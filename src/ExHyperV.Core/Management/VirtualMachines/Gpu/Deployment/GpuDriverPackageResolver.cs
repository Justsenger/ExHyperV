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
/// 部署优先按 GpuDriverClosureResolver 复制最小 FileRepository 闭包（条件不满足时回退全量镜像）；
/// 这个计划负责限定注册表与文件链接来源，防止同名文件错误地链接到另一版本或另一块显卡的驱动包。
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

        string? primaryInfSection = adapterKey.GetValue("InfSection")?.ToString();
        string? primaryInfSectionExt = adapterKey.GetValue("InfSectionExt")?.ToString();
        var pnpProbe = Win32Api.ProbeGpuDriverDependencies(normalizedInstanceId);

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
            PackageNames = [primaryDirectory.Name],
            ExtensionPackageNames = pnpProbe.ExtensionPackages,
            SoftwareComponentPackageNames = pnpProbe.SoftwareComponentPackages,
            HostPnpExtensionsProbed = pnpProbe.Success
        };
    }

    internal static string NormalizeGpuInstanceId(string? gpuInstancePath)
        => GpuDeviceId.NormalizeInstancePath(gpuInstancePath);

    internal static bool MatchesInfArch(string sectionName, string? expectedArch)
    {
        if (string.IsNullOrEmpty(expectedArch))
            return true;
        Match m = InfNtArchRegex.Match(sectionName);
        return !m.Success || m.Groups[1].Value.Equals(expectedArch, StringComparison.OrdinalIgnoreCase);
    }

    internal static IReadOnlyList<string> ResolveActiveInfSections(
        IReadOnlyCollection<string> localSections,
        string? infSection,
        string? infSectionExt,
        string? packageName = null)
    {
        string? expectedArch = InferInfArchToken(packageName, infSectionExt);
        if (string.IsNullOrWhiteSpace(infSection))
            return localSections.Where(s => MatchesInfArch(s, expectedArch)).ToArray();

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
                .Where(s => MatchesInfArch(s, expectedArch))
                .ToArray();
            if (decoratedMatches.Length > 0)
                return decoratedMatches;
        }

        return localSections
            .Where(s => s.Equals(baseSec, StringComparison.OrdinalIgnoreCase) ||
                        s.StartsWith(baseSec + ".", StringComparison.OrdinalIgnoreCase))
            .Where(s => MatchesInfArch(s, expectedArch))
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

        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>();

        void EnqueueWithSubsections(string target)
        {
            foreach (string candidate in allSections)
            {
                if (!MatchesInfArch(candidate, expectedArch)) continue;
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
            if (MatchesInfArch(sec, expectedArch) && visited.Add(sec))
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

    internal static string? InferInfArchToken(string? packageName, string? infSectionExt)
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

    internal static string? ReadNormalizedDriverVersion(DriverInfFile document)
    {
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

    internal static GpuDriverVendor ResolveVendor(
        string? gpuInstancePath,
        string? gpuManufacturer,
        string? matchingDeviceId,
        string? providerName)
    {
        string identity = string.Join('|', gpuInstancePath ?? string.Empty, gpuManufacturer ?? string.Empty, matchingDeviceId ?? string.Empty, providerName ?? string.Empty);
        if (identity.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            return GpuDriverVendor.Nvidia;
        if (identity.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("Intel", StringComparison.OrdinalIgnoreCase))
            return GpuDriverVendor.Intel;
        if (identity.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) ||
            identity.Contains("VEN_1022", StringComparison.OrdinalIgnoreCase) ||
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
        string deviceId = NormalizeGpuInstanceId(gpuInstancePath);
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

}
