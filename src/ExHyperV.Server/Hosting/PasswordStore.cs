using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using ExHyperV.Server.Localization;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Server.Hosting;

internal sealed record PasswordHash(int Iterations, byte[] Salt, byte[] Hash)
{
    private const int WorkFactor = 600_000;
    internal static PasswordHash Create(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length > 1024)
            throw new ArgumentException(L.Get("State_InvalidPassword"));
        byte[] salt = RandomNumberGenerator.GetBytes(32);
        return new(WorkFactor, salt, Derive(password, salt, WorkFactor));
    }

    private static byte[] Derive(string password, byte[] salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

    internal bool Verify(string password) => password.Length is > 0 and <= 1024
        && CryptographicOperations.FixedTimeEquals(Hash, Derive(password, Salt, Iterations));
}

internal sealed class PasswordStore(string directory) : StateFiles(directory, credential: true)
{
    private string FilePath => StatePath("auth.json");
    internal PasswordHash? Load()
    {
        try
        {
            using var file = OpenVerifiedRead(FilePath);
            if (file.Length <= 4096 && JsonSerializer.Deserialize(file, ServerStoreJsonContext.Default.PasswordHash) is
                { Iterations: >= 100_000 and <= 2_000_000, Salt.Length: 32, Hash.Length: 32 } hash) return hash;
            throw new InvalidDataException(L.Get("State_InvalidAuthFile"));
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Save(PasswordHash hash)
    {
        Write(FilePath, file => JsonSerializer.Serialize(file, hash, ServerStoreJsonContext.Default.PasswordHash));
    }

    internal void Clear()
    {
        try { DeleteVerifiedFile(FilePath); }
        catch (DirectoryNotFoundException) { }
        catch (FileNotFoundException) { }
    }
}

internal class StateFiles(string directory, bool credential = false)
{
    private const uint GenericRead = 0x80000000u;
    private const uint ReadControl = 0x00020000u;
    private const uint DeleteAccess = 0x00010000u;
    private const uint FileFlagOpenReparsePoint = 0x00200000u;
    private const uint FileFlagBackupSemantics = 0x02000000u;
    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int FileDispositionInfoClass = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    internal void EnsureDirectory()
    {
        VerifyAncestors();
        CreateProtectedDirectory();
        VerifyDirectory();
    }

    internal void VerifyExistingDirectory() => VerifyDirectory();

    protected string StatePath(string name) => Path.Combine(directory, name);

    private sealed class NamedFileStream(SafeFileHandle handle, string verifiedPath) : FileStream(handle, FileAccess.Read)
    {
        public override string Name => verifiedPath;
    }

    protected FileStream OpenVerifiedRead(string path)
    {
        VerifyDirectory();
        SafeFileHandle handle = OpenNoFollow(path, GenericRead | ReadControl, FileShare.Read | FileShare.Delete, directory: false);
        try
        {
            VerifyOpenFileHandle(handle);
            var stream = new NamedFileStream(handle, path);
            handle = null!;
            return stream;
        }
        finally
        {
            handle?.Dispose();
        }
    }

    protected void DeleteVerifiedFile(string path)
    {
        VerifyDirectory();
        using var handle = OpenNoFollow(path, ReadControl | DeleteAccess, FileShare.ReadWrite | FileShare.Delete, directory: false);
        VerifyOpenFileHandle(handle);
        unsafe
        {
            byte dispose = 1;
            if (!SetFileInformationByHandle(handle, FileDispositionInfoClass, &dispose, 1))
                Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        }
    }

    protected void Write(string path, Action<Stream> serialize)
    {
        VerifyAncestors();
        CreateProtectedDirectory();
        VerifyDirectory();
        try
        {
            using var existing = OpenNoFollow(path, ReadControl, FileShare.ReadWrite | FileShare.Delete, directory: false);
            VerifyOpenFileHandle(existing);
        }
        catch (FileNotFoundException) { }
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var file = new FileInfo(temporary).Create(FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None,
                4096, FileOptions.None, (FileSecurity)ProtectedAcl(false)))
            {
                serialize(file);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private void VerifyOpenFileHandle(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        var attributes = (FileAttributes)info.FileAttributes;
        if ((attributes & FileAttributes.Directory) != 0)
            throw new UnauthorizedAccessException(L.Get("State_FileCannotBeDir"));
        VerifyTrusted(attributes, () => ReadHandleAcl(handle, isDirectory: false), credential);
    }

    private static void VerifyTrustedDirectory(string directory)
    {
        using var handle = OpenNoFollow(directory, ReadControl, FileShare.ReadWrite | FileShare.Delete, directory: true);
        if (!GetFileInformationByHandle(handle, out var info))
            Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        VerifyTrusted((FileAttributes)info.FileAttributes, () => ReadHandleAcl(handle, isDirectory: true));
    }

    private static string ToWin32Path(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.Length < 248 || full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private static SafeFileHandle OpenNoFollow(string path, uint access, FileShare share, bool directory)
    {
        uint flags = FileFlagOpenReparsePoint | (directory ? FileFlagBackupSemantics : 0u);
        var handle = CreateFileW(ToWin32Path(path), access, share, 0, FileMode.Open, flags, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (error == ErrorFileNotFound)
            throw directory ? new DirectoryNotFoundException() : new FileNotFoundException(null, path);
        if (error == ErrorPathNotFound)
            throw new DirectoryNotFoundException();
        if (error == ErrorAccessDenied)
            throw new UnauthorizedAccessException(L.Get("State_ReparseOrInsecureAcl"));
        Marshal.ThrowExceptionForHR(Marshal.GetHRForLastWin32Error());
        throw new IOException(L.Get("State_OpenFailed"));
    }

    private static FileSystemSecurity ReadHandleAcl(SafeFileHandle handle, bool isDirectory)
    {
        uint err = GetSecurityInfo(handle, 1, 5u, out _, out _, out _, out _, out nint sd);
        if (err != 0 || sd == 0)
            throw new UnauthorizedAccessException(L.Get("State_InsecureOwnerOrAcl"));
        try
        {
            uint len = GetSecurityDescriptorLength(sd);
            byte[] binary = new byte[len];
            Marshal.Copy(sd, binary, 0, (int)len);
            FileSystemSecurity security = isDirectory ? new DirectorySecurity() : new FileSecurity();
            security.SetSecurityDescriptorBinaryForm(binary);
            return security;
        }
        finally
        {
            LocalFree(sd);
        }
    }

    private void CreateProtectedDirectory() =>
        FileSystemAclExtensions.CreateDirectory((DirectorySecurity)ProtectedAcl(true), directory);

    internal static DirectorySecurity CreateProtectedDirectoryAcl() => (DirectorySecurity)ProtectedAcl(true);
    internal static FileSecurity CreateProtectedFileAcl() => (FileSecurity)ProtectedAcl(false);

    private static FileSystemSecurity ProtectedAcl(bool forDirectory)
    {
        FileSystemSecurity security = forDirectory ? new DirectorySecurity() : new FileSecurity();
        security.SetAccessRuleProtection(true, false);
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        var principals = new HashSet<SecurityIdentifier> { administrators, new(WellKnownSidType.LocalSystemSid, null) };
        bool isAdmin = identity.IsSystem || new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        if (isAdmin)
            security.SetOwner(administrators);
        else if (identity.User != null)
            principals.Add(identity.User);
        foreach (var sid in principals)
        {
            if (security is DirectorySecurity folder)
                folder.AddAccessRule(new(sid, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                    PropagationFlags.None, AccessControlType.Allow));
            else ((FileSecurity)security).AddAccessRule(new(sid, FileSystemRights.FullControl, AccessControlType.Allow));
        }
        return security;
    }

    private void VerifyDirectory()
    {
        VerifyAncestors();
        VerifyTrustedDirectory(directory);
    }

    private void VerifyAncestors()
    {
        for (var path = new DirectoryInfo(directory); path != null; path = path.Parent)
        {
            try { RejectReparsePoint(File.GetAttributes(path.FullName)); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    private static void RejectReparsePoint(FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException(L.Get("State_ReparsePointRejected"));
    }

    internal static void VerifyTrusted(FileAttributes attributes, Func<FileSystemSecurity> readAcl, bool credential = false)
    {
        RejectReparsePoint(attributes);
        var acl = readAcl();
        using var identity = WindowsIdentity.GetCurrent();
        bool Trusted(SecurityIdentifier sid) => sid == identity.User || sid.IsWellKnown(WellKnownSidType.LocalSystemSid)
            || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid);
        if (!Trusted((SecurityIdentifier)acl.GetOwner(typeof(SecurityIdentifier))!) ||
            acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(rule =>
                rule.AccessControlType == AccessControlType.Allow && !Trusted((SecurityIdentifier)rule.IdentityReference)
                && (rule.FileSystemRights & (FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
                    | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership | (credential ? FileSystemRights.ReadData : 0))) != 0))
            throw new UnauthorizedAccessException(L.Get("State_InsecureOwnerOrAcl"));
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        FileShare dwShareMode,
        nint lpSecurityAttributes,
        FileMode dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern unsafe bool SetFileInformationByHandle(SafeFileHandle hFile, int fileInformationClass, void* lpFileInformation, uint dwBufferSize);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("advapi32.dll", ExactSpelling = true)]
    private static extern uint GetSecurityInfo(
        SafeFileHandle handle,
        int objectType,
        uint securityInfo,
        out nint ppsidOwner,
        out nint ppsidGroup,
        out nint ppDacl,
        out nint ppSacl,
        out nint ppSecurityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("advapi32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern uint GetSecurityDescriptorLength(nint pSecurityDescriptor);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint hMem);
}

internal sealed class StateTempDirectory(string rootStateDirectory, string subDirectoryName, bool credential = false)
    : StateFiles(Path.Combine(rootStateDirectory, subDirectoryName), credential)
{
    private readonly StateFiles root = new(rootStateDirectory, credential: false);
    private readonly string subDirectoryPath = Path.Combine(rootStateDirectory, subDirectoryName);

    private static void RequireSingleFileName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName || fileName is "." or "..")
            throw new ArgumentException(L.Get("State_OpenFailed"));
    }

    internal string PrepareFilePath(string fileName)
    {
        RequireSingleFileName(fileName);
        root.EnsureDirectory();
        EnsureDirectory();
        return StatePath(fileName);
    }

    internal (string FullPath, FileStream Stream) CreateNewFile(string fileName)
    {
        string fullPath = PrepareFilePath(fileName);
        var stream = new FileInfo(fullPath).Create(
            FileMode.CreateNew,
            FileSystemRights.FullControl,
            FileShare.None,
            65536,
            FileOptions.Asynchronous,
            CreateProtectedFileAcl());
        return (fullPath, stream);
    }

    internal FileStream OpenRead(string fullPath)
    {
        root.VerifyExistingDirectory();
        return OpenVerifiedRead(fullPath);
    }

    internal async Task<string> ReadAllTextVerifiedAsync(string fullPath, CancellationToken token)
    {
        using var stream = OpenRead(fullPath);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(token);
    }

    internal async Task<string> WriteNewTextAsync(string fileName, string content, CancellationToken token)
    {
        var (fullPath, stream) = CreateNewFile(fileName);
        try
        {
            await using (stream)
            {
                byte[] bytes = System.Text.Encoding.UTF8.GetBytes(content);
                await stream.WriteAsync(bytes, token);
                await stream.FlushAsync(token);
            }
            return fullPath;
        }
        catch
        {
            TryDelete(fullPath);
            throw;
        }
    }

    internal void TryDelete(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return;
        try
        {
            root.VerifyExistingDirectory();
            DeleteVerifiedFile(fullPath);
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
    }

    internal void Prune(string? keepFullPath = null, Guid? vmId = null)
    {
        try
        {
            VerifyExistingDirectory();
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        root.VerifyExistingDirectory();
        foreach (string entry in Directory.EnumerateFileSystemEntries(subDirectoryPath, vmId is Guid id ? $"{id:N}_*" : "*"))
        {
            if (keepFullPath != null && string.Equals(entry, keepFullPath, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                DeleteVerifiedFile(entry);
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            catch (IOException) { }
        }
    }
}
