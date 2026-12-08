using System.Reflection;
using ExHyperV.Models;
using ExHyperV.Server.Localization;
using ExHyperV.Services;

namespace ExHyperV.Server.Hosting;

internal static class LocalFilePaths
{
    internal static string Normalize(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':'
            || path[2] is not ('\\' or '/') || path.IndexOf(':', 2) >= 0)
            throw new UnauthorizedAccessException(L.Format("Path_LocalDriveOnly", path));
        return Path.GetFullPath(path);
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
