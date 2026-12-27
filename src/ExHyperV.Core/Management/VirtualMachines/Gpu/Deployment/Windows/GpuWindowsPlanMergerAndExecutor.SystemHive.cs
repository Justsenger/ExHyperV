using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal static partial class GpuWindowsPlanMergerAndExecutor
{
    internal static int ApplySystemHivePlan(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        Action<string>? onWarning = null,
        int? guestBuildNumber = null,
        IReadOnlySet<string>? retiredHostPackages = null)
    {
        int vgpuMetadataUpdatedSlots = 0;
        IReadOnlyCollection<string> controlSets = GetOfflineControlSetNames(mountedSystemRoot, mountKeyName);
        string currentControlSet = GetOfflineCurrentControlSetName(mountedSystemRoot, mountKeyName);

        void HandleVendorSystemWarning(string message)
        {
            if (onWarning != null)
            {
                onWarning(SR.Gpu_RegistryEnhancementWarning(message));
            }
            else
            {
                throw new InvalidOperationException(message);
            }
        }

        // 1. Apply NVIDIA kernel bootstrap independently so an Intel slot mismatch never blocks NVIDIA's boot service.
        if (plan.NvidiaServiceSpec != null)
        {
            bool nvidiaCanApply = true;
            foreach (string cs in controlSets)
            {
                using var existingSvc = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    $@"{cs}\Services\nvlddmkm",
                    writable: false);
                if (existingSvc != null)
                {
                    string existingImage = existingSvc.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(existingImage) &&
                        !existingImage.EndsWith("nvlddmkm.sys", StringComparison.OrdinalIgnoreCase))
                    {
                        nvidiaCanApply = false;
                        HandleVendorSystemWarning(SR.Gpu_NvidiaServiceKeyOccupiedByOtherDriver(cs,existingImage));
                        break;
                    }
                }
            }

            if (nvidiaCanApply)
            {
                foreach (string cs in controlSets)
                {
                    using var svcKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                        mountedSystemRoot,
                        mountKeyName,
                        $@"{cs}\Services\nvlddmkm");

                    foreach (GpuRegistryValueSpec val in plan.NvidiaServiceSpec.Values)
                    {
                        svcKey.SetValue(val.Name, val.ToRegistryObject(), val.ToRegistryValueKind());
                    }
                    foreach (GpuNvidiaServiceSubkeySpec subkey in plan.NvidiaServiceSpec.Subkeys ?? Array.Empty<GpuNvidiaServiceSubkeySpec>())
                    {
                        using var child = SafeOfflineRegistry.CreateVerifiedSubKey(
                            mountedSystemRoot, mountKeyName, $@"{cs}\Services\nvlddmkm\{subkey.RelativePath}");
                        foreach (GpuRegistryValueSpec val in subkey.Values)
                            child.SetValue(val.Name, val.ToRegistryObject(), val.ToRegistryValueKind());
                    }

                    // Only remove bare-metal DCH marker DCHUVen in active control set.
                    if (cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase) &&
                        svcKey.GetValue("DCHUVen") != null)
                    {
                        svcKey.DeleteValue("DCHUVen", throwOnMissingValue: false);
                    }
                }
            }
        }

        var intelNpuSpecs = plan.IntelNpuRuntimeSpecsOrEmpty;
        bool hasRetiredHostPackages = retiredHostPackages is { Count: > 0 };
        if (plan.IntelRuntimeSpecs.Count > 0 || intelNpuSpecs.Count > 0 || hasRetiredHostPackages)
        {
            static string[] DriverPaths(IEnumerable<string?> paths) => paths
                .OfType<string>().Select(path => path.Trim()).Where(path => path.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

            var gpuDriverPaths = DriverPaths(plan.IntelRuntimeSpecs.Select(spec => spec.LevelZeroDriverPath));
            var npuDriverPaths = DriverPaths(intelNpuSpecs.Select(spec => spec.LevelZeroDriverPath));
            var npuFileNames = npuDriverPaths.Select(Path.GetFileName).OfType<string>()
                .Where(name => name.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existingControlSets = mountedSystemRoot.GetSubKeyNames()
                .Where(name => name.Length == "ControlSet000".Length &&
                    name.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase) && name.TakeLast(3).All(char.IsAsciiDigit));
            foreach (string cs in controlSets.Union(existingControlSets, StringComparer.OrdinalIgnoreCase))
            {
                bool isCurrentCs = cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase);
                string classRoot = $@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}";
                string computeClassRoot = $@"{cs}\Control\Class\{GpuDriverPackageResolver.ComputeAcceleratorClassGuid}";
                const string envSubPath = @"Control\Session Manager\Environment";
                const string variable = "ZE_ENABLE_ALT_DRIVERS";
                if (gpuDriverPaths.Length > 0 || npuDriverPaths.Length > 0)
                {
                    using var environment = SafeOfflineRegistry.CreateVerifiedSubKey(
                        mountedSystemRoot, mountKeyName, $@"{cs}\{envSubPath}");
                    string existing = environment.GetValue(variable, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                    // A partial sync owns only the family it is updating, while also pruning paths from retired packages.
                    var preserved = existing.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                        .Where(path => !(gpuDriverPaths.Length > 0 && IsHostDriverStoreIntelDriver(path)) &&
                                       !(npuDriverPaths.Length > 0 && IsHostDriverStoreIntelNpuDriver(path, npuFileNames)) &&
                                       !IsRetiredHostDriverStorePath(path, retiredHostPackages));
                    var updated = preserved.Union(gpuDriverPaths, StringComparer.OrdinalIgnoreCase)
                        .Union(npuDriverPaths, StringComparer.OrdinalIgnoreCase);
                    environment.SetValue(variable, string.Join(",", updated), RegistryValueKind.String);
                }
                else if (hasRetiredHostPackages)
                {
                    using var environment = SafeOfflineRegistry.OpenVerifiedSubKey(
                        mountedSystemRoot, mountKeyName, $@"{cs}\{envSubPath}", writable: true);
                    if (environment?.GetValue(variable, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string existing &&
                        !string.IsNullOrWhiteSpace(existing))
                    {
                        string[] entries = existing.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                        string[] remaining = entries
                            .Where(path => !IsRetiredHostDriverStorePath(path, retiredHostPackages))
                            .ToArray();
                        if (remaining.Length != entries.Length)
                        {
                            if (remaining.Length == 0)
                                environment.DeleteValue(variable, throwOnMissingValue: false);
                            else
                                environment.SetValue(variable, string.Join(",", remaining), RegistryValueKind.String);
                        }
                    }
                }

                if (gpuDriverPaths.Length > 0)
                    WriteLevelZeroPaths(mountedSystemRoot, mountKeyName, cs, classRoot, plan, compute: false, onWarning);
                else if (hasRetiredHostPackages)
                    PruneRetiredLevelZeroClassPaths(mountedSystemRoot, mountKeyName, classRoot, IsLevelZeroDisplayTarget, retiredHostPackages!, includeStagedPath: false);

                if (npuDriverPaths.Length > 0)
                    WriteLevelZeroPaths(mountedSystemRoot, mountKeyName, cs, computeClassRoot, plan, compute: true, onWarning);
                else if (hasRetiredHostPackages)
                    PruneRetiredLevelZeroClassPaths(mountedSystemRoot, mountKeyName, computeClassRoot, IsLevelZeroComputeTarget, retiredHostPackages!, includeStagedPath: true);

                // The compute runtime reads the host-projected display-class slot even in a headless guest.
                // Never overwrite UserModeDriverName* / UserModeDriverCompiler* on synthetic Hyper-V Video or RdpIdd slots.
                foreach (GpuIntelRuntimeSpec intelSpec in plan.IntelRuntimeSpecs)
                {
                    bool skipSyntheticDisplayUmd = false;
                    using (var existingRuntimeKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                        mountedSystemRoot,
                        mountKeyName,
                        $@"{classRoot}\{intelSpec.DisplayClassSubKeyName}",
                        writable: false))
                    {
                        if (existingRuntimeKey != null)
                        {
                            if (!IsCompatibleIntelRuntimeTarget(existingRuntimeKey))
                            {
                                string conflictMsg = SR.Gpu_IntelDisplaySubkeyOwnedByOtherDriver(cs,intelSpec.DisplayClassSubKeyName);
                                if (isCurrentCs)
                                    HandleVendorSystemWarning(conflictMsg);
                                else
                                    onWarning?.Invoke(SR.Gpu_RegistryEnhancementWarning(conflictMsg));
                                continue;
                            }

                            skipSyntheticDisplayUmd = IsSyntheticNonRenderDisplaySlot(existingRuntimeKey);
                        }
                    }

                    using (var runtimeKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                        mountedSystemRoot,
                        mountKeyName,
                        $@"{classRoot}\{intelSpec.DisplayClassSubKeyName}"))
                    {
                        foreach (GpuRegistryValueSpec val in intelSpec.RuntimeValues)
                        {
                            // Level Zero discovery belongs exclusively to the guest channel binding above.
                            if (val.Name.Equals("LevelZeroDriverPath", StringComparison.OrdinalIgnoreCase) ||
                                val.Name.Equals("LevelZeroStagedDriverPath", StringComparison.OrdinalIgnoreCase)) continue;
                            if (skipSyntheticDisplayUmd && IsIntelUserModeDriverEntryValueName(val.Name))
                                continue;
                            runtimeKey.SetValue(val.Name, val.ToRegistryObject(), val.ToRegistryValueKind());
                        }
                    }
                }
            }
        }

        ApplyVgpuDriverMetadata(mountedSystemRoot, mountKeyName, controlSets, currentControlSet, plan.VgpuMetadataSpecs, onWarning, ref vgpuMetadataUpdatedSlots, guestBuildNumber);
        return vgpuMetadataUpdatedSlots;
    }

    internal static bool HasSystemCustomizations(GpuWindowsMergedPlan plan) =>
        plan.NvidiaServiceSpec != null ||
        plan.IntelRuntimeSpecs.Count > 0 ||
        plan.IntelNpuRuntimeSpecsOrEmpty.Count > 0 ||
        (plan.VgpuMetadataSpecs?.Count ?? 0) > 0;

    private static IReadOnlyCollection<string> GetExistingOfflineControlSetNames(RegistryKey mountedSystemRoot, string mountKeyName)
    {
        string current = GetOfflineCurrentControlSetName(mountedSystemRoot, mountKeyName);
        IReadOnlyCollection<string> candidates = GetOfflineControlSetNames(mountedSystemRoot, mountKeyName);
        var existing = new List<string>(candidates.Count);
        foreach (string candidate in candidates)
        {
            using var csKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candidate, writable: false);
            if (csKey != null)
                existing.Add(candidate);
        }

        // 仅更新离线 Hive 中真实存在的 ControlSet，避免为尚未生成的 LastKnownGood/Default 凭空创建空壳 ControlSet；
        // 若 Hive 连 Current 自身都尚未创建（如极简测试 Hive），保底返回 Current。
        return existing.Count > 0 ? existing : new[] { current };
    }

    private static IReadOnlyCollection<string> GetOfflineControlSetNames(RegistryKey mountedSystemRoot, string mountKeyName)
    {
        var controlSets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            GetOfflineCurrentControlSetName(mountedSystemRoot, mountKeyName)
        };

        using var selectKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, "Select", writable: false);
        foreach (string valueName in new[] { "Default", "LastKnownGood" })
        {
            if (selectKey?.GetValue(valueName) is int num && num > 0)
                controlSets.Add($"ControlSet{num:D3}");
        }

        return controlSets.ToArray();
    }

    internal static string GetOfflineCurrentControlSetName(RegistryKey mountedSystemRoot, string mountKeyName)
    {
        using var selectKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, "Select", writable: false);
        return selectKey?.GetValue("Current") is int num && num > 0
            ? $"ControlSet{num:D3}"
            : "ControlSet001";
    }
}
