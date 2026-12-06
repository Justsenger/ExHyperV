using System.IO;
using System.Text.RegularExpressions;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal enum GpuDriverVendor
{
    Unknown,
    Nvidia,
    Intel,
    Amd,
    Qualcomm
}

/// <summary>
/// 精确描述当前所选 GPU 的主包和映射依赖。
/// 部署会镜像完整 FileRepository；这个计划只负责限定注册表与文件链接来源，
/// 防止同名文件错误地链接到另一版本或另一块显卡的驱动包。
/// </summary>
internal sealed class GpuDriverPackagePlan
{
    public required GpuDriverVendor Vendor { get; init; }
    public string DeviceClassGuid { get; init; } = GpuDriverPackageResolver.DisplayClassGuid;
    public required string DisplayClassSubKeyName { get; init; }
    public required string HostFileRepository { get; init; }
    public required string PrimaryPackageName { get; init; }
    public string? HostInstanceId { get; init; }
    internal string? PrimaryInfRelativePath { get; init; }
    public string? PrimaryInfSection { get; init; }
    public string? PrimaryInfSectionExt { get; init; }
    public string? PartitionChannelGuid { get; init; }
    public IReadOnlyList<string> ExtensionPackageNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> SoftwareComponentPackageNames { get; init; } = Array.Empty<string>();
    public bool HostPnpExtensionsProbed { get; init; }
    public required IReadOnlyList<string> PackageNames { get; init; }
    public IReadOnlyList<string> AmdOpenClPackageNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> AmdWinPackageNames { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    internal string ResolvedDeviceClassGuid =>
        string.IsNullOrWhiteSpace(DeviceClassGuid) ? GpuDriverPackageResolver.DisplayClassGuid : DeviceClassGuid;

    internal bool IsComputeAccelerator =>
        string.Equals(ResolvedDeviceClassGuid, GpuDriverPackageResolver.ComputeAcceleratorClassGuid, StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<string> PrimaryPackageNames => new[] { PrimaryPackageName };

    internal IReadOnlyList<string> AllKnownPackageNames =>
        PackageNames
            .Concat(ExtensionPackageNames)
            .Concat(SoftwareComponentPackageNames)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal IReadOnlyList<string> ResolveActiveInfSections(IReadOnlyCollection<string> localSections) =>
        GpuDriverPackageResolver.ResolveActiveInfSections(localSections, PrimaryInfSection, PrimaryInfSectionExt, PrimaryPackageName);
}

internal static class GpuDriverPackageResolver
{
    internal const string DisplayClassGuid = "{4d36e968-e325-11ce-bfc1-08002be10318}";
    internal const string ComputeAcceleratorClassGuid = "{f01a9d53-3ff6-48d2-9f97-c8a7004be10c}";
    private static readonly Regex InfNtArchRegex = new(@"(?:^|\.)NT(amd64|arm64|x86|arm)(?:\.|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static GpuDriverPackagePlan Resolve(string gpuInstancePath, string gpuManufacturer) =>
        Resolve(gpuInstancePath, gpuManufacturer, partitionChannelGuid: null);

    public static GpuDriverPackagePlan Resolve(string gpuInstancePath, string gpuManufacturer, string? partitionChannelGuid)
    {
        using RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        string normalizedInstanceId = NormalizeGpuInstanceId(gpuInstancePath);
        var (classGuid, classSubKeyName) = GetSelectedClassKey(baseKey, gpuInstancePath);
        if (string.IsNullOrWhiteSpace(classSubKeyName))
            throw new InvalidOperationException(Properties.Resources.GpuDriverPackage_InstanceMapFailed);

        using RegistryKey adapterKey = baseKey.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Control\Class\{classGuid}\{classSubKeyName}")
            ?? throw new InvalidOperationException(Properties.Resources.GpuDriverPackage_DisplayClassKeyMissing);

        string publishedInfName = adapterKey.GetValue("InfPath")?.ToString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(publishedInfName))
            throw new InvalidOperationException(Properties.Resources.GpuDriverPackage_PublishedInfMissing);

        string primaryInfPath = Win32Api.GetInfDriverStoreLocation(publishedInfName);
        DirectoryInfo primaryDirectory = GetPackageDirectory(primaryInfPath);
        DirectoryInfo fileRepository = primaryDirectory.Parent
            ?? throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_InvalidPackagePath,
                primaryDirectory.FullName));
        if (!fileRepository.Name.Equals("FileRepository", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_OutsideFileRepository,
                primaryInfPath));

        string? matchingDeviceId = adapterKey.GetValue("MatchingDeviceId") as string;
        GpuDriverVendor vendor = ResolveVendor(
            gpuInstancePath,
            gpuManufacturer,
            matchingDeviceId,
            adapterKey.GetValue("ProviderName")?.ToString());

        var packages = new List<DriverPackage>
        {
            new(primaryDirectory, new FileInfo(primaryInfPath))
        };
        IReadOnlyList<string> openClPackages = Array.Empty<string>();
        IReadOnlyList<string> amdWinPackages = Array.Empty<string>();
        var warnings = new List<string>();
        string? primaryInfSection = adapterKey.GetValue("InfSection")?.ToString();
        string? primaryInfSectionExt = adapterKey.GetValue("InfSectionExt")?.ToString();
        var pnpProbe = Win32Api.ProbeGpuDriverDependencies(normalizedInstanceId);

        // 完整 FileRepository 会在复制阶段统一进入来宾。此处仍要精确定位 AMD 映射实际消费的
        // 两个独立软件组件包，供后续链接查找限定来源；CopyINF 中其他设备包无需建立 GPU 文件链接。
        if (vendor == GpuDriverVendor.Amd)
        {
            HashSet<string> declaredDependencies = ReadCopyInfNames(packages[0].Inf)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            string? openClInfName = declaredDependencies.FirstOrDefault(name =>
                name.Equals("amdocl.inf", StringComparison.OrdinalIgnoreCase));
            string? amdWinInfName = declaredDependencies.FirstOrDefault(name =>
                name.StartsWith("amdwin-", StringComparison.OrdinalIgnoreCase));
            string? amdVlkInfName = declaredDependencies.FirstOrDefault(name =>
                name.Equals("amdvlk.inf", StringComparison.OrdinalIgnoreCase));
            string? amdOglInfName = declaredDependencies.FirstOrDefault(name =>
                name.Equals("amdogl.inf", StringComparison.OrdinalIgnoreCase));

            if (openClInfName != null)
            {
                try
                {
                    DriverPackage openCl = SelectExactCompanionPackage(
                        fileRepository,
                        packages[0],
                        openClInfName);
                    packages.Add(openCl);
                    openClPackages = new[] { openCl.Directory.Name };
                }
                catch (InvalidOperationException ex)
                {
                    warnings.Add(string.Format(
                        Properties.Resources.GpuDriverPackage_OptionalOpenClWarning,
                        ex.Message));
                }
            }

            if (amdWinInfName != null)
            {
                try
                {
                    DriverPackage amdWin = SelectExactCompanionPackage(
                        fileRepository,
                        packages[0],
                        amdWinInfName);
                    packages.Add(amdWin);
                    amdWinPackages = new[] { amdWin.Directory.Name };
                }
                catch (InvalidOperationException ex)
                {
                    warnings.Add(string.Format(
                        Properties.Resources.GpuDriverPackage_OptionalWindowsSupportWarning,
                        ex.Message));
                }
            }

            foreach (string? companionInf in new[] { amdVlkInfName, amdOglInfName })
            {
                if (companionInf == null) continue;
                try
                {
                    DriverPackage companion = SelectCompanionPackage(fileRepository, packages[0], companionInf);
                    if (packages.All(p => !p.Directory.Name.Equals(companion.Directory.Name, StringComparison.OrdinalIgnoreCase)))
                        packages.Add(companion);
                }
                catch (InvalidOperationException ex)
                {
                    warnings.Add($"AMD companion INF {companionInf} was skipped: {ex.Message}");
                }
            }
        }

        return new GpuDriverPackagePlan
        {
            Vendor = vendor,
            DeviceClassGuid = classGuid,
            DisplayClassSubKeyName = classSubKeyName,
            HostFileRepository = fileRepository.FullName,
            PrimaryPackageName = primaryDirectory.Name,
            HostInstanceId = normalizedInstanceId,
            PrimaryInfRelativePath = Path.GetRelativePath(primaryDirectory.FullName, primaryInfPath),
            PrimaryInfSection = primaryInfSection,
            PrimaryInfSectionExt = primaryInfSectionExt,
            PartitionChannelGuid = partitionChannelGuid,
            PackageNames = packages.Select(package => package.Directory.Name).ToArray(),
            ExtensionPackageNames = pnpProbe.ExtensionPackages,
            SoftwareComponentPackageNames = pnpProbe.SoftwareComponentPackages,
            HostPnpExtensionsProbed = pnpProbe.Success,
            AmdOpenClPackageNames = openClPackages,
            AmdWinPackageNames = amdWinPackages,
            Warnings = warnings
        };
    }

    internal static string NormalizeGpuInstanceId(string? gpuInstancePath)
    {
        if (string.IsNullOrWhiteSpace(gpuInstancePath))
            return string.Empty;

        string normalized = gpuInstancePath.Trim();
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal))
            normalized = normalized[4..];
        int suffixIndex = normalized.IndexOf('{');
        if (suffixIndex >= 0)
            normalized = normalized[..suffixIndex];
        return normalized.Replace('#', '\\').TrimEnd('\\');
    }

    internal static IReadOnlyList<string> ResolveActiveInfSections(
        IReadOnlyCollection<string> localSections,
        string? infSection,
        string? infSectionExt,
        string? packageName = null)
    {
        string? expectedArch = InferInfArchToken(packageName, infSectionExt);
        bool MatchesArch(string sectionName)
        {
            if (string.IsNullOrEmpty(expectedArch))
                return true;
            Match m = InfNtArchRegex.Match(sectionName);
            return !m.Success || m.Groups[1].Value.Equals(expectedArch, StringComparison.OrdinalIgnoreCase);
        }

        if (string.IsNullOrWhiteSpace(infSection))
            return localSections.Where(MatchesArch).ToArray();

        string baseSec = infSection.Trim();
        string ext = infSectionExt?.Trim() ?? string.Empty;
        if (ext.Length > 0 && !ext.StartsWith('.'))
            ext = "." + ext;

        if (ext.Length > 0)
        {
            string decorated = baseSec + ext;
            string[] decoratedMatches = localSections
                .Where(s => s.Equals(decorated, StringComparison.OrdinalIgnoreCase) ||
                            s.StartsWith(decorated + ".", StringComparison.OrdinalIgnoreCase))
                .Where(MatchesArch)
                .ToArray();
            if (decoratedMatches.Length > 0)
                return decoratedMatches;
        }

        return localSections
            .Where(s => s.Equals(baseSec, StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith(baseSec + ".", StringComparison.OrdinalIgnoreCase))
            .Where(MatchesArch)
            .ToArray();
    }

    internal static IReadOnlyList<string> ExpandSectionsWithLocalNeeds(
        DriverInfFile inf,
        IEnumerable<string> rootSections,
        string? packageName = null,
        string? infSectionExt = null)
    {
        var allSections = inf.ReadSectionNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? expectedArch = InferInfArchToken(packageName, infSectionExt);
        bool MatchesArch(string sectionName)
        {
            if (string.IsNullOrEmpty(expectedArch))
                return true;
            Match m = InfNtArchRegex.Match(sectionName);
            return !m.Success || m.Groups[1].Value.Equals(expectedArch, StringComparison.OrdinalIgnoreCase);
        }

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        void EnqueueWithSubsections(string target)
        {
            foreach (string candidate in allSections)
            {
                if (!MatchesArch(candidate)) continue;
                if ((candidate.Equals(target, StringComparison.OrdinalIgnoreCase) ||
                     candidate.StartsWith(target + ".", StringComparison.OrdinalIgnoreCase)) &&
                    visited.Add(candidate))
                {
                    queue.Enqueue(candidate);
                }
            }
        }

        foreach (string sec in rootSections)
        {
            if (MatchesArch(sec) && visited.Add(sec))
                queue.Enqueue(sec);
        }

        while (queue.Count > 0)
        {
            string current = queue.Dequeue();
            foreach ((string key, string[] fields) in inf.ReadKeyValueSection(current))
            {
                if (!key.Equals("Needs", StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (string rawNeed in fields)
                {
                    string need = rawNeed.Trim().Trim('"');
                    if (need.Length > 0)
                        EnqueueWithSubsections(need);
                }
            }
        }

        return visited.ToArray();
    }

    private static string? InferInfArchToken(string? packageName, string? infSectionExt)
    {
        if (!string.IsNullOrWhiteSpace(infSectionExt))
        {
            Match m = InfNtArchRegex.Match(infSectionExt);
            if (m.Success)
                return m.Groups[1].Value;
        }

        if (!string.IsNullOrWhiteSpace(packageName))
        {
            if (packageName.Contains("_amd64_", StringComparison.OrdinalIgnoreCase)) return "amd64";
            if (packageName.Contains("_arm64_", StringComparison.OrdinalIgnoreCase)) return "arm64";
            if (packageName.Contains("_x86_", StringComparison.OrdinalIgnoreCase)) return "x86";
        }

        return null;
    }

    private static DriverPackage SelectExactCompanionPackage(
        DirectoryInfo fileRepository,
        DriverPackage primaryPackage,
        string dependencyInfName)
    {
        string primaryDriverVersion = ReadDriverVersion(primaryPackage.Inf)
            ?? throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_DriverVersionMissing,
                primaryPackage.Inf.FullName));
        var candidates = new List<DriverPackage>();

        foreach (DirectoryInfo directory in fileRepository.EnumerateDirectories())
        {
            if (!directory.Name.StartsWith($"{dependencyInfName}_", StringComparison.OrdinalIgnoreCase)) continue;

            FileInfo[] matchingInfs;
            try
            {
                matchingInfs = directory.GetFiles(dependencyInfName, SearchOption.AllDirectories);
            }
            catch (UnauthorizedAccessException)
            {
                continue;
            }
            if (matchingInfs.Length != 1) continue;

            FileInfo inf = matchingInfs[0];
            string? driverVersion = ReadDriverVersion(inf);
            if (string.Equals(driverVersion, primaryDriverVersion, StringComparison.OrdinalIgnoreCase))
                candidates.Add(new DriverPackage(directory, inf));
        }

        return candidates.Count switch
        {
            1 => candidates[0],
            0 => throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_CompanionNotInstalled,
                dependencyInfName,
                primaryDriverVersion)),
            _ => throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_CompanionAmbiguous,
                dependencyInfName,
                primaryDriverVersion))
        };
    }

    private static DriverPackage SelectCompanionPackage(
        DirectoryInfo fileRepository,
        DriverPackage primaryPackage,
        string dependencyInfName)
    {
        if (dependencyInfName.Equals("amdvlk.inf", StringComparison.OrdinalIgnoreCase) ||
            dependencyInfName.Equals("amdogl.inf", StringComparison.OrdinalIgnoreCase))
            return SelectExactCompanionPackage(fileRepository, primaryPackage, dependencyInfName);

        string? primaryVersion = ReadDriverVersion(primaryPackage.Inf);
        var candidates = new List<DriverPackage>();
        foreach (DirectoryInfo directory in fileRepository.EnumerateDirectories())
        {
            if (!directory.Name.StartsWith($"{dependencyInfName}_", StringComparison.OrdinalIgnoreCase)) continue;
            FileInfo[] infs;
            try { infs = directory.GetFiles(dependencyInfName, SearchOption.AllDirectories); }
            catch (UnauthorizedAccessException) { continue; }
            if (infs.Length == 1) candidates.Add(new DriverPackage(directory, infs[0]));
        }

        var exact = candidates.Where(c => primaryVersion != null &&
            string.Equals(ReadDriverVersion(c.Inf), primaryVersion, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (exact.Length == 1) return exact[0];
        if (exact.Length > 1) throw new InvalidOperationException($"Multiple exact candidates were found for {dependencyInfName}.");
        return candidates.Count == 1 ? candidates[0] :
            throw new InvalidOperationException($"No unique candidate was found for {dependencyInfName}.");
    }

    private static IReadOnlyList<string> ReadCopyInfNames(FileInfo inf)
    {
        using var document = new DriverInfFile(inf);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // CopyINF 在驱动包导入时处理，保留全部节的声明，不按本机架构限定为单一安装节。
        foreach (string[] fields in document.ReadAllFields("CopyINF"))
        {
            foreach (string entry in fields)
            {
                string path = entry.Trim().Replace('/', '\\');
                string fileName = Path.GetFileName(path);
                if (fileName.EndsWith(".inf", StringComparison.OrdinalIgnoreCase) &&
                    fileName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                {
                    names.Add(fileName);
                }
            }
        }
        return names.ToArray();
    }

    private static string? ReadDriverVersion(FileInfo inf)
    {
        using var document = new DriverInfFile(inf);
        // 匹配伴随包使用 INF 的包级版本，不读取其他安装节中的同名字段。
        string[]? fields = document.ReadFields("Version", "DriverVer");
        return fields == null ? null : Regex.Replace(string.Join(',', fields), @"\s+", string.Empty);
    }

    private static DirectoryInfo GetPackageDirectory(string infPath)
    {
        var inf = new FileInfo(infPath);
        if (!inf.Exists)
            throw new FileNotFoundException(string.Format(
                Properties.Resources.GpuDriverPackage_InfNotFound,
                infPath), infPath);
        return inf.Directory
            ?? throw new InvalidOperationException(string.Format(
                Properties.Resources.GpuDriverPackage_InvalidInfPath,
                infPath));
    }

    private static GpuDriverVendor ResolveVendor(
        string gpuInstancePath,
        string gpuManufacturer,
        string? matchingDeviceId,
        string? providerName)
    {
        string identity = string.Join('|', gpuInstancePath, gpuManufacturer, matchingDeviceId, providerName);
        if (identity.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return GpuDriverVendor.Nvidia;
        if (identity.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return GpuDriverVendor.Intel;
        if (identity.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase) ||
            Regex.IsMatch(identity, @"(^|\|)AMD($|\|)", RegexOptions.IgnoreCase))
            return GpuDriverVendor.Amd;
        if (identity.Contains("VEN_17CB", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("QCOM", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("Qualcomm", StringComparison.OrdinalIgnoreCase))
            return GpuDriverVendor.Qualcomm;
        return GpuDriverVendor.Unknown;
    }

    private static (string ClassGuid, string SubKeyName) GetSelectedClassKey(RegistryKey baseKey, string gpuInstancePath)
    {
        if (string.IsNullOrWhiteSpace(gpuInstancePath)) return (DisplayClassGuid, string.Empty);

        string normalized = gpuInstancePath.Trim();
        if (normalized.StartsWith(@"\\?\", StringComparison.Ordinal)) normalized = normalized[4..];
        int suffixIndex = normalized.IndexOf('{');
        if (suffixIndex >= 0) normalized = normalized[..suffixIndex];
        string deviceId = normalized.Replace('#', '\\').TrimEnd('\\');
        if (string.IsNullOrWhiteSpace(deviceId)) return (DisplayClassGuid, string.Empty);

        using RegistryKey? deviceKey = baseKey.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\{deviceId}");
        string driverKey = deviceKey?.GetValue("Driver")?.ToString() ?? string.Empty;
        foreach (string candidateGuid in new[] { DisplayClassGuid, ComputeAcceleratorClassGuid })
        {
            string classPrefix = $@"{candidateGuid}\";
            if (!driverKey.StartsWith(classPrefix, StringComparison.OrdinalIgnoreCase)) continue;
            string subKeyName = driverKey[classPrefix.Length..];
            if (!subKeyName.Contains('\\')) return (candidateGuid, subKeyName);
        }

        return (DisplayClassGuid, string.Empty);
    }

    private sealed record DriverPackage(DirectoryInfo Directory, FileInfo Inf);
}
