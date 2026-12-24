using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal static partial class GpuWindowsPlanMergerAndExecutor
{
    private static bool IsHyperVVideoClassKey(string driverDesc, string providerName, string infPath) =>
        infPath.Equals("wvmbusvideo.inf", StringComparison.OrdinalIgnoreCase) ||
        (providerName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) &&
         driverDesc.Contains("Hyper-V Video", StringComparison.OrdinalIgnoreCase));

    private static bool IsCompatibleIntelRuntimeTarget(RegistryKey runtimeKey)
    {
        string driverDesc = runtimeKey.GetValue("DriverDesc")?.ToString() ?? string.Empty;
        string providerName = runtimeKey.GetValue("ProviderName")?.ToString() ?? string.Empty;
        string infPath = runtimeKey.GetValue("InfPath")?.ToString() ?? string.Empty;
        string matchingDeviceId = runtimeKey.GetValue("MatchingDeviceId")?.ToString() ?? string.Empty;

        if (string.IsNullOrWhiteSpace(driverDesc) &&
            string.IsNullOrWhiteSpace(providerName) &&
            string.IsNullOrWhiteSpace(infPath) &&
            string.IsNullOrWhiteSpace(matchingDeviceId))
        {
            return true;
        }

        // Reject contradictory non-Intel, non-Microsoft PCI vendor IDs even if an OEM description mentions Intel.
        if (HasForeignPciVendor(matchingDeviceId))
        {
            return false;
        }

        if (matchingDeviceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) ||
            providerName.Contains("Intel", StringComparison.OrdinalIgnoreCase) ||
            driverDesc.Contains("Intel", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return matchingDeviceId.Equals("RdpIdd_IndirectDisplay", StringComparison.OrdinalIgnoreCase) ||
               matchingDeviceId.StartsWith(@"Root\", StringComparison.OrdinalIgnoreCase) ||
               IsLevelZeroDisplayTarget(driverDesc, providerName, infPath, matchingDeviceId);
    }

    private static bool HasForeignPciVendor(string deviceId) =>
        Regex.IsMatch(deviceId, @"VEN_(?!(?:8086|1414)\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsLevelZeroDisplayTarget(string driverDesc, string providerName, string infPath, string matchingDeviceId) =>
        IsHyperVVideoClassKey(driverDesc, providerName, infPath) ||
        infPath.Equals("vrd.inf", StringComparison.OrdinalIgnoreCase) ||
        matchingDeviceId.Equals(@"PCI\VEN_1414&DEV_008E", StringComparison.OrdinalIgnoreCase) ||
        matchingDeviceId.StartsWith(@"PCI\VEN_1414&DEV_008E&", StringComparison.OrdinalIgnoreCase) ||
        (providerName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) &&
         driverDesc.Contains("Virtual Render", StringComparison.OrdinalIgnoreCase));

    internal static bool TryExtractHostDriverStorePackageName(string path, out string packageName)
    {
        packageName = string.Empty;
        if (string.IsNullOrWhiteSpace(path))
            return false;

        const string marker = @"\HostDriverStore\FileRepository\";
        string normalized = @"\" + path.Trim().Replace('/', '\\');
        int idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
            return false;

        string tail = normalized[(idx + marker.Length)..];
        int sep = tail.IndexOf('\\');
        if (sep <= 0)
            return false;

        packageName = tail[..sep];
        return packageName.Length > 0;
    }

    private static bool IsRetiredHostDriverStorePath(string path, IReadOnlySet<string>? retiredHostPackages) =>
        retiredHostPackages is { Count: > 0 } &&
        TryExtractHostDriverStorePackageName(path, out string packageName) &&
        retiredHostPackages.Contains(packageName);

    private static bool IsHostDriverStoreIntelDriver(string path)
    {
        string fileName = Path.GetFileName(path);
        return (@"\" + path.Replace('/', '\\')).Contains(@"\HostDriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase) &&
               fileName.StartsWith("ze_intel_gpu", StringComparison.OrdinalIgnoreCase) &&
               fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHostDriverStoreIntelNpuDriver(string path, IReadOnlySet<string> targetFileNames)
    {
        string fileName = Path.GetFileName(path);
        return (@"\" + path.Replace('/', '\\')).Contains(@"\HostDriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase) &&
               fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
               (fileName.StartsWith("npu_level_zero_umd", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("ze_intel_vpu", StringComparison.OrdinalIgnoreCase) ||
                fileName.StartsWith("ze_intel_npu", StringComparison.OrdinalIgnoreCase) ||
                targetFileNames.Contains(fileName));
    }

    private static bool IsLevelZeroComputeTarget(string driverDesc, string providerName, string infPath, string matchingDeviceId) =>
        infPath.Equals("vca.inf", StringComparison.OrdinalIgnoreCase) ||
        matchingDeviceId.Equals(@"PCI\VEN_1414&DEV_008A", StringComparison.OrdinalIgnoreCase) ||
        matchingDeviceId.StartsWith(@"PCI\VEN_1414&DEV_008A&", StringComparison.OrdinalIgnoreCase) ||
        (providerName.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) &&
         driverDesc.Contains("Virtual Compute", StringComparison.OrdinalIgnoreCase));

    private static void PruneRetiredLevelZeroClassPaths(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classRoot,
        Func<string, string, string, string, bool> isTarget,
        IReadOnlySet<string> retiredHostPackages,
        bool includeStagedPath)
    {
        using var classKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, classRoot, writable: false);
        if (classKey == null) return;

        foreach (string subKeyName in classKey.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (subKeyName.Length != 4 || !subKeyName.All(char.IsAsciiDigit))
                continue;

            bool pruneStaged = false;
            bool pruneDriver = false;
            using (var probe = SafeOfflineRegistry.OpenVerifiedSubKey(
                mountedSystemRoot,
                mountKeyName,
                $@"{classRoot}\{subKeyName}",
                writable: false))
            {
                if (probe == null) continue;
                string driverDesc = probe.GetValue("DriverDesc")?.ToString() ?? string.Empty;
                string providerName = probe.GetValue("ProviderName")?.ToString() ?? string.Empty;
                string infPath = probe.GetValue("InfPath")?.ToString() ?? string.Empty;
                string matchingDeviceId = probe.GetValue("MatchingDeviceId")?.ToString() ?? string.Empty;
                if (!isTarget(driverDesc, providerName, infPath, matchingDeviceId) ||
                    HasForeignPciVendor(matchingDeviceId)) continue;

                pruneStaged = includeStagedPath &&
                    probe.GetValue("LevelZeroStagedDriverPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string staged &&
                    IsRetiredHostDriverStorePath(staged, retiredHostPackages);
                pruneDriver =
                    probe.GetValue("LevelZeroDriverPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string driver &&
                    IsRetiredHostDriverStorePath(driver, retiredHostPackages);
            }

            if (!pruneStaged && !pruneDriver)
                continue;

            RegistryKey? candidate = null;
            try
            {
                candidate = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    $@"{classRoot}\{subKeyName}",
                    writable: true);
            }
            catch (UnauthorizedAccessException) { continue; }
            catch (System.Security.SecurityException) { continue; }
            catch (System.ComponentModel.Win32Exception) { continue; }

            using (candidate)
            {
                if (candidate == null) continue;
                if (pruneStaged)
                    candidate.DeleteValue("LevelZeroStagedDriverPath", throwOnMissingValue: false);
                if (pruneDriver)
                    candidate.DeleteValue("LevelZeroDriverPath", throwOnMissingValue: false);
            }
        }
    }

    private static void WriteLevelZeroComputePaths(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string computeClassRoot,
        IReadOnlyList<GpuIntelNpuRuntimeSpec> specs,
        string primaryPath) =>
        WriteLevelZeroPaths(mountedSystemRoot, mountKeyName, computeClassRoot, primaryPath, IsLevelZeroComputeTarget,
            slot => specs.FirstOrDefault(spec =>
                slot.Equals(spec.DisplayClassSubKeyName, StringComparison.OrdinalIgnoreCase))?.LevelZeroDriverPath,
            writeStagedPath: true);

    private static void WriteLevelZeroDisplayPaths(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classRoot,
        IReadOnlyList<GpuIntelRuntimeSpec> specs,
        string primaryPath) =>
        WriteLevelZeroPaths(mountedSystemRoot, mountKeyName, classRoot, primaryPath, IsLevelZeroDisplayTarget,
            slot => specs.FirstOrDefault(spec =>
                slot.Equals(spec.DisplayClassSubKeyName, StringComparison.OrdinalIgnoreCase))?.LevelZeroDriverPath,
            writeStagedPath: false);

    private static void WriteLevelZeroPaths(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classRoot,
        string primaryPath,
        Func<string, string, string, string, bool> isTarget,
        Func<string, string?> pathForSlot,
        bool writeStagedPath)
    {
        using var classKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, classRoot, writable: false);
        if (classKey == null) return;

        foreach (string subKeyName in classKey.GetSubKeyNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (subKeyName.Length != 4 || !subKeyName.All(char.IsAsciiDigit))
                continue;

            RegistryKey? candidate = null;
            try
            {
                candidate = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    $@"{classRoot}\{subKeyName}",
                    writable: true);
            }
            catch (UnauthorizedAccessException) { continue; }
            catch (System.Security.SecurityException) { continue; }
            catch (System.ComponentModel.Win32Exception) { continue; }

            using (candidate)
            {
                if (candidate == null) continue;
                string driverDesc = candidate.GetValue("DriverDesc")?.ToString() ?? string.Empty;
                string providerName = candidate.GetValue("ProviderName")?.ToString() ?? string.Empty;
                string infPath = candidate.GetValue("InfPath")?.ToString() ?? string.Empty;

                string matchingDeviceId = candidate.GetValue("MatchingDeviceId")?.ToString() ?? string.Empty;
                if (!isTarget(driverDesc, providerName, infPath, matchingDeviceId) ||
                    HasForeignPciVendor(matchingDeviceId)) continue;

                string? matchingPath = pathForSlot(subKeyName);
                string resolvedPath = string.IsNullOrWhiteSpace(matchingPath) ? primaryPath : matchingPath.Trim();
                if (writeStagedPath)
                    candidate.SetValue("LevelZeroStagedDriverPath", resolvedPath, RegistryValueKind.String);
                candidate.SetValue("LevelZeroDriverPath", resolvedPath, RegistryValueKind.String);
            }
        }
    }
}
