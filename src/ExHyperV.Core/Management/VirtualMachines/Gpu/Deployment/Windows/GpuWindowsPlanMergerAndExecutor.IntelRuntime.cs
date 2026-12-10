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

    private static bool IsHostDriverStoreIntelDriver(string path)
    {
        string fileName = Path.GetFileName(path);
        return (@"\" + path.Replace('/', '\\')).Contains(@"\HostDriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase) &&
               fileName.StartsWith("ze_intel_gpu", StringComparison.OrdinalIgnoreCase) &&
               fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
    }

    private static void WriteLevelZeroDisplayPaths(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classRoot,
        IReadOnlyList<GpuIntelRuntimeSpec> specs,
        string primaryPath)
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
                if (!IsLevelZeroDisplayTarget(driverDesc, providerName, infPath, matchingDeviceId) ||
                    HasForeignPciVendor(matchingDeviceId)) continue;

                string? matchingPath = specs.FirstOrDefault(spec =>
                    subKeyName.Equals(spec.DisplayClassSubKeyName, StringComparison.OrdinalIgnoreCase))?.LevelZeroDriverPath;
                candidate.SetValue("LevelZeroDriverPath", string.IsNullOrWhiteSpace(matchingPath) ? primaryPath : matchingPath.Trim(),
                    RegistryValueKind.String);
            }
        }
    }
}
