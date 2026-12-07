using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace ExHyperV.Tools;

internal readonly record struct VirtualDiskBinaryMetadata(string Format, string Type, long VirtualCapacityBytes, string? ParentPath);

// MS-VHDX 2.2.2 and 2.6.2.6. The parent's persistent virtual disk ID is
// independent of the DataWriteGuid stored in the child's parent locator.
internal static class VirtualDiskLinkage
{
    private static readonly Guid MetadataRegionGuid = new("8b7ca206-4790-4b9a-b8fe-575f050f886e");
    private static readonly Guid FileParametersGuid = new("caa16737-fa36-4d43-b3b6-33f0aa44e76b");
    private static readonly Guid VirtualDiskSizeGuid = new("2fa54224-cd1b-4876-b211-5dbed83bf4b8");
    private static readonly Guid ParentLocatorGuid = new("a8d35f2d-b30b-454d-abf7-d3d84834ab0c");
    private static readonly Guid VhdxParentLocatorGuid = new("b04aefb7-d19e-4a81-b789-25b8e9445913");

    internal static Guid ReadDataWriteGuid(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return ReadDataWriteGuid(stream);
    }

    internal static Guid ReadDataWriteGuid(Stream stream) => ReadHeader(stream).Data;

    /// <summary>以共享只读方式解析 VHDX/VHD 头部与元数据，供宿主进程占用活动差分盘时回退使用。</summary>
    internal static bool TryReadBinaryMetadata(string imagePath, out VirtualDiskBinaryMetadata metadata)
    {
        metadata = default;
        if (string.IsNullOrWhiteSpace(imagePath)) return false;
        try
        {
            using var stream = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return TryReadBinaryMetadata(stream, imagePath, out metadata);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            metadata = default;
            return false;
        }
    }

    internal static bool TryReadBinaryMetadata(Stream stream, string childPath, out VirtualDiskBinaryMetadata metadata)
    {
        metadata = default;
        try
        {
            if (stream.Length < 512) return false;
            var signature = new byte[8];
            stream.Position = 0;
            stream.ReadExactly(signature);
            if (signature.AsSpan().SequenceEqual("vhdxfile"u8))
                return TryReadVhdxMetadata(stream, childPath, out metadata);
            return TryReadVhdMetadata(stream, childPath, out metadata);
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or IOException or ArgumentOutOfRangeException)
        {
            metadata = default;
            return false;
        }
    }

    private static (ulong Sequence, Guid Data, Guid Log) ReadHeader(Stream stream)
    {
        (ulong Sequence, Guid Data, Guid Log)? current = null;
        var buffer = new byte[4096];
        foreach (long offset in new[] { 65536L, 131072L })
        {
            stream.Position = offset;
            stream.ReadExactly(buffer);
            if (!buffer.AsSpan(0, 4).SequenceEqual("head"u8) || !ValidChecksum(buffer)) continue;
            ulong sequence = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(8));
            if (sequence == current?.Sequence) throw new InvalidDataException(SR.Vhd_VhdxActiveHeaderNotUnique);
            if (current == null || sequence > current.Value.Sequence)
                current = (sequence, new Guid(buffer.AsSpan(32, 16)), new Guid(buffer.AsSpan(48, 16)));
        }
        return current ?? throw new InvalidDataException(SR.Vhd_VhdxActiveHeaderVerifyFailed);
    }

    // Called only after VirtDisk identified a standalone dynamic VHDX. A blank
    // boot sector alone is insufficient evidence that RAW guest data is disposable.
    internal static bool HasEmptyAllocationTable(Stream stream)
    {
        if (ReadHeader(stream).Log != Guid.Empty) return false;
        var first = new byte[65536];
        var copy = new byte[first.Length];
        stream.Position = 192 * 1024;
        stream.ReadExactly(first);
        stream.ReadExactly(copy);
        if (!first.AsSpan().SequenceEqual(copy) || !first.AsSpan(0, 4).SequenceEqual("regi"u8) || !ValidChecksum(first)) return false;
        int count = BitConverter.ToInt32(first, 8);
        if (count is < 1 or > 2047) return false;
        const int mib = 1 << 20;
        long start = 0, length = 0;
        var bat = new Guid("2dc27766-f623-4200-9d64-115e9bfd4a08");
        for (int index = 0; index < count; index++)
        {
            int entry = 16 + index * 32;
            if (new Guid(first.AsSpan(entry, 16)) != bat) continue;
            if (start != 0) return false;
            start = BitConverter.ToInt64(first, entry + 16);
            length = BitConverter.ToUInt32(first, entry + 24);
            if (start < mib || start % mib != 0 || length < mib || length % mib != 0 || start > stream.Length - length) return false;
        }
        if (length == 0) return false;
        stream.Position = start;
        for (long offset = 0; offset < length; offset += copy.Length)
        {
            stream.ReadExactly(copy);
            if (copy.AsSpan().ContainsAnyExcept((byte)0)) return false;
        }
        return true;
    }

    private static bool ValidChecksum(byte[] buffer)
    {
        uint expected = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(4));
        buffer.AsSpan(4, 4).Clear();
        uint crc = uint.MaxValue;
        foreach (byte value in buffer)
        {
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0x82F63B78u);
        }
        return ~crc == expected;
    }

    private static bool TryReadVhdxMetadata(Stream stream, string imagePath, out VirtualDiskBinaryMetadata metadata)
    {
        metadata = default;
        ReadHeader(stream);
        byte[]? regionTable = null;
        foreach (long regOffset in new[] { 192L * 1024, 256L * 1024 })
        {
            if (stream.Length < regOffset + 65536) continue;
            var candidate = new byte[65536];
            stream.Position = regOffset;
            stream.ReadExactly(candidate);
            if (candidate.AsSpan(0, 4).SequenceEqual("regi"u8) && ValidChecksum(candidate))
            {
                regionTable = candidate;
                break;
            }
        }
        if (regionTable == null) return false;
        int regionCount = BinaryPrimitives.ReadInt32LittleEndian(regionTable.AsSpan(8));
        if (regionCount is < 1 or > 2047) return false;

        long metaOffset = -1;
        uint metaLength = 0;
        for (int index = 0; index < regionCount; index++)
        {
            int entry = 16 + index * 32;
            if (new Guid(regionTable.AsSpan(entry, 16)) != MetadataRegionGuid) continue;
            metaOffset = BinaryPrimitives.ReadInt64LittleEndian(regionTable.AsSpan(entry + 16));
            metaLength = BinaryPrimitives.ReadUInt32LittleEndian(regionTable.AsSpan(entry + 24));
            break;
        }
        if (metaOffset < 1024 * 1024 || metaLength < 65536 || metaOffset > stream.Length - 64) return false;

        int readLength = (int)Math.Min(Math.Min(metaLength, 2u * 1024u * 1024u), (ulong)(stream.Length - metaOffset));
        var meta = new byte[readLength];
        stream.Position = metaOffset;
        stream.ReadExactly(meta);
        if (!meta.AsSpan(0, 8).SequenceEqual("metadata"u8)) return false;

        ushort itemCount = BinaryPrimitives.ReadUInt16LittleEndian(meta.AsSpan(10));
        if (itemCount > 2047 || 32 + itemCount * 32 > meta.Length) return false;

        string? vhdType = null;
        long virtualSize = -1;
        string? parentPath = null;
        for (int i = 0; i < itemCount; i++)
        {
            int e = 32 + i * 32;
            var itemId = new Guid(meta.AsSpan(e, 16));
            uint offset = BinaryPrimitives.ReadUInt32LittleEndian(meta.AsSpan(e + 16));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(meta.AsSpan(e + 20));
            if (offset > (uint)meta.Length || length > (uint)(meta.Length - (int)offset)) continue;
            var itemSpan = meta.AsSpan((int)offset, (int)length);
            if (itemId == FileParametersGuid && itemSpan.Length >= 8)
            {
                uint flags = BinaryPrimitives.ReadUInt32LittleEndian(itemSpan.Slice(4, 4));
                vhdType = (flags & 2u) != 0 ? "Differencing" : (flags & 1u) != 0 ? "Fixed" : "Dynamic";
            }
            else if (itemId == VirtualDiskSizeGuid && itemSpan.Length >= 8)
            {
                ulong size = BinaryPrimitives.ReadUInt64LittleEndian(itemSpan.Slice(0, 8));
                if (size <= long.MaxValue) virtualSize = (long)size;
            }
            else if (itemId == ParentLocatorGuid && itemSpan.Length >= 20)
            {
                parentPath = ParseVhdxParentLocator(itemSpan, imagePath);
            }
        }
        if (vhdType == null || virtualSize < 0) return false;
        metadata = new(".vhdx", vhdType, virtualSize, vhdType == "Differencing" ? parentPath : null);
        return true;
    }

    private static string? ParseVhdxParentLocator(ReadOnlySpan<byte> item, string childPath)
    {
        if (new Guid(item.Slice(0, 16)) != VhdxParentLocatorGuid) return null;
        ushort kvCount = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(18, 2));
        if (20 + kvCount * 12 > item.Length) return null;
        string? relativePath = null;
        string? absolutePath = null;
        string? volumePath = null;
        for (int i = 0; i < kvCount; i++)
        {
            int e = 20 + i * 12;
            uint keyOff = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(e, 4));
            uint valOff = BinaryPrimitives.ReadUInt32LittleEndian(item.Slice(e + 4, 4));
            ushort keyLen = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(e + 8, 2));
            ushort valLen = BinaryPrimitives.ReadUInt16LittleEndian(item.Slice(e + 10, 2));
            if (keyOff > (uint)item.Length || keyLen > (uint)(item.Length - (int)keyOff)) continue;
            if (valOff > (uint)item.Length || valLen > (uint)(item.Length - (int)valOff)) continue;
            string key = Encoding.Unicode.GetString(item.Slice((int)keyOff, keyLen)).TrimEnd('\0');
            string val = Encoding.Unicode.GetString(item.Slice((int)valOff, valLen)).TrimEnd('\0');
            if (string.Equals(key, "relative_path", StringComparison.OrdinalIgnoreCase)) relativePath = val;
            else if (string.Equals(key, "absolute_win32_path", StringComparison.OrdinalIgnoreCase)) absolutePath = val;
            else if (string.Equals(key, "volume_path", StringComparison.OrdinalIgnoreCase)) volumePath = val;
        }
        return ResolveParentLocatorPath(childPath, relativePath, absolutePath, volumePath);
    }

    private static bool TryReadVhdMetadata(Stream stream, string imagePath, out VirtualDiskBinaryMetadata metadata)
    {
        metadata = default;
        if (stream.Length < 512) return false;
        var footer = new byte[512];
        stream.Position = stream.Length - 512;
        stream.ReadExactly(footer);
        if (!footer.AsSpan(0, 8).SequenceEqual("conectix"u8) || !ValidVhdFooterChecksum(footer, 64))
        {
            stream.Position = 0;
            stream.ReadExactly(footer);
            if (!footer.AsSpan(0, 8).SequenceEqual("conectix"u8) || !ValidVhdFooterChecksum(footer, 64))
                return false;
        }
        uint diskTypeCode = BinaryPrimitives.ReadUInt32BigEndian(footer.AsSpan(60, 4));
        string? vhdType = diskTypeCode switch { 2 => "Fixed", 3 => "Dynamic", 4 => "Differencing", _ => null };
        ulong virtualSize = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(48, 8));
        if (vhdType == null || virtualSize > long.MaxValue) return false;

        string? parentPath = null;
        if (diskTypeCode == 4)
        {
            ulong dataOffset = BinaryPrimitives.ReadUInt64BigEndian(footer.AsSpan(16, 8));
            if (dataOffset <= (ulong)(stream.Length - 1024))
            {
                var dynHeader = new byte[1024];
                stream.Position = (long)dataOffset;
                stream.ReadExactly(dynHeader);
                if (dynHeader.AsSpan(0, 8).SequenceEqual("cxsparse"u8) && ValidVhdFooterChecksum(dynHeader, 36))
                {
                    string? relativePath = null;
                    string? absolutePath = null;
                    for (int i = 0; i < 8; i++)
                    {
                        int loc = 576 + i * 24;
                        uint platform = BinaryPrimitives.ReadUInt32BigEndian(dynHeader.AsSpan(loc, 4));
                        uint dataLen = BinaryPrimitives.ReadUInt32BigEndian(dynHeader.AsSpan(loc + 8, 4));
                        ulong dataOff = BinaryPrimitives.ReadUInt64BigEndian(dynHeader.AsSpan(loc + 16, 8));
                        if (platform is not (0x57327275u or 0x57326B75u) || dataLen is 0 or > 65536 || dataOff > (ulong)stream.Length - dataLen)
                            continue;
                        var textBytes = new byte[dataLen];
                        stream.Position = (long)dataOff;
                        stream.ReadExactly(textBytes);
                        string val = Encoding.Unicode.GetString(textBytes).TrimEnd('\0');
                        if (platform == 0x57327275u) relativePath = val;
                        else absolutePath = val;
                    }
                    parentPath = ResolveParentLocatorPath(imagePath, relativePath, absolutePath);
                }
            }
        }
        metadata = new(".vhd", vhdType, (long)virtualSize, parentPath);
        return true;
    }

    private static bool ValidVhdFooterChecksum(ReadOnlySpan<byte> sector, int checksumOffset)
    {
        uint expected = BinaryPrimitives.ReadUInt32BigEndian(sector.Slice(checksumOffset, 4));
        uint sum = 0;
        for (int i = 0; i < sector.Length; i++)
        {
            if (i >= checksumOffset && i < checksumOffset + 4) continue;
            sum += sector[i];
        }
        return ~sum == expected;
    }

    private static string? ResolveParentLocatorPath(
        string childPath,
        string? relativePath,
        string? absolutePath,
        string? volumePath = null)
    {
        string? normalizedAbsolute = NormalizeWin32Path(absolutePath);
        string? normalizedVolume = NormalizeWin32Path(volumePath);
        string? resolvedRelative = null;
        if (!string.IsNullOrWhiteSpace(relativePath))
        {
            string? childDir = Path.GetDirectoryName(Path.GetFullPath(childPath));
            if (!string.IsNullOrEmpty(childDir))
            {
                try { resolvedRelative = Path.GetFullPath(Path.Combine(childDir, relativePath)); }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
                catch (PathTooLongException) { }
            }
        }
        if (!string.IsNullOrWhiteSpace(resolvedRelative) && File.Exists(resolvedRelative))
            return resolvedRelative;
        if (!string.IsNullOrWhiteSpace(normalizedAbsolute) && File.Exists(normalizedAbsolute))
            return normalizedAbsolute;
        if (!string.IsNullOrWhiteSpace(normalizedVolume) && File.Exists(normalizedVolume))
            return normalizedVolume;
        return !string.IsNullOrWhiteSpace(normalizedAbsolute)
            ? normalizedAbsolute
            : !string.IsNullOrWhiteSpace(normalizedVolume)
                ? normalizedVolume
                : resolvedRelative;
    }

    private static string? NormalizeWin32Path(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string trimmed = path.Trim();
        if (trimmed.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase))
        {
            return TryResolveMountedVolumePath(trimmed) ?? trimmed;
        }
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            trimmed = @"\\" + trimmed[8..];
        else if (trimmed.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            trimmed = trimmed[4..];
        try { return Path.GetFullPath(trimmed); }
        catch (Exception) { return trimmed; }
    }

    private static unsafe string? TryResolveMountedVolumePath(string volumeGuidPath)
    {
        int closeBrace = volumeGuidPath.IndexOf('}', 11);
        if (closeBrace < 0) return null;
        int restStart = closeBrace + 1;
        string volumeRoot = volumeGuidPath[..restStart] + @"\";
        string relativeTail = restStart < volumeGuidPath.Length
            ? volumeGuidPath[restStart..].TrimStart('\\', '/')
            : string.Empty;

        char[] buffer = new char[1024];
        fixed (char* ptr = buffer)
        {
            if (!GetVolumePathNamesForVolumeNameW(volumeRoot, ptr, (uint)buffer.Length, out uint returnLength) || returnLength == 0)
                return null;
        }
        int firstNull = Array.IndexOf(buffer, '\0');
        if (firstNull <= 0) return null;
        string mountPoint = new(buffer, 0, firstNull);
        if (string.IsNullOrWhiteSpace(mountPoint)) return null;
        try
        {
            return string.IsNullOrEmpty(relativeTail)
                ? Path.GetFullPath(mountPoint)
                : Path.GetFullPath(Path.Combine(mountPoint, relativeTail));
        }
        catch
        {
            return null;
        }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool GetVolumePathNamesForVolumeNameW(
        string volumeName,
        char* volumePathNames,
        uint bufferLength,
        out uint returnLength);
}
