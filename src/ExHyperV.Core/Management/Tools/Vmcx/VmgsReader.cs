using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using ExHyperV.Tools;
using ExHyperV.Vmcx.Internal;

namespace ExHyperV.Vmcx;

internal enum VmgsFormatVersion
{
    V1PlaintextJson = 0x00010000,
    V3BlockStore = 0x00030000,
}

internal readonly record struct VmgsVhd1Footer(
    string CreatorApplication,
    ulong CurrentSize,
    uint DiskType,
    Guid UniqueId);

internal readonly record struct VmgsGptSummary(
    Guid DiskGuid,
    Guid PartitionUniqueGuid,
    ulong PartitionOffsetBytes,
    ulong PartitionLengthBytes,
    string PartitionName,
    bool BackupGptStrictCrc,
    bool BackupGptWindowsQuirkCrc);

internal readonly record struct VmgsUefiVariable(
    string VendorGuid,
    string Name,
    uint Attributes,
    string? Timestamp,
    int DataLength);

internal readonly record struct VmgsUefiNvramSummary(
    string? DeviceVersion,
    string? LastUpdateTime,
    int VendorCount,
    int VariableCount,
    bool HasPk,
    bool HasKek,
    bool HasDb,
    bool HasDbx,
    bool HasDbDefault,
    bool IsSecureBootEnrolled,
    IReadOnlyList<VmgsUefiVariable> Variables);

internal readonly record struct VmgsV3FileEntry(
    int FileId,
    uint BlockOffset,
    uint BlockCount,
    ulong ValidDataSize);

internal sealed record VmgsInspection(
    string FilePath,
    long FileLength,
    VmgsVhd1Footer Vhd1Footer,
    VmgsGptSummary Gpt,
    VmgsFormatVersion FormatVersion,
    int ActiveHeaderSlot,
    uint SequenceNumber,
    bool IsEncrypted,
    ushort EncryptionAlgorithmId,
    int? ActiveV1DataSlot,
    uint? ActiveV1PayloadBytes,
    string? RuntimeStateVersion,
    IReadOnlyList<string> DeviceIds,
    VmgsUefiNvramSummary? Nvram,
    IReadOnlyList<VmgsV3FileEntry> V3Files);

/// <summary>
/// 纯托管零拷贝 .vmgs（客体运行时状态盘：Fixed VHD1 + GPT + GUESTRTS V1/V3）只读解析器。
/// 兼容 Windows vmchipset.dll!GuestStatePartition::FormatBlockStorage 备份 GPT 头漏清零 +0x10 校验和的实机行为，
/// 支持离线直读 Gen2 UEFI NVRAM 变量清单、Secure Boot PK/KEK/db/dbx 证书装载状态以及 V3 块表与加密包络识别。
/// </summary>
internal static class VmgsReader
{
    private static readonly Guid GuestStateGptPartitionType = new("700f0c12-1515-4e4d-8d32-53f685bf44af");
    private const string BiosLoaderDeviceId = "ac6b8dc1-3257-4a70-b1b2-a9c9215659ad";
    private static ReadOnlySpan<byte> ConectixCookie => "conectix"u8;
    private static ReadOnlySpan<byte> EfiPartSignature => "EFI PART"u8;
    private static ReadOnlySpan<byte> GuestRtsMagic => "GUESTRTS"u8;

    private const uint GuestRtsV1 = 0x00010000u;
    private const uint GuestRtsV3 = 0x00030000u;
    private const int GuestRtsV1HeaderSize = 0x60;
    private const int GuestRtsV1EntrySize = 0x20;
    private const int GuestRtsV3HeaderSize = 0xA8;
    private const int GuestRtsV3BlockSize = 0x1000;
    private const int SectorSize = 512;
    private const long MaxVmgsFileLength = 64L * 1024 * 1024;

    private static readonly UnicodeEncoding StrictUtf16Le = new(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);

    internal static VmgsInspection Inspect(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        if (!Path.GetExtension(full).Equals(".vmgs", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Only .vmgs files are supported.");
        ReparsePointSafety.EnsureNoReparseAncestors(full);

        using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
        long fileLength = stream.Length;
        if (fileLength < 4096 || fileLength > MaxVmgsFileLength)
            throw new IOException($"Invalid .vmgs file size ({fileLength} bytes).");

        var source = new FileHandleBinarySource(stream.SafeFileHandle, fileLength);
        var vhd1 = ParseVhd1Footer(source, fileLength);
        long diskBytes = fileLength - SectorSize; // VHD1 footer is always 512 bytes.
        var gpt = ParseGptAndLocateGuestPartition(source, diskBytes, out uint sector);
        ulong partOff = gpt.PartitionOffsetBytes;
        ulong partLen = gpt.PartitionLengthBytes;
        if (partLen < sector * 4 || partOff > (ulong)diskBytes || partLen > (ulong)diskBytes - partOff)
            throw new IOException("Guest Runtime State GPT partition bounds are invalid.");

        // Both versions fit in 0xA8. Validate each copy before trusting even its version.
        Span<byte> block0 = stackalloc byte[GuestRtsV3HeaderSize];
        Span<byte> block1 = stackalloc byte[GuestRtsV3HeaderSize];
        source.ReadExactly((long)partOff, block0);
        source.ReadExactly((long)(partOff + sector), block1);
        var v10 = ParseV1Header(block0, partLen / sector);
        var v11 = ParseV1Header(block1, partLen / sector);
        var v30 = ParseV3Header(block0);
        var v31 = ParseV3Header(block1);

        // VMGS::DataStore::Initialize uses AlignUp(0xA8, logicalSectorSize).
        // A 512-byte GPT envelope may still contain a 4Kn V3 store.
        if (sector == SectorSize && !v11.Valid && !v31.Valid && partLen >= GuestRtsV3BlockSize + GuestRtsV3HeaderSize)
        {
            source.ReadExactly((long)partOff + GuestRtsV3BlockSize, block1);
            v31 = ParseV3Header(block1);
        }

        if (v10.Valid || v11.Valid)
        {
            if (v30.Valid || v31.Valid) throw new IOException("GUESTRTS header versions disagree.");
            return ParseV1(full, fileLength, vhd1, gpt, source, v10, v11, sector);
        }
        return ParseV3(full, fileLength, vhd1, gpt, source, v30, v31);
    }

    private static VmgsVhd1Footer ParseVhd1Footer(IVmBinarySource source, long fileLength)
    {
        Span<byte> ft = stackalloc byte[SectorSize];
        source.ReadExactly(fileLength - SectorSize, ft);

        if (!ft[..8].SequenceEqual(ConectixCookie))
            throw new IOException("Invalid VHD1 footer cookie (expected 'conectix').");

        uint diskType = BinaryPrimitives.ReadUInt32BigEndian(ft.Slice(60, 4));
        if (diskType != 2)
            throw new IOException($"Unexpected VHD1 disk type {diskType} in .vmgs (expected Fixed = 2).");

        uint storedChecksum = BinaryPrimitives.ReadUInt32BigEndian(ft.Slice(64, 4));
        uint sum = 0;
        for (int i = 0; i < SectorSize; i++)
        {
            if (i is >= 64 and < 68)
                continue;
            sum += ft[i];
        }
        if (~sum != storedChecksum)
            throw new IOException("VHD1 footer checksum mismatch.");

        string creatorApp = Encoding.ASCII.GetString(ft.Slice(28, 4));
        ulong currentSize = BinaryPrimitives.ReadUInt64BigEndian(ft.Slice(48, 8));
        Guid uniqueId = ReadBigEndianGuid(ft.Slice(68, 16));
        return new VmgsVhd1Footer(creatorApp, currentSize, diskType, uniqueId);
    }

    private static Guid ReadBigEndianGuid(ReadOnlySpan<byte> bytes)
    {
        Span<byte> le = stackalloc byte[16];
        bytes.CopyTo(le);
        // Convert RFC 4122 network-order UUID to .NET mixed-endian Guid byte layout.
        le[..4].Reverse();
        le.Slice(4, 2).Reverse();
        le.Slice(6, 2).Reverse();
        return new Guid(le);
    }

    private static VmgsGptSummary ParseGptAndLocateGuestPartition(IVmBinarySource source, long diskBytes, out uint sector)
    {
        Span<byte> mbr = stackalloc byte[SectorSize];
        source.ReadExactly(0, mbr);
        ushort mbrSig = BinaryPrimitives.ReadUInt16LittleEndian(mbr.Slice(0x1FE, 2));
        byte mbrPartType = mbr[0x1BE + 4];
        if (mbrSig != 0xAA55 || mbrPartType != 0xEE)
            throw new IOException("Missing Protective MBR (0xEE / 0xAA55) in .vmgs.");

        sector = SectorSize;
        Span<byte> priHdr = stackalloc byte[GuestRtsV3BlockSize];
        source.ReadExactly(sector, priHdr[..SectorSize]);
        if (!priHdr[..8].SequenceEqual(EfiPartSignature) && diskBytes >= 2 * GuestRtsV3BlockSize)
        {
            sector = GuestRtsV3BlockSize;
            source.ReadExactly(sector, priHdr);
        }
        if (!priHdr[..8].SequenceEqual(EfiPartSignature))
            throw new IOException("Missing Primary GPT 'EFI PART' signature.");

        uint hdrSize = BinaryPrimitives.ReadUInt32LittleEndian(priHdr.Slice(12, 4));
        if (hdrSize is < 92 || hdrSize > sector)
            throw new IOException($"Invalid Primary GPT header size {hdrSize}.");

        uint storedPriCrc = BinaryPrimitives.ReadUInt32LittleEndian(priHdr.Slice(16, 4));
        if (HyperVCrc32.ComputeWithZeroedField(priHdr[..(int)hdrSize], 16, 4) != storedPriCrc)
            throw new IOException("Primary GPT header CRC-32 mismatch.");

        var diskGuid = new Guid(priHdr.Slice(56, 16));
        ulong partLba = BinaryPrimitives.ReadUInt64LittleEndian(priHdr.Slice(72, 8));
        uint numParts = BinaryPrimitives.ReadUInt32LittleEndian(priHdr.Slice(80, 4));
        uint partEntrySize = BinaryPrimitives.ReadUInt32LittleEndian(priHdr.Slice(84, 4));
        uint storedPartArrayCrc = BinaryPrimitives.ReadUInt32LittleEndian(priHdr.Slice(88, 4));

        if (numParts is 0 or > 1024 || partEntrySize is < 128 or > 4096)
            throw new IOException("Invalid GPT partition array geometry.");

        ulong arrayOffset = checked(partLba * sector);
        int arrayBytesLen = checked((int)(numParts * partEntrySize));
        if (arrayOffset > (ulong)diskBytes || (ulong)arrayBytesLen > (ulong)diskBytes - arrayOffset)
            throw new IOException("GPT partition entry array overflows disk size.");

        var arrayBytes = new byte[arrayBytesLen];
        source.ReadExactly((long)arrayOffset, arrayBytes);
        if (HyperVCrc32.Compute(arrayBytes) != storedPartArrayCrc)
            throw new IOException("GPT partition entry array CRC-32 mismatch.");

        // Backup GPT header sits at the last logical sector (immediately before the VHD1 footer).
        Span<byte> bakHdr = stackalloc byte[(int)sector];
        source.ReadExactly(diskBytes - sector, bakHdr);
        if (!bakHdr[..8].SequenceEqual(EfiPartSignature))
            throw new IOException("Missing Backup GPT 'EFI PART' signature.");

        uint bakHdrSize = BinaryPrimitives.ReadUInt32LittleEndian(bakHdr.Slice(12, 4));
        if (bakHdrSize is < 92 || bakHdrSize > sector)
            throw new IOException($"Invalid Backup GPT header size {bakHdrSize}.");

        uint storedBakCrc = BinaryPrimitives.ReadUInt32LittleEndian(bakHdr.Slice(16, 4));
        bool strictBakOk = HyperVCrc32.ComputeWithZeroedField(bakHdr[..(int)bakHdrSize], 16, 4) == storedBakCrc;
        bool msQuirkBakOk = false;
        if (!strictBakOk)
        {
            // vmchipset.dll!GuestStatePartition::FormatBlockStorage computes Backup GPT CRC-32 without clearing +0x10 first.
            Span<byte> quirkBuf = stackalloc byte[(int)bakHdrSize];
            bakHdr[..(int)bakHdrSize].CopyTo(quirkBuf);
            priHdr.Slice(16, 4).CopyTo(quirkBuf.Slice(16, 4));
            msQuirkBakOk = HyperVCrc32.Compute(quirkBuf) == storedBakCrc;
        }
        if (!strictBakOk && !msQuirkBakOk)
            throw new IOException("Backup GPT header CRC-32 failed both strict UEFI and Windows quirk checks.");

        for (uint i = 0; i < numParts; i++)
        {
            ReadOnlySpan<byte> entry = arrayBytes.AsSpan((int)(i * partEntrySize), (int)partEntrySize);
            var typeGuid = new Guid(entry[..16]);
            if (typeGuid != GuestStateGptPartitionType)
                continue;

            var uniqueGuid = new Guid(entry.Slice(16, 16));
            ulong firstLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(32, 8));
            ulong lastLba = BinaryPrimitives.ReadUInt64LittleEndian(entry.Slice(40, 8));
            if (lastLba < firstLba)
                throw new IOException("Invalid Guest Runtime State GPT LBA range.");

            string name = Encoding.Unicode.GetString(entry.Slice(56, 72)).TrimEnd('\0');
            return new VmgsGptSummary(
                diskGuid,
                uniqueGuid,
                checked(firstLba * sector),
                checked((lastLba - firstLba + 1) * sector),
                name,
                strictBakOk,
                msQuirkBakOk);
        }

        throw new IOException("Guest Runtime State GPT partition {700f0c12-1515-4e4d-8d32-53f685bf44af} not found.");
    }

    private readonly record struct V1Header(
        bool Valid,
        uint Sequence,
        uint ActiveEntryIndex,
        ulong ActiveBlockOffset,
        ulong ActiveBlockCount,
        uint ActiveDataSize);

    private static VmgsInspection ParseV1(
        string fullPath,
        long fileLength,
        VmgsVhd1Footer vhd1,
        VmgsGptSummary gpt,
        IVmBinarySource source,
        V1Header h0,
        V1Header h1,
        uint sector)
    {
        var (active, activeSlot) = SelectDual32(h0.Valid, h0.Sequence, h0, h1.Valid, h1.Sequence, h1);

        string? runtimeVersion = null;
        string[] deviceIds = [];
        VmgsUefiNvramSummary? nvram = null;

        if (active.ActiveDataSize > 0)
        {
            ulong maxSlotBytes = checked(active.ActiveBlockCount * sector);
            if (active.ActiveDataSize < 2 || active.ActiveDataSize % 2 != 0 || active.ActiveDataSize > maxSlotBytes)
                throw new IOException($"Invalid GUESTRTS V1 payload length {active.ActiveDataSize}.");

            ulong payloadOffset = checked(gpt.PartitionOffsetBytes + active.ActiveBlockOffset * sector);
            var rawPayload = new byte[active.ActiveDataSize];
            source.ReadExactly((long)payloadOffset, rawPayload);
            if (rawPayload[^2] != 0 || rawPayload[^1] != 0)
                throw new IOException("GUESTRTS V1 UTF-16LE JSON payload is missing its NUL terminator.");

            string jsonText;
            try
            {
                jsonText = StrictUtf16Le.GetString(rawPayload.AsSpan(0, rawPayload.Length - 2)).TrimEnd('\0');
            }
            catch (DecoderFallbackException ex)
            {
                throw new IOException("Invalid UTF-16LE in GUESTRTS V1 payload.", ex);
            }

            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var root = doc.RootElement;
                runtimeVersion = FormatMajorMinor(root, "Version");
                if (root.TryGetProperty("Devices", out var devicesEl) && devicesEl.ValueKind == JsonValueKind.Object)
                {
                    var ids = new List<string>();
                    foreach (var devProp in devicesEl.EnumerateObject())
                    {
                        ids.Add(devProp.Name);
                        if (devProp.Name.Equals(BiosLoaderDeviceId, StringComparison.OrdinalIgnoreCase))
                            nvram = ParseBiosLoaderNvram(devProp.Value);
                    }
                    deviceIds = ids.ToArray();
                }
            }
            catch (JsonException ex)
            {
                throw new IOException("Malformed JSON in GUESTRTS V1 payload.", ex);
            }
        }

        return new VmgsInspection(
            FilePath: fullPath,
            FileLength: fileLength,
            Vhd1Footer: vhd1,
            Gpt: gpt,
            FormatVersion: VmgsFormatVersion.V1PlaintextJson,
            ActiveHeaderSlot: activeSlot,
            SequenceNumber: active.Sequence,
            IsEncrypted: false,
            EncryptionAlgorithmId: 0,
            ActiveV1DataSlot: (int)active.ActiveEntryIndex,
            ActiveV1PayloadBytes: active.ActiveDataSize,
            RuntimeStateVersion: runtimeVersion,
            DeviceIds: deviceIds,
            Nvram: nvram,
            V3Files: []);
    }

    private static V1Header ParseV1Header(ReadOnlySpan<byte> raw, ulong totalBlocks)
    {
        ReadOnlySpan<byte> hdr = raw[..GuestRtsV1HeaderSize];
        bool sigOk = hdr[..8].SequenceEqual(GuestRtsMagic);
        uint ver = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(8, 4));
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(12, 4));
        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(16, 4));
        uint hdrSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(20, 4));
        uint entSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(24, 4));
        uint activeIdx = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(28, 4));

        ulong slotBlocks = (totalBlocks - 2) >> 1;
        ulong off0 = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x20, 8));
        ulong cnt0 = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x28, 8));
        uint sz0 = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x30, 4));

        ulong off1 = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x40, 8));
        ulong cnt1 = BinaryPrimitives.ReadUInt64LittleEndian(hdr.Slice(0x48, 8));
        uint sz1 = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(0x50, 4));

        bool layoutOk = off0 == 2
            && cnt0 == slotBlocks
            && off1 == 2 + slotBlocks
            && cnt1 == slotBlocks
            && activeIdx < 2;

        bool valid = sigOk
            && ver == GuestRtsV1
            && hdrSize == GuestRtsV1HeaderSize
            && entSize == GuestRtsV1EntrySize
            && layoutOk
            && HyperVCrc32.ComputeWithZeroedField(hdr, 12, 4) == storedCrc;

        return activeIdx == 0
            ? new V1Header(valid, seq, activeIdx, off0, cnt0, sz0)
            : new V1Header(valid, seq, activeIdx, off1, cnt1, sz1);
    }

    private static VmgsUefiNvramSummary ParseBiosLoaderNvram(JsonElement biosDevice)
    {
        string? devVer = FormatMajorMinor(biosDevice, "Version");
        string? lastUpdate = null;
        int vendorCount = 0;
        var variables = new List<VmgsUefiVariable>();
        bool hasPk = false, hasKek = false, hasDb = false, hasDbx = false, hasDbDefault = false;

        if (biosDevice.TryGetProperty("States", out var states)
            && states.ValueKind == JsonValueKind.Object
            && states.TryGetProperty("Nvram", out var nvram)
            && nvram.ValueKind == JsonValueKind.Object)
        {
            if (nvram.TryGetProperty("LastUpdateTime", out var lu) && lu.ValueKind == JsonValueKind.String)
                lastUpdate = lu.GetString();

            if (nvram.TryGetProperty("Vendors", out var vendors) && vendors.ValueKind == JsonValueKind.Object)
            {
                foreach (var vendorProp in vendors.EnumerateObject())
                {
                    vendorCount++;
                    if (!vendorProp.Value.TryGetProperty("Variables", out var varsObj) || varsObj.ValueKind != JsonValueKind.Object)
                        continue;

                    foreach (var varProp in varsObj.EnumerateObject())
                    {
                        uint attrs = varProp.Value.TryGetProperty("Attributes", out var attrEl) && attrEl.TryGetUInt32(out uint a) ? a : 0u;
                        string? ts = varProp.Value.TryGetProperty("Timestamp", out var tsEl) && tsEl.ValueKind == JsonValueKind.String ? tsEl.GetString() : null;
                        int dataLen = 0;
                        if (varProp.Value.TryGetProperty("Data", out var dataArr) && dataArr.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var byteEl in dataArr.EnumerateArray())
                            {
                                if (!byteEl.TryGetInt32(out int b) || b is < 0 or > 255)
                                    throw new IOException($"UEFI NVRAM variable '{varProp.Name}' contains non-byte Data element.");
                                dataLen++;
                            }
                        }

                        if (dataLen > 0)
                        {
                            switch (varProp.Name)
                            {
                                case "PK": hasPk = true; break;
                                case "KEK": hasKek = true; break;
                                case "db": hasDb = true; break;
                                case "dbx": hasDbx = true; break;
                                case "dbDefault": hasDbDefault = true; break;
                            }
                        }

                        variables.Add(new VmgsUefiVariable(vendorProp.Name, varProp.Name, attrs, ts, dataLen));
                    }
                }
            }
        }

        return new VmgsUefiNvramSummary(
            devVer,
            lastUpdate,
            vendorCount,
            variables.Count,
            hasPk,
            hasKek,
            hasDb,
            hasDbx,
            hasDbDefault,
            IsSecureBootEnrolled: hasPk && hasKek && hasDb,
            Variables: variables);
    }

    private readonly record struct V3Header(
        bool Valid,
        uint Sequence,
        uint FileTableBlockOffset,
        uint FileTableBlockCount,
        ushort EncryptionAlgorithm);

    private static VmgsInspection ParseV3(
        string fullPath,
        long fileLength,
        VmgsVhd1Footer vhd1,
        VmgsGptSummary gpt,
        IVmBinarySource source,
        V3Header h0,
        V3Header h1)
    {
        var (active, activeSlot) = SelectDual32(h0.Valid, h0.Sequence, h0, h1.Valid, h1.Sequence, h1);

        ulong ftOffset = checked(gpt.PartitionOffsetBytes + (ulong)active.FileTableBlockOffset * GuestRtsV3BlockSize);
        if (ftOffset + GuestRtsV3BlockSize > gpt.PartitionOffsetBytes + gpt.PartitionLengthBytes)
            throw new IOException("GUESTRTS V3 file table overflows Guest Runtime State partition.");

        var ftRaw = new byte[GuestRtsV3BlockSize];
        source.ReadExactly((long)ftOffset, ftRaw);
        var files = new List<VmgsV3FileEntry>();
        for (int fid = 0; fid < 64; fid++)
        {
            ReadOnlySpan<byte> slot = ftRaw.AsSpan(fid * 0x40, 0x40);
            uint blockOff = BinaryPrimitives.ReadUInt32LittleEndian(slot[..4]);
            uint blockCnt = BinaryPrimitives.ReadUInt32LittleEndian(slot.Slice(4, 4));
            ulong validSize = BinaryPrimitives.ReadUInt64LittleEndian(slot.Slice(8, 8));
            if (blockCnt > 0)
                files.Add(new VmgsV3FileEntry(fid, blockOff, blockCnt, validSize));
        }

        return new VmgsInspection(
            FilePath: fullPath,
            FileLength: fileLength,
            Vhd1Footer: vhd1,
            Gpt: gpt,
            FormatVersion: VmgsFormatVersion.V3BlockStore,
            ActiveHeaderSlot: activeSlot,
            SequenceNumber: active.Sequence,
            IsEncrypted: active.EncryptionAlgorithm != 0,
            EncryptionAlgorithmId: active.EncryptionAlgorithm,
            ActiveV1DataSlot: null,
            ActiveV1PayloadBytes: null,
            RuntimeStateVersion: null,
            DeviceIds: [],
            Nvram: null,
            V3Files: files);
    }

    private static V3Header ParseV3Header(ReadOnlySpan<byte> raw)
    {
        ReadOnlySpan<byte> hdr = raw[..GuestRtsV3HeaderSize];
        bool sigOk = hdr[..8].SequenceEqual(GuestRtsMagic);
        uint ver = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(8, 4));
        uint storedCrc = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(12, 4));
        uint seq = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(16, 4));
        uint hdrSize = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(20, 4));
        uint ftOff = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(24, 4));
        uint ftCnt = BinaryPrimitives.ReadUInt32LittleEndian(hdr.Slice(28, 4));
        ushort encAlg = BinaryPrimitives.ReadUInt16LittleEndian(hdr.Slice(32, 2));

        bool valid = sigOk
            && ver == GuestRtsV3
            && hdrSize == GuestRtsV3HeaderSize
            && ftOff > 1
            && ftCnt == 1
            && HyperVCrc32.ComputeWithZeroedField(hdr, 12, 4) == storedCrc;

        return new V3Header(valid, seq, ftOff, ftCnt, encAlg);
    }

    private static (T Active, int Slot) SelectDual32<T>(bool v0, uint s0, T h0, bool v1, uint s1, T h1)
    {
        if (!v0 && !v1)
            throw new IOException("Both GUESTRTS redundant headers failed validation.");
        if (v0 && !v1)
            return (h0, 0);
        if (v1 && !v0)
            return (h1, 1);
        if (s0 == s1)
            throw new IOException($"Duplicate sequence number {s0} in both GUESTRTS headers.");
        if (s0 == unchecked(s1 + 1))
            return (h0, 0);
        if (s1 == unchecked(s0 + 1))
            return (h1, 1);
        throw new IOException($"Sequence gap between GUESTRTS headers: slot0={s0}, slot1={s1}.");
    }

    private static string? FormatMajorMinor(JsonElement parent, string propName)
    {
        if (!parent.TryGetProperty(propName, out var ver) || ver.ValueKind != JsonValueKind.Object)
            return null;
        if (ver.TryGetProperty("Major", out var maj) && maj.TryGetInt32(out int major)
            && ver.TryGetProperty("Minor", out var min) && min.TryGetInt32(out int minor))
        {
            return $"{major}.{minor}";
        }
        return null;
    }
}
