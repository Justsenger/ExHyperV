using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    private static bool IsWithin(string path, string root)
    {
        string fullPath = Path.GetFullPath(path);
        string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return fullPath.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static void EnsureTargetAbsent(string path)
    {
        if (!IsImportPathMissing(path)) throw ImportTargetConflict(path);
    }

    private static CoreOperationException ImportTargetConflict(string path) =>
        new(ApiResponse.Fail(SR.VmImport_TargetAlreadyExists(path), kind: ApiErrorKind.Conflict));

    internal static void CreateOwnedTargetDirectory(string path, ICollection<string> createdPaths)
        => CreateOwnedTargetDirectory(path, createdPaths, null);

    private static void CreateOwnedTargetDirectory(string path, ICollection<string> createdPaths,
        IDictionary<string, VmImportOwnedPath>? identities)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        VmPurgeFileSafety.EnsureNoReparseAncestors(path);
        if (Path.GetDirectoryName(path) is string parent) VmPurgeFileSafety.CreateDirectoryNoReparse(parent);
        if (!TryCreateImportDirectory(path)) throw ImportTargetConflict(path);
        VmPurgeFileSafety.EnsureNoReparse(path);
        createdPaths.Add(path);
        identities?.Add(path, new(HostDiskResource.DirectoryIdentity(path), Directory: true));
    }

    private static bool TryCreateImportDirectory(string path)
    {
        const int LegacyDirectoryPathLimit = 248;
        const int ErrorFileExists = 80;
        const int ErrorAlreadyExists = 183;
        string nativePath = path;
        if (path.Length >= LegacyDirectoryPathLimit && !path.StartsWith(@"\\?\", StringComparison.Ordinal)
            && !path.StartsWith(@"\\.\", StringComparison.Ordinal))
            nativePath = path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
        if (CreateImportDirectoryW(nativePath, 0)) return true;
        int error = Marshal.GetLastWin32Error();
        if (error is ErrorFileExists or ErrorAlreadyExists) return false;
        throw new Win32Exception(error);
    }

    private static void CreateOwnedImportDirectory(string directory, ICollection<string> paths,
        IDictionary<string, VmImportOwnedPath> owned)
        => VmPurgeFileSafety.CreateDirectoryNoReparse(directory, path =>
        {
            paths.Add(path);
            owned.Add(path, new(HostDiskResource.DirectoryIdentity(path), Directory: true));
        });

    private static void VerifyOwnedImportDirectory(string directory, IDictionary<string, VmImportOwnedPath> owned)
    {
        if (!owned.TryGetValue(directory, out var expected) || !expected.Directory
            || HostDiskResource.DirectoryIdentity(directory) != expected.Identity)
            throw new IOException(SR.VmImport_ZipStagingCommitFailed);
    }

    private static FileStream CreateOwnedImportFile(string path, int bufferSize, ICollection<string> paths,
        IDictionary<string, VmImportOwnedPath> owned, string? stagingRoot = null)
    {
        string directory = Path.GetDirectoryName(path)!;
        if (stagingRoot != null) VerifyOwnedImportDirectory(stagingRoot, owned);
        CreateOwnedImportDirectory(directory, paths, owned);
        if (stagingRoot != null) VerifyOwnedImportDirectory(directory, owned);
        VmPurgeFileSafety.EnsureNoReparseAncestors(path);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            bufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            paths.Add(path);
            owned.Add(path, new(HostDiskResource.Image(stream.SafeFileHandle), Directory: false));
            return stream;
        }
        catch { stream.Dispose(); throw; }
    }

    private const uint ImportGenericRead = 0x80000000u;
    private const uint ImportFileFlagBackupSemantics = 0x02000000u;
    private const uint ImportFileFlagOpenReparsePoint = 0x00200000u;
    private const uint ImportFileFlagSequentialScan = 0x08000000u;
    private const uint ImportFileFlagOverlapped = 0x40000000u;

    [StructLayout(LayoutKind.Sequential)]
    private struct ImportByHandleFileInfo
    {
        public uint FileAttributes;
        public uint CreationTimeLow, CreationTimeHigh;
        public uint LastAccessTimeLow, LastAccessTimeHigh;
        public uint LastWriteTimeLow, LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh, FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh, FileIndexLow;
    }

    internal static void EnsureDirectoryTreeNoReparse(string root)
    {
        string full = Path.GetFullPath(root);
        VmPurgeFileSafety.EnsureNoReparse(full);
        var stack = new Stack<string>();
        stack.Push(full);
        while (stack.Count > 0)
        {
            string dir = stack.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(dir))
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(SR.Vm_ConfigCleanupReparsePointSkipped(entry));
                if ((attrs & FileAttributes.Directory) != 0)
                    stack.Push(entry);
            }
        }
    }

    private static bool IsExtractedArchiveDiskPath(VmImportSession session, string candidate)
    {
        if (session.ExtractedArchivePaths is not { Count: > 0 } map) return false;
        string full = Path.GetFullPath(candidate);
        foreach (string extracted in map.Values)
        {
            if (string.Equals(Path.GetFullPath(extracted), full, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool IsWithinAllowedHostCopyRoots(VmImportSession session, string path)
    {
        string full = Path.GetFullPath(path);
        if (!string.IsNullOrWhiteSpace(session.SourceRoot) && IsWithin(full, session.SourceRoot))
            return true;
        if (!string.IsNullOrWhiteSpace(session.TargetDiskRoot) && IsWithin(full, session.TargetDiskRoot))
            return true;
        return false;
    }

    private static void RequireAllowedDiskInSessionBounds(VmImportSession session, string diskPath)
    {
        if (session.SourceKind == VmImportSourceKind.Zip)
        {
            if (session.ArchiveFullyExtracted && !IsExtractedArchiveDiskPath(session, diskPath))
                throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
            return;
        }

        if (session.PlacementMode == VmImportPlacementMode.HostDirectories && !IsWithinAllowedHostCopyRoots(session, diskPath))
            throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);
    }

    private static void EnsureVerifiedDiskFile(string path, bool requireSingleLink)
    {
        string full = Path.GetFullPath(path);
        VmPurgeFileSafety.EnsureNoReparse(full);
        using var handle = OpenImportHandleNoReparse(full, directory: false, asyncSequential: false);
        if (!GetImportFileInformationByHandle(handle, out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        if ((info.FileAttributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0)
            throw new IOException(SR.Vm_ConfigCleanupReparsePointSkipped(full));
        if (requireSingleLink && info.NumberOfLinks != 1)
            throw new IOException(SR.VmExport_SourceFileMultipleHardLinks + full);
    }

    private static FileStream OpenVerifiedSourceDiskForCopy(VmImportSession session, string sourcePath, int bufferSize)
    {
        string full = Path.GetFullPath(sourcePath);
        RequireSupportedDiskExtension(full);
        RequireAllowedDiskInSessionBounds(session, full);
        VmPurgeFileSafety.EnsureNoReparse(full);

        SafeFileHandle handle = OpenImportHandleNoReparse(full, directory: false, asyncSequential: true);
        try
        {
            if (!GetImportFileInformationByHandle(handle, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((info.FileAttributes & ((uint)FileAttributes.ReparsePoint | (uint)FileAttributes.Directory)) != 0)
                throw new IOException(SR.Vm_ConfigCleanupReparsePointSkipped(full));
            if (info.NumberOfLinks != 1)
                throw new IOException(SR.VmExport_SourceFileMultipleHardLinks + full);

            string fileFinal = GetImportFinalPath(handle);
            bool withinFinalRoot = false;
            foreach (string? rootCandidate in new[] { session.SourceRoot, session.TargetDiskRoot })
            {
                if (string.IsNullOrWhiteSpace(rootCandidate) || !Directory.Exists(rootCandidate)) continue;
                using var rootHandle = OpenImportHandleNoReparse(Path.GetFullPath(rootCandidate), directory: true, asyncSequential: false);
                string rootFinal = GetImportFinalPath(rootHandle);
                if (IsWithin(fileFinal, rootFinal))
                {
                    withinFinalRoot = true;
                    break;
                }
            }
            if (!withinFinalRoot)
                throw new InvalidDataException(SR.VmImport_DiskTargetPathOutOfBounds);

            var stream = new FileStream(handle, FileAccess.Read, bufferSize, isAsync: true);
            handle = null!;
            return stream;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    private static SafeFileHandle OpenImportHandleNoReparse(string fullPath, bool directory, bool asyncSequential)
    {
        uint flags = ImportFileFlagOpenReparsePoint
            | (directory ? ImportFileFlagBackupSemantics : 0u)
            | (asyncSequential ? (ImportFileFlagOverlapped | ImportFileFlagSequentialScan) : 0u);
        var share = directory ? (FileShare.ReadWrite | FileShare.Delete) : FileShare.Read;
        var handle = CreateImportFileW(fullPath, ImportGenericRead, share, 0, FileMode.Open, flags, 0);
        if (handle.IsInvalid)
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (err is 2 or 3)
                throw new FileNotFoundException(SR.VmImport_VirtualDiskNotFound, fullPath);
            throw new Win32Exception(err);
        }
        return handle;
    }

    private static string GetImportFinalPath(SafeFileHandle handle)
    {
        var sb = new StringBuilder(32768);
        uint len = GetImportFinalPathNameByHandleW(handle, sb, (uint)sb.Capacity, 0);
        if (len == 0 || len >= sb.Capacity)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        string raw = sb.ToString();
        if (raw.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + raw[8..];
        if (raw.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            return raw[4..];
        return Path.GetFullPath(raw);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", EntryPoint = "CreateDirectoryW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateImportDirectoryW(string path, nint securityAttributes);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateImportFileW(string lpFileName, uint dwDesiredAccess, FileShare dwShareMode, nint lpSecurityAttributes, FileMode dwCreationDisposition, uint dwFlagsAndAttributes, nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandle", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetImportFileInformationByHandle(SafeFileHandle hFile, out ImportByHandleFileInfo lpFileInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetImportFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath, uint cchFilePath, uint dwFlags);
}
