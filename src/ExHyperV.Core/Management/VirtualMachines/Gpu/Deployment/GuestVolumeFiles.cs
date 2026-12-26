using ExHyperV.Tools;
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

internal enum GuestDirectoryJunctionStatus
{
    Created,
    Updated,
    Unchanged,
    SkippedParentMissing,
    SkippedRealEntry,
    SkippedForeignReparsePoint
}

// Paths used after mounting are relative to a specific volume GUID. Hold each
// directory open without write/delete sharing until the operation below it ends.
internal sealed partial class GuestVolumeFiles : IDisposable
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
            throw new GuestVolumeBoundaryException(SR.Gpu_TemporaryDrivePartitionMismatch);
        // MSFT_Partition.AccessPaths can repeat the same volume GUID on a mounted VHDX.
        var roots = paths.Where(p => p.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)
            && p.EndsWith(@"}\", StringComparison.Ordinal) && Guid.TryParseExact(p[11..^2], "D", out _))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return roots.Length == 1 ? roots[0] : throw new GuestVolumeBoundaryException(SR.Gpu_GuestPartitionVolumeGuidAmbiguous);
    }

    internal IDisposable PinDirectory(string directory, bool create = false)
    {
        string relative = Path.GetRelativePath(Root, Path.GetFullPath(directory));
        var pins = new DirectoryPins();
        try
        {
            if (relative == ".") return pins;
            if (Path.IsPathRooted(relative)) throw new GuestVolumeBoundaryException(SR.Gpu_TargetDirectoryOutsideGuestVolume);
            string current = Root;
            foreach (string component in relative.Split(Path.DirectorySeparatorChar))
            {
                if (component is "" or "." or ".." || component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    throw new GuestVolumeBoundaryException(SR.Gpu_GuestDirectoryPathInvalid);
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

    internal SafeFileHandle OpenReadOnlyInboxFile(string path) => OpenReadOnlyInboxFile(path, out _);

    private SafeFileHandle OpenReadOnlyInboxFile(string path, out FileInformation info)
    {
        CheckLeafName(path);
        using var parents = PinDirectory(Path.GetDirectoryName(path)!);
        var handle = Open(path, 0x80000080u /* GENERIC_READ | FILE_READ_ATTRIBUTES */, 1u, 3, directory: false);
        try
        {
            info = CheckLeafOnGuestVolume(handle, path);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new GuestVolumeBoundaryException(SR.Gpu_GuestSystemFileIsReparsePoint(path));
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
            throw new IOException(SR.Gpu_HostReparseSourceCopyRefused(source));
        using var input = new FileStream(sourceHandle, FileAccess.Read);
        // 刚刚解除链接后改用 CREATE_NEW，常规覆盖仍用 OPEN_ALWAYS 在核对句柄后再清空内容。
        using var target = Open(destination, 0x40000180, 0, unlinkedStale ? 1u : 4u, directory: false);
        var info = CheckVolume(target, directory: false, destination);
        using var output = new FileStream(target, FileAccess.Write);
        for (int attempt = 0; ; attempt++)
        {
            output.SetLength(0);
            input.Position = output.Position = 0;
            input.CopyTo(output);
            output.Flush();
            if (!preserveTimestamps) break;
            if (!GetFileInformationByHandle(sourceHandle, out var after))
                throw new Win32Exception(Marshal.GetLastWin32Error(), source);
            if (sourceInfo.SizeLow == after.SizeLow && sourceInfo.SizeHigh == after.SizeHigh &&
                sourceInfo.Write.dwLowDateTime == after.Write.dwLowDateTime &&
                sourceInfo.Write.dwHighDateTime == after.Write.dwHighDateTime &&
                (ulong)output.Length == (((ulong)after.SizeHigh << 32) | after.SizeLow)) break;
            if (attempt == 2) throw new IOException($"Driver source changed during copy: {source}");
            sourceInfo = after;
        }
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

    internal string PackageIdentity(string path)
    {
        CheckLeafName(path);
        using var parents = PinDirectory(Path.GetDirectoryName(path)!);
        using var handle = Open(path, 0x80, 1, 3, directory: true);
        CheckVolume(handle, directory: true, path);
        return HostDiskResource.Image(handle);
    }

    internal void RenamePackage(string source, string target, string expectedIdentity)
    {
        CheckLeafName(source);
        CheckLeafName(target);
        string parent = Path.GetDirectoryName(source)!;
        if (!string.Equals(parent, Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupPathDirectoryMismatch);
        using var parents = PinDirectory(parent);
        using var handle = Open(source, 0x10080, 0, 3, directory: true);
        CheckVolume(handle, directory: true, source);
        if (HostDiskResource.Image(handle) != expectedIdentity)
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupFileIdentityChanged(source));
        RenameVerifiedLeaf(handle, source, target);
    }

    // Never follow a junction or change attributes on a shared file while retiring a package.
    internal void DeletePackage(string path, string expectedIdentity)
    {
        CheckLeafName(path);
        using var parents = PinDirectory(Path.GetDirectoryName(path)!);
        using (PinDirectory(path))
        {
            if (PackageIdentity(path) != expectedIdentity)
                throw new GuestVolumeBoundaryException(SR.Gpu_BackupFileIdentityChanged(path));
            foreach (var entry in new DirectoryInfo(path).GetFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new GuestVolumeBoundaryException(SR.Gpu_GuestSystemFileIsReparsePoint(entry.FullName));
                if (entry is DirectoryInfo)
                    DeletePackage(entry.FullName, PackageIdentity(entry.FullName));
                else
                {
                    using var file = Open(entry.FullName, 0x10180, 0, 3, directory: false);
                    var info = CheckVolume(file, directory: false, entry.FullName);
                    DeleteByHandle(file, info.Attributes);
                }
            }
        }
        using var handle = Open(path, 0x10180, 0, 3, directory: true);
        var dirInfo = CheckVolume(handle, directory: true, path);
        if (HostDiskResource.Image(handle) != expectedIdentity)
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupFileIdentityChanged(path));
        DeleteByHandle(handle, dirInfo.Attributes);
    }

    internal bool MatchesSource(string source, string destination, bool requireSingleLink = false, bool requireReadOnly = false)
    {
        using var parents = PinDirectory(Path.GetDirectoryName(destination)!);
        using var handle = OpenReadOnlyInboxFile(destination, out var destInfo);
        if (requireSingleLink && destInfo.Links != 1) return false;
        if (requireReadOnly && !destInfo.Attributes.HasFlag(FileAttributes.ReadOnly)) return false;
        using var target = new FileStream(handle, FileAccess.Read);
        using var inputHandle = Open(source, 0x80000080, 7, 3, directory: false);
        if (!GetFileInformationByHandle(inputHandle, out var info) || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(SR.Gpu_HostReparseSourceCopyRefused(source));
        using var input = new FileStream(inputHandle, FileAccess.Read);
        return input.Length == target.Length &&
            System.Security.Cryptography.SHA256.HashData(input).AsSpan()
                .SequenceEqual(System.Security.Cryptography.SHA256.HashData(target));
    }

    internal string StageExistingLeafForReplacement(string sourcePath, string backupPath)
    {
        CheckLeafName(sourcePath);
        CheckLeafName(backupPath);
        string parent = Path.GetDirectoryName(sourcePath)!;
        if (!string.Equals(parent, Path.GetDirectoryName(backupPath), StringComparison.OrdinalIgnoreCase))
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupPathDirectoryMismatch);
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
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupPathDirectoryMismatch);
        using var parents = PinDirectory(parent);
        using var handle = Open(backupPath, 0x10080 /* DELETE | READ_ATTR */, 0, 3, directory: false);
        CheckLeafOnGuestVolume(handle, backupPath);
        if (!string.Equals(HostDiskResource.Image(handle), expectedIdentity, StringComparison.Ordinal))
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupFileIdentityChanged(backupPath));
        RenameVerifiedLeaf(handle, backupPath, targetPath);
    }

    internal void DeleteStagedLeaf(string backupPath, string expectedIdentity)
    {
        CheckLeafName(backupPath);
        using var parents = PinDirectory(Path.GetDirectoryName(backupPath)!);
        using var handle = Open(backupPath, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: false);
        var info = CheckLeafOnGuestVolume(handle, backupPath);
        if (!string.Equals(HostDiskResource.Image(handle), expectedIdentity, StringComparison.Ordinal))
            throw new GuestVolumeBoundaryException(SR.Gpu_BackupFileIdentityChanged(backupPath));
        DeleteByHandle(handle, info.Attributes);
    }

    private static void CheckLeafName(string path)
    {
        string name = Path.GetFileName(path);
        if (name is "" or "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new GuestVolumeBoundaryException(SR.Gpu_GuestFilePathInvalid);
    }

    private FileInformation CheckLeafOnGuestVolume(SafeFileHandle handle, string path)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (info.Volume != volumeSerial) throw new GuestVolumeBoundaryException(SR.Gpu_TargetOnDifferentVolume);
        if (info.Attributes.HasFlag(FileAttributes.Directory))
            throw new GuestVolumeBoundaryException(SR.Gpu_TargetIsDirectoryNotFile(path));
        return info;
    }

    private FileInformation CheckVolume(SafeFileHandle handle, bool directory, string? path = null)
    {
        var info = Inspect(handle, directory, path);
        if (info.Volume != volumeSerial) throw new GuestVolumeBoundaryException(SR.Gpu_TargetOnDifferentVolume);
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
            string detail = SR.Gpu_FileObjectAttributesSummary(info.Attributes,info.Links,directory);
            throw new GuestVolumeBoundaryException(
                string.IsNullOrWhiteSpace(path)
                    ? SR.Gpu_TargetObjectUnsafe(detail)
                    : SR.Gpu_TargetPathObjectUnsafe(path,detail));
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
            Attributes = (uint)attributes
        };
        if (!SetFileInformationByHandle(handle, 0, ref basic, (uint)Marshal.SizeOf<BasicInfo>()))
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NativeFileTime { internal uint dwLowDateTime, dwHighDateTime; }

    private static long ToPositiveFileTime(NativeFileTime value)
    {
        long raw = ((long)value.dwHighDateTime << 32) | value.dwLowDateTime;
        return raw > 0 ? raw : 0;
    }

    private sealed class DirectoryPins : IDisposable
    {
        internal List<SafeFileHandle> Handles { get; } = [];
        public void Dispose() { for (int i = Handles.Count - 1; i >= 0; i--) Handles[i].Dispose(); }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct BasicInfo { internal long Creation, Access, Write, Change; internal uint Attributes; }
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileInformation
    {
        internal uint RawAttributes;
        internal NativeFileTime Creation, Access, Write;
        internal readonly FileAttributes Attributes => (FileAttributes)RawAttributes;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    /// <summary>
    /// 在来宾卷内创建或校对指向 <c>C:\Windows\System32\HostDriverStore\FileRepository\&lt;pkg&gt;</c> 的 NTFS 目录联接（Mount Point），
    /// 使用 <c>SeRestorePrivilege</c> 配合句柄相对 <c>NtCreateFile</c> 执行，不修改父目录（如 <c>DriverStore\FileRepository</c>）的所有者或 ACL，
    /// 且绝不覆盖真实目录、普通文件或指向其他路径的重解析点。
    /// </summary>
    internal GuestDirectoryJunctionStatus EnsureHostDriverStoreJunction(string parentDirectory, string packageFolderName, bool useBackupRestorePrivilege = true)
    {
        if (string.IsNullOrWhiteSpace(packageFolderName) ||
            packageFolderName is "." or ".." ||
            packageFolderName.Contains('\\') ||
            packageFolderName.Contains('/') ||
            packageFolderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new GuestVolumeBoundaryException(SR.Gpu_DriverPackageDirectoryNameInvalid(packageFolderName));
        }

        string fullParent = Path.GetFullPath(parentDirectory);
        if (!Directory.Exists(fullParent))
            return GuestDirectoryJunctionStatus.SkippedParentMissing;

        const string allowedPrefix = @"C:\Windows\System32\HostDriverStore\FileRepository\";
        string guestPrintTarget = allowedPrefix + packageFolderName;
        string guestSubstituteTarget = @"\??\" + guestPrintTarget;

        GuestDirectoryJunctionStatus ExecuteCore()
        {
            using var ancestorPins = PinDirectory(Path.GetDirectoryName(fullParent)!, create: false);
            CheckLeafName(fullParent);
            // FILE_ADD_SUBDIRECTORY (0x04) | FILE_READ_ATTRIBUTES (0x80) | SYNCHRONIZE (0x100000)
            using SafeFileHandle parentHandle = Open(fullParent, 0x00100084u, 1u, 3u, directory: true);
            CheckVolume(parentHandle, directory: true, fullParent);

            string leafFullPath = Path.Combine(fullParent, packageFolderName);
            using SafeFileHandle? leafHandle = NtOpenOrCreateRelativeDirectory(parentHandle, packageFolderName, out bool created, out bool notADirectory, leafFullPath);
            if (notADirectory || leafHandle == null)
                return GuestDirectoryJunctionStatus.SkippedRealEntry;
            if (created)
            {
                try
                {
                    SetMountPointReparsePoint(leafHandle, guestSubstituteTarget, guestPrintTarget, leafFullPath);
                    return GuestDirectoryJunctionStatus.Created;
                }
                catch
                {
                    try { DeleteByHandle(leafHandle, FileAttributes.Directory); } catch { }
                    throw;
                }
            }

            if (!GetFileInformationByHandle(leafHandle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), leafFullPath);
            if (info.Volume != volumeSerial)
                throw new GuestVolumeBoundaryException(SR.Gpu_JunctionTargetOutsideGuestVolume(leafFullPath));
            if (!info.Attributes.HasFlag(FileAttributes.Directory) || (info.Attributes & FileAttributes.ReparsePoint) == 0)
                return GuestDirectoryJunctionStatus.SkippedRealEntry;

            if (!TryReadMountPointTarget(leafHandle, out string existingPrintTarget))
                return GuestDirectoryJunctionStatus.SkippedForeignReparsePoint;

            string normalizedExisting = NormalizeMountPointTarget(existingPrintTarget);
            if (string.Equals(normalizedExisting, guestPrintTarget, StringComparison.OrdinalIgnoreCase))
                return GuestDirectoryJunctionStatus.Unchanged;

            if (!normalizedExisting.StartsWith(allowedPrefix, StringComparison.OrdinalIgnoreCase))
                return GuestDirectoryJunctionStatus.SkippedForeignReparsePoint;

            SetMountPointReparsePoint(leafHandle, guestSubstituteTarget, guestPrintTarget, leafFullPath);
            return GuestDirectoryJunctionStatus.Updated;
        }

        return useBackupRestorePrivilege
            ? ExHyperV.Tools.TemporaryPrivileges.Run(["SeRestorePrivilege", "SeBackupPrivilege"], ExecuteCore)
            : ExecuteCore();
    }

    internal void RemoveMatchingStoreJunction(string name)
    {
        string parent = Path.Combine(Root, "Windows", "System32", "DriverStore", "FileRepository");
        if (!Directory.Exists(parent)) return;
        if (name != Path.GetFileName(name))
            throw new GuestVolumeBoundaryException(SR.Gpu_DriverPackageDirectoryNameInvalid(name));
        CheckLeafName(name);

        void ExecuteCore()
        {
            using var pin = PinDirectory(parent);
            string path = Path.Combine(parent, name);
            try
            {
                using var handle = Open(path, 0x10180 /* DELETE | READ_ATTR | WRITE_ATTR */, 0, 3, directory: true);
                if (GetFileInformationByHandle(handle, out var info) && info.Volume == volumeSerial &&
                    info.Attributes.HasFlag(FileAttributes.Directory | FileAttributes.ReparsePoint) &&
                    TryReadMountPointTarget(handle, out string target) &&
                    NormalizeMountPointTarget(target).Equals(
                        Path.Combine(@"C:\Windows\System32\HostDriverStore\FileRepository", name),
                        StringComparison.OrdinalIgnoreCase))
                    DeleteByHandle(handle, info.Attributes);
            }
            catch (Win32Exception error) when (error.NativeErrorCode is 2 or 3) { }
        }

        // 来宾系统卷上的 DriverStore\FileRepository 由 TrustedInstaller 所有，管理员默认无 DELETE 权限；
        // 先尝试常规打开（兼容非提权单测目录），命中 ERROR_ACCESS_DENIED 时自动借用 SeRestore/SeBackupPrivilege 删除，
        // 保持父目录所有者与 ACL 零改动。
        try
        {
            ExecuteCore();
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 5)
        {
            ExHyperV.Tools.TemporaryPrivileges.Run(["SeRestorePrivilege", "SeBackupPrivilege"], () =>
            {
                ExecuteCore();
                return true;
            });
        }
    }

    private static string NormalizeMountPointTarget(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
            trimmed = trimmed[4..];
        trimmed = trimmed.Replace('/', '\\');
        if (trimmed.Length >= 3 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':' && trimmed[2] == '\\')
        {
            try { trimmed = Path.GetFullPath(trimmed); }
            catch { return string.Empty; }
        }
        else if (trimmed.Contains("..", StringComparison.Ordinal))
        {
            return string.Empty;
        }
        return trimmed.TrimEnd('\\');
    }

    private static unsafe SafeFileHandle? NtOpenOrCreateRelativeDirectory(
        SafeFileHandle parentHandle,
        string leafName,
        out bool created,
        out bool notADirectory,
        string displayPath)
    {
        const uint desiredAccess = 0x40110080u; // GENERIC_WRITE | DELETE | SYNCHRONIZE | FILE_READ_ATTRIBUTES
        const uint shareAccess = 7u;            // READ | WRITE | DELETE
        const uint fileOpenIf = 3u;
        const uint createOptions = 0x00204021u; // FILE_DIRECTORY_FILE | FILE_SYNCHRONOUS_IO_NONALERT | FILE_OPEN_FOR_BACKUP_INTENT | FILE_OPEN_REPARSE_POINT
        const uint objCaseInsensitive = 0x40u;
        const int statusNotADirectory = unchecked((int)0xC0000103);
        const int statusFileIsADirectory = unchecked((int)0xC00000BA);

        created = false;
        notADirectory = false;
        byte[] nameBytes = Encoding.Unicode.GetBytes(leafName);
        fixed (byte* namePtr = nameBytes)
        {
            var unicodeName = new UnicodeString
            {
                Length = checked((ushort)nameBytes.Length),
                MaximumLength = checked((ushort)nameBytes.Length),
                Buffer = (nint)namePtr
            };
            var objAttr = new ObjectAttributes
            {
                Length = Marshal.SizeOf<ObjectAttributes>(),
                ObjectName = (nint)(&unicodeName),
                Attributes = objCaseInsensitive
            };
            var ioStatus = new IoStatusBlock();
            nint rawHandle = 0;
            bool addedRef = false;
            try
            {
                parentHandle.DangerousAddRef(ref addedRef);
                objAttr.RootDirectory = parentHandle.DangerousGetHandle();
                int status = NtCreateFile(
                    out rawHandle,
                    desiredAccess,
                    ref objAttr,
                    ref ioStatus,
                    nint.Zero,
                    (uint)FileAttributes.Directory,
                    shareAccess,
                    fileOpenIf,
                    createOptions,
                    nint.Zero,
                    0);
                if (status == statusNotADirectory || status == statusFileIsADirectory)
                {
                    notADirectory = true;
                    return null;
                }
                if (status < 0)
                {
                    int win32 = (int)RtlNtStatusToDosError(status);
                    throw new Win32Exception(win32, $"{displayPath} (NTSTATUS=0x{(uint)status:X8})");
                }
                created = ioStatus.Information == 2; // FILE_CREATED
                return new SafeFileHandle(rawHandle, ownsHandle: true);
            }
            finally
            {
                if (addedRef) parentHandle.DangerousRelease();
            }
        }
    }

    private static void SetMountPointReparsePoint(SafeFileHandle dirHandle, string substituteName, string printName, string displayPath)
    {
        const uint fsctlSetReparsePoint = 0x000900A4u;
        const uint ioReparseTagMountPoint = 0xA0000003u;

        byte[] subBytes = Encoding.Unicode.GetBytes(substituteName);
        byte[] printBytes = Encoding.Unicode.GetBytes(printName);
        int pathBufferLen = subBytes.Length + 2 + printBytes.Length + 2;
        int reparseDataLen = 8 + pathBufferLen; // 4 ushort offsets/lengths + PathBuffer
        byte[] buffer = new byte[8 + reparseDataLen];

        BitConverter.GetBytes(ioReparseTagMountPoint).CopyTo(buffer, 0);
        BitConverter.GetBytes(checked((ushort)reparseDataLen)).CopyTo(buffer, 4);
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 6);
        // MountPointReparseBuffer header
        BitConverter.GetBytes((ushort)0).CopyTo(buffer, 8);                                  // SubstituteNameOffset
        BitConverter.GetBytes(checked((ushort)subBytes.Length)).CopyTo(buffer, 10);          // SubstituteNameLength
        BitConverter.GetBytes(checked((ushort)(subBytes.Length + 2))).CopyTo(buffer, 12);    // PrintNameOffset
        BitConverter.GetBytes(checked((ushort)printBytes.Length)).CopyTo(buffer, 14);        // PrintNameLength
        subBytes.CopyTo(buffer, 16);
        printBytes.CopyTo(buffer, 16 + subBytes.Length + 2);

        if (!DeviceIoControl(dirHandle, fsctlSetReparsePoint, buffer, (uint)buffer.Length, null, 0, out _, nint.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), displayPath);
    }

    private static bool TryReadMountPointTarget(SafeFileHandle dirHandle, out string target)
    {
        const uint fsctlGetReparsePoint = 0x000900A8u;
        const uint ioReparseTagMountPoint = 0xA0000003u;
        target = string.Empty;

        byte[] buffer = new byte[16384];
        if (!DeviceIoControl(dirHandle, fsctlGetReparsePoint, null, 0, buffer, (uint)buffer.Length, out uint returned, nint.Zero))
            return false;
        if (returned < 16)
            return false;
        uint tag = BitConverter.ToUInt32(buffer, 0);
        if (tag != ioReparseTagMountPoint)
            return false;

        ushort subOffset = BitConverter.ToUInt16(buffer, 8);
        ushort subLength = BitConverter.ToUInt16(buffer, 10);
        if (subLength == 0 || 16 + subOffset + subLength > returned)
            return false;

        target = Encoding.Unicode.GetString(buffer, 16 + subOffset, subLength);
        return true;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString { internal ushort Length, MaximumLength; internal nint Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes { internal int Length; internal nint RootDirectory, ObjectName; internal uint Attributes; internal nint SecurityDescriptor, SecurityQualityOfService; }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock { internal nint Status, Information; }

    [LibraryImport("ntdll.dll")]
    private static partial int NtCreateFile(out nint fileHandle, uint desiredAccess, ref ObjectAttributes objectAttributes,
        ref IoStatusBlock ioStatusBlock, nint allocationSize, uint fileAttributes, uint shareAccess,
        uint createDisposition, uint createOptions, nint eaBuffer, uint eaLength);
    [LibraryImport("ntdll.dll")]
    private static partial uint RtlNtStatusToDosError(int status);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint controlCode, byte[]? inBuffer, uint inSize,
        Span<byte> outBuffer, uint outSize, out uint bytesReturned, nint overlapped);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint disposition, uint flags, nint template);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref BasicInfo info, uint size);
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int kind, byte[] data, uint size);
    [LibraryImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandleExDword(SafeFileHandle file, int kind, ref uint data, uint size);
    public void Dispose() => rootHandle.Dispose();
}
