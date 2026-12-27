using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Vmcx.Internal;

/// <summary>
/// Hyper-V 存储容器（VmDataStore.dll / VMGS / GPT）统一使用的标准 IEEE 802.3 CRC-32（反射多项式 0xEDB88320）。
/// </summary>
internal static class HyperVCrc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint crc = i;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
            table[i] = crc;
        }
        return table;
    }

    internal static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < data.Length; i++)
            crc = Table[(byte)(crc ^ data[i])] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }

    internal static uint ComputeWithZeroedField(ReadOnlySpan<byte> data, int zeroOffset, int zeroCount)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < zeroOffset; i++)
            crc = Table[(byte)(crc ^ data[i])] ^ (crc >> 8);
        for (int i = 0; i < zeroCount; i++)
            crc = Table[(byte)crc] ^ (crc >> 8);
        for (int i = zeroOffset + zeroCount; i < data.Length; i++)
            crc = Table[(byte)(crc ^ data[i])] ^ (crc >> 8);
        return crc ^ 0xFFFFFFFFu;
    }
}

internal interface IVmBinarySource
{
    long Length { get; }
    void ReadExactly(long offset, Span<byte> destination);
}

internal sealed class MemoryBinarySource(byte[] buffer) : IVmBinarySource
{
    public long Length => buffer.Length;

    public void ReadExactly(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > buffer.Length - destination.Length)
            throw new IOException($"Out-of-bounds container read at 0x{offset:X} ({destination.Length} bytes).");
        buffer.AsSpan((int)offset, destination.Length).CopyTo(destination);
    }
}

internal sealed class FileHandleBinarySource(SafeFileHandle handle, long length) : IVmBinarySource
{
    public long Length => length;

    public void ReadExactly(long offset, Span<byte> destination)
    {
        if (offset < 0 || offset > length - destination.Length)
            throw new IOException($"Out-of-bounds file read at 0x{offset:X} ({destination.Length} bytes).");

        int total = 0;
        while (total < destination.Length)
        {
            int read = RandomAccess.Read(handle, destination[total..], offset + total);
            if (read <= 0)
                throw new IOException($"Unexpected EOF while reading at 0x{offset + total:X}.");
            total += read;
        }
    }
}

internal sealed class WalOverlayBinarySource(IVmBinarySource inner, IReadOnlyList<(long TargetOffset, byte[] Data)> overlays) : IVmBinarySource
{
    public long Length => inner.Length;

    public void ReadExactly(long offset, Span<byte> destination)
    {
        inner.ReadExactly(offset, destination);
        long readEnd = offset + destination.Length;
        for (int i = 0; i < overlays.Count; i++)
        {
            var (targetOffset, data) = overlays[i];
            long overlayEnd = targetOffset + data.Length;
            long start = Math.Max(offset, targetOffset);
            long end = Math.Min(readEnd, overlayEnd);
            if (start < end)
            {
                int count = (int)(end - start);
                data.AsSpan((int)(start - targetOffset), count).CopyTo(destination[(int)(start - offset)..]);
            }
        }
    }
}

/// <summary>
/// 纯托管零拷贝 VmDataStore（魔数 0x01282014，.vmcx 与 .vmrs 共用）只读容器解析器。
/// 完整对齐 VmDataStore.dll 双文件头序列裁决、ReplayLog 校验与内存重放、ObjectTable 链遍历、
/// KeyTable/KeyTableEntry CRC-32 校验以及 _stricmp + InsertionSequence 兄弟排序与选择器路径拼接语义。
/// </summary>
internal static class VmDataStoreReader
{
    internal const uint HeaderMagic = 0x01282014u;
    internal const int HeaderSize = 0x2E;
    internal const int HeaderSlot1Offset = 0x1000;
    internal const long FirstObjectTableOffset = 0x2000;

    internal const uint ObjectTableMagic = 0x01110001u;
    internal const int ObjectTableHeaderSize = 8;
    internal const int ObjectTableEntrySize = 0x12;

    internal const uint ReplayLogMagic = 0x01110003u;
    internal const int ReplayLogHeaderSize = 0x22;
    internal const int ReplayLogEntrySize = 0x1C;
    internal const uint MaxHardenedReplayEntries = 0x09249248u;

    internal const int KeyTableHeaderSize = 0x0A;
    internal const int KeyEntryHeaderSizeV302 = 0x15;
    internal const int KeyEntryHeaderSizeV102 = 0x11;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    internal readonly record struct StorageHeader(
        int Slot,
        bool Valid,
        uint Signature,
        uint Checksum,
        ushort SequenceNumber,
        uint FormatVersion,
        uint DataVersion,
        uint DataAlignment,
        ulong ReplayLogOffset,
        ulong ReplayLogSize,
        uint ReplayLogHeaderBytes);

    internal readonly record struct ReplayLogSummary(
        bool Present,
        ulong Offset,
        ulong Size,
        uint HeaderBytes,
        uint CurrentEntryCount,
        uint MaxEntryCount,
        bool TrimmedTail,
        bool HasChangeTracking);

    internal readonly record struct OutOfLinePointer(
        uint ActualDataSize,
        ulong FileOffset,
        uint AllocatedSize,
        bool TrimmedTail);

    internal sealed class ParsedKeyNode
    {
        internal required ushort TableIndex { get; init; }
        internal required uint EntryOffset { get; init; }
        internal required byte RawType { get; init; }
        internal required byte Flags { get; init; }
        internal required ushort ParentTableIndex { get; init; }
        internal required uint ParentTableOffset { get; init; }
        internal required uint InsertionSequence { get; init; }
        internal required int LoadOrder { get; init; }
        internal required byte[] Utf8Name { get; init; }
        internal required string Name { get; init; }
        internal byte[]? InlineBytes { get; init; }
        internal OutOfLinePointer? OutOfLine { get; init; }
        internal List<ParsedKeyNode>? Children { get; set; }
        internal string FullPath { get; set; } = string.Empty;

        internal bool IsContainer => RawType == 9;
        internal bool IsSelector => (Flags & 0x02) != 0;
        internal bool IsOutOfLine => (Flags & 0x01) != 0;
    }

    internal sealed class ParsedContainer
    {
        internal required IVmBinarySource Source { get; init; }
        internal required int ActiveHeaderSlot { get; init; }
        internal required StorageHeader ActiveHeader { get; init; }
        internal required StorageHeader Header0 { get; init; }
        internal required StorageHeader Header1 { get; init; }
        internal required ReplayLogSummary ReplayLog { get; init; }
        internal required int ObjectTableCount { get; init; }
        internal required int NonEmptyObjectCount { get; init; }
        internal required int KeyTableCount { get; init; }
        internal required int TrimmedFileObjectCount { get; init; }
        internal required IReadOnlyList<ParsedKeyNode> RootChildren { get; init; }
        internal required IReadOnlyList<ParsedKeyNode> AllNodes { get; init; }
        internal required IReadOnlyDictionary<string, ParsedKeyNode> NodesByLowerPath { get; init; }
        internal required IReadOnlyList<ParsedKeyNode> OutOfLineNodes { get; init; }

        internal byte[] ReadNodePayloadBytes(ParsedKeyNode node, long maxAllowedBytes)
        {
            if (node.IsOutOfLine)
            {
                var ool = node.OutOfLine ?? throw new IOException($"Missing out-of-line descriptor on '{node.FullPath}'.");
                if (ool.ActualDataSize > maxAllowedBytes)
                    throw new InvalidDataException(SR.Vmcx_ValueTooLarge);
                var data = new byte[ool.ActualDataSize];
                if (data.Length > 0)
                    Source.ReadExactly(checked((long)ool.FileOffset), data);
                return data;
            }
            byte[] inline = node.InlineBytes ?? [];
            if (inline.Length > maxAllowedBytes)
                throw new InvalidDataException(SR.Vmcx_ValueTooLarge);
            return inline;
        }
    }

    internal static List<VmcxEntry> ReadEntriesFromBuffer(byte[] bytes, Guid owner)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var container = Parse(new MemoryBinarySource(bytes));
        return BuildVmcxEntries(container, owner);
    }

    internal static (StorageHeader Active, int ActiveSlot, StorageHeader Slot0, StorageHeader Slot1) ReadHeadersOnly(IVmBinarySource source)
    {
        if (source.Length < HeaderSlot1Offset + HeaderSize)
            throw new IOException("VmDataStore file is smaller than the dual-header minimum size.");

        Span<byte> buf0 = stackalloc byte[HeaderSize];
        Span<byte> buf1 = stackalloc byte[HeaderSize];
        source.ReadExactly(0, buf0);
        source.ReadExactly(HeaderSlot1Offset, buf1);

        var h0 = ParseHeader(buf0, 0);
        var h1 = ParseHeader(buf1, 1);
        var (active, slot) = SelectActiveHeader(h0, h1);
        return (active, slot, h0, h1);
    }

    internal static ParsedContainer Parse(IVmBinarySource rawSource)
    {
        var (active, activeSlot, h0, h1) = ReadHeadersOnly(rawSource);
        if (active.FormatVersion < 0x102)
            throw new NotSupportedException($"Legacy VmDataStore format 0x{active.FormatVersion:X} is not supported.");

        var (effectiveSource, replaySummary) = InspectAndOverlayReplayLog(rawSource, active);

        // 1. Walk singly-linked ObjectTable chain starting at 0x2000.
        var seenTables = new HashSet<ulong>();
        var keyTables = new List<(ulong Offset, uint Size)>();
        var fileObjects = new Dictionary<ulong, uint>();
        int objectTableCount = 0;
        int nonEmptyObjectCount = 0;
        int trimmedFileObjects = 0;
        ulong? nextTableOffset = (ulong)FirstObjectTableOffset;
        Span<byte> tableHdr = stackalloc byte[ObjectTableHeaderSize];

        while (nextTableOffset is ulong tableOff)
        {
            if (!seenTables.Add(tableOff) || seenTables.Count > 65536)
                throw new IOException($"Cyclic or excessive ObjectTable chain at 0x{tableOff:X}.");
            if (tableOff > (ulong)effectiveSource.Length || (ulong)effectiveSource.Length - tableOff < ObjectTableHeaderSize)
                throw new IOException($"ObjectTable header truncated at 0x{tableOff:X}.");

            effectiveSource.ReadExactly((long)tableOff, tableHdr);
            uint tableSig = BinaryPrimitives.ReadUInt32LittleEndian(tableHdr[..4]);
            uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(tableHdr[4..8]);
            if (tableSig != ObjectTableMagic)
                throw new IOException($"Invalid ObjectTable magic 0x{tableSig:X8} at 0x{tableOff:X}.");
            if (entryCount > 4_194_304)
                throw new IOException($"Excessive ObjectTable entry count {entryCount} at 0x{tableOff:X}.");

            ulong tableBytesU64 = ObjectTableHeaderSize + (ulong)entryCount * ObjectTableEntrySize;
            if (tableBytesU64 > (ulong)effectiveSource.Length - tableOff || tableBytesU64 > int.MaxValue)
                throw new IOException($"ObjectTable body exceeds EOF at 0x{tableOff:X}.");

            var rawTable = new byte[(int)tableBytesU64];
            effectiveSource.ReadExactly((long)tableOff, rawTable);
            objectTableCount++;

            ulong? chainedNext = null;
            for (uint idx = 0; idx < entryCount; idx++)
            {
                ReadOnlySpan<byte> eb = rawTable.AsSpan(ObjectTableHeaderSize + (int)(idx * ObjectTableEntrySize), ObjectTableEntrySize);
                byte objType = eb[0];
                if (objType == 0)
                    continue;

                uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(eb.Slice(1, 4));
                ulong objOffset = BinaryPrimitives.ReadUInt64LittleEndian(eb.Slice(5, 8));
                uint objSize = BinaryPrimitives.ReadUInt32LittleEndian(eb.Slice(13, 4));
                byte objFlags = eb[17];

                if (active.FormatVersion >= 0x301 && HyperVCrc32.ComputeWithZeroedField(eb, 1, 4) != storedCrc)
                    throw new IOException($"ObjectTable entry CRC mismatch at table 0x{tableOff:X} slot {idx}.");

                if ((objType == 5 || objType > 7) && (objFlags & 0x01) != 0)
                    throw new NotSupportedException($"Unsupported VmDataStore object type {objType}.");

                nonEmptyObjectCount++;
                if (objType == 1)
                {
                    if (idx != entryCount - 1)
                        throw new IOException($"Chained ObjectTable must occupy the final slot (table 0x{tableOff:X} slot {idx}).");
                    chainedNext = objOffset;
                }

                bool exceedsEof = objOffset > (ulong)effectiveSource.Length || objSize > (ulong)effectiveSource.Length - objOffset;
                if (exceedsEof)
                {
                    if (objType == 3 && objOffset < (ulong)effectiveSource.Length)
                    {
                        trimmedFileObjects++;
                    }
                    else if (objType is not (4 or 6))
                    {
                        throw new IOException($"Object type {objType} at 0x{objOffset:X}+0x{objSize:X} overflows file length 0x{effectiveSource.Length:X}.");
                    }
                }

                if (objType == 2)
                {
                    keyTables.Add((objOffset, objSize));
                }
                else if (objType == 3)
                {
                    if (!fileObjects.TryAdd(objOffset, objSize))
                        throw new IOException($"Duplicate FileObject offset 0x{objOffset:X} in ObjectTable.");
                }
            }

            nextTableOffset = chainedNext;
        }

        // 2. Parse all KeyTables and KeyTableEntry records.
        int entryHeaderSize = active.FormatVersion >= 0x302 ? KeyEntryHeaderSizeV302 : KeyEntryHeaderSizeV102;
        var seenTableIndices = new HashSet<ushort>();
        var nodesByPos = new Dictionary<(ushort TableIndex, uint Offset), ParsedKeyNode>();
        var allNodes = new List<ParsedKeyNode>();
        var oolNodes = new List<ParsedKeyNode>();
        int loadOrder = 0;

        foreach (var (ktOffset, ktSize) in keyTables)
        {
            if (ktSize < KeyTableHeaderSize || ktSize > VmcxDocument.MaximumLength)
                throw new IOException($"Invalid KeyTable size 0x{ktSize:X} at 0x{ktOffset:X}.");

            var kraw = new byte[(int)ktSize];
            effectiveSource.ReadExactly((long)ktOffset, kraw);

            ushort ktType = BinaryPrimitives.ReadUInt16LittleEndian(kraw.AsSpan(0, 2));
            ushort tableIndex = BinaryPrimitives.ReadUInt16LittleEndian(kraw.AsSpan(2, 2));
            uint ktCrc = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(6, 4));
            if (ktType != 2 || HyperVCrc32.ComputeWithZeroedField(kraw.AsSpan(0, KeyTableHeaderSize), 6, 4) != ktCrc)
                throw new IOException($"KeyTable header validation failed at 0x{ktOffset:X}.");
            if (!seenTableIndices.Add(tableIndex))
                throw new IOException($"Duplicate KeyTable index {tableIndex} at 0x{ktOffset:X}.");

            int pos = KeyTableHeaderSize;
            while (pos + entryHeaderSize < kraw.Length)
            {
                byte etype = kraw[pos];
                byte eflags = kraw[pos + 1];
                uint totalEntrySize = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(pos + 2, 4));
                if (totalEntrySize < (uint)entryHeaderSize || totalEntrySize > (uint)(kraw.Length - pos))
                    throw new IOException($"KeyTableEntry size {totalEntrySize} out of bounds in KeyTable {tableIndex} at 0x{pos:X}.");

                if (etype == 1) // Free slot
                {
                    pos += (int)totalEntrySize;
                    continue;
                }

                if (etype is < 3 or > 9)
                    throw new IOException($"Invalid KeyTableEntry type {etype} in KeyTable {tableIndex} at 0x{pos:X}.");

                ushort parentTableIdx = BinaryPrimitives.ReadUInt16LittleEndian(kraw.AsSpan(pos + 6, 2));
                uint parentTableOff = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(pos + 8, 4));
                uint entryCrc = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(pos + 12, 4));
                uint insertionSeq = entryHeaderSize == KeyEntryHeaderSizeV302
                    ? BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(pos + 16, 4))
                    : 0u;
                byte nameLen = kraw[pos + (entryHeaderSize - 1)];

                if (nameLen == 0 || entryHeaderSize + nameLen > (int)totalEntrySize)
                    throw new IOException($"Invalid KeyTableEntry name length {nameLen} in KeyTable {tableIndex} at 0x{pos:X}.");

                int nameStart = pos + entryHeaderSize;
                ReadOnlySpan<byte> rawNameSpan = kraw.AsSpan(nameStart, nameLen);
                int nulIdx = rawNameSpan.IndexOf((byte)0);
                if (nulIdx < 0)
                    throw new IOException($"KeyTableEntry name missing NUL terminator in KeyTable {tableIndex} at 0x{pos:X}.");

                byte[] utf8Name = rawNameSpan[..nulIdx].ToArray();
                string decodedName;
                try
                {
                    decodedName = StrictUtf8.GetString(utf8Name);
                }
                catch (DecoderFallbackException ex)
                {
                    throw new IOException($"Invalid UTF-8 key name in KeyTable {tableIndex} at 0x{pos:X}.", ex);
                }

                int dataStart = nameStart + nameLen;
                int maxDataAvailable = pos + (int)totalEntrySize - dataStart;
                bool isOol = (eflags & 0x01) != 0;
                int dataLen;
                byte[]? inlineBytes = null;
                OutOfLinePointer? ool = null;

                if (isOol)
                {
                    if (etype is not (6 or 7) || maxDataAvailable < 12)
                        throw new IOException($"Invalid out-of-line KeyTableEntry in KeyTable {tableIndex} at 0x{pos:X}.");
                    dataLen = 12;
                    uint actualSize = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(dataStart, 4));
                    ulong fileObjOffset = BinaryPrimitives.ReadUInt64LittleEndian(kraw.AsSpan(dataStart + 4, 8));
                    if (!fileObjects.TryGetValue(fileObjOffset, out uint allocSize))
                        throw new IOException($"Missing FileObject at 0x{fileObjOffset:X} for '{decodedName}'.");
                    if (actualSize > allocSize)
                        throw new IOException($"Out-of-line size {actualSize} exceeds allocated size {allocSize} for '{decodedName}'.");
                    if (fileObjOffset > (ulong)effectiveSource.Length || actualSize > (ulong)effectiveSource.Length - fileObjOffset)
                        throw new IOException($"Out-of-line payload truncated at 0x{fileObjOffset:X}+0x{actualSize:X} for '{decodedName}'.");

                    bool trimmedTail = fileObjOffset + allocSize > (ulong)effectiveSource.Length;
                    ool = new OutOfLinePointer(actualSize, fileObjOffset, allocSize, trimmedTail);
                }
                else
                {
                    switch (etype)
                    {
                        case 3:
                        case 4:
                        case 5:
                            dataLen = 8;
                            if (maxDataAvailable < 8)
                                throw new IOException($"Truncated 64-bit value in KeyTable {tableIndex} at 0x{pos:X}.");
                            inlineBytes = kraw.AsSpan(dataStart, 8).ToArray();
                            break;
                        case 8:
                            dataLen = 4;
                            if (maxDataAvailable < 4)
                                throw new IOException($"Truncated Boolean value in KeyTable {tableIndex} at 0x{pos:X}.");
                            inlineBytes = kraw.AsSpan(dataStart, 4).ToArray();
                            break;
                        case 9:
                            dataLen = 12;
                            if (maxDataAvailable < 12)
                                throw new IOException($"Truncated Node payload in KeyTable {tableIndex} at 0x{pos:X}.");
                            break;
                        case 6:
                        case 7:
                            if (maxDataAvailable < 4)
                                throw new IOException($"Truncated length prefix in KeyTable {tableIndex} at 0x{pos:X}.");
                            uint byteLength = BinaryPrimitives.ReadUInt32LittleEndian(kraw.AsSpan(dataStart, 4));
                            if (byteLength > (uint)(maxDataAvailable - 4))
                                throw new IOException($"Inline value length {byteLength} exceeds entry bounds in KeyTable {tableIndex} at 0x{pos:X}.");
                            dataLen = 4 + (int)byteLength;
                            inlineBytes = kraw.AsSpan(dataStart + 4, (int)byteLength).ToArray();
                            break;
                        default:
                            throw new IOException($"Unsupported KeyTableEntry type {etype}.");
                    }
                }

                int crcBytes = entryHeaderSize + nameLen + dataLen;
                if (HyperVCrc32.ComputeWithZeroedField(kraw.AsSpan(pos, crcBytes), 0x0C, 4) != entryCrc)
                    throw new IOException($"KeyTableEntry CRC-32 mismatch for '{decodedName}' in KeyTable {tableIndex} at 0x{pos:X}.");

                var node = new ParsedKeyNode
                {
                    TableIndex = tableIndex,
                    EntryOffset = (uint)pos,
                    RawType = etype,
                    Flags = eflags,
                    ParentTableIndex = parentTableIdx,
                    ParentTableOffset = parentTableOff,
                    InsertionSequence = insertionSeq,
                    LoadOrder = loadOrder++,
                    Utf8Name = utf8Name,
                    Name = decodedName,
                    InlineBytes = inlineBytes,
                    OutOfLine = ool,
                };

                if (allNodes.Count >= 1_000_000)
                    throw new InvalidDataException(SR.Vmcx_TooManyNodes);

                nodesByPos.Add((tableIndex, (uint)pos), node);
                allNodes.Add(node);
                if (isOol)
                    oolNodes.Add(node);

                pos += (int)totalEntrySize;
            }

            if (pos != kraw.Length)
                throw new IOException($"KeyTable {tableIndex} at 0x{ktOffset:X} ended with {kraw.Length - pos} trailing untiled bytes.");
        }

        // 3. Link parent-child hierarchy, sort children with exact _stricmp + InsertionSequence, and resolve full paths.
        var rootChildren = new List<ParsedKeyNode>();
        foreach (var node in allNodes)
        {
            if (node.ParentTableIndex == 0 && node.ParentTableOffset == 0)
            {
                rootChildren.Add(node);
                continue;
            }

            if (!nodesByPos.TryGetValue((node.ParentTableIndex, node.ParentTableOffset), out var parent) || !parent.IsContainer)
                throw new IOException($"KeyTableEntry '{node.Name}' references missing or non-container parent ({node.ParentTableIndex}, 0x{node.ParentTableOffset:X}).");

            (parent.Children ??= []).Add(node);
        }

        rootChildren.Sort(CompareSiblings);
        foreach (var node in allNodes)
            node.Children?.Sort(CompareSiblings);

        var nodesByLowerPath = new Dictionary<string, ParsedKeyNode>(allNodes.Count, StringComparer.OrdinalIgnoreCase);
        int visitedCount = 0;
        var stack = new Stack<(ParsedKeyNode Node, string ParentPath, int Depth)>();
        for (int i = rootChildren.Count - 1; i >= 0; i--)
            stack.Push((rootChildren[i], string.Empty, 1));

        while (stack.Count > 0)
        {
            var (node, parentPath, depth) = stack.Pop();
            if (depth > 256)
                throw new InvalidDataException(SR.Vmcx_NodeDepthInvalidOrTooDeep);
            if (++visitedCount > allNodes.Count)
                throw new IOException("Cycle detected in KeyTable parent hierarchy.");

            string segment = node.IsContainer ? FormatContainerSegment(node) : node.Name;
            string fullPath = parentPath + "/" + segment;
            node.FullPath = fullPath;
            nodesByLowerPath.TryAdd(fullPath, node);

            if (node.Children is { Count: > 0 } children)
            {
                for (int i = children.Count - 1; i >= 0; i--)
                    stack.Push((children[i], fullPath, depth + 1));
            }
        }

        if (visitedCount != allNodes.Count)
            throw new IOException("Disconnected cycle detected in KeyTable parent hierarchy.");

        oolNodes.Sort(static (a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));

        return new ParsedContainer
        {
            Source = effectiveSource,
            ActiveHeaderSlot = activeSlot,
            ActiveHeader = active,
            Header0 = h0,
            Header1 = h1,
            ReplayLog = replaySummary,
            ObjectTableCount = objectTableCount,
            NonEmptyObjectCount = nonEmptyObjectCount,
            KeyTableCount = keyTables.Count,
            TrimmedFileObjectCount = trimmedFileObjects,
            RootChildren = rootChildren,
            AllNodes = allNodes,
            NodesByLowerPath = nodesByLowerPath,
            OutOfLineNodes = oolNodes,
        };
    }

    private static List<VmcxEntry> BuildVmcxEntries(ParsedContainer container, Guid owner)
    {
        var entries = new List<VmcxEntry>(container.AllNodes.Count + 1)
        {
            new(owner, 0, null, "RootNode", "RootNode", null, false)
        };

        var stack = new Stack<(ParsedKeyNode Node, int ParentId)>();
        for (int i = container.RootChildren.Count - 1; i >= 0; i--)
            stack.Push((container.RootChildren[i], 0));

        while (stack.Count > 0)
        {
            var (node, parentId) = stack.Pop();
            VmcxValue? value = node.IsContainer ? null : DecodeVmcxValue(container, node);
            int id = entries.Count;
            entries.Add(new(owner, id, parentId, node.Name, node.FullPath, value, node.IsSelector));

            if (node.Children is { Count: > 0 } children)
            {
                for (int i = children.Count - 1; i >= 0; i--)
                    stack.Push((children[i], id));
            }
        }

        return entries;
    }

    private static VmcxValue DecodeVmcxValue(ParsedContainer container, ParsedKeyNode node)
    {
        byte[] data = container.ReadNodePayloadBytes(node, VmcxDocument.MaximumLength);
        return node.RawType switch
        {
            3 when data.Length == 8 => VmcxValue.Integer(BinaryPrimitives.ReadInt64LittleEndian(data)),
            4 when data.Length == 8 => VmcxValue.UnsignedInteger(BinaryPrimitives.ReadUInt64LittleEndian(data)),
            5 when data.Length == 8 && double.IsFinite(BitConverter.ToDouble(data)) => VmcxValue.Double(BitConverter.ToDouble(data)),
            8 when data.Length == 4 => VmcxValue.Boolean(BinaryPrimitives.ReadUInt32LittleEndian(data) != 0),
            6 when data.Length % 2 == 0 => new VmcxValue(VmcxValueType.String, DecodeStrictUtf16(data)),
            7 => VmcxValue.Raw(data),
            _ => throw new NotSupportedException(SR.Vmcx_DataStoreValueTypeUnsupported(node.RawType, data.Length)),
        };
    }

    internal static string DecodeStrictUtf16(byte[] data)
    {
        try
        {
            return StrictUtf16Le.GetString(data);
        }
        catch (DecoderFallbackException ex)
        {
            throw new IOException("Invalid UTF-16 string payload in VmDataStore.", ex);
        }
    }

    private static string FormatContainerSegment(ParsedKeyNode container)
    {
        // Matches HyperVStorageKeyTableEntry::GetSubComponent (RVA 0x4B1C8):
        // scans sorted children for the first entry with (Flags & 0x02) != 0, requiring inline String (Type == 6, (Flags & 0x01) == 0).
        if (container.Children is { Count: > 0 } children)
        {
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if ((child.Flags & 0x02) == 0)
                    continue;
                if (child.RawType != 6 || child.IsOutOfLine || child.InlineBytes is not { } bytes || bytes.Length % 2 != 0)
                    return container.Name;
                string selectorVal = DecodeStrictUtf16(bytes);
                return $"{container.Name}[{child.Name}=\"{selectorVal}\"]";
            }
        }
        return container.Name;
    }

    private static int CompareSiblings(ParsedKeyNode a, ParsedKeyNode b)
    {
        int cmp = CompareUtf8AsciiCaseInsensitive(a.Utf8Name, b.Utf8Name);
        if (cmp != 0)
            return cmp;
        cmp = a.InsertionSequence.CompareTo(b.InsertionSequence);
        return cmp != 0 ? cmp : a.LoadOrder.CompareTo(b.LoadOrder);
    }

    /// <summary>
    /// 精确匹配 VmDataStore.dll KeyTableMapTraits 调用的 C 运行时 _stricmp（将 ASCII 'A'..'Z' 折叠至 'a'..'z' 后按无符号字节序比较）。
    /// </summary>
    internal static int CompareUtf8AsciiCaseInsensitive(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        int min = Math.Min(a.Length, b.Length);
        for (int i = 0; i < min; i++)
        {
            byte ca = a[i];
            byte cb = b[i];
            if (ca is >= (byte)'A' and <= (byte)'Z')
                ca = (byte)(ca + 32);
            if (cb is >= (byte)'A' and <= (byte)'Z')
                cb = (byte)(cb + 32);
            if (ca != cb)
                return ca - cb;
        }
        return a.Length - b.Length;
    }

    private static StorageHeader ParseHeader(ReadOnlySpan<byte> raw, int slot)
    {
        uint sig = BinaryPrimitives.ReadUInt32LittleEndian(raw[..4]);
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(4, 4));
        ushort seq = BinaryPrimitives.ReadUInt16LittleEndian(raw.Slice(8, 2));
        uint fmtVer = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(10, 4));
        uint dataVer = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(14, 4));
        uint align = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(22, 4));
        ulong logOff = BinaryPrimitives.ReadUInt64LittleEndian(raw.Slice(26, 8));
        ulong logSz = BinaryPrimitives.ReadUInt64LittleEndian(raw.Slice(34, 8));
        uint logHdrSz = BinaryPrimitives.ReadUInt32LittleEndian(raw.Slice(42, 4));

        uint calcCrc = HyperVCrc32.ComputeWithZeroedField(raw[..HeaderSize], 4, 4);
        bool valid = sig == HeaderMagic
            && calcCrc == storedCrc
            && fmtVer >= 0x100
            && ((fmtVer >> 8) & 0xFF) <= 4
            && align is >= 0x1000 and <= 0x10000
            && logHdrSz <= logSz;

        return new StorageHeader(slot, valid, sig, storedCrc, seq, fmtVer, dataVer, align, logOff, logSz, logHdrSz);
    }

    private static (StorageHeader Active, int Slot) SelectActiveHeader(StorageHeader h0, StorageHeader h1)
    {
        if (!h0.Valid && !h1.Valid)
            throw new IOException("Both VmDataStore redundant headers failed validation.");
        if (h0.Valid && !h1.Valid)
            return (h0, 0);
        if (h1.Valid && !h0.Valid)
            return (h1, 1);

        if (h0.SequenceNumber == h1.SequenceNumber)
            throw new IOException($"Duplicate sequence number {h0.SequenceNumber} in both VmDataStore headers.");
        if (h0.SequenceNumber == unchecked((ushort)(h1.SequenceNumber + 1)))
            return (h0, 0);
        if (h1.SequenceNumber == unchecked((ushort)(h0.SequenceNumber + 1)))
            return (h1, 1);

        throw new IOException($"Sequence gap between VmDataStore headers: slot0={h0.SequenceNumber}, slot1={h1.SequenceNumber}.");
    }

    private static (IVmBinarySource Source, ReplayLogSummary Summary) InspectAndOverlayReplayLog(
        IVmBinarySource rawSource,
        StorageHeader active)
    {
        if (active.ReplayLogSize == 0)
            return (rawSource, new ReplayLogSummary(false, 0, 0, 0, 0, 0, false, false));

        ulong fileLen = (ulong)rawSource.Length;
        if (active.ReplayLogOffset > fileLen || fileLen - active.ReplayLogOffset < ReplayLogHeaderSize)
            throw new IOException($"ReplayLog header truncated at 0x{active.ReplayLogOffset:X}.");

        bool trimmedTail = active.ReplayLogSize > fileLen - active.ReplayLogOffset;
        ulong readableHdr = Math.Min(active.ReplayLogHeaderBytes, fileLen - active.ReplayLogOffset);
        if (readableHdr is < ReplayLogHeaderSize or > int.MaxValue)
            throw new IOException($"Invalid ReplayLog header buffer size 0x{readableHdr:X}.");

        var hdrBuf = new byte[(int)readableHdr];
        rawSource.ReadExactly((long)active.ReplayLogOffset, hdrBuf);

        uint logSig = BinaryPrimitives.ReadUInt32LittleEndian(hdrBuf.AsSpan(0, 4));
        uint logCrc = BinaryPrimitives.ReadUInt32LittleEndian(hdrBuf.AsSpan(4, 4));
        uint curEntries = BinaryPrimitives.ReadUInt32LittleEndian(hdrBuf.AsSpan(8, 4));
        uint maxEntries = BinaryPrimitives.ReadUInt32LittleEndian(hdrBuf.AsSpan(13, 4));
        bool hasChangeTracking = hdrBuf[17] != 0;

        if (logSig != ReplayLogMagic || HyperVCrc32.ComputeWithZeroedField(hdrBuf.AsSpan(0, ReplayLogHeaderSize), 4, 4) != logCrc)
            throw new IOException("ReplayLog header magic or CRC-32 validation failed.");
        if (maxEntries == 0 || curEntries > maxEntries || curEntries > MaxHardenedReplayEntries)
            throw new IOException($"Invalid ReplayLog entry counts ({curEntries}/{maxEntries}).");

        var summary = new ReplayLogSummary(
            Present: true,
            Offset: active.ReplayLogOffset,
            Size: active.ReplayLogSize,
            HeaderBytes: active.ReplayLogHeaderBytes,
            CurrentEntryCount: curEntries,
            MaxEntryCount: maxEntries,
            TrimmedTail: trimmedTail,
            HasChangeTracking: hasChangeTracking);

        if (curEntries == 0)
            return (rawSource, summary);

        if (trimmedTail)
            throw new IOException($"Active ReplayLog ({curEntries} entries) overflows file EOF.");

        ulong requiredHeaderBytes = ReplayLogHeaderSize + (ulong)curEntries * ReplayLogEntrySize;
        if (requiredHeaderBytes > (ulong)hdrBuf.Length)
            throw new IOException("Active ReplayLog entry array truncated.");

        var overlays = new List<(long TargetOffset, byte[] Data)>((int)curEntries);
        for (uint i = 0; i < curEntries; i++)
        {
            ReadOnlySpan<byte> eb = hdrBuf.AsSpan(ReplayLogHeaderSize + (int)(i * ReplayLogEntrySize), ReplayLogEntrySize);
            ulong targetOff = BinaryPrimitives.ReadUInt64LittleEndian(eb[..8]);
            uint dataSize = BinaryPrimitives.ReadUInt32LittleEndian(eb.Slice(8, 4));
            ulong relOff = BinaryPrimitives.ReadUInt64LittleEndian(eb.Slice(12, 8));
            uint entryCrc = BinaryPrimitives.ReadUInt32LittleEndian(eb.Slice(20, 4));
            uint dataCrc = BinaryPrimitives.ReadUInt32LittleEndian(eb.Slice(24, 4));

            if (HyperVCrc32.ComputeWithZeroedField(eb, 20, 4) != entryCrc)
                throw new IOException($"ReplayLog entry {i} CRC-32 mismatch.");
            if (relOff < active.ReplayLogHeaderBytes || relOff > active.ReplayLogSize || dataSize > active.ReplayLogSize - relOff)
                throw new IOException($"ReplayLog entry {i} data range out of bounds.");
            if (targetOff > fileLen || dataSize > fileLen - targetOff)
                throw new IOException($"ReplayLog entry {i} target offset out of bounds.");

            // Target must not overlap the ReplayLog region itself.
            ulong targetEnd = targetOff + dataSize;
            ulong logEnd = active.ReplayLogOffset + active.ReplayLogSize;
            if (targetOff < logEnd && targetEnd > active.ReplayLogOffset)
                throw new IOException($"ReplayLog entry {i} overlaps ReplayLog region.");

            var payload = new byte[dataSize];
            if (dataSize > 0)
                rawSource.ReadExactly((long)(active.ReplayLogOffset + relOff), payload);
            if (HyperVCrc32.Compute(payload) != dataCrc)
                throw new IOException($"ReplayLog entry {i} payload CRC-32 mismatch.");

            overlays.Add(((long)targetOff, payload));
        }

        return (new WalOverlayBinarySource(rawSource, overlays), summary);
    }
}
