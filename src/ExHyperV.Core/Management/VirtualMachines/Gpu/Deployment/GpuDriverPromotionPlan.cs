using System.Diagnostics;
using System.IO;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal enum GpuFilePromotionMode
{
    PreserveExisting,
    WhenNewer,
    Overwrite
}

internal sealed record GpuFilePromotionRule(
    string SourceName,
    string TargetName,
    string TargetSubDir,
    GpuFilePromotionMode Mode = GpuFilePromotionMode.PreserveExisting,
    IReadOnlyList<string>? PreferredPackageNames = null,
    bool RequirePreferredPackage = false,
    bool AllowAbsentInPackage = false,
    bool UsePhysicalCopy = false)
{
    internal bool FromInfCopyFiles { get; init; }
}

internal sealed record GpuRegistryValueSpec(
    string Name,
    string Kind,
    string? StringValue = null,
    string[]? MultiStringValue = null,
    int? DwordValue = null,
    byte[]? BinaryValue = null,
    long? QwordValue = null)
{
    internal RegistryValueKind ToRegistryValueKind() => Kind switch
    {
        nameof(RegistryValueKind.ExpandString) => RegistryValueKind.ExpandString,
        nameof(RegistryValueKind.MultiString) => RegistryValueKind.MultiString,
        nameof(RegistryValueKind.DWord) => RegistryValueKind.DWord,
        nameof(RegistryValueKind.QWord) => RegistryValueKind.QWord,
        nameof(RegistryValueKind.Binary) => RegistryValueKind.Binary,
        _ => RegistryValueKind.String
    };

    internal object ToRegistryObject() => Kind switch
    {
        nameof(RegistryValueKind.ExpandString) => StringValue ?? string.Empty,
        nameof(RegistryValueKind.MultiString) => MultiStringValue ?? Array.Empty<string>(),
        nameof(RegistryValueKind.DWord) => DwordValue ?? 0,
        nameof(RegistryValueKind.QWord) => QwordValue ?? 0L,
        nameof(RegistryValueKind.Binary) => BinaryValue ?? Array.Empty<byte>(),
        _ => StringValue ?? string.Empty
    };
}

internal sealed record GpuNvidiaServiceSubkeySpec(string RelativePath, IReadOnlyList<GpuRegistryValueSpec> Values);
internal sealed record GpuNvidiaServiceSpec(
    IReadOnlyList<GpuRegistryValueSpec> Values,
    IReadOnlyList<GpuNvidiaServiceSubkeySpec>? Subkeys = null);

internal sealed record GpuIntelRuntimeSpec(
    string DisplayClassSubKeyName,
    IReadOnlyList<GpuRegistryValueSpec> RuntimeValues,
    string? LevelZeroDriverPath,
    string? PartitionChannelGuid = null);

internal static class GpuDriverPromotionBuilder
{
    internal const string DisplayClassGuid = GpuDriverPackageResolver.DisplayClassGuid;

    internal static IReadOnlyList<GpuFilePromotionRule> CollectRegistryPromotions(
        GpuDriverPackagePlan packagePlan,
        bool includeWow64)
    {
        var rules = new List<GpuFilePromotionRule>();
        string classGuidPath = $@"SYSTEM\CurrentControlSet\Control\Class\{packagePlan.ResolvedDeviceClassGuid}";
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? classKey = baseKey.OpenSubKey(classGuidPath);
        if (classKey == null || string.IsNullOrEmpty(packagePlan.DisplayClassSubKeyName))
            return rules;

        using RegistryKey? selectedKey = classKey.OpenSubKey(packagePlan.DisplayClassSubKeyName);
        if (selectedKey == null)
            throw new InvalidOperationException("The selected display-class registry key could not be opened.");

        IReadOnlyList<string> preferred = packagePlan.PrimaryPackageNames.ToArray();
        CollectKey(selectedKey, "CopyToVmWhenNewer", "System32", GpuFilePromotionMode.WhenNewer, preferred, rules);
        CollectKey(selectedKey, "CopyToVmOverwrite", "System32", GpuFilePromotionMode.Overwrite, preferred, rules);
        if (includeWow64)
        {
            CollectKey(selectedKey, "CopyToVmWhenNewerWow64", "SysWOW64", GpuFilePromotionMode.WhenNewer, preferred, rules);
            CollectKey(selectedKey, "CopyToVmOverwriteWow64", "SysWOW64", GpuFilePromotionMode.Overwrite, preferred, rules);
        }

        var paths = new List<string>();
        foreach (string name in selectedKey.GetValueNames())
        {
            object? value;
            try { value = selectedKey.GetValue(name); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (value is string path) paths.Add(path);
            else if (value is string[] values) paths.AddRange(values);
        }
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return rules.Where(rule => !IsObsoleteRegistryCopy(packagePlan, rule, windows))
            .Select(rule => BindDeviceReferencedSource(packagePlan, rule, paths)).ToArray();
    }

    internal static bool IsObsoleteRegistryCopy(GpuDriverPackagePlan plan, GpuFilePromotionRule rule, string windows)
    {
        string? primaryInf = Path.GetFileName(plan.PrimaryInfRelativePath);
        if (string.IsNullOrEmpty(primaryInf) || !plan.HostPnpExtensionsProbed ||
            rule.SourceName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !string.Equals(rule.SourceName, rule.TargetName, StringComparison.OrdinalIgnoreCase)) return false;
        string target = Path.Combine(windows, rule.TargetSubDir, rule.TargetName);
        if (!File.Exists(target)) return false;
        try
        {
            if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint)) return false;
            string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(plan.HostFileRepository)) + "\\";
            var owners = GpuInstalledFileLinks.Names(target).Where(path => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(path => path[prefix.Length..].Split('\\')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            if (owners.Length != 1 || plan.AllKnownPackageNames.Contains(owners[0], StringComparer.OrdinalIgnoreCase)) return false;
            string otherInf = Path.Combine(prefix, owners[0], primaryInf);
            if (!File.Exists(otherInf) || !DeclaresRegistryCopy(otherInf, rule)) return false;

            var closure = GpuDriverClosureResolver.Resolve(plan.HostFileRepository, [plan]);
            if (!closure.IsMinimal || closure.SelectedPackageDirectories.Contains(owners[0], StringComparer.OrdinalIgnoreCase)) return false;
            var search = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
            foreach (string package in closure.SelectedPackageDirectories)
            {
                string folder = Path.Combine(prefix, package);
                if (Directory.EnumerateFiles(folder, rule.SourceName, search).Any() ||
                    Directory.EnumerateFiles(folder, "*.inf", search).Any(file => DeclaresRegistryCopy(file, rule))) return false;
            }
            CoreDiagnostics.Report("RegistryCopyBelongsToOtherDriverVersion", details: $"{rule.TargetName}: {owners[0]}");
            return true;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("RegistryCopyOwnerCheckFailed", error: ex);
            return false;
        }
    }

    private static bool DeclaresRegistryCopy(string path, GpuFilePromotionRule rule)
    {
        using var inf = new DriverInfFile(new FileInfo(path));
        string subkey = rule.Mode == GpuFilePromotionMode.Overwrite ? "CopyToVmOverwrite" : "CopyToVmWhenNewer";
        if (rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase)) subkey += "Wow64";
        foreach (string section in inf.ReadSectionNames())
            foreach (string[] row in inf.ReadListSection(section))
                if (row.Length >= 5 && row[0].Equals("HKR", StringComparison.OrdinalIgnoreCase) &&
                    row[1].Equals(subkey, StringComparison.OrdinalIgnoreCase) &&
                    row[4].Equals(rule.SourceName, StringComparison.OrdinalIgnoreCase) &&
                    (row.Length == 5 || row[5].Equals(rule.TargetName, StringComparison.OrdinalIgnoreCase))) return true;
        return false;
    }

    internal static GpuFilePromotionRule BindDeviceReferencedSource(GpuDriverPackagePlan plan, GpuFilePromotionRule rule, IReadOnlyList<string> paths)
    {
        string source = rule.SourceName.Replace('/', '\\');
        if (!source.Contains('\\') || Path.IsPathRooted(source) ||
            source.Split('\\').Any(part => part.Length == 0 || part is "." or ".." ||
                part.EndsWith('.') || part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return rule;

        string current = Path.Combine(plan.HostFileRepository, plan.PrimaryPackageName);
        try
        {
            if (!Directory.Exists(current) || File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return rule;
            foreach (string part in source.Split('\\'))
            {
                current = Path.Combine(current, part);
                if (File.GetAttributes(current).HasFlag(FileAttributes.ReparsePoint)) return rule;
            }
            return rule;
        }
        catch (FileNotFoundException) { }
        catch (DirectoryNotFoundException) { }
        catch (IOException) { return rule; }
        catch (UnauthorizedAccessException) { return rule; }

        // A stale relative directory can survive an upgrade. Only the selected adapter's
        // own current file references in its bound packages can identify a replacement.
        var candidates = new Dictionary<string, VerifiedPackageFile>(StringComparer.OrdinalIgnoreCase);
        string name = Path.GetFileName(source);
        foreach (string path in paths)
        {
            if (!string.Equals(Path.GetFileName(path.Trim().Trim('"')), name, StringComparison.OrdinalIgnoreCase)) continue;
            if (GpuWindowsHostCollector.TryResolveVerifiedPackageFile(path, plan, false, out var file))
                candidates.TryAdd(file.HostFullPath, file);
        }
        if (candidates.Count != 1) return rule;
        var selected = candidates.Values.Single();
        return rule with { SourceName = selected.PackageRelativePath, PreferredPackageNames = [selected.PackageName], RequirePreferredPackage = true };
    }

    private static void CollectKey(
        RegistryKey adapterKey,
        string subKeyName,
        string targetSubDir,
        GpuFilePromotionMode mode,
        IReadOnlyList<string> preferredPackageNames,
        List<GpuFilePromotionRule> destination)
    {
        using RegistryKey? promotionKey = adapterKey.OpenSubKey(subKeyName);
        if (promotionKey == null) return;

        foreach (string valName in promotionKey.GetValueNames())
        {
            object? val = promotionKey.GetValue(valName);
            string? sourceSearch = null;
            string? targetLinkName = null;

            if (val is string[] pairs && pairs.Length > 0)
            {
                sourceSearch = pairs[0];
                targetLinkName = pairs.Length > 1 ? pairs[1] : pairs[0];
            }
            else if (val is string single)
            {
                sourceSearch = targetLinkName = single;
            }

            if (!string.IsNullOrEmpty(sourceSearch) && !string.IsNullOrEmpty(targetLinkName))
            {
                // 来宾启动时 dxgkrnl!DxgkpPopulateFile 会对 CopyToVm* 目标执行 ZwDeleteFile（无 FILE_OPEN_REPARSE_POINT），
                // 若目标为符号链接会穿透删除 HostDriverStore 源文件，因此显式声明的 CopyToVm* 统一走只读实体拷贝。
                destination.Add(new GpuFilePromotionRule(
                    sourceSearch,
                    targetLinkName,
                    targetSubDir,
                    mode,
                    preferredPackageNames,
                    UsePhysicalCopy: true));
            }
        }
    }

    internal static IReadOnlyList<GpuFilePromotionRule> GetVendorPromotions(GpuDriverPackagePlan packagePlan)
    {
        var baseline = ReadInfCopyFilePromotions(packagePlan).ToList();
        if (!string.IsNullOrEmpty(packagePlan.HostInstanceId))
        {
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            var closure = GpuDriverClosureResolver.Resolve(packagePlan.HostFileRepository, [packagePlan]);
            if (closure.IsMinimal)
                AddInfSupplements(baseline, GpuInstalledFileLinks.Discover(packagePlan.HostFileRepository,
                    closure.SelectedPackageDirectories, windows));
        }
        if (packagePlan.IsComputeAccelerator || packagePlan.Vendor != GpuDriverVendor.Nvidia) return baseline;
        const string lxss = @"System32\lxss\lib";
        string primaryDir = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        if (Directory.Exists(primaryDir))
        {
            ushort expectedElfMachine = packagePlan.PrimaryPackageName.Contains("_arm64_", StringComparison.OrdinalIgnoreCase)
                ? Elf64Inspector.EmAarch64
                : Elf64Inspector.EmX86_64;
            IReadOnlyList<Elf64ExportMapping> elfExports = Elf64Inspector.DiscoverPackageExports([primaryDir], expectedElfMachine);
            AddInfSupplements(baseline, elfExports.Select(export => new GpuFilePromotionRule(
                Path.GetRelativePath(primaryDir, export.SourceFullPath),
                export.TargetFileName,
                lxss,
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                AllowAbsentInPackage: true)));
        }

        return baseline;
    }

    internal static IReadOnlyList<GpuFilePromotionRule> ReadInfCopyFilePromotions(GpuDriverPackagePlan plan)
    {
        var rules = new List<GpuFilePromotionRule>();
        foreach (string packageName in plan.AllKnownPackageNames)
        {
            string root = Path.Combine(plan.HostFileRepository, packageName);
            if (!Directory.Exists(root)) continue;
            var rootInfo = new DirectoryInfo(root);
            if ((rootInfo.Attributes & FileAttributes.ReparsePoint) != 0) continue;

            bool isPrimary = packageName.Equals(plan.PrimaryPackageName, StringComparison.OrdinalIgnoreCase);
            IEnumerable<FileInfo> infs = rootInfo.EnumerateFiles("*.inf", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true
            });
            if (isPrimary && !string.IsNullOrWhiteSpace(plan.PrimaryInfRelativePath))
            {
                if (!GpuWindowsHostCollector.TryResolvePackageRelativeFile(packageName, plan.PrimaryInfRelativePath,
                    plan, requirePeBinary: false, out var boundInf)) continue;
                infs = [new FileInfo(boundInf.HostFullPath)];
            }
            foreach (FileInfo inf in infs)
            {
                var parsed = new List<GpuFilePromotionRule>();
                try
                {
                    ReadInfFile(
                        inf,
                        packageName,
                        parsed,
                        isPrimary ? plan.PrimaryInfSection : null,
                        isPrimary ? plan.PrimaryInfSectionExt : null);
                    rules.AddRange(parsed);
                }
                catch (Exception ex) { CoreDiagnostics.Report("GpuDriverPromotionRuleReadFailed", TraceEventType.Verbose, error: ex); }
            }
        }
        return rules.GroupBy(r => $"{r.PreferredPackageNames?.SingleOrDefault()}|{r.TargetSubDir}|{r.TargetName}|{r.SourceName}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First()).ToArray();
    }

    private static void ReadInfFile(
        FileInfo inf,
        string packageName,
        List<GpuFilePromotionRule> rules,
        string? primaryInfSection,
        string? primaryInfSectionExt)
    {
        using var doc = new DriverInfFile(inf);
        IReadOnlyList<string> allSections = doc.ReadSectionNames();
        var destinations = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        foreach (string destSec in GpuDriverPackageResolver.ResolveActiveInfSections(allSections, "DestinationDirs", primaryInfSectionExt, packageName))
        {
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(destSec))
                if (!string.IsNullOrWhiteSpace(key) && fields.Length >= 1)
                    destinations[key.Trim()] = fields;
        }

        string? expectedArch = GpuDriverPackageResolver.InferInfArchToken(packageName, primaryInfSectionExt);
        var diskPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // 先读通用节再读架构装饰节，按 INF SourceDisksNames 语法 diskid = description[,tag[,unused[,path[,flags]]]] 取 fields[3]。
        foreach (string section in allSections
                     .Where(s => (s.Equals("SourceDisksNames", StringComparison.OrdinalIgnoreCase) ||
                                  s.StartsWith("SourceDisksNames.", StringComparison.OrdinalIgnoreCase)) &&
                                 GpuDriverPackageResolver.MatchesInfArch(s, expectedArch))
                     .OrderBy(s => s.Contains('.') ? 1 : 0))
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(section))
                if (fields.Length >= 4 && !string.IsNullOrWhiteSpace(fields[0]))
                    diskPaths[key.Trim()] = fields[3].Trim().Trim('"').Replace('/', '\\').Trim('\\');
        var sourcePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string section in allSections
                     .Where(s => (s.Equals("SourceDisksFiles", StringComparison.OrdinalIgnoreCase) ||
                                  s.StartsWith("SourceDisksFiles.", StringComparison.OrdinalIgnoreCase)) &&
                                 GpuDriverPackageResolver.MatchesInfArch(s, expectedArch))
                     .OrderBy(s => s.Contains('.') ? 1 : 0))
            foreach ((string key, string[] fields) in doc.ReadKeyValueSection(section))
            {
                if (fields.Length == 0) continue;
                string prefix = fields.Length >= 2 ? fields[1].Trim().Trim('"').Replace('/', '\\').Trim('\\') : string.Empty;
                if (fields.Length >= 1 && diskPaths.TryGetValue(fields[0].Trim(), out string? diskPath) && !string.IsNullOrEmpty(diskPath))
                    prefix = string.IsNullOrEmpty(prefix) ? diskPath : $"{diskPath}\\{prefix}";
                if (prefix.Length > 0) sourcePaths[key.Trim()] = prefix;
            }

        if (string.IsNullOrWhiteSpace(primaryInfSection))
        {
            // Without a bound DDInstall section, multiple copy declarations can describe different devices.
            var declaring = allSections.Where(section => doc.ReadFields(section, "CopyFiles") != null).Take(2).ToArray();
            if (declaring.Length > 1)
                CoreDiagnostics.Report("InfMultipleCopySectionsUnbound", details: $"{packageName}:{inf.Name}");
            if (declaring.Length != 1) return;
            primaryInfSection = declaring[0];
        }
        IReadOnlyList<string> rootSections = GpuDriverPackageResolver.ResolveActiveInfSections(
            allSections,
            primaryInfSection,
            primaryInfSectionExt,
            packageName);
        IReadOnlyList<string> sections = GpuDriverPackageResolver.ExpandSectionsWithLocalNeeds(
            doc,
            rootSections,
            packageName,
            primaryInfSectionExt);
        HashSet<string>? serviceBinaries = null;
        foreach (string section in sections)
        {
            IReadOnlyList<string[]> copyRows = doc.ReadKeyValueSection(section)
                .Where(row => row.Key.Equals("CopyFiles", StringComparison.OrdinalIgnoreCase))
                .Select(row => row.Fields)
                .ToArray();
            foreach (string group in copyRows.SelectMany(fields => fields).Select(s => s.Trim()).Where(s => s.Length > 0))
            {
                string[] destination = destinations.TryGetValue(group.TrimStart('@'), out var d) ? d :
                    destinations.TryGetValue("DefaultDestDir", out var dd) ? dd : Array.Empty<string>();
                if (!TryMapDestination(destination, out string targetDir)) continue;
                IReadOnlyList<string[]> rows = group.StartsWith("@", StringComparison.Ordinal)
                    ? new[] { new[] { group } }
                    : doc.ReadListSection(group);
                foreach (string[] row in rows)
                {
                    if (row.Length == 0) continue;
                    string target = row[0].Trim().TrimStart('@').Replace('/', '\\');
                    string source = row.Length > 1 && !string.IsNullOrWhiteSpace(row[1]) ? row[1].Trim() : target;
                    source = source.TrimStart('@').Replace('/', '\\');
                    if (!source.Contains('\\') && sourcePaths.TryGetValue(source, out string? sourcePrefix))
                        source = $"{sourcePrefix}\\{source}";
                    target = Path.GetFileName(target);
                    if (target.Length == 0 || source.Length == 0) continue;
                    if (targetDir.StartsWith(@"System32\drivers\", StringComparison.OrdinalIgnoreCase))
                    {
                        serviceBinaries ??= ReadActiveServiceBinaries(doc, sections);
                        if (IsDriverImage(target) || IsDriverImage(source) ||
                            serviceBinaries.Contains(target) || serviceBinaries.Contains(Path.GetFileName(source))) continue;
                    }
                    rules.Add(new GpuFilePromotionRule(source, target, targetDir, GpuFilePromotionMode.PreserveExisting,
                        new[] { packageName }, RequirePreferredPackage: true) { FromInfCopyFiles = true });
                }
            }
        }
    }

    private static bool TryMapDestination(string[] fields, out string targetDir)
    {
        targetDir = string.Empty;
        if (fields.Length == 0 || !int.TryParse(fields[0], out int dirId)) return false;
        string relative = fields.Length > 1 ? fields[1].Trim().Replace('/', '\\') : string.Empty;
        string subdir = relative.Trim('\\');
        if (dirId is 11 or 12)
        {
            if (Path.IsPathRooted(relative) || (dirId == 12 && subdir.Length == 0)) return false;
            if (subdir.Length > 0 && subdir.Split('\\').Any(part => part.Length == 0 || part.EndsWith('.') ||
                part.EndsWith(' ') || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return false;
            targetDir = Path.Combine(dirId == 11 ? "System32" : @"System32\drivers", subdir);
        }
        else if (dirId == 16425) targetDir = string.IsNullOrEmpty(subdir) ? "SysWOW64" : $"SysWOW64\\{subdir}";
        else if (dirId == 10 && relative.Equals("SysArm32", StringComparison.OrdinalIgnoreCase)) targetDir = relative;
        else if (dirId == 10 && (subdir.StartsWith("SysWOW64", StringComparison.OrdinalIgnoreCase) || subdir.StartsWith("SyChpe32", StringComparison.OrdinalIgnoreCase))) targetDir = subdir;
        else return false;
        return true;
    }

    private static bool IsDriverImage(string file) =>
        Path.GetExtension(file).Equals(".sys", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(file).Equals(".drv", StringComparison.OrdinalIgnoreCase);

    private static HashSet<string> ReadActiveServiceBinaries(DriverInfFile inf, IReadOnlyList<string> sections)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string section in sections)
        {
            foreach (var (key, fields) in inf.ReadKeyValueSection(section))
            {
                string? serviceSection = null;
                if (key.Equals("AddService", StringComparison.OrdinalIgnoreCase) && fields.Length >= 3)
                    serviceSection = fields[2];
                else if (key.Equals("UmdfService", StringComparison.OrdinalIgnoreCase) && fields.Length >= 2)
                    serviceSection = fields[1];
                if (string.IsNullOrWhiteSpace(serviceSection)) continue;
                if (inf.ReadFields(serviceSection, "ServiceBinary") is { Length: > 0 } binary)
                    names.Add(Path.GetFileName(binary[0].Trim().Trim('"').Replace('/', '\\')));
            }
        }
        return names;
    }

    private static void AddInfSupplements(List<GpuFilePromotionRule> baseline, IEnumerable<GpuFilePromotionRule> supplements)
    {
        var keys = baseline.Select(r => $"{r.TargetSubDir}|{r.TargetName}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (GpuFilePromotionRule rule in supplements)
            if (keys.Add($"{rule.TargetSubDir}|{rule.TargetName}")) baseline.Add(rule);
    }

    internal static GpuRegistryValueSpec ToRegistryValueSpec(string name, object value, RegistryValueKind kind) => kind switch
    {
        RegistryValueKind.ExpandString => new(name, nameof(RegistryValueKind.ExpandString), StringValue: Convert.ToString(value)),
        RegistryValueKind.MultiString => new(name, nameof(RegistryValueKind.MultiString), MultiStringValue: value as string[] ?? Array.Empty<string>()),
        RegistryValueKind.DWord => new(name, nameof(RegistryValueKind.DWord), DwordValue: Convert.ToInt32(value)),
        RegistryValueKind.QWord => new(name, nameof(RegistryValueKind.QWord), QwordValue: Convert.ToInt64(value)),
        RegistryValueKind.Binary => new(name, nameof(RegistryValueKind.Binary), BinaryValue: value as byte[] ?? Array.Empty<byte>()),
        _ => new(name, nameof(RegistryValueKind.String), StringValue: Convert.ToString(value))
    };
}
