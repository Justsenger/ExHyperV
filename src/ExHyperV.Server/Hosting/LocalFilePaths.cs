using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ExHyperV.Models;
using ExHyperV.Server.Localization;
using ExHyperV.Services;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Server.Hosting;

internal static class LocalFilePaths
{
    internal static string Normalize(string path) => Normalize(path, LocalPathResolver.Default);

    internal static string Normalize(string path, LocalPathResolver resolver)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || path[2] is not ('\\' or '/') || path.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", path));
        string fullPath = Path.GetFullPath(path);
        if (!LocalPathResolver.IsLocal(resolver.GetDriveType(Path.GetPathRoot(fullPath)!)))
            throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", path));
        // A missing output can still be under a redirected directory. Never skip a dangling link.
        string existing = fullPath;
        while (true)
        {
            try { _ = File.GetAttributes(existing); break; }
            catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                existing = Path.GetDirectoryName(existing)
                    ?? throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", path));
            }
        }
        try
        {
            using var handle = resolver.OpenDirectory(existing);
            resolver.RequireLocal(handle, path);
        }
        catch (DirectoryNotFoundException)
        {
            throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", path));
        }
        return fullPath;
    }

    internal static object? NormalizeModel(object? decoded)
    {
        switch (decoded)
        {
            case VmCreationParameters creation:
                if (!string.IsNullOrWhiteSpace(creation.Path))
                    creation.Path = Normalize(creation.Path);
                ValidateCreationName(creation.Name);
                if (!string.IsNullOrWhiteSpace(creation.IsoPath))
                    creation.IsoPath = Normalize(creation.IsoPath);
                if (!string.IsNullOrWhiteSpace(creation.VhdPath))
                    creation.VhdPath = Normalize(creation.VhdPath);
                if (!string.IsNullOrWhiteSpace(creation.DifferencingDiskRoot))
                    creation.DifferencingDiskRoot = Normalize(creation.DifferencingDiskRoot);
                if (!string.IsNullOrWhiteSpace(creation.OpenHclIgvmPath))
                    creation.OpenHclIgvmPath = Normalize(creation.OpenHclIgvmPath);
                return creation;

            case VmStorageAddRequest addReq:
                return addReq with
                {
                    PathOrNumber = !addReq.IsPhysical && !string.IsNullOrWhiteSpace(addReq.PathOrNumber)
                        ? Normalize(addReq.PathOrNumber)
                        : addReq.PathOrNumber,
                    ParentPath = !string.IsNullOrWhiteSpace(addReq.ParentPath)
                        ? Normalize(addReq.ParentPath)
                        : addReq.ParentPath,
                    IsoSourcePath = !string.IsNullOrWhiteSpace(addReq.IsoSourcePath)
                        ? Normalize(addReq.IsoSourcePath)
                        : addReq.IsoSourcePath,
                    IsoOutputPath = !string.IsNullOrWhiteSpace(addReq.IsoOutputPath)
                        ? Normalize(addReq.IsoOutputPath)
                        : addReq.IsoOutputPath
                };

            case VmImportArchiveOptions archive when !string.IsNullOrWhiteSpace(archive.TemporaryDirectory):
                return new VmImportArchiveOptions
                {
                    Password = archive.Password,
                    MaxEntries = archive.MaxEntries,
                    MaxEntryBytes = archive.MaxEntryBytes,
                    MaxTotalBytes = archive.MaxTotalBytes,
                    TemporaryDirectory = Normalize(archive.TemporaryDirectory)
                };

            case VmImportOptions importOpts:
                string? cfgDir = !string.IsNullOrWhiteSpace(importOpts.ConfigurationDirectory)
                    ? Normalize(importOpts.ConfigurationDirectory)
                    : importOpts.ConfigurationDirectory;
                string? diskDir = !string.IsNullOrWhiteSpace(importOpts.DiskDirectory)
                    ? Normalize(importOpts.DiskDirectory)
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

            case GpuLinuxBundleSelection linuxBundle
                when linuxBundle.Source == GpuLinuxBundleSource.LocalFile || !string.IsNullOrWhiteSpace(linuxBundle.LocalBundlePath):
                return linuxBundle with { LocalBundlePath = Normalize(linuxBundle.LocalBundlePath ?? string.Empty) };

            default:
                return decoded;
        }
    }

    internal static object? NormalizeArgument(ParameterInfo parameter, object? decoded)
    {
        decoded = NormalizeModel(decoded);
        var owner = parameter.Member.DeclaringType;
        string method = parameter.Member.Name;
        string? paramName = parameter.Name;

        // Named pipe serial port endpoints legitimately use \\.\pipe\<name> and are validated by Core.
        if (owner == typeof(VmSerialPortService))
            return decoded;

        if (owner == typeof(VmStorageService) && method == nameof(VmStorageService.GetVirtualDiskSizesAsync)
            && decoded is IEnumerable<string> paths)
            return paths.Select(Normalize).ToArray();

        if (decoded is not string path)
            return decoded;

        if (IsRequiredLocalPath(owner, method, paramName))
            return Normalize(path);

        if (IsOptionalLocalPath(owner, method, paramName) && !string.IsNullOrWhiteSpace(path))
            return Normalize(path);

        return decoded;
    }

    private static bool IsRequiredLocalPath(Type? owner, string method, string? paramName) =>
        (owner == typeof(WindowsInstallationMedia) && method == nameof(WindowsInstallationMedia.ProbeAsync) && paramName == "isoPath")
        || (owner == typeof(WindowsUnattendedInstallService) && method == nameof(WindowsUnattendedInstallService.StartInstallAsync) && paramName == "isoPath")
        || (owner == typeof(ExHyperV.Vmcx.VmcxDocument) && method == nameof(ExHyperV.Vmcx.VmcxDocument.Read))
        || (owner == typeof(VmGpuService) && method == nameof(VmGpuService.InspectLinuxGpuPvBundleAsync))
        || (owner == typeof(HostDiskService) && method is nameof(HostDiskService.MountDiskImageAsync)
            or nameof(HostDiskService.MountVhdxAsync)
            or nameof(HostDiskService.DismountVhdxAsync)
            or nameof(HostDiskService.SetDefaultVirtualHardDiskPathAsync))
        || (owner == typeof(HyperVHostSettingsService) && method == nameof(HyperVHostSettingsService.SetDefaultVirtualMachinePathAsync))
        || (owner == typeof(VmStorageService) && method is nameof(VmStorageService.InspectDifferencingChainAsync)
            or nameof(VmStorageService.CompactDiskAsync)
            or nameof(VmStorageService.ReconnectParentDiskAsync)
            or nameof(VmStorageService.ExportDifferencingDiskAsync)
            or nameof(VmStorageService.MergeDifferencingDiskAsync))
        || (owner == typeof(IsoBuilderService) && method == nameof(IsoBuilderService.BuildUdfIso)
            && paramName is "sourceDirectory" or "targetIsoPath")
        || (owner == typeof(VmExportService) && method == nameof(VmExportService.ExportAsync) && paramName == "destinationRoot")
        || (owner == typeof(VmExportPackagingService) && method == nameof(VmExportPackagingService.CreatePackageAsync)
            && paramName is "sourceDirectory" or "destinationArchivePath")
        || (owner == typeof(VmImportService) && method == nameof(VmImportService.PreparePreviewsAsync) && paramName == "sourcePath")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.ExportLocalGuardianAsync) && paramName == "path")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.GrantHostAccessAsync) && paramName == "path");

    private static bool IsOptionalLocalPath(Type? owner, string method, string? paramName) =>
        (owner == typeof(VmStorageService) && method is nameof(VmStorageService.GetMediaPathError)
            or nameof(VmStorageService.ModifyDvdDrivePathAsync)
            or nameof(VmStorageService.ModifyHardDrivePathAsync))
        || (owner == typeof(ExHyperV.Vmcx.VmcxEditSession) && method == nameof(ExHyperV.Vmcx.VmcxEditSession.AddScsiDrive)
            && paramName == "mediaPath")
        || (owner == typeof(VmSecurityService) && method == nameof(VmSecurityService.GrantHostAccessAsync)
            && paramName == "metadataPath");

    private static void ValidateCreationName(string? name)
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
            throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", name));
        }
    }
}

internal class LocalPathResolver
{
    internal static LocalPathResolver Default { get; } = new();
    private const string ExtendedPrefix = @"\\?\";

    internal string RequireLocal(SafeFileHandle handle, string originalPath)
    {
        string? path = Resolve(handle);
        if (path != null && path.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
        {
            string relative = path[ExtendedPrefix.Length..];
            string? root = null;
            if (relative.Length >= 3 && char.IsAsciiLetter(relative[0]) && relative[1] == ':' && relative[2] == '\\')
                root = relative[..3];
            else if (relative.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase))
            {
                int separator = relative.IndexOf('\\');
                if (separator > 6 && Guid.TryParse(relative.AsSpan(6, separator - 6), out _))
                    root = path[..(ExtendedPrefix.Length + separator + 1)];
            }
            if (root != null && IsLocal(GetDriveType(root))) return path;
        }
        throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", originalPath));
    }

    internal static bool IsLocal(DriveType driveType) =>
        driveType is DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram;

    internal virtual DriveType GetDriveType(string root) => GetDriveTypeW(root);

    internal SafeFileHandle OpenDirectory(string path)
    {
        const uint backupSemantics = 0x02000000;
        var handle = CreateFileW(path, 0, FileShare.ReadWrite | FileShare.Delete, 0, FileMode.Open, backupSemantics, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error();
        handle.Dispose();
        if (error is 2 or 3 or 267) throw new DirectoryNotFoundException();
        if (error == 5) throw new UnauthorizedAccessException();
        Marshal.ThrowExceptionForHR(unchecked((int)(0x80070000u | (uint)error)));
        throw new IOException();
    }

    internal virtual string? Resolve(SafeFileHandle handle) => Resolve(handle, 0) ?? Resolve(handle, 1);

    private static string? Resolve(SafeFileHandle handle, uint volumeName)
    {
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, volumeName);
        if (length > 32768) return null;
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity((int)length + 1);
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, volumeName);
        }
        return length > 0 && length < buffer.Capacity ? buffer.ToString() : null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern DriveType GetDriveTypeW(string rootPathName);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        FileMode creation, uint flags, nint template);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);
}
