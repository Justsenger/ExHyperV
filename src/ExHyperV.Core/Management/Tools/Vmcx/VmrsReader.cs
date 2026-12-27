using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Tools;
using ExHyperV.Vmcx.Internal;

namespace ExHyperV.Vmcx;

internal readonly record struct VmrsHeaderSnapshot(
    string FilePath,
    long FileLength,
    int ActiveHeaderSlot,
    ushort SequenceNumber,
    uint FormatVersion,
    uint DataVersion,
    uint DataAlignment,
    ulong ReplayLogOffset,
    ulong ReplayLogSize);

internal readonly record struct VmrsVdevVersionEntry(
    string Path,
    long RawVersion,
    int Major,
    int Minor);

internal readonly record struct VmrsPartitionStateSummary(
    int PayloadBytes,
    ulong PlainEnd,
    ulong TotalEnd,
    uint? Version,
    uint? VirtualProcessorCount,
    bool HasPlaintextSummary,
    bool IsEncrypted,
    string? EncryptionAlgorithm,
    bool TailIntegrityValid);

internal readonly record struct VmrsRamMemoryBlockDescriptor(
    string Path,
    uint Version,
    uint Flags,
    ulong TotalPageCount,
    long ConfiguredRamMiB,
    ulong RamIndex,
    ulong BaseGpaPage,
    ulong NumaNode,
    ulong PersistId);

internal readonly record struct VmrsRamBlocksSummary(
    int BlockCount,
    long TotalStoredBytes,
    bool IsEncryptedXts,
    bool AllEncryptedBlocksSectorAligned,
    int VerifiedCompressedBlocks,
    long VerifiedPages);

internal readonly record struct VmrsVtpmSummary(
    bool HasKeyProtector,
    int KeyProtectorBytes,
    int? NvramBytes,
    bool? NvramSha256Valid,
    int? RuntimeStateBytes,
    bool? RuntimeStateSha256Valid,
    int? DeviceSavedStateBytes);

internal sealed record VmrsInspection(
    string FilePath,
    long FileLength,
    int ActiveHeaderSlot,
    ushort SequenceNumber,
    uint FormatVersion,
    uint DataAlignment,
    int ObjectTableCount,
    int NonEmptyObjectCount,
    int KeyTableCount,
    int KeyEntryCount,
    int OutOfLineObjectCount,
    int TrimmedFileObjectCount,
    uint ReplayLogPendingEntries,
    IReadOnlyList<string> TopLevelNamespaces,
    string? SavedStateType,
    long? VmVersion,
    string? VmwpVersion,
    IReadOnlyList<VmrsVdevVersionEntry> VdevVersions,
    VmrsPartitionStateSummary? PartitionState,
    IReadOnlyList<VmrsRamMemoryBlockDescriptor> RamMemoryBlocks,
    VmrsRamBlocksSummary? RamBlocks,
    VmrsVtpmSummary Vtpm);

/// <summary>
/// 纯托管按需偏移直读 .vmrs（运行时内存、设备保存态与标准检查点）诊断解析器。
/// 默认仅读取文件头、ObjectTable 链、KeyTable 树与小型元数据块，跳过数 GiB 的 RamBlock 物理内存页。
/// </summary>
internal static class VmrsReader
{
    private const uint VidItemMagic = 0x4954454Du; // 'ITEM' BE / "METI" LE
    private const int RamBlockRawBytes = 0x100000; // 1 MiB = 256 x 4 KiB pages
    private const int XtsSectorAlignment = 0x200;
    private const long MaxMetadataBlobBytes = 64L * 1024 * 1024;

    internal static VmrsHeaderSnapshot InspectHeaderOnly(string path)
    {
        string full = ValidateVmrsPath(path);
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        long length = stream.Length;
        var source = new FileHandleBinarySource(stream.SafeFileHandle, length);
        var (active, slot, _, _) = VmDataStoreReader.ReadHeadersOnly(source);
        return new VmrsHeaderSnapshot(
            full,
            length,
            slot,
            active.SequenceNumber,
            active.FormatVersion,
            active.DataVersion,
            active.DataAlignment,
            active.ReplayLogOffset,
            active.ReplayLogSize);
    }

    internal static VmrsInspection Inspect(string path, bool verifyCompressedRamBlocks = false)
    {
        string full = ValidateVmrsPath(path);
        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        long length = stream.Length;
        var source = new FileHandleBinarySource(stream.SafeFileHandle, length);
        var container = VmDataStoreReader.Parse(source);

        var topLevel = container.RootChildren
            .Select(n => n.Name)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        string? savedType = TryReadString(container, "/savedstate/type");
        long? vmVersion = TryReadInt64(container, "/savedstate/vmversion");
        string? vmwpVersion = TryReadString(container, "/savedstate/vmwpversion");

        var vdevs = new List<VmrsVdevVersionEntry>();
        var ramMemBlocks = new List<VmrsRamMemoryBlockDescriptor>();
        int? vtpmRuntimeBytes = null;
        bool? vtpmRuntimeHashOk = null;
        int? vtpmDeviceStateBytes = null;

        foreach (var node in container.AllNodes)
        {
            if (node.IsContainer)
                continue;

            if (node.Name.Equals("VDEVVersion", StringComparison.OrdinalIgnoreCase) && TryDecodeIntegerLike(node, out long rawVer))
            {
                vdevs.Add(new VmrsVdevVersionEntry(
                    node.FullPath,
                    rawVer,
                    (int)((rawVer >> 8) & 0xFFFF),
                    (int)(rawVer & 0xFF)));
                continue;
            }

            if (node.Name.StartsWith("RamMemoryBlock", StringComparison.OrdinalIgnoreCase)
                && IsAllAsciiDigits(node.Name.AsSpan("RamMemoryBlock".Length)))
            {
                byte[] rmb = container.ReadNodePayloadBytes(node, 256);
                if (rmb.Length == 48)
                {
                    uint ver = BinaryPrimitives.ReadUInt32LittleEndian(rmb.AsSpan(0, 4));
                    uint flags = BinaryPrimitives.ReadUInt32LittleEndian(rmb.AsSpan(4, 4));
                    ulong pages = BinaryPrimitives.ReadUInt64LittleEndian(rmb.AsSpan(8, 8));
                    ulong ramIdx = BinaryPrimitives.ReadUInt64LittleEndian(rmb.AsSpan(16, 8));
                    ulong baseGpa = BinaryPrimitives.ReadUInt64LittleEndian(rmb.AsSpan(24, 8));
                    ulong numa = BinaryPrimitives.ReadUInt64LittleEndian(rmb.AsSpan(32, 8));
                    ulong persistId = BinaryPrimitives.ReadUInt64LittleEndian(rmb.AsSpan(40, 8));
                    ramMemBlocks.Add(new VmrsRamMemoryBlockDescriptor(
                        node.FullPath,
                        ver,
                        flags,
                        pages,
                        checked((long)((pages * 4096UL) / (1024UL * 1024UL))),
                        ramIdx,
                        baseGpa,
                        numa,
                        persistId));
                }
                continue;
            }

            if (node.Name.Equals("vtpm_engine_runtime_state", StringComparison.OrdinalIgnoreCase))
            {
                byte[] rtBlob = container.ReadNodePayloadBytes(node, MaxMetadataBlobBytes);
                vtpmRuntimeBytes = rtBlob.Length;
                if (container.NodesByLowerPath.TryGetValue(node.FullPath + "_hash", out var hashNode))
                {
                    byte[] expectedHash = container.ReadNodePayloadBytes(hashNode, 128);
                    vtpmRuntimeHashOk = expectedHash.Length == 32 && SHA256.HashData(rtBlob).AsSpan().SequenceEqual(expectedHash);
                }
                continue;
            }

            if (node.Name.Equals("vtpm_device_saved_state", StringComparison.OrdinalIgnoreCase))
            {
                vtpmDeviceStateBytes = GetLogicalValueByteLength(node);
            }
        }

        vdevs.Sort(static (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        ramMemBlocks.Sort(static (a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));

        bool hasKeyProtector = container.NodesByLowerPath.TryGetValue("/configuration/security/keys/key_protector", out var kpNode) && !kpNode.IsContainer;
        int kpBytes = hasKeyProtector ? GetLogicalValueByteLength(kpNode!) : 0;

        int? vtpmNvramBytes = null;
        bool? vtpmNvramHashOk = null;
        if (container.NodesByLowerPath.TryGetValue("/configuration/security/vtpm/vtpm_engine_nvram", out var nvNode) && !nvNode.IsContainer)
        {
            byte[] nvBlob = container.ReadNodePayloadBytes(nvNode, MaxMetadataBlobBytes);
            vtpmNvramBytes = nvBlob.Length;
            if (container.NodesByLowerPath.TryGetValue("/configuration/security/vtpm/vtpm_engine_nvram_hash", out var nvHashNode) && !nvHashNode.IsContainer)
            {
                byte[] expectedHash = container.ReadNodePayloadBytes(nvHashNode, 128);
                vtpmNvramHashOk = expectedHash.Length == 32 && SHA256.HashData(nvBlob).AsSpan().SequenceEqual(expectedHash);
            }
        }

        VmrsPartitionStateSummary? partitionState = null;
        if (container.NodesByLowerPath.TryGetValue("/savedstate/savedvm/partition_state", out var psNode) && !psNode.IsContainer)
        {
            byte[] psBytes = container.ReadNodePayloadBytes(psNode, MaxMetadataBlobBytes);
            partitionState = ParsePartitionState(psBytes);
        }

        bool isEncryptedState = partitionState?.IsEncrypted == true;
        VmrsRamBlocksSummary? ramBlocks = InspectRamBlocks(container, isEncryptedState, verifyCompressedRamBlocks);

        return new VmrsInspection(
            FilePath: full,
            FileLength: length,
            ActiveHeaderSlot: container.ActiveHeaderSlot,
            SequenceNumber: container.ActiveHeader.SequenceNumber,
            FormatVersion: container.ActiveHeader.FormatVersion,
            DataAlignment: container.ActiveHeader.DataAlignment,
            ObjectTableCount: container.ObjectTableCount,
            NonEmptyObjectCount: container.NonEmptyObjectCount,
            KeyTableCount: container.KeyTableCount,
            KeyEntryCount: container.AllNodes.Count,
            OutOfLineObjectCount: container.OutOfLineNodes.Count,
            TrimmedFileObjectCount: container.TrimmedFileObjectCount,
            ReplayLogPendingEntries: container.ReplayLog.CurrentEntryCount,
            TopLevelNamespaces: topLevel,
            SavedStateType: savedType,
            VmVersion: vmVersion,
            VmwpVersion: vmwpVersion,
            VdevVersions: vdevs,
            PartitionState: partitionState,
            RamMemoryBlocks: ramMemBlocks,
            RamBlocks: ramBlocks,
            Vtpm: new VmrsVtpmSummary(
                hasKeyProtector,
                kpBytes,
                vtpmNvramBytes,
                vtpmNvramHashOk,
                vtpmRuntimeBytes,
                vtpmRuntimeHashOk,
                vtpmDeviceStateBytes));
    }

    private static VmrsPartitionStateSummary ParsePartitionState(ReadOnlySpan<byte> ps)
    {
        if (ps.Length < 0x18)
            throw new IOException($"partition_state header truncated ({ps.Length} bytes).");

        ulong hdrSz = BinaryPrimitives.ReadUInt64LittleEndian(ps[..8]);
        ulong plainEnd = BinaryPrimitives.ReadUInt64LittleEndian(ps.Slice(8, 8));
        ulong totalEnd = BinaryPrimitives.ReadUInt64LittleEndian(ps.Slice(16, 8));
        if (hdrSz != 0x18 || plainEnd < hdrSz || plainEnd > totalEnd || totalEnd > (ulong)ps.Length)
            throw new IOException("partition_state stream bounds are invalid.");

        uint? version = null;
        uint? vpCount = null;
        bool hasHvSm = false;
        int pos = (int)hdrSz;
        int plainLimit = (int)plainEnd;

        while (pos + 16 <= plainLimit)
        {
            uint itemSig = BinaryPrimitives.ReadUInt32LittleEndian(ps.Slice(pos, 4));
            uint itemTag = BinaryPrimitives.ReadUInt32LittleEndian(ps.Slice(pos + 4, 4));
            uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(ps.Slice(pos + 8, 4));
            uint dataLen = BinaryPrimitives.ReadUInt32LittleEndian(ps.Slice(pos + 12, 4));
            if (itemSig != VidItemMagic || dataOff < 0x10 || (ulong)pos + dataOff + dataLen > plainEnd)
                throw new IOException($"Invalid Vid ITEM header in partition_state at +0x{pos:X}.");

            ReadOnlySpan<byte> payload = ps.Slice(pos + (int)dataOff, (int)dataLen);
            switch (itemTag)
            {
                case 0x56657273u when payload.Length >= 4: // 'Vers'
                    version = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                    break;
                case 0x56704374u when payload.Length >= 4: // 'VpCt'
                    vpCount = BinaryPrimitives.ReadUInt32LittleEndian(payload[..4]);
                    break;
                case 0x4876536Du: // 'HvSm'
                    hasHvSm = true;
                    break;
            }
            pos += (int)(dataOff + dataLen);
        }

        bool isEncrypted = false;
        string? encAlg = null;
        bool tailValid = true;
        if (totalEnd > plainEnd)
        {
            ReadOnlySpan<byte> tail = ps.Slice((int)plainEnd, (int)(totalEnd - plainEnd));
            if (tail.Length >= 16 && BinaryPrimitives.ReadUInt32LittleEndian(tail[..4]) == VidItemMagic)
            {
                uint dataOff = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(8, 4));
                uint dataLen = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(12, 4));
                tailValid = (ulong)dataOff + dataLen == (ulong)tail.Length;
            }
            else if (tail.Length >= 0x20 && tail[0] == 1 && tail[1] is 0 or 1)
            {
                isEncrypted = true;
                byte algId = tail[1];
                encAlg = algId == 0 ? "AES-CBC" : "AES-XTS";
                uint totalSz = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(8, 4));
                uint ivSz = BinaryPrimitives.ReadUInt32LittleEndian(tail.Slice(12, 4));
                tailValid = totalSz == (uint)tail.Length && ivSz == (algId == 0 ? 16u : 8u);
            }
            else
            {
                tailValid = false;
            }

            if (!tailValid)
                throw new IOException("partition_state HvSt tail envelope failed validation.");
        }

        return new VmrsPartitionStateSummary(
            ps.Length,
            plainEnd,
            totalEnd,
            version,
            vpCount,
            hasHvSm,
            isEncrypted,
            encAlg,
            tailValid);
    }

    private static VmrsRamBlocksSummary? InspectRamBlocks(
        VmDataStoreReader.ParsedContainer container,
        bool isEncryptedState,
        bool verifyCompressedBlocks)
    {
        var blocks = container.OutOfLineNodes
            .Where(n => n.Name.StartsWith("RamBlock", StringComparison.OrdinalIgnoreCase)
                && IsAllAsciiDigits(n.Name.AsSpan("RamBlock".Length)))
            .ToArray();

        if (blocks.Length == 0)
            return null;

        long totalStoredBytes = 0;
        bool allAligned = true;
        int verifiedBlocks = 0;
        long verifiedPages = 0;

        foreach (var block in blocks)
        {
            var ool = block.OutOfLine!.Value;
            totalStoredBytes += ool.ActualDataSize;
            if (isEncryptedState)
            {
                if (ool.ActualDataSize % XtsSectorAlignment != 0)
                    allAligned = false;
                continue;
            }

            if (!verifyCompressedBlocks)
                continue;

            if (ool.ActualDataSize == RamBlockRawBytes)
            {
                verifiedBlocks++;
                verifiedPages += 256;
                continue;
            }

            var buf = new byte[ool.ActualDataSize];
            container.Source.ReadExactly((long)ool.FileOffset, buf);
            int pages = VerifyVmCompressStream(buf, block.FullPath);
            verifiedBlocks++;
            verifiedPages += pages;
        }

        if (isEncryptedState && !allAligned)
            throw new IOException("Encrypted XTS-AES RamBlock failed 512-byte sector alignment.");

        return new VmrsRamBlocksSummary(
            blocks.Length,
            totalStoredBytes,
            isEncryptedState,
            allAligned,
            verifiedBlocks,
            verifiedPages);
    }

    private static int VerifyVmCompressStream(ReadOnlySpan<byte> buf, string path)
    {
        int pos = 0;
        int pages = 0;
        bool eofSeen = false;
        while (pos + 4 <= buf.Length)
        {
            uint tag = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos, 4));
            if (tag == 0xFFFFFFFFu)
            {
                eofSeen = true;
                break;
            }
            if (tag == 0xFFFFFFFEu)
            {
                if (pos + 12 > buf.Length)
                    throw new IOException($"Truncated RLE1 record in {path}.");
                pos += 12;
                pages += 1;
            }
            else if (tag == 0xFFFFFFFDu)
            {
                if (pos + 16 > buf.Length)
                    throw new IOException($"Truncated RLEn record in {path}.");
                uint count = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos + 12, 4));
                if (count is 0 or > 0x7FFFFu)
                    throw new IOException($"Invalid RLEn page count {count} in {path}.");
                pos += 16;
                pages += (int)count;
            }
            else if (tag == 0xFFFFFFFCu)
            {
                if (pos + 12 > buf.Length)
                    throw new IOException($"Truncated partial record in {path}.");
                uint uncompLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos + 4, 4));
                uint compLen = BinaryPrimitives.ReadUInt32LittleEndian(buf.Slice(pos + 8, 4));
                if (uncompLen is 0 or > 0xFFFu || compLen == 0 || compLen > uncompLen || pos + 12 + (int)compLen > buf.Length)
                    throw new IOException($"Invalid partial record lengths in {path}.");
                pos += 12 + (int)compLen;
            }
            else if (tag == 0x1000u)
            {
                if (pos + 4 + 0x1000 > buf.Length)
                    throw new IOException($"Truncated raw 4K page in {path}.");
                pos += 4 + 0x1000;
                pages += 1;
            }
            else if (tag is >= 1u and <= 0xFFFu)
            {
                if (pos + 4 + (int)tag > buf.Length)
                    throw new IOException($"Truncated XPRESS compressed 4K page in {path}.");
                pos += 4 + (int)tag;
                pages += 1;
            }
            else
            {
                throw new IOException($"Unknown VmCompress record tag 0x{tag:X8} in {path} at +0x{pos:X}.");
            }
        }

        if (!eofSeen || pages != 256)
            throw new IOException($"VmCompress stream in {path} did not decode to 256 pages (eof={eofSeen}, pages={pages}).");
        return pages;
    }

    private static string? TryReadString(VmDataStoreReader.ParsedContainer container, string lowerPath)
    {
        if (!container.NodesByLowerPath.TryGetValue(lowerPath, out var node) || node.RawType != 6)
            return null;
        return VmDataStoreReader.DecodeStrictUtf16(container.ReadNodePayloadBytes(node, MaxMetadataBlobBytes)).TrimEnd('\0');
    }

    private static long? TryReadInt64(VmDataStoreReader.ParsedContainer container, string lowerPath)
        => container.NodesByLowerPath.TryGetValue(lowerPath, out var node) && TryDecodeIntegerLike(node, out long val)
            ? val
            : null;

    private static bool TryDecodeIntegerLike(VmDataStoreReader.ParsedKeyNode node, out long value)
    {
        if (!node.IsOutOfLine && node.InlineBytes is { Length: 8 } b)
        {
            if (node.RawType == 3)
            {
                value = BinaryPrimitives.ReadInt64LittleEndian(b);
                return true;
            }
            if (node.RawType == 4)
            {
                value = unchecked((long)BinaryPrimitives.ReadUInt64LittleEndian(b));
                return true;
            }
        }
        value = 0;
        return false;
    }

    private static int GetLogicalValueByteLength(VmDataStoreReader.ParsedKeyNode node)
        => node.IsOutOfLine ? (int)node.OutOfLine!.Value.ActualDataSize : (node.InlineBytes?.Length ?? 0);

    private static bool IsAllAsciiDigits(ReadOnlySpan<char> span)
    {
        if (span.IsEmpty)
            return false;
        for (int i = 0; i < span.Length; i++)
        {
            if (!char.IsAsciiDigit(span[i]))
                return false;
        }
        return true;
    }

    private static string ValidateVmrsPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        ReparsePointSafety.EnsureNoReparseAncestors(full);
        return full;
    }
}
