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

    private static void WriteLevelZeroPaths(RegistryKey root, string mount, string cs, string classRoot,
        GpuWindowsMergedPlan plan, bool compute, Action<string>? onWarning)
    {
        using var classKey = SafeOfflineRegistry.OpenVerifiedSubKey(root, mount, classRoot, writable: false);
        if (classKey == null) return;

        string device = compute ? "VEN_1414&DEV_008A" : "VEN_1414&DEV_008E";
        string classGuid = compute ? GpuDriverPackageResolver.ComputeAcceleratorClassGuid : GpuDriverPromotionBuilder.DisplayClassGuid;
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string slot in classKey.GetSubKeyNames())
        {
            if (slot.Length != 4 || !slot.All(char.IsAsciiDigit)) continue;
            using var key = SafeOfflineRegistry.OpenVerifiedSubKey(root, mount, $@"{classRoot}\{slot}", writable: false);
            if (key == null) return; // Incomplete enumeration cannot establish uniqueness.
            string desc = key.GetValue("DriverDesc") as string ?? "";
            string provider = key.GetValue("ProviderName") as string ?? "";
            string inf = key.GetValue("InfPath") as string ?? "";
            string id = key.GetValue("MatchingDeviceId") as string ?? "";
            if (HasForeignPciVendor(id) ||
                GpuDriverPackageResolver.ResolveVendor(null, desc, id, provider) is not (GpuDriverVendor.Unknown or GpuDriverVendor.Intel))
                continue;
            if (compute ? IsLevelZeroComputeTarget(desc, provider, inf, id) : IsLevelZeroDisplayTarget(desc, provider, inf, id))
                candidates.Add(slot);
        }

        // Host class numbers do not identify guest slots. A supplied channel must resolve all the way to Driver.
        var paths = compute
            ? plan.IntelNpuRuntimeSpecsOrEmpty.Select(s => (Channel: s.PartitionChannelGuid, Path: (string?)s.LevelZeroDriverPath)).ToArray()
            : plan.IntelRuntimeSpecs.Select(s => (Channel: s.PartitionChannelGuid, Path: s.LevelZeroDriverPath)).ToArray();
        bool multiple = compute ? plan.MultipleComputeAdapters : plan.MultipleDisplayAdapters;
        var metadata = plan.VgpuMetadataSpecs ?? [];
        if (!compute && paths.Length == 1 && paths[0].Channel == null)
        {
            var intel = metadata.Where(m => m.Vendor == GpuDriverVendor.Intel).ToArray();
            if (intel.Length == 1) paths[0].Channel = intel[0].PartitionChannelGuid;
        }

        var writes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (channel, path) in paths)
        {
            if (string.IsNullOrWhiteSpace(path)) continue;
            string slot;
            if (string.IsNullOrWhiteSpace(channel))
            {
                if (multiple || paths.Length != 1 || candidates.Count != 1 ||
                    (!compute && (metadata.Count > 1 || metadata.Any(m => m.Vendor != GpuDriverVendor.Intel))))
                    continue;
                slot = candidates.Single();
            }
            else
            {
                if (!Guid.TryParse(channel, out Guid guid) ||
                    !TryResolveVpciInstance(root, mount, cs, guid, device, onWarning, out string pciPath))
                    continue;
                using var pci = SafeOfflineRegistry.OpenVerifiedSubKey(root, mount, pciPath, writable: false);
                if (pci?.GetValue("Driver") is not string driver ||
                    !driver.StartsWith(classGuid + @"\", StringComparison.OrdinalIgnoreCase)) continue;
                slot = driver[(classGuid.Length + 1)..];
                if (!candidates.Contains(slot)) continue;
            }

            if (!writes.TryAdd(slot, path.Trim())) writes[slot] = null; // Two channels claim one slot.
        }

        foreach (var (slot, path) in writes)
        {
            if (path == null) continue;
            try
            {
                using var key = SafeOfflineRegistry.OpenVerifiedSubKey(root, mount, $@"{classRoot}\{slot}", writable: true);
                if (key == null) continue;
                if (compute) key.SetValue("LevelZeroStagedDriverPath", path, RegistryValueKind.String);
                key.SetValue("LevelZeroDriverPath", path, RegistryValueKind.String);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception)
            {
                Tools.CoreDiagnostics.Report("IntelRuntimeSlotWriteFailed", error: ex);
            }
        }
    }
}
