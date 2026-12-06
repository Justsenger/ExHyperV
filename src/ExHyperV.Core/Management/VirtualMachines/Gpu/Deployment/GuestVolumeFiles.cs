using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace ExHyperV.Services;

internal sealed class GuestVolumeBoundaryException(string message) : IOException(message)
{
    internal static bool IsBoundaryFailure(Exception error) => error is GuestVolumeBoundaryException
        || error is AggregateException aggregate && aggregate.Flatten().InnerExceptions.Any(IsBoundaryFailure);
}

// Paths used after mounting are relative to a specific volume GUID. Hold each
// directory open without write/delete sharing until the operation below it ends.
internal sealed class GuestVolumeFiles : IDisposable
{
    private readonly SafeFileHandle rootHandle;
    private readonly uint volumeSerial;
    internal string Root { get; }

    internal GuestVolumeFiles(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        rootHandle = Open(Root, 0x80, 1, 3, directory: true);
        try { volumeSerial = Inspect(rootHandle, directory: true).Volume; }
        catch { rootHandle.Dispose(); throw; }
    }

    internal static string PartitionVolume(IEnumerable<string> accessPaths, char assignedLetter)
    {
        var paths = accessPaths.ToArray();
        if (!paths.Contains($"{assignedLetter}:\\", StringComparer.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException("临时盘符与目标分区不一致。");
        var roots = paths.Where(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)
            && p.EndsWith(@"}\", StringComparison.Ordinal) && Guid.TryParseExact(p[11..^2], "D", out _)).ToArray();
        return roots.Length == 1 ? roots[0] : throw new GuestVolumeBoundaryException("无法唯一确定来宾分区的卷 GUID。");
    }

    internal IDisposable PinDirectory(string directory, bool create = false)
    {
        string relative = Path.GetRelativePath(Root, Path.GetFullPath(directory));
        var pins = new DirectoryPins();
        try
        {
            if (relative == ".") return pins;
            if (Path.IsPathRooted(relative)) throw new GuestVolumeBoundaryException("目标目录位于来宾卷之外。");
            string current = Root;
            foreach (string component in relative.Split(Path.DirectorySeparatorChar))
            {
                if (component is "" or "." or ".." || component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new GuestVolumeBoundaryException("无效的来宾目录路径。");
                current = Path.Combine(current, component);
                if (create) Directory.CreateDirectory(current);
                var handle = Open(current, 0x80, 1, 3, directory: true);
                pins.Handles.Add(handle);
                CheckVolume(handle, directory: true, current);
            }
            return pins;
        }
        catch { pins.Dispose(); throw; }
    }

    internal SafeFileHandle PinFile(string path, bool allowWrites = false)
    {
        CheckLeafName(path);
        using var parents = PinDirectory(Path.GetDirectoryName(path)!);
        var handle = Open(path, 0x80, allowWrites ? 3u : 1u, 3, directory: false);
        try { CheckVolume(handle, directory: false, path); return handle; }
        catch { handle.Dispose(); throw; }
    }

    internal SafeFileHandle OpenReadOnlyInboxFile(string path)
    {
        CheckLeafName(path);
        using var parents = PinDirectory(Path.GetDirectoryName(path)!);
        var handle = Open(path, 0x80000080u /* GENERIC_READ | FILE_READ_ATTRIBUTES */, 1u, 3, directory: false);
        try
        {
            var info = CheckLeafOnGuestVolume(handle, path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new GuestVolumeBoundaryException($"来宾系统文件是重解析点：{path}");
            return handle;
        }
        catch { handle.Dispose(); throw; }
    }

    internal void CopyFile(string source, string destination, bool readOnly, bool preserveTimestamps = false)
    {
        CheckLeafName(destination);
        using var parents = PinDirectory(Path.GetDirectoryName(destination)!, create: true);
        bool unlinkedStale = false;
        // 核对已有目标条目的卷归属与类型，绝不沿重解析点写入或原地改写共享硬链接。
        try
        {
            using var existing = Open(destination, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: false);
            var existingInfo = CheckLeafOnGuestVolume(existing, destination);
            if ((existingInfo.Attributes & FileAttributes.ReparsePoint) != 0 || existingInfo.Links != 1)
            {
                DeleteByHandle(existing, existingInfo.Attributes);
                unlinkedStale = true;
            }
            else if ((existingInfo.Attributes & FileAttributes.ReadOnly) != 0)
            {
                SetAttributes(existing, existingInfo.Attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2) { }

        using var sourceHandle = Open(source, 0x80000080u /* GENERIC_READ | FILE_READ_ATTRIBUTES */, 7u /* READ | WRITE | DELETE */, 3u /* OPEN_EXISTING */, directory: false);
        if (!GetFileInformationByHandle(sourceHandle, out var sourceInfo))
            throw new Win32Exception(Marshal.GetLastWin32Error(), source);
        if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0 || sourceInfo.Attributes.HasFlag(FileAttributes.Directory))
            throw new IOException($"拒绝复制宿主机重解析点或非普通源文件：{source}");
        using var input = new FileStream(sourceHandle, FileAccess.Read);
        // 刚刚解除链接后改用 CREATE_NEW，常规覆盖仍用 OPEN_ALWAYS 在核对句柄后再清空内容。
        using var target = Open(destination, 0x40000180, 0, unlinkedStale ? 1u : 4u, directory: false);
        var info = CheckVolume(target, directory: false, destination);
        using var output = new FileStream(target, FileAccess.Write);
        output.SetLength(0);
        input.CopyTo(output);
        output.Flush();
        if (readOnly || preserveTimestamps)
        {
            FileAttributes targetAttributes = readOnly ? (info.Attributes | FileAttributes.ReadOnly) : 0;
            long creationTime = preserveTimestamps ? ToPositiveFileTime(sourceInfo.Creation) : 0;
            long writeTime = preserveTimestamps ? ToPositiveFileTime(sourceInfo.Write) : 0;
            if (targetAttributes != 0 || creationTime != 0 || writeTime != 0)
                SetBasicInfo(target, targetAttributes, creationTime, writeTime);
        }
    }

    internal void WriteAllBytes(string destination, byte[] data, bool readOnly = false)
    {
        ArgumentNullException.ThrowIfNull(data);
        CheckLeafName(destination);
        using var parents = PinDirectory(Path.GetDirectoryName(destination)!, create: true);
        bool unlinkedStale = false;
        try
        {
            using var existing = Open(destination, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: false);
            var existingInfo = CheckLeafOnGuestVolume(existing, destination);
            if ((existingInfo.Attributes & FileAttributes.ReparsePoint) != 0 || existingInfo.Links != 1)
            {
                DeleteByHandle(existing, existingInfo.Attributes);
                unlinkedStale = true;
            }
            else if ((existingInfo.Attributes & FileAttributes.ReadOnly) != 0)
            {
                SetAttributes(existing, existingInfo.Attributes & ~FileAttributes.ReadOnly);
            }
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2) { }

        using var target = Open(destination, 0x40000180, 0, unlinkedStale ? 1u : 4u, directory: false);
        var info = CheckVolume(target, directory: false, destination);
        using var output = new FileStream(target, FileAccess.Write);
        output.SetLength(0);
        output.Write(data, 0, data.Length);
        output.Flush();
        if (readOnly) SetAttributes(target, info.Attributes | FileAttributes.ReadOnly);
    }

    internal void DeleteFileIfExists(string path)
    {
        CheckLeafName(path);
        string parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent)) return;
        using var parents = PinDirectory(parent, create: false);
        try
        {
            using var existing = Open(path, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: false);
            var info = CheckLeafOnGuestVolume(existing, path);
            DeleteByHandle(existing, info.Attributes);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2) { }
    }

    internal string StageExistingLeafForReplacement(string sourcePath, string backupPath)
    {
        CheckLeafName(sourcePath);
        CheckLeafName(backupPath);
        string parent = Path.GetDirectoryName(sourcePath)!;
        if (!string.Equals(parent, Path.GetDirectoryName(backupPath), StringComparison.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException("备份路径必须与目标位于同一来宾目录。");
        using var parents = PinDirectory(parent);
        using var handle = Open(sourcePath, 0x10080 /* DELETE | READ_ATTR */, 0, 3, directory: false);
        CheckLeafOnGuestVolume(handle, sourcePath);
        string identity = HostDiskResource.Image(handle);
        RenameVerifiedLeaf(handle, sourcePath, backupPath);
        return identity;
    }

    internal void RestoreStagedLeaf(string backupPath, string targetPath, string expectedIdentity)
    {
        CheckLeafName(backupPath);
        CheckLeafName(targetPath);
        string parent = Path.GetDirectoryName(targetPath)!;
        if (!string.Equals(parent, Path.GetDirectoryName(backupPath), StringComparison.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException("备份路径必须与目标位于同一来宾目录。");
        using var parents = PinDirectory(parent);
        using var handle = Open(backupPath, 0x10080 /* DELETE | READ_ATTR */, 0, 3, directory: false);
        CheckLeafOnGuestVolume(handle, backupPath);
        if (!string.Equals(HostDiskResource.Image(handle), expectedIdentity, StringComparison.Ordinal))
            throw new GuestVolumeBoundaryException($"备份文件身份已变化：{backupPath}");
        RenameVerifiedLeaf(handle, backupPath, targetPath);
    }

    internal void DeleteStagedLeaf(string backupPath, string expectedIdentity)
    {
        CheckLeafName(backupPath);
        using var parents = PinDirectory(Path.GetDirectoryName(backupPath)!);
        using var handle = Open(backupPath, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: false);
        var info = CheckLeafOnGuestVolume(handle, backupPath);
        if (!string.Equals(HostDiskResource.Image(handle), expectedIdentity, StringComparison.Ordinal))
            throw new GuestVolumeBoundaryException($"备份文件身份已变化：{backupPath}");
        DeleteByHandle(handle, info.Attributes);
    }

    private static void CheckLeafName(string path)
    {
        string name = Path.GetFileName(path);
        if (name is "" or "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GuestVolumeBoundaryException("无效的来宾文件路径。");
    }

    private FileInformation CheckLeafOnGuestVolume(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (info.Volume != volumeSerial) throw new GuestVolumeBoundaryException("目标属于不同的卷。");
        if (info.Attributes.HasFlag(FileAttributes.Directory))
            throw new GuestVolumeBoundaryException($"目标是目录而非文件：{path}");
        return info;
    }

    private FileInformation CheckVolume(SafeFileHandle handle, bool directory, string? path = null)
    {
        var info = Inspect(handle, directory, path);
        if (info.Volume != volumeSerial) throw new GuestVolumeBoundaryException("目标属于不同的卷。");
        return info;
    }

    private static FileInformation Inspect(SafeFileHandle handle, bool directory, string? path = null)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Attributes.HasFlag(FileAttributes.Directory) != directory
            || !directory && info.Links != 1)
        {
            ExHyperV.Tools.CoreDiagnostics.Report(
                "GuestVolumeBoundaryRejected",
                details: $"dir={directory},reparse={(info.Attributes & FileAttributes.ReparsePoint) != 0},isDir={info.Attributes.HasFlag(FileAttributes.Directory)},links={info.Links}");
            string detail = $"属性={info.Attributes}，硬链接={info.Links}，期望目录={directory}";
            throw new GuestVolumeBoundaryException(
                string.IsNullOrWhiteSpace(path)
                    ? $"目标具有重解析点、额外硬链接或意外的对象类型（{detail}）。"
                    : $"目标具有重解析点、额外硬链接或意外的对象类型：{path}（{detail}）。");
        }
        return info;
    }

    private static void RenameVerifiedLeaf(SafeFileHandle handle, string sourcePath, string destinationPath)
    {
        byte[] name = Encoding.Unicode.GetBytes(Path.GetFullPath(destinationPath));
        int lengthOffset = IntPtr.Size * 2;
        byte[] info = new byte[lengthOffset + 4 + name.Length + 2];
        BitConverter.GetBytes(name.Length).CopyTo(info, lengthOffset);
        name.CopyTo(info, lengthOffset + 4);
        if (!SetFileInformationByHandle(handle, 3 /* FileRenameInfo */, info, (uint)info.Length))
            throw new Win32Exception(Marshal.GetLastWin32Error(), sourcePath);
    }

    private static void DeleteByHandle(SafeFileHandle handle, FileAttributes attributes)
    {
        uint flags = 0x13u; // DELETE | POSIX_SEMANTICS | IGNORE_READONLY_ATTRIBUTE
        if (SetFileInformationByHandleExDword(handle, 21 /* FileDispositionInfoEx */, ref flags, sizeof(uint)))
            return;
        if ((attributes & FileAttributes.ReadOnly) != 0)
            SetAttributes(handle, attributes & ~FileAttributes.ReadOnly);
        if (!SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, [1], 1))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static SafeFileHandle Open(string path, uint access, uint share, uint disposition, bool directory)
    {
        var file = CreateFileW(path, access, share, 0, disposition, 0x00200000u | (directory ? 0x02000000u : 0), 0);
        if (!file.IsInvalid) return file;
        int error = Marshal.GetLastWin32Error();
        file.Dispose();
        throw new Win32Exception(error, path);
    }

    private static void SetAttributes(SafeFileHandle handle, FileAttributes attributes) =>
        SetBasicInfo(handle, attributes == 0 ? FileAttributes.Normal : attributes);

    private static void SetBasicInfo(SafeFileHandle handle, FileAttributes attributes, long creationTime = 0, long writeTime = 0)
    {
        var basic = new BasicInfo
        {
            Creation = creationTime,
            Write = writeTime,
            Attributes = attributes
        };
        if (!SetFileInformationByHandle(handle, 0, ref basic, (uint)Marshal.SizeOf<BasicInfo>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    private static long ToPositiveFileTime(System.Runtime.InteropServices.ComTypes.FILETIME value)
    {
        long raw = ((long)(uint)value.dwHighDateTime << 32) | (uint)value.dwLowDateTime;
        return raw > 0 ? raw : 0;
    }

    private sealed class DirectoryPins : IDisposable
    {
        internal List<SafeFileHandle> Handles { get; } = [];
        public void Dispose() { for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicInfo { internal long Creation, Access, Write, Change; internal FileAttributes Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        internal FileAttributes Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Creation, Access, Write;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref BasicInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    private static extern bool SetFileInformationByHandleExDword(SafeFileHandle file, int kind, ref uint data, uint size);
    public void Dispose() => rootHandle.Dispose();
}
