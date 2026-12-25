using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Tools;

/// <summary>通过 VirtDisk 只读查询本机可访问的 VHD/VHDX 文件；不挂载、修复或修改磁盘。</summary>
/// <remarks>单次查询范围内复用信息缓冲区，每个文件句柄在读取后释放。实例不支持并发使用或并发释放。</remarks>
internal sealed class VirtualDiskMetadataReader : IDisposable
{
    private const int MaximumInformationSize = 1024 * 1024;
    private static readonly Guid MicrosoftVendor = new("EC984AEC-A0F9-47E9-901F-71415A66345B");
    private readonly Func<string, SafeFileHandle>? _openDisk;
    private InformationBuffer? _buffer;
    private bool _disposed;

    internal VirtualDiskMetadataReader() { }

    internal VirtualDiskMetadataReader(Func<string, SafeFileHandle> openDisk) => _openDisk = openDisk;

    internal (string Format, long Capacity, string Type) ReadGeometry(string path)
    {
        try
        {
            using var disk = Open(path);
            uint type = ReadType(disk, out uint storageFormat);
            string format = storageFormat == 2 ? ".vhd" : ".vhdx";
            ReadInformation(disk, 1, 32);
            return (format, checked((long)_buffer!.Read<ulong>(8)), type switch { 2 => "Fixed", 3 => "Dynamic", _ => "Differencing" });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 32 or 33)
        {
            if (VirtualDiskLinkage.TryReadBinaryMetadata(path, out var meta, resolveParent: false))
                return (meta.Format, meta.VirtualCapacityBytes, meta.Type);
            throw;
        }
    }

    internal long ReadMinimumSize(string path)
    {
        using var disk = Open(path);
        ReadInformation(disk, 11 /* SMALLEST_SAFE_VIRTUAL_SIZE */, 16);
        return checked((long)_buffer!.Read<ulong>(8));
    }

    internal bool IsLoaded(string path)
    {
        using var disk = Open(path);
        ReadInformation(disk, 13 /* IS_LOADED */, 12);
        return _buffer!.Read<int>(8) != 0;
    }

    internal Guid ReadLinkageId(string path, bool expectedParent)
    {
        using var disk = Open(path);
        ReadInformation(disk, expectedParent ? 4u : 2u, 24);
        return _buffer!.Read<Guid>(8);
    }

    // An unresolved locator can still describe a missing or moved parent. Only use
    // an existing candidate when all existing locators identify the same file.
    internal string ReadParentLocator(string path)
    {
        try
        {
            using var disk = Open(path);
            uint used = ReadInformation(disk, 3, 14);
            if (_buffer!.Read<uint>(8) != 0) return ReadResolvedParent(used);
            if ((used - 12) % 2 != 0) throw new InvalidDataException(SR.Vhd_ParentLocatorRecordLengthInvalid);
            var chars = new char[(used - 12) / 2];
            _buffer.ReadArray(12, chars, 0, chars.Length);
            if (chars[^1] != '\0') throw new InvalidDataException(SR.Vhd_ParentLocatorRecordIncomplete);
            var candidates = new string(chars).Split('\0', StringSplitOptions.RemoveEmptyEntries)
                .Select(candidate => Path.GetFullPath(candidate, Path.GetDirectoryName(path)!))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var existing = candidates.Where(candidate =>
            {
                try { _ = File.GetAttributes(candidate); return true; }
                catch (FileNotFoundException) { return false; }
                catch (DirectoryNotFoundException) { return false; }
            }).ToArray();
            if (existing.Select(HostDiskResource.Image).Distinct().Skip(1).Any())
                throw new InvalidDataException(SR.Vhd_MultipleParentCandidatesFound);
            return existing.FirstOrDefault() ?? candidates.FirstOrDefault()
                ?? throw new InvalidDataException(SR.Vhd_ParentLocatorRecordNotFound);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 32 or 33)
        {
            if (VirtualDiskLinkage.TryReadBinaryMetadata(path, out var meta) && !string.IsNullOrWhiteSpace(meta.ParentPath))
                return meta.ParentPath!;
            throw;
        }
    }

    internal (long Max, string Type) ReadSettings(string imagePath)
    {
        var geometry = ReadGeometry(imagePath);
        return (geometry.Capacity, geometry.Type);
    }

    /// <summary>仅独立盘返回 null；差分盘的父路径未解析成功时抛出错误。</summary>
    internal string? ReadParentPath(string imagePath)
    {
        try
        {
            using var disk = Open(imagePath);
            if (ReadType(disk, out _) != 4) return null;
            uint used = ReadInformation(disk, 3 /* PARENT_LOCATION */, 14);
            return ReadResolvedParent(used);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 5 or 32 or 33)
        {
            if (VirtualDiskLinkage.TryReadBinaryMetadata(imagePath, out var meta))
            {
                if (meta.Type != "Differencing") return null;
                if (!string.IsNullOrWhiteSpace(meta.ParentPath)) return meta.ParentPath;
            }
            throw;
        }
    }

    /// <summary>读取差分盘的直接父盘、链深度与根基盘路径；独立盘深度为 0。</summary>
    internal (string? ParentPath, int? DiffDepth, string? BasePath) ReadDifferencingChainSummary(
        string imagePath,
        string? knownType = null,
        string? knownParentPath = null)
    {
        string type = !string.IsNullOrWhiteSpace(knownType) ? knownType : ReadGeometry(imagePath).Type;
        if (!string.Equals(type, "Differencing", StringComparison.Ordinal))
            return (null, 0, null);

        string? directParent = knownParentPath;
        if (string.IsNullOrWhiteSpace(directParent))
        {
            try { directParent = ReadParentLocator(imagePath); }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("VirtualDiskParentLocatorReadFailed", TraceEventType.Verbose, error: ex);
                directParent = ReadParentPath(imagePath);
            }
        }
        if (string.IsNullOrWhiteSpace(directParent))
            return (null, null, null);

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try { visited.Add(Path.GetFullPath(imagePath)); }
        catch (Exception ex) { CoreDiagnostics.Report("VirtualDiskPathNormalizationFailed", TraceEventType.Verbose, error: ex); }

        int depth = 1;
        string current = directParent;
        string? basePath = null;
        while (depth < 256)
        {
            string normalized;
            try { normalized = Path.GetFullPath(current); }
            catch (Exception ex)
            {
                CoreDiagnostics.Report("VirtualDiskParentPathNormalizationFailed", TraceEventType.Verbose, error: ex);
                break;
            }
            if (!visited.Add(normalized)) break;

            try
            {
                string? next = ReadParentPath(normalized);
                if (string.IsNullOrWhiteSpace(next))
                {
                    basePath = normalized;
                    break;
                }
                depth++;
                current = next;
            }
            catch (Exception)
            {
                try
                {
                    string locator = ReadParentLocator(normalized);
                    if (!string.IsNullOrWhiteSpace(locator))
                    {
                        depth++;
                        current = locator;
                        continue;
                    }
                }
                catch (Exception ex) { CoreDiagnostics.Report("VirtualDiskAncestorReadFailed", TraceEventType.Verbose, error: ex); }
                break;
            }
        }
        return (directParent, depth, basePath);
    }

    private SafeFileHandle Open(string imagePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(imagePath);
        if (!Path.IsPathFullyQualified(imagePath))
            throw new ArgumentException(SR.Vhd_FullPathRequired, nameof(imagePath));
        if (_openDisk != null) return _openDisk(imagePath);

        var storage = new VirtualStorageType { VendorId = MicrosoftVendor };
        var parameters = new OpenParameters { Version = 2, GetInfoOnly = 1, ReadOnly = 1 };
        // 不打开父链：父盘失效不妨碍读取子盘容量；依赖查询另行检查 ParentResolved。
        uint code = Native.OpenVirtualDisk(ref storage, imagePath, 0 /* ACCESS_NONE */,
            1 /* NO_PARENTS */, ref parameters, out IntPtr handle);
        // 失败时 handle 未定义，不得关闭；函数直接返回 Win32 错误码，不使用 GetLastError。
        if (code != 0) throw NativeError("OpenVirtualDisk", code);
        var disk = new SafeFileHandle(handle, ownsHandle: true);
        if (disk.IsInvalid)
        {
            disk.Dispose();
            throw new InvalidDataException(SR.Vhd_QueryHandleInvalid);
        }
        return disk;
    }

    private uint ReadType(SafeFileHandle disk, out uint format)
    {
        ReadInformation(disk, 6 /* VIRTUAL_STORAGE_TYPE */, 28);
        format = _buffer!.Read<uint>(8);
        if (format is not (2 or 3) || _buffer.Read<Guid>(12) != MicrosoftVendor)
            throw new NotSupportedException(SR.Vhd_OnlyMicrosoftMetadataSupported);
        ReadInformation(disk, 7 /* PROVIDER_SUBTYPE */, 12);
        uint type = _buffer.Read<uint>(8);
        if (type is not (2 or 3 or 4))
            throw new NotSupportedException(SR.Vhd_UnknownTypeMetadataUnconfirmed);
        return type;
    }

    private uint ReadInformation(SafeFileHandle disk, uint version, uint minimumSize)
    {
        _buffer ??= new InformationBuffer(32);
        for (int attempt = 0; attempt < 4; attempt++)
        {
            _buffer.Clear();
            _buffer.Write(0, version);
            uint size = checked((uint)_buffer.ByteLength);
            uint code = Native.GetVirtualDiskInformation(disk, ref size, _buffer, out uint used);
            if (code is 122 or 234 /* INSUFFICIENT_BUFFER / MORE_DATA */ &&
                size > _buffer.ByteLength && size <= MaximumInformationSize)
            {
                var larger = new InformationBuffer(checked((int)size));
                _buffer.Dispose();
                _buffer = larger;
                continue;
            }
            if (code != 0) throw NativeError("GetVirtualDiskInformation", code);
            if (used < minimumSize || used > _buffer.ByteLength)
                throw new InvalidDataException(SR.Vhd_InfoLengthInvalid);
            return used;
        }
        throw new InvalidDataException(SR.Vhd_InfoLengthUnstable);
    }

    private string ReadResolvedParent(uint used)
    {
        // FALSE 后面是 MULTI_SZ 搜索清单，不能取第一项当作已确认父盘，更不能视为独立盘。
        if (_buffer!.Read<uint>(8) == 0)
            throw new InvalidDataException(SR.Vhd_DifferencingParentUnconfirmed);
        if ((used - 12) % sizeof(char) != 0)
            throw new InvalidDataException(SR.Vhd_ParentPathBufferLengthInvalid);
        var characters = new char[checked((int)(used - 12) / sizeof(char))];
        _buffer.ReadArray(12, characters, 0, characters.Length);
        int end = Array.IndexOf(characters, '\0');
        if (end <= 0 || characters.AsSpan(end + 1).ContainsAnyExcept('\0'))
            throw new InvalidDataException(SR.Vhd_ParentPathNotUniqueOrFull);
        string parent = new(characters, 0, end);
        if (!Path.IsPathFullyQualified(parent))
            throw new InvalidDataException(SR.Vhd_ResolvedParentPathNotFull);
        return Path.GetFullPath(parent);
    }

    private static Win32Exception NativeError(string operation, uint code) =>
        new(unchecked((int)code), SR.Vhd_QueryFailedFormat(operation,code,new Win32Exception(unchecked((int)code)).Message));

    public void Dispose()
    {
        _disposed = true;
        _buffer?.Dispose();
        _buffer = null;
    }

    private sealed class InformationBuffer : SafeBuffer
    {
        internal InformationBuffer(int size) : base(ownsHandle: true)
        {
            SetHandle(Marshal.AllocHGlobal(size));
            Initialize(checked((ulong)size));
        }

        internal unsafe void Clear()
        {
            byte* pointer = null;
            AcquirePointer(ref pointer);
            try { new Span<byte>(pointer, checked((int)ByteLength)).Clear(); }
            finally { ReleasePointer(); }
        }

        protected override bool ReleaseHandle()
        {
            Marshal.FreeHGlobal(handle);
            return true;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct VirtualStorageType
    {
        internal uint DeviceId;
        internal Guid VendorId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenParameters
    {
        internal uint Version;
        internal int GetInfoOnly;
        internal int ReadOnly;
        internal Guid ResiliencyGuid;
    }

    private static class Native
    {
        [DllImport("virtdisk.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint OpenVirtualDisk(ref VirtualStorageType storageType, string path,
            uint accessMask, uint flags, ref OpenParameters parameters, out IntPtr handle);

        [DllImport("virtdisk.dll", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern uint GetVirtualDiskInformation(SafeFileHandle handle, ref uint informationSize,
            InformationBuffer information, out uint sizeUsed);
    }
}
