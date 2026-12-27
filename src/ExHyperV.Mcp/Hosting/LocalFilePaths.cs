using System.ComponentModel;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Mcp.Hosting;

internal static partial class LocalFilePaths
{
    internal static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || path[2] is not ('\\' or '/') || path.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException(L.Format("Local_DriveRequired", path));
        return Path.GetFullPath(path);
    }

    internal static string ValidateIsoSource(string path, IReadOnlyList<string>? roots) =>
        ValidateSource(path, roots, "Iso_PathNotAllowed");

    internal static string ValidateVhdSource(string path, IReadOnlyList<string>? roots) =>
        ValidateSource(path, roots, "Vhd_PathNotAllowed");

    private static string ValidateSource(string path, IReadOnlyList<string>? roots, string deniedKey)
    {
        string full = NormalizeSource(path, roots, deniedKey);
        // Inspect ancestors before the leaf so checking attributes never follows a rejected junction.
        CheckComponents(full, deniedKey);
        return full;
    }

    private static string NormalizeSource(string path, IReadOnlyList<string>? roots, string deniedKey)
    {
        string full = Normalize(path);
        CheckRawTrailingDotOrSpace(path, deniedKey);
        if (roots is { Count: > 0 } && !roots.Any(root => IsWithinRoot(full, Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase)))
            throw new UnauthorizedAccessException(L.Format(deniedKey, path));
        return full;
    }

    private static bool IsWithinRoot(string full, string root, StringComparison comparison)
    {
        root = Path.TrimEndingDirectorySeparator(root);
        return Path.TrimEndingDirectorySeparator(full).Equals(root, comparison)
            || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + '\\', comparison);
    }

    internal static IsoSource OpenIsoSource(string path, IReadOnlyList<string>? roots, bool destinationDirectory = false) =>
        OpenSource(path, roots, "Iso_PathNotAllowed", destinationDirectory);

    internal static IsoSource OpenVhdDirectory(string path, IReadOnlyList<string>? roots) =>
        OpenSource(path, roots, "Vhd_PathNotAllowed", destinationDirectory: false);

    private static IsoSource OpenSource(string path, IReadOnlyList<string>? roots, string deniedKey, bool destinationDirectory)
    {
        string full = Path.TrimEndingDirectorySeparator(NormalizeSource(path, roots, deniedKey));
        var source = OpenIsoPath(full, deniedKey, destinationDirectory);
        try
        {
            if (destinationDirectory && !source.IsDirectory) throw new DirectoryNotFoundException();
            if (roots is null || roots.Count == 0) return source;
            foreach (string root in roots.Select(Path.GetFullPath).Where(root => IsWithinRoot(full, root, StringComparison.OrdinalIgnoreCase)))
            {
                using var allowed = OpenIsoPath(Path.TrimEndingDirectorySeparator(Normalize(root)), deniedKey);
                if (IsWithinRoot(source.Path, allowed.Path, StringComparison.Ordinal)) return source;
            }
            throw new UnauthorizedAccessException(L.Format(deniedKey, path));
        }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static IsoSource OpenIsoPath(string full, string deniedKey, bool destinationDirectory = false)
    {
        var components = new Stack<string>();
        for (string? component = full; component is not null; component = Path.GetDirectoryName(component))
            components.Push(component);

        IsoSource? parent = null;
        try
        {
            foreach (string component in components)
                parent = IsoSource.Open(component, parent, ownParent: true, skipReparsePoint: false,
                    allowWrites: destinationDirectory && component == full, deniedKey: deniedKey)!;
            return parent!;
        }
        catch
        {
            parent?.Dispose();
            throw;
        }
    }

    internal sealed partial class IsoSource : IDisposable
    {
        private const uint GenericRead = 0x80000000;
        private const uint OpenReparsePoint = 0x00200000;
        private const uint BackupSemantics = 0x02000000;
        private const int FileAttributeTagInfo = 9;
        private readonly SafeFileHandle handle;
        private readonly IsoSource? ownedParent;

        private IsoSource(SafeFileHandle handle, string path, bool isDirectory, IsoSource? ownedParent)
        {
            this.handle = handle;
            this.ownedParent = ownedParent;
            Path = path;
            IsDirectory = isDirectory;
        }

        internal string Path { get; }
        internal bool IsDirectory { get; }

        internal static IsoSource? Open(string path, IsoSource? parent, bool ownParent, bool skipReparsePoint,
            bool allowWrites = false, string deniedKey = "Iso_PathNotAllowed")
        {
            // Keep directory handles open without delete sharing to block renames during traversal.
            SafeFileHandle? handle = CreateFileW(@"\\?\" + path, GenericRead, allowWrites ? FileShare.ReadWrite : FileShare.Read,
                0, FileMode.Open, OpenReparsePoint | BackupSemantics, 0);
            try
            {
                if (handle.IsInvalid)
                {
                    int error = Marshal.GetLastWin32Error();
                    if (error is 2 or 3) throw new FileNotFoundException(L.Format("Iso_SourceNotFound", path), path);
                    throw new IOException(L.Format("Iso_SourceOpenFailed", path), new Win32Exception(error));
                }

                if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var info, 8))
                    throw new IOException(L.Format("Iso_SourceOpenFailed", path), new Win32Exception(Marshal.GetLastWin32Error()));
                if (((FileAttributes)info.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (skipReparsePoint) return null;
                    throw new UnauthorizedAccessException(L.Format(deniedKey, path));
                }

                var buffer = new char[512];
                uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
                if (length >= buffer.Length)
                {
                    buffer = new char[checked((int)length)];
                    length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Length, 0);
                }
                if (length == 0 || length >= buffer.Length)
                    throw new IOException(L.Format("Iso_SourceOpenFailed", path), new Win32Exception(Marshal.GetLastWin32Error()));

                string final = new(buffer, 0, (int)length);
                if (!final.Equals(@"\\?\" + path, StringComparison.OrdinalIgnoreCase)
                    || parent is not null && !string.Equals(System.IO.Path.GetDirectoryName(final[4..]), parent.Path, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException(L.Format(deniedKey, path));

                var source = new IsoSource(handle, final[4..], ((FileAttributes)info.Attributes & FileAttributes.Directory) != 0, ownParent ? parent : null);
                handle = null; // Ownership transferred to source.
                return source;
            }
            finally
            {
                handle?.Dispose();
            }
        }

        internal IsoSource? OpenChild(string name)
        {
            string path = System.IO.Path.Combine(Path, name);
            CheckRawTrailingDotOrSpace(path);
            return Open(path, this, ownParent: false, skipReparsePoint: true);
        }

        internal FileStream OpenRead() => new(handle, FileAccess.Read, 81920, isAsync: false);

        public void Dispose()
        {
            handle.Dispose();
            ownedParent?.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct AttributeTagInfo
        {
            public uint Attributes;
            public uint ReparseTag;
        }

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
            FileMode creationDisposition, uint flags, nint template);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out AttributeTagInfo info, uint size);

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
        private static partial uint GetFinalPathNameByHandleW(SafeFileHandle handle, [Out] char[] path, uint length, uint flags);
    }

    private static void CheckRawTrailingDotOrSpace(string rawPath, string deniedKey = "Iso_PathNotAllowed")
    {
        // Path.GetFullPath silently trims trailing dots/spaces on the final segment on Windows,
        // so inspect the caller-supplied segments before normalization hides them.
        foreach (string segment in rawPath[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or "..") continue;
            if (segment.EndsWith('.') || segment.EndsWith(' '))
                throw new UnauthorizedAccessException(L.Format(deniedKey, rawPath));
        }
    }

    internal static void EnsurePrivateDirectory(string directory)
    {
        string full = Path.GetFullPath(directory);
        for (var current = new DirectoryInfo(full); current is not null; current = current.Parent)
        {
            try
            {
                if ((File.GetAttributes(current.FullName) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException(L.Get("Local_StatePathReparse"));
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }

        if (!Directory.Exists(full))
            FileSystemAclExtensions.CreateDirectory(CreatePrivateDirectorySecurity(), full);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new UnauthorizedAccessException(L.Get("Local_StatePathReparse"));

        var acl = new DirectoryInfo(full).GetAccessControl(AccessControlSections.Owner | AccessControlSections.Access);
        using var identity = WindowsIdentity.GetCurrent();
        bool Trusted(SecurityIdentifier? sid) => sid is not null && (sid == identity.User
            || sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid));
        const FileSystemRights writeRights = FileSystemRights.Write | FileSystemRights.Delete | FileSystemRights.DeleteSubdirectoriesAndFiles
            | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        if (!Trusted((SecurityIdentifier?)acl.GetOwner(typeof(SecurityIdentifier)))
            || new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(), 0).DiscretionaryAcl is null
            || acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).OfType<FileSystemAccessRule>().Any(rule =>
                rule.AccessControlType == AccessControlType.Allow && !Trusted((SecurityIdentifier)rule.IdentityReference)
                && (rule.FileSystemRights & writeRights) != 0))
            throw new UnauthorizedAccessException(L.Get("Local_StateInsecureOwnerOrAcl"));
    }

    internal static DirectorySecurity CreatePrivateDirectorySecurity()
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        var administrators = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        bool isAdministrator = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        var principals = new HashSet<SecurityIdentifier>
        {
            administrators,
            new(WellKnownSidType.LocalSystemSid, null)
        };
        if (isAdministrator)
            security.SetOwner(administrators);
        else if (identity.User is not null)
            principals.Add(identity.User);
        foreach (var sid in principals)
        {
            security.AddAccessRule(new FileSystemAccessRule(
                sid,
                FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));
        }
        return security;
    }

    internal static object? NormalizeModel(object? decoded, IReadOnlyList<string>? allowedIsoRoots = null)
    {
        bool hasSandbox = allowedIsoRoots is { Count: > 0 };
        switch (decoded)
        {
            case VmCreationParameters creation:
                if (hasSandbox)
                    creation.Path = ValidateIsoSource(creation.Path, allowedIsoRoots);
                else if (!string.IsNullOrWhiteSpace(creation.Path))
                    creation.Path = Normalize(creation.Path);
                ValidateCreationName(creation.Name, hasSandbox);
                if (!string.IsNullOrEmpty(creation.IsoPath))
                    creation.IsoPath = hasSandbox
                        ? ValidateIsoSource(creation.IsoPath, allowedIsoRoots)
                        : Normalize(creation.IsoPath);
                if (hasSandbox && (creation.DiskMode == 1 || !string.IsNullOrWhiteSpace(creation.VhdPath)))
                    creation.VhdPath = ValidateIsoSource(creation.VhdPath, allowedIsoRoots);
                else if (!string.IsNullOrWhiteSpace(creation.VhdPath))
                    creation.VhdPath = Normalize(creation.VhdPath);
                if (hasSandbox && (creation.CreateDifferencingDisk || !string.IsNullOrWhiteSpace(creation.DifferencingDiskRoot)))
                    creation.DifferencingDiskRoot = ValidateIsoSource(creation.DifferencingDiskRoot, allowedIsoRoots);
                else if (!string.IsNullOrWhiteSpace(creation.DifferencingDiskRoot))
                    creation.DifferencingDiskRoot = Normalize(creation.DifferencingDiskRoot);
                if (!string.IsNullOrWhiteSpace(creation.OpenHclIgvmPath))
                    creation.OpenHclIgvmPath = hasSandbox
                        ? ValidateIsoSource(creation.OpenHclIgvmPath, allowedIsoRoots)
                        : Normalize(creation.OpenHclIgvmPath);
                if (hasSandbox && !string.IsNullOrWhiteSpace(creation.Name))
                {
                    ValidateIsoSource(Path.Combine(creation.Path, creation.Name), allowedIsoRoots);
                    if (creation.DiskMode == 0 || (creation.DiskMode == 1 && creation.CreateDifferencingDisk))
                    {
                        ValidateIsoSource(creation.GetNewDiskDirectory(creation.Name), allowedIsoRoots);
                        ValidateIsoSource(creation.GetDiskPath(creation.Name)!, allowedIsoRoots);
                    }
                }
                return creation;

            case VmStorageAddRequest addReq:
                return addReq with
                {
                    PathOrNumber = !addReq.IsPhysical && !string.IsNullOrWhiteSpace(addReq.PathOrNumber)
                        ? (hasSandbox ? ValidateIsoSource(addReq.PathOrNumber, allowedIsoRoots) : Normalize(addReq.PathOrNumber))
                        : addReq.PathOrNumber,
                    ParentPath = !string.IsNullOrWhiteSpace(addReq.ParentPath)
                        ? (hasSandbox ? ValidateIsoSource(addReq.ParentPath, allowedIsoRoots) : Normalize(addReq.ParentPath))
                        : addReq.ParentPath,
                    IsoSourcePath = !string.IsNullOrWhiteSpace(addReq.IsoSourcePath)
                        ? (hasSandbox ? ValidateIsoSource(addReq.IsoSourcePath, allowedIsoRoots) : Normalize(addReq.IsoSourcePath))
                        : addReq.IsoSourcePath,
                    IsoOutputPath = !string.IsNullOrWhiteSpace(addReq.IsoOutputPath)
                        ? (hasSandbox ? ValidateIsoSource(addReq.IsoOutputPath, allowedIsoRoots) : Normalize(addReq.IsoOutputPath))
                        : addReq.IsoOutputPath
                };

            case VmImportArchiveOptions archive when !string.IsNullOrWhiteSpace(archive.TemporaryDirectory):
                return new VmImportArchiveOptions
                {
                    Password = archive.Password,
                    MaxEntries = archive.MaxEntries,
                    MaxEntryBytes = archive.MaxEntryBytes,
                    MaxTotalBytes = archive.MaxTotalBytes,
                    TemporaryDirectory = hasSandbox ? ValidateIsoSource(archive.TemporaryDirectory, allowedIsoRoots) : Normalize(archive.TemporaryDirectory)
                };

            case VmImportOptions importOpts:
                string? cfgDir = !string.IsNullOrWhiteSpace(importOpts.ConfigurationDirectory)
                    ? (hasSandbox ? ValidateIsoSource(importOpts.ConfigurationDirectory, allowedIsoRoots) : Normalize(importOpts.ConfigurationDirectory))
                    : importOpts.ConfigurationDirectory;
                string? diskDir = !string.IsNullOrWhiteSpace(importOpts.DiskDirectory)
                    ? (hasSandbox ? ValidateIsoSource(importOpts.DiskDirectory, allowedIsoRoots) : Normalize(importOpts.DiskDirectory))
                    : importOpts.DiskDirectory;
                return cfgDir == importOpts.ConfigurationDirectory && diskDir == importOpts.DiskDirectory
                    ? importOpts
                    : new VmImportOptions(importOpts.GuidMode)
                    {
                        Name = importOpts.Name,
                        ConfigurationDirectory = cfgDir,
                        DiskDirectory = diskDir,
                        SwitchMappings = importOpts.SwitchMappings
                    };

            default:
                return decoded;
        }
    }

    internal static object? NormalizeArgument(ParameterInfo parameter, object? decoded, IReadOnlyList<string>? allowedIsoRoots = null)
    {
        decoded = NormalizeModel(decoded, allowedIsoRoots);
        var owner = parameter.Member.DeclaringType;
        string method = parameter.Member.Name;
        string? paramName = parameter.Name;

        // Named pipe serial port endpoints legitimately use \\.\pipe\<name> and are validated by Core.
        if (owner == typeof(VmSerialPortService))
            return decoded;

        if (owner == typeof(VmStorageService) && method == nameof(VmStorageService.GetVirtualDiskSizesAsync)
            && decoded is IEnumerable<string> paths)
            return paths.Select(p => allowedIsoRoots is { Count: > 0 } ? ValidateIsoSource(p, allowedIsoRoots) : Normalize(p)).ToArray();

        if (decoded is not string path)
            return decoded;

        if (IsRequiredLocalPath(owner, method, paramName))
            return allowedIsoRoots is { Count: > 0 } ? ValidateIsoSource(path, allowedIsoRoots) : Normalize(path);

        if (IsOptionalLocalPath(owner, method, paramName) && !string.IsNullOrWhiteSpace(path))
            return allowedIsoRoots is { Count: > 0 } ? ValidateIsoSource(path, allowedIsoRoots) : Normalize(path);

        return decoded;
    }

    internal static bool IsBlockedByIsoSandbox(MemberInfo member)
    {
        Type? owner = member as Type ?? member.DeclaringType;
        if (owner == typeof(IsoBuilderService)
            || owner == typeof(ExHyperV.Vmcx.VmcxDocument)
            || owner == typeof(ExHyperV.Vmcx.VmcxEditSession)
            || owner == typeof(VmImportService)
            || owner == typeof(VmExportService)
            || owner == typeof(VmExportPackagingService)
            || owner == typeof(WindowsUnattendedInstallService))
            return true;
        return member is MethodBase callable && callable.GetParameters().Any(IsUnrestrictedHostPathParameter);
    }

    internal static bool IsUnrestrictedHostPathParameter(ParameterInfo parameter)
    {
        var owner = parameter.Member.DeclaringType;
        string method = parameter.Member.Name;
        string? paramName = parameter.Name;
        if (owner == typeof(VmStorageService) && method == nameof(VmStorageService.GetVirtualDiskSizesAsync) && paramName == "paths")
            return true;
        if (owner == typeof(VmStorageService) && method is nameof(VmStorageService.AddDriveAsync) or nameof(VmStorageService.PrepareAddRequest)
            && parameter.ParameterType == typeof(VmStorageAddRequest))
            return true;
        if (parameter.ParameterType != typeof(string))
            return false;
        return IsRequiredLocalPath(owner, method, paramName) || IsOptionalLocalPath(owner, method, paramName);
    }

    private static bool IsRequiredLocalPath(Type? owner, string method, string? paramName) =>
        (owner == typeof(WindowsInstallationMedia) && method == nameof(WindowsInstallationMedia.ProbeAsync) && paramName == "isoPath")
        || (owner == typeof(WindowsUnattendedInstallService) && paramName == "isoPath")
        || (owner == typeof(ExHyperV.Vmcx.VmcxDocument) && method == nameof(ExHyperV.Vmcx.VmcxDocument.Read))
        || (owner == typeof(HostDiskService) && method is nameof(HostDiskService.MountDiskImageAsync)
            or nameof(HostDiskService.MountVhdxAsync)
            or nameof(HostDiskService.DismountVhdxAsync)
            or nameof(HostDiskService.SetDefaultVirtualHardDiskPathAsync))
        || (owner == typeof(HyperVHostSettingsService) && method == nameof(HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync))
        || (owner == typeof(VmStorageService) && (method == nameof(VmStorageService.InspectDifferencingChainAsync) && paramName == "diskPath"
            || method == nameof(VmStorageService.CompactDiskAsync) && paramName == "vhdPath"
            || method is nameof(VmStorageService.CreateDifferencingDiskAsync)
                or nameof(VmStorageService.ReconnectParentDiskAsync)
                or nameof(VmStorageService.ExportDifferencingDiskAsync)
                or nameof(VmStorageService.MergeDifferencingDiskAsync)))
        || (owner == typeof(IsoBuilderService) && method == nameof(IsoBuilderService.BuildUdfIso)
            && paramName is "sourceDirectory" or "targetIsoPath")
        || (owner == typeof(VmExportService) && method == nameof(VmExportService.ExportAsync) && paramName == "destinationRoot")
        || (owner == typeof(VmExportPackagingService) && method == nameof(VmExportPackagingService.CreatePackageAsync)
            && paramName is "sourceDirectory" or "destinationArchivePath")
        || (owner == typeof(VmImportService) && method == nameof(VmImportService.PreparePreviewsAsync) && paramName == "sourcePath")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.ExportLocalGuardianAsync) && paramName == "path")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.GrantHostAccessAsync) && paramName == "path");

    private static bool IsOptionalLocalPath(Type? owner, string method, string? paramName) =>
        (owner == typeof(VmStorageService) && (method is nameof(VmStorageService.GetMediaPathError)
            or nameof(VmStorageService.ModifyDvdDrivePathAsync)
            or nameof(VmStorageService.ModifyHardDrivePathAsync)
            || method == nameof(VmStorageService.InspectDifferencingChainAsync) && paramName == "overrideParentPath"))
        || (owner == typeof(ExHyperV.Vmcx.VmcxEditSession) && method == nameof(ExHyperV.Vmcx.VmcxEditSession.AddScsiDrive)
            && paramName == "mediaPath")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.GrantHostAccessAsync)
            && paramName == "metadataPath");

    private static void CheckComponents(string path, string deniedKey)
    {
        int rootLength = Path.GetPathRoot(path)!.Length;

        int start = rootLength;
        while (start < path.Length)
        {
            int end = path.IndexOf(Path.DirectorySeparatorChar, start);
            string component = end < 0 ? path : path[..end];
            if (component.EndsWith('.') || component.EndsWith(' '))
                throw new UnauthorizedAccessException(L.Format(deniedKey, component));
            if (end < 0) break;
            start = end + 1;
        }

        start = rootLength;
        while (start < path.Length)
        {
            int end = path.IndexOf(Path.DirectorySeparatorChar, start);
            string component = end < 0 ? path : path[..end];
            try
            {
                if ((File.GetAttributes(component) & FileAttributes.ReparsePoint) != 0)
                    throw new UnauthorizedAccessException(L.Format(deniedKey, component));
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            if (end < 0) break;
            start = end + 1;
        }
    }

    private static void ValidateCreationName(string? name, bool hasSandbox)
    {
        if (string.IsNullOrWhiteSpace(name))
            return;
        string trimmed = name.Trim();
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.IndexOfAny(['\\', '/', ':']) >= 0
            || trimmed is "." or ".."
            || name.EndsWith('.')
            || name.EndsWith(' ')
            || trimmed.EndsWith('.'))
        {
            throw new UnauthorizedAccessException(
                hasSandbox ? L.Format("Iso_PathNotAllowed", name) : L.Format("Local_DriveRequired", name));
        }
    }
}
