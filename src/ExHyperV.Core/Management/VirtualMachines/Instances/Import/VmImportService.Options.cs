using System.Collections.ObjectModel;
using ExHyperV.Models;

namespace ExHyperV.Services;

public static partial class VmImportService
{
    internal sealed record ImportPlan(string Name, string ConfigurationRoot, string DiskRoot,
        bool GenerateNewGuid, IReadOnlyDictionary<Guid, Guid?> SwitchMappings);

    internal static VmImportOptions SnapshotOptions(VmImportPlacementMode placement, VmImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Enum.IsDefined(placement) || !Enum.IsDefined(options.GuidMode))
            throw new ArgumentException(SR.VmImport_InvalidPlacementOrGuidPolicy);
        if (placement == VmImportPlacementMode.ExistingDirectory &&
            (options.GuidMode != VmImportGuidMode.Preserve || options.ConfigurationDirectory != null || options.DiskDirectory != null))
            throw new ArgumentException(SR.VmImport_RegisterInPlaceInvalidOptions);
        if (options.Name != null && string.IsNullOrWhiteSpace(options.Name))
            throw new ArgumentException(SR.VmImport_NameCannotBeWhitespace);
        static string? DirectoryOption(string? path)
        {
            if (path == null) return null;
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
                throw new ArgumentException(SR.VmImport_DirectoryMustBeAbsolute);
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        ArgumentNullException.ThrowIfNull(options.SwitchMappings);
        var mappings = new Dictionary<Guid, Guid?>();
        foreach (var (source, target) in options.SwitchMappings)
        {
            if (source == Guid.Empty || target == Guid.Empty)
                throw new ArgumentException(SR.VmImport_SwitchMappingEmptyGuid);
            mappings.Add(source, target);
        }
        return new(options.GuidMode)
        {
            Name = options.Name,
            ConfigurationDirectory = DirectoryOption(options.ConfigurationDirectory),
            DiskDirectory = DirectoryOption(options.DiskDirectory),
            SwitchMappings = new ReadOnlyDictionary<Guid, Guid?>(mappings)
        };
    }

    internal static ImportPlan BuildImportPlan(VmImportSession session, VmImportOptions options,
        string defaultVmPath, string defaultDiskPath, IReadOnlySet<Guid> usedGuids,
        IReadOnlySet<Guid> availableSwitches)
    {
        options = SnapshotOptions(session.PlacementMode, options);
        ValidateImportGuid(session.Preview.OriginalGuid, options.GuidMode, usedGuids);
        foreach (var (source, target) in options.SwitchMappings)
        {
            if (!session.Preview.SourceSwitchIds.Contains(source))
                throw new ArgumentException(SR.VmImport_PreviewSwitchNotFound(source));
            if (target is Guid destination && !availableSwitches.Contains(destination))
                throw new InvalidOperationException(SR.VmImport_TargetSwitchNotFound(destination));
        }
        string name = options.Name ?? session.Preview.Name;
        string config = session.SourceRoot, disk = session.SourceRoot;
        if (session.PlacementMode == VmImportPlacementMode.HostDirectories)
        {
            string suffix = SanitizeFileName(name);
            config = options.ConfigurationDirectory ?? DefaultTarget(defaultVmPath, suffix);
            disk = options.DiskDirectory ?? (string.IsNullOrWhiteSpace(defaultDiskPath)
                ? config : DefaultTarget(defaultDiskPath, suffix));
            foreach (string target in new[] { config, disk }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // 失败清理不得触及来源文件；目录相同或互为祖先都不是复制目标。
                if (IsSameOrWithin(target, session.SourceRoot) || IsSameOrWithin(session.SourceRoot, target))
                    throw new ArgumentException(SR.VmImport_CopyTargetOverlapsSourceDirectory);
                if (session.SourceKind == VmImportSourceKind.Zip
                    && IsWithin(session.ArchiveContext?.PreviewSource?.Path ?? session.SourcePath, target))
                    throw new ArgumentException(SR.VmImport_TargetDirectoryContainsSourceZip);
            }
        }
        return new(name, config, disk, options.GuidMode == VmImportGuidMode.GenerateNew, options.SwitchMappings);
    }

    private static string DefaultTarget(string root, string suffix)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))
            throw new InvalidOperationException(SR.VmImport_HostDefaultDirectoryInvalid);
        return Path.GetFullPath(Path.Combine(root, suffix));
    }

    private static bool IsSameOrWithin(string path, string root) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)), StringComparison.OrdinalIgnoreCase) || IsWithin(path, root);

    internal static void ValidateImportGuid(Guid original, VmImportGuidMode mode, IReadOnlySet<Guid> used)
    {
        if (mode == VmImportGuidMode.GenerateNew) return;
        if (original == Guid.Empty) throw new InvalidDataException(SR.VmImport_SourceGuidMissingForRetain);
        if (used.Contains(original))
            throw new InvalidOperationException(SR.VmImport_RetainedGuidAlreadyExists(original));
    }

    private static async Task ConfigureImportOptionsAsync(VmImportSession session, VmImportOptions options,
        CancellationToken cancellationToken)
    {
        options = SnapshotOptions(session.PlacementMode, options);
        cancellationToken.ThrowIfCancellationRequested();
        if (session.SourceKind == VmImportSourceKind.Zip)
        {
            if (options.ConfigurationDirectory is string config) VmPurgeFileSafety.EnsureNoReparseAncestors(config);
            if (options.DiskDirectory is string disk) VmPurgeFileSafety.EnsureNoReparseAncestors(disk);
        }
        string vmPath = string.Empty, diskPath = string.Empty;
        if (session.PlacementMode == VmImportPlacementMode.HostDirectories &&
            (options.ConfigurationDirectory == null || options.DiskDirectory == null))
        {
            var defaults = await VmCreateService.GetHostDefaultPathsAsync();
            if (!defaults.HasData) throw new InvalidOperationException(defaults.Error);
            (vmPath, diskPath) = (defaults.Data.DefaultVmPath, defaults.Data.DefaultVhdPath);
        }
        IReadOnlySet<Guid> used = options.GuidMode == VmImportGuidMode.Preserve
            ? await GetUsedVmGuidsAsync() : new HashSet<Guid>();
        var switches = await GetAvailableSwitchesAsync(cancellationToken);
        var plan = BuildImportPlan(session, options, vmPath, diskPath, used, switches.Keys.ToHashSet());
        if (session.PlacementMode == VmImportPlacementMode.HostDirectories)
            foreach (string path in new[] { plan.ConfigurationRoot, plan.DiskRoot }.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                VmPurgeFileSafety.EnsureNoReparseAncestors(path);
                EnsureTargetAbsent(path);
            }
        cancellationToken.ThrowIfCancellationRequested();
        session.TargetName = plan.Name;
        session.TargetConfigurationRoot = plan.ConfigurationRoot;
        session.TargetDiskRoot = plan.DiskRoot;
        session.GenerateNewGuid = plan.GenerateNewGuid;
        session.SwitchMappings = plan.SwitchMappings;
    }

    // null = 保持配置；空串 = 断开；其他值 = 经 GUID 解析的当前宿主交换机路径。
    internal static string? ResolveImportNetworkTarget(Guid source, IReadOnlyDictionary<Guid, Guid?> mappings,
        IReadOnlyDictionary<Guid, string> available)
    {
        if (mappings.TryGetValue(source, out Guid? target))
        {
            if (target == null) return string.Empty;
            if (!available.TryGetValue(target.Value, out string? path))
                throw new InvalidOperationException(SR.VmImport_TargetSwitchNoLongerExists(target));
            return path;
        }
        return source == Guid.Empty || available.ContainsKey(source) ? null : string.Empty;
    }

    internal static (string Configuration, string Disk) GetImportStagingRoots(string config, string disk, string token)
    {
        if (IsSameOrWithin(disk, config))
        {
            string staging = config + ".importing-" + token;
            return (staging, Path.GetFullPath(Path.Combine(staging, Path.GetRelativePath(config, disk))));
        }
        if (IsWithin(config, disk))
        {
            string staging = disk + ".importing-" + token;
            return (Path.GetFullPath(Path.Combine(staging, Path.GetRelativePath(disk, config))), staging);
        }
        return (config + ".importing-" + token, disk + ".importing-" + token);
    }
}
