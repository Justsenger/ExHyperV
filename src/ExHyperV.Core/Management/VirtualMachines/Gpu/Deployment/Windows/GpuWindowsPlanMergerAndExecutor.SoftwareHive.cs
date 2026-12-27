using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal static partial class GpuWindowsPlanMergerAndExecutor
{
    internal static void ApplySoftwareHivePlan(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        bool ngxFilesVerifiedInGuest,
        bool drsDirectoryPreparedInGuest = true,
        int? guestBuildNumber = null,
        IReadOnlySet<string>? retiredHostPackages = null)
    {
        // Win10（19041 起才有自动镜像，E12 §2）的旧版 MFTEnumEx 不会按 CLSID 对 DisplayClass 与 SOFTWARE\Classes 去重，
        // 若宿主 DisplayClass\MediaFoundation\Transforms\Categories 已声明同分类索引，开机时 dxgkrnl!CopyRegistryKeys
        // 会自动将其镜像至客体 DisplayClass，此时仅保留 SOFTWARE\Classes 下的 CLSID 与 Transforms 元数据（供 CoCreateInstance/MFTGetInfo），
        // 跳过（并清理升级残留的）重复 Categories 索引键，Win11（>= 22000）及 Build 未知路径保持零改动。
        bool skipAdapterClassDuplicateCategories =
            guestBuildNumber.HasValue && guestBuildNumber.Value >= 19041 &&
            guestBuildNumber.Value < Win11MinWindowsBuild;

        // 1. Media Foundation Hardware MFTs (physical Classes vs Classes\Wow6432Node — NEVER Wow6432Node\Classes!).
        //    COM CLSID keys use braced {GUID}, whereas MediaFoundation\Transforms and Categories use bare GUIDs without braces.
        foreach (GpuMftRegistrationSpec mft in plan.MftSpecs)
        {
            string classesPrefix = mft.View == GpuRegistryView.Wow64X86
                ? @"Classes\Wow6432Node"
                : "Classes";
            Guid parsedClsid = Guid.Parse(mft.Clsid);
            string bracedClsid = parsedClsid.ToString("B").ToUpperInvariant();
            string bareClsid = parsedClsid.ToString("D");

            using (var clsidKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                $@"{classesPrefix}\CLSID\{bracedClsid}"))
            {
                clsidKey.SetValue(string.Empty, mft.FriendlyName, RegistryValueKind.String);
            }

            using (var inprocKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                $@"{classesPrefix}\CLSID\{bracedClsid}\InprocServer32"))
            {
                inprocKey.SetValue(string.Empty, mft.GuestDllPath, RegistryValueKind.String);
                if (!string.IsNullOrWhiteSpace(mft.ThreadingModel))
                    inprocKey.SetValue("ThreadingModel", mft.ThreadingModel, RegistryValueKind.String);
            }

            using (var txKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                $@"{classesPrefix}\MediaFoundation\Transforms\{bareClsid}"))
            {
                txKey.SetValue(string.Empty, mft.FriendlyName, RegistryValueKind.String);
                if (mft.MftFlags.HasValue)
                    txKey.SetValue("MFTFlags", mft.MftFlags.Value, RegistryValueKind.DWord);
                if (mft.Attributes is { Length: > 0 } attrs)
                    txKey.SetValue("Attributes", attrs, RegistryValueKind.Binary);
                if (mft.InputTypes is { Length: > 0 } inputs)
                    txKey.SetValue("InputTypes", inputs, RegistryValueKind.Binary);
                if (mft.OutputTypes is { Length: > 0 } outputs)
                    txKey.SetValue("OutputTypes", outputs, RegistryValueKind.Binary);
            }

            foreach (string categoryGuid in mft.CategoryGuids)
            {
                string bareCategory = Guid.Parse(categoryGuid).ToString("D");
                string categorySubPath = $@"{classesPrefix}\MediaFoundation\Transforms\Categories\{bareCategory}";
                if (skipAdapterClassDuplicateCategories &&
                    mft.HasAdapterClassCategory &&
                    mft.HasAdapterClassCategoryFor(categoryGuid))
                {
                    foreach (string duplicateMemberName in new[] { bareClsid, bracedClsid })
                    {
                        using var existingMember = SafeOfflineRegistry.OpenVerifiedSubKey(
                            mountedSoftwareRoot,
                            mountKeyName,
                            $@"{categorySubPath}\{duplicateMemberName}",
                            writable: false);
                        if (existingMember == null)
                            continue;
                        using var categoryKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                            mountedSoftwareRoot,
                            mountKeyName,
                            categorySubPath,
                            writable: true);
                        categoryKey?.DeleteSubKeyTree(duplicateMemberName, throwOnMissingSubKey: false);
                    }
                    continue;
                }

                using var memberKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSoftwareRoot,
                    mountKeyName,
                    $@"{categorySubPath}\{bareClsid}");
            }
        }

        // 2. HardwareMFT policy: enable per view ONLY if corresponding MFT capability is present, preserving explicit 0.
        foreach (GpuRegistryView view in new[] { GpuRegistryView.Native64, GpuRegistryView.Wow64X86 })
        {
            if (!plan.GuestCapabilities.SupportsRegistryView(view)) continue;
            bool hasEncoders = plan.MftSpecs.Any(m => m.View == view && m.IsEncoder);
            bool hasDecoders = plan.MftSpecs.Any(m => m.View == view && m.IsDecoder);
            if (!hasEncoders && !hasDecoders) continue;

            string hwMftPath = view == GpuRegistryView.Wow64X86
                ? @"Wow6432Node\Microsoft\Windows Media Foundation\HardwareMFT"
                : @"Microsoft\Windows Media Foundation\HardwareMFT";

            using var hwMftKey = SafeOfflineRegistry.CreateVerifiedSubKey(mountedSoftwareRoot, mountKeyName, hwMftPath);
            if (hasEncoders && hwMftKey.GetValue("EnableEncoders") == null)
                hwMftKey.SetValue("EnableEncoders", 1, RegistryValueKind.DWord);
            if (hasDecoders && hwMftKey.GetValue("EnableDecoders") == null)
                hwMftKey.SetValue("EnableDecoders", 1, RegistryValueKind.DWord);
        }

        // 3. Khronos Vulkan Drivers & ImplicitLayers (preserve existing user enable/disable DWORD if already present).
        foreach (GpuVulkanManifestSpec vk in plan.VulkanSpecs)
        {
            if (vk.IsVulkanSc && !vk.IsDriverIcd && !vk.IsImplicitLayer)
            {
                // Vulkan SC is an adapter-scoped manifest. It must not be promoted into
                // the host-wide Khronos ICD/layer lists, which may contain third-party layers.
                continue;
            }
            string khronosPrefix = vk.View == GpuRegistryView.Wow64X86 ? @"Wow6432Node\Khronos" : "Khronos";
            // GPU-PV 已通过设备提供这份清单。重复写入全局列表会让 Vulkan 枚举出两份同一显卡。
            // 仅移除旧部署对同一仓库文件写下的启用项，保留禁用项、第三方路径和显式全局注册。
            if (vk.AdapterOnly)
            {
                string expected = Path.Join(@"C:\Windows\System32\HostDriverStore\FileRepository",
                    vk.PackageName, vk.PackageRelativeJsonPath);
                if (vk.GuestJsonPath.Equals(expected, StringComparison.OrdinalIgnoreCase))
                {
                    if (vk.IsDriverIcd) RemoveDuplicate("Drivers");
                    if (vk.IsImplicitLayer) RemoveDuplicate("ImplicitLayers");
                }
                continue;

                void RemoveDuplicate(string subKey)
                {
                    using var key = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSoftwareRoot, mountKeyName,
                        $@"{khronosPrefix}\Vulkan\{subKey}", writable: true);
                    if (key?.GetValue(vk.GuestJsonPath) is 0)
                        key.DeleteValue(vk.GuestJsonPath);
                }
            }
            if (vk.IsDriverIcd)
            {
                using var driversKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSoftwareRoot,
                    mountKeyName,
                    $@"{khronosPrefix}\Vulkan\Drivers");
                if (driversKey.GetValue(vk.GuestJsonPath) is not int)
                    driversKey.SetValue(vk.GuestJsonPath, 0, RegistryValueKind.DWord);
            }

            if (vk.IsImplicitLayer)
            {
                using var layersKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSoftwareRoot,
                    mountKeyName,
                    $@"{khronosPrefix}\Vulkan\ImplicitLayers");
                if (layersKey.GetValue(vk.GuestJsonPath) is not int)
                    layersKey.SetValue(vk.GuestJsonPath, 0, RegistryValueKind.DWord);
            }
        }

        // 4. Khronos OpenCL Vendors (preserve existing user enable/disable DWORD if already present).
        foreach (GpuOpenClIcdSpec ocl in plan.OpenClSpecs)
        {
            string khronosPrefix = ocl.View == GpuRegistryView.Wow64X86 ? @"Wow6432Node\Khronos" : "Khronos";
            using var vendorsKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                $@"{khronosPrefix}\OpenCL\Vendors");
            if (vendorsKey.GetValue(ocl.GuestDllPath) is not int)
                vendorsKey.SetValue(ocl.GuestDllPath, 0, RegistryValueKind.DWord);
        }

        // 4b. 跨版本升级时清理即将退役旧包在全局 Khronos 列表中留下的失效启用项，保留其他在役 GPU、第三方路径及显式禁用项。
        if (retiredHostPackages is { Count: > 0 })
        {
            PruneRetiredKhronosEntries(mountedSoftwareRoot, mountKeyName, plan, retiredHostPackages);
        }

        // 5. NVIDIA NGXCore & DrsPath.
        if (plan.NvidiaNgxSpec != null && ngxFilesVerifiedInGuest)
        {
            using var ngxKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                @"NVIDIA Corporation\Global\NGXCore");
            ngxKey.SetValue("FullPath", plan.NvidiaNgxSpec.GuestPackagePath, RegistryValueKind.String);
            ngxKey.SetValue("Installed", 1, RegistryValueKind.DWord);
        }

        if (plan.NvidiaDrsSpec != null && drsDirectoryPreparedInGuest)
        {
            using var drsKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                @"NVIDIA Corporation\Global\DrsPath");
            drsKey.SetValue("NVDRS_GOLD_PATH", plan.NvidiaDrsSpec.GoldPath, RegistryValueKind.String);
            drsKey.SetValue("NVDRS_PATH", plan.NvidiaDrsSpec.DrsDataPath, RegistryValueKind.String);
        }

        // 6. Intel Media Delivery Framework (CM Runtime) DriverStorePath under Classes\[Wow6432Node\]CLSID\{EB3C4B33-...}\MDF.
        if (plan.IntelMdfSpecs is { Count: > 0 })
        {
            const string mdfClsidSubPath = @"CLSID\{EB3C4B33-C93C-4A5C-91DE-43FDB945FF80}\MDF";
            foreach (GpuIntelMdfSpec mdf in plan.IntelMdfSpecs)
            {
                if (!plan.GuestCapabilities.SupportsRegistryView(mdf.View)) continue;
                string classesPrefix = mdf.View == GpuRegistryView.Wow64X86
                    ? @"Classes\Wow6432Node"
                    : "Classes";
                using var mdfKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSoftwareRoot,
                    mountKeyName,
                    $@"{classesPrefix}\{mdfClsidSubPath}");
                mdfKey.SetValue("DriverStorePath", mdf.GuestPackagePath, RegistryValueKind.String);
            }
        }
    }

    internal static bool HasSoftwareCustomizations(GpuWindowsMergedPlan plan) =>
        plan.MftSpecs.Count > 0 ||
        plan.VulkanSpecs.Count > 0 ||
        plan.OpenClSpecs.Count > 0 ||
        plan.NvidiaNgxSpec != null ||
        plan.NvidiaDrsSpec != null ||
        plan.IntelMdfSpecs is { Count: > 0 };

    private static void PruneRetiredKhronosEntries(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        IReadOnlySet<string> retiredHostPackages)
    {
        const string hostRepoPrefix = @"C:\Windows\System32\HostDriverStore\FileRepository\";
        var activeVkDrivers = plan.VulkanSpecs
            .Where(v => v.IsDriverIcd && !v.AdapterOnly && !v.IsVulkanSc)
            .Select(v => $"{v.View}|{v.GuestJsonPath}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeVkLayers = plan.VulkanSpecs
            .Where(v => v.IsImplicitLayer && !v.AdapterOnly && !v.IsVulkanSc)
            .Select(v => $"{v.View}|{v.GuestJsonPath}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var activeOpenCl = plan.OpenClSpecs
            .Select(o => $"{o.View}|{o.GuestDllPath}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        void PruneKey(GpuRegistryView view, string subPath, HashSet<string> activePaths)
        {
            using var key = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSoftwareRoot, mountKeyName, subPath, writable: true);
            if (key == null) return;
            foreach (string valueName in key.GetValueNames())
            {
                if (activePaths.Contains($"{view}|{valueName}")) continue;
                if (key.GetValue(valueName) is not 0) continue;
                string normalized = valueName.Trim().Replace('/', '\\');
                if (!normalized.StartsWith(hostRepoPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                string tail = normalized[hostRepoPrefix.Length..];
                int sep = tail.IndexOf('\\');
                if (sep <= 0) continue;
                string pkgName = tail[..sep];
                if (retiredHostPackages.Contains(pkgName))
                    key.DeleteValue(valueName, throwOnMissingValue: false);
            }
        }

        foreach (GpuRegistryView view in new[] { GpuRegistryView.Native64, GpuRegistryView.Wow64X86 })
        {
            if (!plan.GuestCapabilities.SupportsRegistryView(view)) continue;
            string khronosPrefix = view == GpuRegistryView.Wow64X86 ? @"Wow6432Node\Khronos" : "Khronos";
            PruneKey(view, $@"{khronosPrefix}\Vulkan\Drivers", activeVkDrivers);
            PruneKey(view, $@"{khronosPrefix}\Vulkan\ImplicitLayers", activeVkLayers);
            PruneKey(view, $@"{khronosPrefix}\OpenCL\Vendors", activeOpenCl);
        }
    }
}
