using System.Diagnostics;
using System.ComponentModel;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Services;

/// <summary>
/// 在写入前合并多卡计划、校验单实例冲突并按来宾能力确定性地执行文件与双离线 Hive 定制。
/// </summary>
internal static class GpuWindowsPlanMergerAndExecutor
{
    internal static GpuWindowsMergedPlan MergePlans(
        GuestWindowsCapabilities guestCapabilities,
        IReadOnlyList<GpuWindowsVendorPlan> vendorPlans)
    {
        ArgumentNullException.ThrowIfNull(guestCapabilities);
        ArgumentNullException.ThrowIfNull(vendorPlans);

        // Canonicalize cross-GPU plan ordering so [Intel, Nvidia] and [Nvidia, Intel] produce identical merged plans
        // while preserving intra-plan rule ordering.
        List<GpuWindowsVendorPlan> orderedPlans = vendorPlans
            .OrderBy(p => p.PackagePlan.PrimaryPackageName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.PackagePlan.Vendor)
            .ThenBy(p => p.PackagePlan.DisplayClassSubKeyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => string.Join(",", p.PackagePlan.PackageNames.OrderBy(n => n, StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase)
            .ToList();

        // 1. Validate & merge singleton NVIDIA kernel service bootstrap.
        GpuNvidiaServiceSpec? mergedNvidiaService = null;
        string? mergedNvidiaImagePath = null;
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            if (plan.NvidiaServiceSpec == null) continue;
            string? imagePath = plan.NvidiaServiceSpec.Values
                .FirstOrDefault(v => v.Name.Equals("ImagePath", StringComparison.OrdinalIgnoreCase))
                ?.StringValue;
            if (mergedNvidiaService == null)
            {
                mergedNvidiaService = plan.NvidiaServiceSpec;
                mergedNvidiaImagePath = imagePath;
            }
            else if (!string.Equals(mergedNvidiaImagePath, imagePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    SR.Gpu_NvidiaMultiGpuKernelDriverConflict(mergedNvidiaImagePath,imagePath));
            }
        }

        // 2. Validate & merge NVIDIA NGXCore singleton.
        GpuNvidiaNgxSpec? mergedNgx = null;
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            if (plan.NvidiaNgxSpec == null) continue;
            if (mergedNgx == null)
            {
                mergedNgx = plan.NvidiaNgxSpec;
            }
            else if (!string.Equals(mergedNgx.GuestPackagePath, plan.NvidiaNgxSpec.GuestPackagePath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    SR.Gpu_NvidiaMultiGpuNgxCorePathConflict(mergedNgx.GuestPackagePath,plan.NvidiaNgxSpec.GuestPackagePath));
            }
        }

        // 3. Validate & merge NVIDIA DrsPath singleton.
        GpuNvidiaDrsSpec? mergedDrs = orderedPlans.Select(p => p.NvidiaDrsSpec).FirstOrDefault(d => d != null);

        // Merge Intel runtime values by display-class slot and MDF COM paths by registry view.
        var intelBySubKey = new Dictionary<string, GpuIntelRuntimeSpec>(StringComparer.OrdinalIgnoreCase);
        var intelMdfByView = new Dictionary<GpuRegistryView, GpuIntelMdfSpec>();
        var vgpuMetadata = new List<GpuVgpuDriverMetadataSpec>();
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            vgpuMetadata.AddRange(plan.VgpuMetadataSpecs ?? Array.Empty<GpuVgpuDriverMetadataSpec>());
            if (plan.IntelMdfSpecs != null)
            {
                foreach (GpuIntelMdfSpec mdf in plan.IntelMdfSpecs)
                {
                    if (!guestCapabilities.SupportsRegistryView(mdf.View)) continue;
                    if (!PeArchitectureInspector.MatchesRegistryView(mdf.BinaryArchitecture, guestCapabilities.NativeArchitecture, mdf.View))
                        continue;

                    if (intelMdfByView.TryGetValue(mdf.View, out var existingMdf))
                    {
                        if (!string.Equals(existingMdf.GuestPackagePath, mdf.GuestPackagePath, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidOperationException(
                                SR.Gpu_IntelMultiGpuMdfPathConflict(mdf.View,existingMdf.GuestPackagePath,mdf.GuestPackagePath));
                        }
                    }
                    else
                    {
                        intelMdfByView[mdf.View] = mdf;
                    }
                }
            }

            if (plan.IntelRuntimeSpec == null) continue;
            GpuIntelRuntimeSpec spec = plan.IntelRuntimeSpec;
            if (intelBySubKey.TryGetValue(spec.DisplayClassSubKeyName, out var prevIntel))
            {
                string prevSummary = string.Join("|", prevIntel.RuntimeValues.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(FormatRegistryValuePayload));
                string nextSummary = string.Join("|", spec.RuntimeValues.OrderBy(v => v.Name, StringComparer.OrdinalIgnoreCase).Select(FormatRegistryValuePayload));
                if (!string.Equals(prevSummary, nextSummary, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(prevIntel.LevelZeroDriverPath, spec.LevelZeroDriverPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(SR.Gpu_IntelMultiGpuRuntimeConflict(spec.DisplayClassSubKeyName));
            }
            else
            {
                intelBySubKey[spec.DisplayClassSubKeyName] = spec;
            }
        }

        // 5. Filter & merge MFTs by guest view & architecture, detecting CLSID collisions.
        var mftByViewAndClsid = new Dictionary<string, GpuMftRegistrationSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            foreach (GpuMftRegistrationSpec mft in plan.MftSpecs)
            {
                if (!guestCapabilities.SupportsRegistryView(mft.View)) continue;
                if (!PeArchitectureInspector.MatchesRegistryView(mft.BinaryArchitecture, guestCapabilities.NativeArchitecture, mft.View))
                    continue;

                string key = $"{mft.View}|{mft.Clsid}";
                if (mftByViewAndClsid.TryGetValue(key, out var existingMft))
                {
                    if (!string.Equals(existingMft.GuestDllPath, mft.GuestDllPath, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            SR.Gpu_DriverPackageMftClsidConflict(mft.View,mft.Clsid,existingMft.GuestDllPath,mft.GuestDllPath));
                    }

                    string[] mergedCategories = existingMft.CategoryGuids
                        .Concat(mft.CategoryGuids)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    string[] mergedAdapterClassCategories = existingMft.AdapterClassCategoryGuids
                        .Concat(mft.AdapterClassCategoryGuids)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                    mftByViewAndClsid[key] = new GpuMftRegistrationSpec(
                        existingMft.View,
                        existingMft.Clsid,
                        string.IsNullOrWhiteSpace(existingMft.FriendlyName) ? mft.FriendlyName : existingMft.FriendlyName,
                        existingMft.PackageName,
                        existingMft.PackageRelativeDllPath,
                        existingMft.GuestDllPath,
                        existingMft.BinaryArchitecture,
                        existingMft.ThreadingModel ?? mft.ThreadingModel,
                        existingMft.MftFlags ?? mft.MftFlags,
                        existingMft.Attributes is { Length: > 0 } ? existingMft.Attributes : mft.Attributes,
                        existingMft.InputTypes is { Length: > 0 } ? existingMft.InputTypes : mft.InputTypes,
                        existingMft.OutputTypes is { Length: > 0 } ? existingMft.OutputTypes : mft.OutputTypes,
                        mergedCategories,
                        existingMft.IsEncoder || mft.IsEncoder,
                        existingMft.IsDecoder || mft.IsDecoder,
                        mergedAdapterClassCategories);
                }
                else
                {
                    mftByViewAndClsid[key] = mft;
                }
            }
        }

        // 6. Filter & merge Vulkan & OpenCL registrations (distinct value names coexist cleanly across multi-GPU).
        var vulkanByViewAndPath = new Dictionary<string, GpuVulkanManifestSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            foreach (GpuVulkanManifestSpec vk in plan.VulkanSpecs)
            {
                if (!guestCapabilities.SupportsRegistryView(vk.View)) continue;
                if (!PeArchitectureInspector.MatchesRegistryView(vk.BinaryArchitecture, guestCapabilities.NativeArchitecture, vk.View))
                    continue;

                string key = $"{(vk.IsVulkanSc ? "VKSC" : "VK")}|{vk.View}|{vk.GuestJsonPath}";
                if (vulkanByViewAndPath.TryGetValue(key, out var prevVk))
                {
                    vulkanByViewAndPath[key] = prevVk with
                    {
                        IsDriverIcd = vk.IsVulkanSc ? false : (prevVk.IsDriverIcd || vk.IsDriverIcd),
                        IsImplicitLayer = vk.IsVulkanSc ? false : (prevVk.IsImplicitLayer || vk.IsImplicitLayer),
                        IsVulkanSc = prevVk.IsVulkanSc || vk.IsVulkanSc
                    };
                }
                else
                {
                    vulkanByViewAndPath[key] = vk;
                }
            }
        }

        var openClByViewAndPath = new Dictionary<string, GpuOpenClIcdSpec>(StringComparer.OrdinalIgnoreCase);
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            foreach (GpuOpenClIcdSpec ocl in plan.OpenClSpecs)
            {
                if (!guestCapabilities.SupportsRegistryView(ocl.View)) continue;
                if (!PeArchitectureInspector.MatchesRegistryView(ocl.BinaryArchitecture, guestCapabilities.NativeArchitecture, ocl.View))
                    continue;

                string key = $"{ocl.View}|{ocl.GuestDllPath}";
                openClByViewAndPath[key] = ocl;
            }
        }

        // 7. Filter file promotions by GuestWindowsCapabilities, protect shared guest redistributables from driver CopyToVm* overwrites,
        //    keep any destination touched by CopyToVm* materialized as a read-only physical copy (so guest dxgkrnl!DxgkpPopulateFile
        //    can never traverse a symlink via ZwDeleteFile and delete files inside HostDriverStore),
        //    and deterministically resolve multi-GPU shared targets (e.g., System32\vulkan-1.dll, OpenCL.dll) so GPU order never changes the winning binary.
        var allBoundRules = new List<GpuBoundFilePromotion>();
        var physicalCopyDestinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            foreach (GpuFilePromotionRule regRule in plan.RegistryFileRules)
            {
                if (guestCapabilities.SupportsTargetSubDir(regRule.TargetSubDir))
                {
                    physicalCopyDestinations.Add(NormalizeDestinationKey(regRule.TargetSubDir, regRule.TargetName));
                    allBoundRules.Add(new GpuBoundFilePromotion(
                        plan.PackagePlan,
                        ClampProtectedRedistributableMode(regRule with { UsePhysicalCopy = true })));
                }
            }

            foreach (GpuFilePromotionRule vendorRule in plan.VendorFileRules)
            {
                if (guestCapabilities.SupportsTargetSubDir(vendorRule.TargetSubDir))
                {
                    if (vendorRule.UsePhysicalCopy)
                        physicalCopyDestinations.Add(NormalizeDestinationKey(vendorRule.TargetSubDir, vendorRule.TargetName));
                    allBoundRules.Add(new GpuBoundFilePromotion(plan.PackagePlan, ClampProtectedRedistributableMode(vendorRule)));
                }
            }
        }

        IReadOnlyList<GpuBoundFilePromotion> resolvedPromotions = ResolveSharedTargetWinners(
            guestCapabilities,
            allBoundRules,
            physicalCopyDestinations);

        return new GpuWindowsMergedPlan(
            guestCapabilities,
            resolvedPromotions,
            mergedNvidiaService,
            intelBySubKey.Values.OrderBy(i => i.DisplayClassSubKeyName, StringComparer.OrdinalIgnoreCase).ToArray(),
            mftByViewAndClsid.Values.OrderBy(m => m.View).ThenBy(m => m.Clsid, StringComparer.OrdinalIgnoreCase).ToArray(),
            vulkanByViewAndPath.Values.OrderBy(v => v.View).ThenBy(v => v.GuestJsonPath, StringComparer.OrdinalIgnoreCase).ToArray(),
            openClByViewAndPath.Values.OrderBy(o => o.View).ThenBy(o => o.GuestDllPath, StringComparer.OrdinalIgnoreCase).ToArray(),
            mergedNgx,
            mergedDrs,
            intelMdfByView.Values.OrderBy(m => m.View).ToArray(),
            vgpuMetadata
                .GroupBy(x => $"{x.PartitionChannelGuid ?? string.Empty}|{x.HostInstanceId ?? string.Empty}|{x.Vendor}|{x.PrimaryPackageName}|{x.DriverVersion}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToArray());
    }

    private static readonly HashSet<string> ProtectedGuestRedistributableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msvcp140.dll",
        "vcruntime140.dll",
        "vcruntime140_1.dll"
    };

    private static GpuFilePromotionRule ClampProtectedRedistributableMode(GpuFilePromotionRule rule)
    {
        string normSubDir = rule.TargetSubDir.Trim().Replace('/', '\\').Trim('\\');
        if ((normSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) ||
             normSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) ||
             normSubDir.Equals("SyChpe32", StringComparison.OrdinalIgnoreCase)) &&
            ProtectedGuestRedistributableNames.Contains(rule.TargetName) &&
            rule.Mode != GpuFilePromotionMode.PreserveExisting)
        {
            return rule with { Mode = GpuFilePromotionMode.PreserveExisting };
        }

        return rule;
    }

    private static string FormatRegistryValuePayload(GpuRegistryValueSpec spec)
    {
        string multi = spec.MultiStringValue != null ? string.Join("\u001F", spec.MultiStringValue) : string.Empty;
        string bin = spec.BinaryValue != null ? Convert.ToHexString(spec.BinaryValue) : string.Empty;
        return $"{spec.Name}:{spec.Kind}:{spec.StringValue}:{spec.DwordValue}:{multi}:{bin}";
    }

    private static string CanonicalPackageScopeKey(GpuBoundFilePromotion item)
    {
        IEnumerable<string> scopes = item.Rule.PreferredPackageNames ?? item.PackagePlan.PackageNames;
        return $"{item.PackagePlan.PrimaryPackageName}[{string.Join(",", scopes.OrderBy(s => s, StringComparer.OrdinalIgnoreCase))}]";
    }

    private static string NormalizeDestinationKey(string targetSubDir, string targetName)
    {
        string subDir = targetSubDir.Trim().Replace('/', '\\').Trim('\\');
        string target = targetName.Trim().Replace('/', '\\').Trim('\\');
        return $@"{subDir}\{target}";
    }

    private static IReadOnlyList<GpuBoundFilePromotion> ResolveSharedTargetWinners(
        GuestWindowsCapabilities guestCapabilities,
        IReadOnlyList<GpuBoundFilePromotion> candidates,
        IReadOnlySet<string> physicalCopyDestinations)
    {
        // Within a single package scope, CopyToVm* registry rules run before fixed vendor rules; preserve that intra-plan order
        // unless multiple distinct package scopes compete for the exact same destination path.
        var byDestination = new Dictionary<string, List<GpuBoundFilePromotion>>(StringComparer.OrdinalIgnoreCase);
        var destinationOrder = new List<string>();

        foreach (GpuBoundFilePromotion item in candidates)
        {
            string destKey = NormalizeDestinationKey(item.Rule.TargetSubDir, item.Rule.TargetName);
            if (!byDestination.TryGetValue(destKey, out var group))
            {
                group = new List<GpuBoundFilePromotion>();
                byDestination[destKey] = group;
                destinationOrder.Add(destKey);
            }
            group.Add(item);
        }

        var finalList = new List<GpuBoundFilePromotion>(destinationOrder.Count);
        foreach (string destKey in destinationOrder)
        {
            bool requirePhysicalCopy = physicalCopyDestinations.Contains(destKey);
            List<GpuBoundFilePromotion> group = byDestination[destKey];
            if (group.Count == 1)
            {
                GpuBoundFilePromotion single = group[0];
                finalList.Add(requirePhysicalCopy && !single.Rule.UsePhysicalCopy
                    ? single with { Rule = single.Rule with { UsePhysicalCopy = true } }
                    : single);
                continue;
            }

            bool crossPackageCompetition = group
                .Select(CanonicalPackageScopeKey)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Skip(1)
                .Any();

            if (!crossPackageCompetition)
            {
                // Same package & scope (e.g. CopyToVmWhenNewer followed by fixed vendor rule, or dual identical GPUs):
                // deduplicate identical (PackageScope, SourceName, Mode, RequirePreferredPackage) while preserving intra-package rule order.
                var seenIntra = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (GpuBoundFilePromotion item in group)
                {
                    if (seenIntra.Add($"{CanonicalPackageScopeKey(item)}|{item.Rule.SourceName}|{item.Rule.Mode}|{item.Rule.RequirePreferredPackage}"))
                    {
                        finalList.Add(requirePhysicalCopy && !item.Rule.UsePhysicalCopy
                            ? item with { Rule = item.Rule with { UsePhysicalCopy = true } }
                            : item);
                    }
                }
                continue;
            }

            // Multiple GPUs compete for the same shared destination (e.g., vulkan-1.dll or OpenCL.dll):
            // exclude PE-architecture-mismatched candidates, then deterministically select highest FileVersion -> LastWriteTimeUtc -> canonical scope.
            GpuBoundFilePromotion? best = null;
            FileInfo? bestFile = null;
            string? bestPkgName = null;
            string? bestPkgRelativePath = null;
            var eligibleModes = new List<GpuFilePromotionMode>(group.Count);
            foreach (GpuBoundFilePromotion cand in group)
            {
                var resolved = TryFindSingleHostSourceFile(cand);
                if (resolved == null) continue;
                if (!guestCapabilities.MatchesTargetSubDirBinaryArchitecture(cand.Rule.TargetSubDir, resolved.Value.File.FullName))
                    continue;
                eligibleModes.Add(cand.Rule.Mode);
                if (best == null || CompareHostFilesDeterministically(resolved.Value.File, bestFile!, cand, best) > 0)
                {
                    best = cand;
                    bestFile = resolved.Value.File;
                    bestPkgName = resolved.Value.PackageName;
                    bestPkgRelativePath = resolved.Value.PackageRelativePath;
                }
            }

            if (best != null && bestPkgName != null && bestPkgRelativePath != null)
            {
                // Aggregate highest promotion strength across eligible competing candidates only, preserving PreserveExisting when all eligible competitors request it.
                GpuFilePromotionMode winnerMode = eligibleModes.Contains(GpuFilePromotionMode.Overwrite)
                    ? GpuFilePromotionMode.Overwrite
                    : eligibleModes.Contains(GpuFilePromotionMode.WhenNewer)
                        ? GpuFilePromotionMode.WhenNewer
                        : GpuFilePromotionMode.PreserveExisting;
                finalList.Add(best with
                {
                    Rule = ClampProtectedRedistributableMode(best.Rule with
                    {
                        SourceName = bestPkgRelativePath,
                        Mode = winnerMode,
                        PreferredPackageNames = new[] { bestPkgName },
                        RequirePreferredPackage = true,
                        UsePhysicalCopy = requirePhysicalCopy || best.Rule.UsePhysicalCopy
                    })
                });
            }
            else
            {
                Tools.CoreDiagnostics.Report("SharedPromotionNoEligibleHostCandidate", details: destKey);
            }
        }

        return finalList;
    }

    private static (FileInfo File, string PackageName, string PackageRelativePath)? TryFindSingleHostSourceFile(GpuBoundFilePromotion item)
    {
        try
        {
            IReadOnlyCollection<string> scopes = item.Rule.PreferredPackageNames ?? item.PackagePlan.PackageNames;
            string normalized = item.Rule.SourceName.Replace('/', Path.DirectorySeparatorChar);
            string relDir = Path.GetDirectoryName(normalized) ?? string.Empty;
            string pattern = Path.GetFileName(normalized);
            var matches = new List<(FileInfo File, string PackageName, string PackageRelativePath)>();

            foreach (string pkg in scopes)
            {
                if (string.IsNullOrWhiteSpace(pkg) || Path.GetFileName(pkg) != pkg) continue;
                string pkgRoot = Path.Combine(item.PackagePlan.HostFileRepository, pkg);
                if (!Directory.Exists(pkgRoot) || (File.GetAttributes(pkgRoot) & FileAttributes.ReparsePoint) != 0)
                    continue;
                string searchDir = Path.Combine(pkgRoot, relDir);
                if (!Directory.Exists(searchDir) || (File.GetAttributes(searchDir) & FileAttributes.ReparsePoint) != 0)
                    continue;
                string fullPkgRoot = Path.GetFullPath(pkgRoot).TrimEnd(Path.DirectorySeparatorChar);
                string fullSearchDir = Path.GetFullPath(searchDir);
                if (!fullSearchDir.Equals(fullPkgRoot, StringComparison.OrdinalIgnoreCase) &&
                    !fullSearchDir.StartsWith(fullPkgRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    continue;
                foreach (FileInfo f in new DirectoryInfo(searchDir).GetFiles(
                    pattern,
                    new EnumerationOptions
                    {
                        MatchCasing = MatchCasing.CaseInsensitive,
                        RecurseSubdirectories = string.IsNullOrEmpty(relDir),
                        AttributesToSkip = FileAttributes.ReparsePoint,
                        IgnoreInaccessible = true
                    }))
                {
                    string relInPkg = Path.GetRelativePath(pkgRoot, f.FullName);
                    if (!relInPkg.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relInPkg))
                        matches.Add((f, pkg, relInPkg));
                }
            }

            return matches.Count == 1 ? matches[0] : null;
        }
        catch
        {
            return null;
        }
    }

    private static int CompareHostFilesDeterministically(
        FileInfo leftFile,
        FileInfo rightFile,
        GpuBoundFilePromotion leftRule,
        GpuBoundFilePromotion rightRule)
    {
        string ext = leftFile.Extension;
        if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) ||
            ext.Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                FileVersionInfo lv = FileVersionInfo.GetVersionInfo(leftFile.FullName);
                FileVersionInfo rv = FileVersionInfo.GetVersionInfo(rightFile.FullName);
                int cmp = lv.FileMajorPart.CompareTo(rv.FileMajorPart);
                if (cmp != 0) return cmp;
                cmp = lv.FileMinorPart.CompareTo(rv.FileMinorPart);
                if (cmp != 0) return cmp;
                cmp = lv.FileBuildPart.CompareTo(rv.FileBuildPart);
                if (cmp != 0) return cmp;
                cmp = lv.FilePrivatePart.CompareTo(rv.FilePrivatePart);
                if (cmp != 0) return cmp;
            }
            catch
            {
                // Fall back to timestamp and canonical path tie-breaker.
            }
        }

        int timeCmp = leftFile.LastWriteTimeUtc.CompareTo(rightFile.LastWriteTimeUtc);
        if (timeCmp != 0) return timeCmp;

        return StringComparer.OrdinalIgnoreCase.Compare(
            $"{leftRule.PackagePlan.PrimaryPackageName}|{leftFile.FullName}",
            $"{rightRule.PackagePlan.PrimaryPackageName}|{rightFile.FullName}");
    }

    internal static int ApplySystemHivePlan(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        Action<string>? onWarning = null)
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

        if (plan.IntelRuntimeSpecs.Count > 0)
        {
        var driverPaths = plan.IntelRuntimeSpecs
            .Select(spec => spec.LevelZeroDriverPath?.Trim())
            .OfType<string>()
            .Where(path => path.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var existingControlSets = mountedSystemRoot.GetSubKeyNames()
            .Where(name => name.Length == "ControlSet000".Length &&
                name.StartsWith("ControlSet", StringComparison.OrdinalIgnoreCase) && name.TakeLast(3).All(char.IsAsciiDigit));
        foreach (string cs in controlSets.Union(existingControlSets, StringComparer.OrdinalIgnoreCase))
        {
            bool isCurrentCs = cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase);
            string classRoot = $@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}";
            if (driverPaths.Length > 0)
            {
                using var environment = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSystemRoot, mountKeyName, $@"{cs}\Control\Session Manager\Environment");
                const string variable = "ZE_ENABLE_ALT_DRIVERS";
                string existing = environment.GetValue(variable, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "";
                var customPaths = existing.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Where(path => !IsHostDriverStoreIntelDriver(path));
                environment.SetValue(variable, string.Join(",", customPaths.Union(driverPaths, StringComparer.OrdinalIgnoreCase)), RegistryValueKind.String);
                WriteLevelZeroDisplayPaths(mountedSystemRoot, mountKeyName, classRoot, plan.IntelRuntimeSpecs, driverPaths[0]);
            }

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
                        if (skipSyntheticDisplayUmd && IsIntelUserModeDriverEntryValueName(val.Name))
                            continue;
                        runtimeKey.SetValue(val.Name, val.ToRegistryObject(), val.ToRegistryValueKind());
                    }
                }
            }
        }
        }

        ApplyVgpuDriverMetadata(mountedSystemRoot, mountKeyName, controlSets, currentControlSet, plan.VgpuMetadataSpecs, onWarning, ref vgpuMetadataUpdatedSlots);
        return vgpuMetadataUpdatedSlots;
    }

    private const string VmbusVpciBusGuid = "{44c4f61d-4444-4400-9d52-802e27ede19f}";
    private const string DeviceDriverPropSetGuid = "{a8b865dd-2e3d-4094-ad97-e593a70c75d6}";
    private const uint RegSzType = 1u;
    private const uint RegBinaryType = 3u;
    private const uint DevPropTypeFileTime = 0xFFFF0010u;
    private const uint DevPropTypeString = 0xFFFF0012u;
    private static readonly Regex DriverSlotRegex = new(
        $"^\\{{{Regex.Escape(GpuDriverPromotionBuilder.DisplayClassGuid.Trim('{', '}'))}\\}}\\\\(?<slot>[0-9]{{4}})$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex VpciSerialRegex = new(
        @"\bSerial\s+(?<serial>[0-9]+)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly record struct SavedRawRegistryValue(
        string ParentPath,
        string? ChildKeyName,
        string ValueName,
        bool ExistedBefore,
        bool ChildKeyExistedBefore,
        uint OriginalType,
        byte[] OriginalData);

    private static void ApplyVgpuDriverMetadata(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        IReadOnlyCollection<string> controlSets,
        string currentControlSet,
        IReadOnlyList<GpuVgpuDriverMetadataSpec>? metadataSpecs,
        Action<string>? onWarning,
        ref int updatedCurrentControlSetSlots)
    {
        if (metadataSpecs is not { Count: > 0 })
            return;

        foreach (string cs in controlSets)
        {
            bool isCurrentCs = cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase);
            var claimedSlots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimedInstances = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var resolvedTargets = new List<(GpuVgpuDriverMetadataSpec Spec, string InstancePath, string ClassPath, string PropertiesPath, string Slot)>();

            bool anyChannelGuided = metadataSpecs.Any(s => !string.IsNullOrWhiteSpace(s.PartitionChannelGuid));
            if (anyChannelGuided)
            {
                foreach (GpuVgpuDriverMetadataSpec spec in metadataSpecs)
                {
                    if (string.IsNullOrWhiteSpace(spec.PartitionChannelGuid) ||
                        !Guid.TryParse(spec.PartitionChannelGuid.Trim(), out Guid channelGuid))
                    {
                        onWarning?.Invoke(SR.Gpu_PartitionChannelGuidMissingWarning(spec.PrimaryPackageName));
                        continue;
                    }

                    if (!TryResolveVgpuTargetByChannelGuid(
                            mountedSystemRoot,
                            mountKeyName,
                            cs,
                            channelGuid,
                            onWarning,
                            out string instancePath,
                            out string classPath,
                            out string propertiesPath,
                            out string slot))
                    {
                        continue;
                    }

                    if (!claimedInstances.Add(instancePath) || !claimedSlots.Add(slot))
                    {
                        onWarning?.Invoke(SR.Gpu_GuestDisplaySlotConflictWarning(cs,slot));
                        resolvedTargets.RemoveAll(t => t.Slot.Equals(slot, StringComparison.OrdinalIgnoreCase));
                        continue;
                    }

                    resolvedTargets.Add((spec, instancePath, classPath, propertiesPath, slot));
                }
            }
            else if (metadataSpecs.Count == 1)
            {
                // Single-GPU offline unit/synthetic path without VMBus channel context: only apply if there is uniquely ONE vrd.inf VEN_1414&DEV_008E instance.
                if (TryResolveUniqueChannelLessVgpuTarget(
                        mountedSystemRoot,
                        mountKeyName,
                        cs,
                        onWarning,
                        out string instancePath,
                        out string classPath,
                        out string propertiesPath,
                        out string slot))
                {
                    resolvedTargets.Add((metadataSpecs[0], instancePath, classPath, propertiesPath, slot));
                }
            }
            else
            {
                onWarning?.Invoke(SR.Gpu_MultiGpuVmbusGuidMissingWarning(cs));
                continue;
            }

            foreach (var target in resolvedTargets)
            {
                if (TryApplyFiveVgpuValuesAtomically(
                        mountedSystemRoot,
                        mountKeyName,
                        target.ClassPath,
                        target.PropertiesPath,
                        target.InstancePath,
                        target.Spec,
                        onWarning) && isCurrentCs)
                {
                    updatedCurrentControlSetSlots++;
                }
            }
        }
    }

    private static bool TryResolveVgpuTargetByChannelGuid(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        Guid channelGuid,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        string vmbusBusPath = $@"{cs}\Enum\VMBUS\{VmbusVpciBusGuid}";
        using RegistryKey? vmbusBusKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, vmbusBusPath, writable: false);
        if (vmbusBusKey == null)
            return false; // Pending guest first-boot enumeration.

        string bracedGuid = channelGuid.ToString("B");
        string bareGuid = channelGuid.ToString("D");
        string[] matchingVmbusNodes = vmbusBusKey.GetSubKeyNames()
            .Where(name =>
                name.Equals(bracedGuid, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(bareGuid, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("&" + bracedGuid, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("&" + bareGuid, StringComparison.OrdinalIgnoreCase))
            .ToArray();

        if (matchingVmbusNodes.Length == 0)
            return false; // Pending enumeration for this channel.
        if (matchingVmbusNodes.Length > 1)
        {
            onWarning?.Invoke(SR.Gpu_VmbusChannelDuplicateNodesWarning(bracedGuid,cs));
            return false;
        }

        using RegistryKey? vmbusInst = SafeOfflineRegistry.OpenVerifiedSubKey(
            mountedSystemRoot, mountKeyName, $@"{vmbusBusPath}\{matchingVmbusNodes[0]}", writable: false);
        string parentIdPrefix = (vmbusInst?.GetValue("ParentIdPrefix", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(parentIdPrefix))
            return false;

        using RegistryKey? pciRoot = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI", writable: false);
        if (pciRoot == null)
            return false;

        uint expectedSerial = BitConverter.ToUInt32(channelGuid.ToByteArray(), 0);
        var matchedPciPaths = new List<string>();
        foreach (string devName in pciRoot.GetSubKeyNames().Where(n => n.StartsWith("VEN_1414&DEV_008E", StringComparison.OrdinalIgnoreCase)))
        {
            using RegistryKey? devKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI\{devName}", writable: false);
            if (devKey == null) continue;
            foreach (string instName in devKey.GetSubKeyNames())
            {
                if (!instName.Equals($"{parentIdPrefix}&0", StringComparison.OrdinalIgnoreCase) &&
                    !instName.StartsWith($"{parentIdPrefix}&", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string candPath = $@"{cs}\Enum\PCI\{devName}\{instName}";
                using RegistryKey? candInst = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candPath, writable: false);
                if (candInst == null) continue;

                // Optional cross-check on Virtual PCI Bus Slot Serial when LocationInformation is present.
                string locInfo = candInst.GetValue("LocationInformation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
                Match serialMatch = VpciSerialRegex.Match(locInfo);
                if (serialMatch.Success && uint.TryParse(serialMatch.Groups["serial"].Value, out uint parsedSerial) && parsedSerial != expectedSerial)
                {
                    onWarning?.Invoke(SR.Gpu_VpciSlotChannelMismatchWarning(parsedSerial, bracedGuid, expectedSerial, candPath));
                    continue;
                }

                matchedPciPaths.Add(candPath);
            }
        }

        if (matchedPciPaths.Count == 0)
            return false;
        if (matchedPciPaths.Count > 1)
        {
            onWarning?.Invoke(SR.Gpu_VgpuParentIdPrefixAmbiguousWarning(parentIdPrefix,cs));
            return false;
        }

        return TryValidateVrdInstanceAndProperties(
            mountedSystemRoot,
            mountKeyName,
            cs,
            matchedPciPaths[0],
            onWarning,
            out instancePath,
            out classPath,
            out propertiesPath,
            out slot);
    }

    private static bool TryResolveUniqueChannelLessVgpuTarget(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        using RegistryKey? pciRoot = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI", writable: false);
        if (pciRoot == null)
            return false;

        var candidates = new List<(string InstancePath, string ClassPath, string PropertiesPath, string Slot)>();
        foreach (string devName in pciRoot.GetSubKeyNames().Where(n => n.StartsWith("VEN_1414&DEV_008E", StringComparison.OrdinalIgnoreCase)))
        {
            using RegistryKey? devKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, $@"{cs}\Enum\PCI\{devName}", writable: false);
            if (devKey == null) continue;
            foreach (string instName in devKey.GetSubKeyNames())
            {
                string candPath = $@"{cs}\Enum\PCI\{devName}\{instName}";
                if (TryValidateVrdInstanceAndProperties(
                        mountedSystemRoot,
                        mountKeyName,
                        cs,
                        candPath,
                        onWarning: null,
                        out string vInst,
                        out string vClass,
                        out string vProps,
                        out string vSlot))
                {
                    candidates.Add((vInst, vClass, vProps, vSlot));
                }
            }
        }

        if (candidates.Count == 0)
            return false;
        if (candidates.Count > 1)
        {
            onWarning?.Invoke(SR.Gpu_MultipleVgpuMissingVmbusGuidWarning(cs));
            return false;
        }

        (instancePath, classPath, propertiesPath, slot) = candidates[0];
        return true;
    }

    private static bool TryValidateVrdInstanceAndProperties(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string cs,
        string candidateInstancePath,
        Action<string>? onWarning,
        out string instancePath,
        out string classPath,
        out string propertiesPath,
        out string slot)
    {
        instancePath = string.Empty;
        classPath = string.Empty;
        propertiesPath = string.Empty;
        slot = string.Empty;

        using RegistryKey? instKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candidateInstancePath, writable: false);
        if (instKey == null)
            return false;

        string driver = (instKey.GetValue("Driver", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        Match driverMatch = DriverSlotRegex.Match(driver);
        if (!driverMatch.Success)
            return false;

        string candidateSlot = driverMatch.Groups["slot"].Value;
        string candidateClassPath = $@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\{candidateSlot}";
        using RegistryKey? classKey = SafeOfflineRegistry.OpenVerifiedSubKey(mountedSystemRoot, mountKeyName, candidateClassPath, writable: false);
        if (classKey == null)
        {
            onWarning?.Invoke(SR.Gpu_VgpuDisplaySlotNotFoundWarning(candidateClassPath));
            return false;
        }

        string infPath = (classKey.GetValue("InfPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string)?.Trim() ?? string.Empty;
        if (!infPath.Equals("vrd.inf", StringComparison.OrdinalIgnoreCase))
        {
            onWarning?.Invoke(SR.Gpu_DisplaySlotInfPathMismatchWarning(candidateClassPath,infPath));
            return false;
        }

        string candidatePropsPath = $@"{candidateInstancePath}\Properties\{DeviceDriverPropSetGuid}";
        using RegistryKey? existingProps = SafeOfflineRegistry.OpenProtectedVerifiedSubKey(mountedSystemRoot, mountKeyName, candidatePropsPath, writable: false);
        if (existingProps == null)
        {
            // Device has not finished PnP property population yet; defer to first boot rather than fabricating Properties keys.
            return false;
        }

        instancePath = candidateInstancePath;
        classPath = candidateClassPath;
        propertiesPath = candidatePropsPath;
        slot = candidateSlot;
        return true;
    }

    private static bool TryApplyFiveVgpuValuesAtomically(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        string classPath,
        string propertiesPath,
        string instancePath,
        GpuVgpuDriverMetadataSpec spec,
        Action<string>? onWarning)
    {
        if (spec.DriverDateData is not { Length: 8 })
            return false;

        byte[] expectedDateSz = Encoding.Unicode.GetBytes(spec.DriverDate + "\0");
        byte[] expectedDateBin = spec.DriverDateData.ToArray();
        byte[] expectedVerSz = Encoding.Unicode.GetBytes(spec.DriverVersion + "\0");

        var operations = new (string ParentPath, string? ChildKey, string ValueName, uint ExpectedType, byte[] ExpectedBytes)[]
        {
            (classPath, null, "DriverDate", RegSzType, expectedDateSz),
            (classPath, null, "DriverDateData", RegBinaryType, expectedDateBin),
            (classPath, null, "DriverVersion", RegSzType, expectedVerSz),
            (propertiesPath, "0002", string.Empty, DevPropTypeFileTime, expectedDateBin),
            (propertiesPath, "0003", string.Empty, DevPropTypeString, expectedVerSz)
        };

        var undoLog = new List<SavedRawRegistryValue>(operations.Length);
        try
        {
            var pendingWrites = new List<(string ParentPath, string? ChildKey, string ValueName, uint ExpectedType, byte[] ExpectedBytes, SavedRawRegistryValue Snapshot)>(operations.Length);
            foreach (var op in operations)
            {
                string fullKeyPath = op.ChildKey == null ? op.ParentPath : $@"{op.ParentPath}\{op.ChildKey}";
                bool childKeyExisted = true;
                if (op.ChildKey != null)
                {
                    using RegistryKey? existingChild = SafeOfflineRegistry.OpenProtectedVerifiedSubKey(mountedSystemRoot, mountKeyName, fullKeyPath, writable: false);
                    childKeyExisted = existingChild != null;
                }

                uint origType = 0;
                byte[] origBytes = Array.Empty<byte>();
                bool existed = childKeyExisted &&
                               SafeOfflineRegistry.TryQueryRawValue(mountedSystemRoot, mountKeyName, fullKeyPath, op.ValueName, out origType, out origBytes);
                if (!existed)
                {
                    origType = 0;
                    origBytes = Array.Empty<byte>();
                }

                if (existed && origType == op.ExpectedType && origBytes.AsSpan().SequenceEqual(op.ExpectedBytes))
                    continue; // alreadyCurrent — zero write!

                var snapshot = new SavedRawRegistryValue(op.ParentPath, op.ChildKey, op.ValueName, existed, childKeyExisted, origType, origBytes);
                pendingWrites.Add((op.ParentPath, op.ChildKey, op.ValueName, op.ExpectedType, op.ExpectedBytes, snapshot));
            }

            if (pendingWrites.Count == 0)
                return true;

            foreach (var write in pendingWrites)
            {
                if (write.ChildKey == null)
                {
                    int lastSep = write.ParentPath.LastIndexOf('\\');
                    string pPath = lastSep > 0 ? write.ParentPath[..lastSep] : string.Empty;
                    string cKey = lastSep > 0 ? write.ParentPath[(lastSep + 1)..] : write.ParentPath;
                    SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, pPath, cKey, write.ValueName, write.ExpectedType, write.ExpectedBytes);
                }
                else
                {
                    SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, write.ParentPath, write.ChildKey, write.ValueName, write.ExpectedType, write.ExpectedBytes);
                }
                undoLog.Add(write.Snapshot);
            }

            // Read-back verification of all 5 values.
            foreach (var op in operations)
            {
                string fullKeyPath = op.ChildKey == null ? op.ParentPath : $@"{op.ParentPath}\{op.ChildKey}";
                if (!SafeOfflineRegistry.TryQueryRawValue(mountedSystemRoot, mountKeyName, fullKeyPath, op.ValueName, out uint readType, out byte[] readBytes) ||
                    readType != op.ExpectedType ||
                    !readBytes.AsSpan().SequenceEqual(op.ExpectedBytes))
                {
                    throw new IOException(SR.Gpu_RegistryReadBackMismatch(fullKeyPath,op.ValueName));
                }
            }

            return true;
        }
        catch (Exception ex) when (!GuestVolumeBoundaryException.IsBoundaryFailure(ex))
        {
            for (int i = undoLog.Count - 1; i >= 0; i--)
            {
                SavedRawRegistryValue saved = undoLog[i];
                try
                {
                    if (saved.ExistedBefore)
                    {
                        if (saved.ChildKeyName == null)
                        {
                            int lastSep = saved.ParentPath.LastIndexOf('\\');
                            string pPath = lastSep > 0 ? saved.ParentPath[..lastSep] : string.Empty;
                            string cKey = lastSep > 0 ? saved.ParentPath[(lastSep + 1)..] : saved.ParentPath;
                            SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, pPath, cKey, saved.ValueName, saved.OriginalType, saved.OriginalData);
                        }
                        else
                        {
                            SafeOfflineRegistry.SetRawValue(mountedSystemRoot, mountKeyName, saved.ParentPath, saved.ChildKeyName, saved.ValueName, saved.OriginalType, saved.OriginalData);
                        }
                    }
                    else
                    {
                        SafeOfflineRegistry.DeleteRawValueOrEmptyChildKey(
                            mountedSystemRoot,
                            mountKeyName,
                            saved.ParentPath,
                            saved.ChildKeyName,
                            saved.ValueName,
                            deleteChildKeyIfCreated: !saved.ChildKeyExistedBefore);
                    }
                }
                catch (Exception rollbackEx)
                {
                    onWarning?.Invoke(SR.Gpu_VgpuMetadataRollbackFailedWarning(instancePath,rollbackEx.Message));
                }
            }

            onWarning?.Invoke(SR.Gpu_VgpuMetadataWriteRolledBackWarning(instancePath,ex.Message));
            return false;
        }
    }

    private static bool IsIntelUserModeDriverEntryValueName(string valueName) =>
        valueName.Equals("UserModeDriverName", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverNameWow", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverCompiler", StringComparison.OrdinalIgnoreCase) ||
        valueName.Equals("UserModeDriverCompilerWow", StringComparison.OrdinalIgnoreCase);

    private static bool IsSyntheticNonRenderDisplaySlot(RegistryKey runtimeKey)
    {
        string driverDesc = runtimeKey.GetValue("DriverDesc")?.ToString() ?? string.Empty;
        string providerName = runtimeKey.GetValue("ProviderName")?.ToString() ?? string.Empty;
        string infPath = runtimeKey.GetValue("InfPath")?.ToString() ?? string.Empty;
        string matchingDeviceId = runtimeKey.GetValue("MatchingDeviceId")?.ToString() ?? string.Empty;
        return IsHyperVVideoClassKey(driverDesc, providerName, infPath) ||
               matchingDeviceId.Equals("RdpIdd_IndirectDisplay", StringComparison.OrdinalIgnoreCase) ||
               matchingDeviceId.StartsWith(@"Root\", StringComparison.OrdinalIgnoreCase);
    }

    internal static void ApplySoftwareHivePlan(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        bool ngxFilesVerifiedInGuest,
        bool drsDirectoryPreparedInGuest = true,
        int? guestBuildNumber = null)
    {
        // Win10（Build < 22000）的旧版 MFTEnumEx 不会按 CLSID 对 DisplayClass 与 SOFTWARE\Classes 去重，
        // 若宿主 DisplayClass\MediaFoundation\Transforms\Categories 已声明同分类索引，开机时 dxgkrnl!CopyRegistryKeys
        // 会自动将其镜像至客体 DisplayClass，此时仅保留 SOFTWARE\Classes 下的 CLSID 与 Transforms 元数据（供 CoCreateInstance/MFTGetInfo），
        // 跳过（并清理升级残留的）重复 Categories 索引键，Win11（>= 22000）及 Build 未知路径保持零改动。
        bool skipAdapterClassDuplicateCategories =
            guestBuildNumber.HasValue &&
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

    internal static bool HasSystemCustomizations(GpuWindowsMergedPlan plan) =>
        plan.NvidiaServiceSpec != null ||
        plan.IntelRuntimeSpecs.Count > 0 ||
        (plan.VgpuMetadataSpecs?.Count ?? 0) > 0;

    internal const int Win11MinWindowsBuild = 22000;
    internal const int DisplayRefreshRateMinWindowsBuild = 26100;
    internal const int SoftwareMftEncoderDefaultMinWindowsBuild = 17763;
    internal const int SafeHwEnc444PerfThresholdMs = 250;
    internal const int SafeHwEncConsecFramesForFallback = 30;
    internal const int StandardRefreshRateHz = 60;
    internal const int MaxSweetSpotRefreshRateHz = 125;
    internal const int HighRefreshSweetSpotHz = 120;
    internal const int LowCpuVmThreshold = 4;
    internal const int VeryLowCpuVmThreshold = 2;

    private static readonly byte[] MfVideoFormatH264Bytes =
        new Guid("34363248-0000-0010-8000-00AA00389B71").ToByteArray();
    private static readonly byte[] MfVideoFormatHevcBytes =
        new Guid("43564548-0000-0010-8000-00AA00389B71").ToByteArray();

    private const string TerminalServicesPolicySubKey = @"Policies\Microsoft\Windows NT\Terminal Services";
    private const string TerminalServicesH264EncodingSubKey = @"Policies\Microsoft\Windows NT\Terminal Services\H264Encoding";
    private const string TerminalServicesHevcEncodingSubKey = @"Policies\Microsoft\Windows NT\Terminal Services\HevcEncoding";
    private const string WindowsCurrentVersionSubKey = @"Microsoft\Windows NT\CurrentVersion";

    /// <summary>按宿主/虚拟机/显卡/来宾系统环境推导增强会话（RDP）策略所需的输入参数。</summary>
    internal sealed record EnhancedSessionRecommendationInput(
        int? GuestBuildNumber,
        int? HostDisplayRefreshRateHz,
        int? VmProcessorCount,
        GpuDriverVendor PrimaryDisplayVendor,
        bool HasHardwareAvcEncoderMft,
        bool HasNvidiaDisplayGpu = false,
        bool HasHardwareHevcEncoderMft = false,
        bool HasNonNvidiaDisplayGpu = false);

    /// <summary>根据设备能力自动推导出的增强会话（RDP）离线策略推荐结果。</summary>
    internal sealed record EnhancedSessionPolicyRecommendation(
        bool UseDisplayRefreshRateKey,
        int TargetRefreshRateHz,
        int LegacyFrameIntervalMs,
        int ImageQuality,
        bool PreferHardwareAvcEncode,
        bool PreferAvc444,
        bool EnumerateHardwareBeforeSoftware,
        string Summary,
        bool GuestBuildKnown = true,
        bool DisableSoftwareMftEncode = false,
        bool DisableChromaForHwEncode = false,
        int? HwEnc444PerfThresholdMs = null,
        int? NumLowPerfConsecFramesForFallback = null,
        bool PreferHardwareHevcEncode = false,
        string EncodeTier = "Tier3-Software");

    /// <summary>
    /// 结合 Hyper-V 虚拟处理器数量与处理器资源百分比上限（单位 0.001%，100000 表示 100%），
    /// 计算用于推导编码与刷新率负载能力的等效 vCPU 核数。
    /// </summary>
    internal static int? ComputeEffectiveVmProcessorCount(int? rawProcessorCount, ulong? processorLimitRaw = null)
    {
        if (!rawProcessorCount.HasValue || rawProcessorCount.Value <= 0)
            return null;
        if (!processorLimitRaw.HasValue || processorLimitRaw.Value == 0 || processorLimitRaw.Value >= 100_000UL)
            return rawProcessorCount.Value;
        int scaled = (int)Math.Floor(rawProcessorCount.Value * (processorLimitRaw.Value / 100_000.0) + 1e-6);
        return Math.Max(1, scaled);
    }

    /// <summary>检查当前合并后的 Windows 驱动部署计划中是否包含原生 64 位硬件 H.264/AVC 编码器 MFT。</summary>
    internal static bool HasHardwareAvcEncoderMft(GpuWindowsMergedPlan plan)
    {
        foreach (GpuMftRegistrationSpec spec in plan.MftSpecs)
        {
            if (spec.View != GpuRegistryView.Native64 || !spec.IsEncoder)
                continue;
            if (ContainsByteSequence(spec.OutputTypes, MfVideoFormatH264Bytes))
                return true;
            string probe = $"{spec.FriendlyName} {spec.GuestDllPath} {spec.PackageRelativeDllPath}";
            bool mentionsH264 = probe.Contains("h264", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h.264", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("avc", StringComparison.OrdinalIgnoreCase);
            bool mentionsOther = probe.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("h265", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("h.265", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("av1", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("vp9", StringComparison.OrdinalIgnoreCase);
            if (mentionsH264 && !mentionsOther)
                return true;
        }
        return false;
    }

    /// <summary>检查当前合并后的 Windows 驱动部署计划中是否包含原生 64 位硬件 HEVC/H.265 编码器 MFT。</summary>
    internal static bool HasHardwareHevcEncoderMft(GpuWindowsMergedPlan plan)
    {
        foreach (GpuMftRegistrationSpec spec in plan.MftSpecs)
        {
            if (spec.View != GpuRegistryView.Native64 || !spec.IsEncoder)
                continue;
            if (ContainsByteSequence(spec.OutputTypes, MfVideoFormatHevcBytes))
                return true;
            string probe = $"{spec.FriendlyName} {spec.GuestDllPath} {spec.PackageRelativeDllPath}";
            bool mentionsHevc = probe.Contains("hevc", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h265", StringComparison.OrdinalIgnoreCase) ||
                                probe.Contains("h.265", StringComparison.OrdinalIgnoreCase);
            bool mentionsOther = probe.Contains("av1", StringComparison.OrdinalIgnoreCase) ||
                                 probe.Contains("vp9", StringComparison.OrdinalIgnoreCase);
            if (mentionsHevc && !mentionsOther)
                return true;
        }
        return false;
    }

    private static bool ContainsByteSequence(byte[]? buffer, byte[] pattern)
    {
        if (buffer == null || buffer.Length < pattern.Length || pattern.Length == 0)
            return false;
        return buffer.AsSpan().IndexOf(pattern) >= 0;
    }

    /// <summary>
    /// 结合宿主机显示器刷新率、目标虚拟机 vCPU 数量、来宾 Windows Build 号与可用硬件 AVC 编码器能力，
    /// 推导跨系统、零厂商白名单的增强会话（RDP）策略参数。
    /// </summary>
    /// <remarks>
    /// 跨系统与实机压测及反汇编定位结论（Win10 19041、Win11 26300 x64 与 Win11 28000 ARM64，RTX 2060 / Iris Xe / Adreno X1-85）：
    /// 1. 存在可用硬件 AVC 编码器 MFT（HasHardwareAvcEncoderMft=true，且已经过 VendorProfile 过滤已知故障编码 MFT）时，
    ///    在 Win10 与 Win11 统一启用安全单路硬件编码组合：
    ///    - AVCHardwareEncodePreferred=1、bEnumerateHWBeforeSW=1、AVC444ModePreferred=1，配合 H264Encoding\DisableChroma=1，
    ///      规避 NVENC 单 MFT 复用 2 槽 LTR 双流（Luma+Chroma）触发的紫色宏块与残影，同时保留 AVC444 路径的 GPU D3D11 Shader 色彩转换（CSC），
    ///      避免纯 AVC420 模式下的高开销 CPU 色彩转换瓶颈。
    ///    - 同步写入 HwEnc444PerfThresholdinMilliSec=250 与 NumLowPerfConsecFramesForFallback=30，
    ///      消除 Intel QuickSync 在默认阈值下误触发 Event 170 硬件到软件回退的问题。
    ///    - Win10（Build &lt; 22000）配合 ApplySoftwareHivePlan 的通用 HasAdapterClassCategory 分类去重，消除旧版 MFTEnumEx 重复计数对 FindBestFitEncoder 的干扰。
    ///    - 严格删除 H264Encoding\DisableSoftwareMFTEncode（该键在 rdpcorets!AvcCompressor::InitializeHelper 中优先级高于 AVCHardwareEncodePreferred，
    ///      同时为 1 会覆盖硬件编码导致其失效）。
    /// 2. 无可用硬件 AVC 编码器 MFT（如高通 Adreno 8380 已被过滤故障编码 MFT，或无硬编 MFT 的显卡）时，
    ///    关闭硬编（删除 AVCHardwareEncodePreferred）并清理硬编专属子键（DisableChroma、HwEnc444PerfThresholdinMilliSec、NumLowPerfConsecFramesForFallback），
    ///    以保留完整 4:4:4 软件画质，并在 GuestBuild &gt;= 17763 时写入 DisableSoftwareMFTEncode=1 切换至 rdpcorets.dll 内置 AvcSoftWareEncoder（mode=0）兜底。
    /// 3. ImageQuality=1（无损）在 Win10/Win11、软编/硬编下均不可用，永不自动写入，常规场景用 ImageQuality=2（高画质），2 核低配用 ImageQuality=3（中画质）。
    /// 4. 刷新率按来宾系统版本分流：Build 26100 及以上写 DisplayRefreshRate（Hz），更早版本回退 DWMFRAMEINTERVAL（ms）。
    /// </remarks>
    internal static bool ShouldDisableSoftwareMftEncode(bool preferHardwareAvcEncode, int? guestBuildNumber) =>
        !preferHardwareAvcEncode &&
        guestBuildNumber.HasValue &&
        guestBuildNumber.Value >= SoftwareMftEncoderDefaultMinWindowsBuild;

    internal static EnhancedSessionPolicyRecommendation RecommendEnhancedSessionPolicy(
        EnhancedSessionRecommendationInput input)
    {
        bool useDisplayRefreshRateKey = input.GuestBuildNumber.HasValue &&
                                        input.GuestBuildNumber.Value >= DisplayRefreshRateMinWindowsBuild;

        // 三档策略推导：
        // - Tier 1 (HEVC)：需同时满足可用硬件 AVC MFT、Win11 (Build >= 22000)、硬件 HEVC MFT、纯 NVIDIA 显示 GPU（无非 NVIDIA 显示 GPU）。
        // - Tier 2 (AVC)：存在可用原生 64 位硬件 AVC 编码器 MFT，采用安全单路硬编组合（同时作为 Tier 1 降级兜底）。
        // - Tier 3 (Software)：无可用硬件 AVC 编码器 MFT，切回内置 AvcSoftWareEncoder（Build >= 17763）保留完整 4:4:4 画质。
        bool preferHardwareAvcEncode = input.HasHardwareAvcEncoderMft;
        bool preferHardwareHevcEncode = preferHardwareAvcEncode &&
                                        input.GuestBuildNumber.HasValue &&
                                        input.GuestBuildNumber.Value >= Win11MinWindowsBuild &&
                                        input.HasHardwareHevcEncoderMft &&
                                        input.HasNvidiaDisplayGpu &&
                                        !input.HasNonNvidiaDisplayGpu;
        bool disableSoftwareMftEncode = ShouldDisableSoftwareMftEncode(preferHardwareAvcEncode, input.GuestBuildNumber);
        bool disableChromaForHwEncode = preferHardwareAvcEncode;
        int? hwEnc444PerfThresholdMs = preferHardwareAvcEncode ? SafeHwEnc444PerfThresholdMs : null;
        int? numLowPerfConsecFramesForFallback = preferHardwareAvcEncode ? SafeHwEncConsecFramesForFallback : null;

        bool hasHighRefreshCpuHeadroom =
            (input.VmProcessorCount.HasValue && input.VmProcessorCount.Value > LowCpuVmThreshold) ||
            (preferHardwareHevcEncode && (!input.VmProcessorCount.HasValue || input.VmProcessorCount.Value >= LowCpuVmThreshold));
        bool isVeryLowCpuVm = input.VmProcessorCount.HasValue &&
                              input.VmProcessorCount.Value <= VeryLowCpuVmThreshold;

        int targetRefreshRateHz = ComputeTargetRefreshRateHz(
            input.HostDisplayRefreshRateHz,
            hasHighRefreshCpuHeadroom);

        // Build < 26100 回退 DWMFRAMEINTERVAL（毫秒）：60Hz->16ms(62.5Hz), 75Hz->13ms, 90Hz->11ms, 100Hz->10ms, 120Hz->8ms(125Hz)。
        int legacyFrameIntervalMs = Math.Clamp((int)Math.Floor(1000.0 / targetRefreshRateHz), 8, 16);

        // 2 核低配场景改用 ImageQuality=3（中画质）换取额外 CPU/帧率裕量，其余场景均采用 ImageQuality=2（高画质，Profile 2048）。
        int imageQuality = isVeryLowCpuVm ? 3 : 2;

        string encodeTier = preferHardwareHevcEncode
            ? "Tier1-HEVC"
            : preferHardwareAvcEncode
                ? "Tier2-AVC"
                : "Tier3-Software";
        string refreshDesc = useDisplayRefreshRateKey
            ? $"DisplayRefreshRate={targetRefreshRateHz}Hz"
            : $"DWMFRAMEINTERVAL={legacyFrameIntervalMs}ms (target={targetRefreshRateHz}Hz)";
        string hostHzDesc = input.HostDisplayRefreshRateHz.HasValue ? $"{input.HostDisplayRefreshRateHz.Value}Hz" : "Unknown";
        string vcpuDesc = input.VmProcessorCount.HasValue ? input.VmProcessorCount.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "Unknown";
        string buildDesc = input.GuestBuildNumber.HasValue ? input.GuestBuildNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) : "Unknown";
        string encodeDesc = preferHardwareHevcEncode
            ? $"Tier={encodeTier}, HEVC=1, HWEncode=1, DisableChroma=1, HwPerfMs={SafeHwEnc444PerfThresholdMs}, FallbackFrames={SafeHwEncConsecFramesForFallback}, DisableSwMFT=0"
            : preferHardwareAvcEncode
                ? $"Tier={encodeTier}, HEVC=0, HWEncode=1, DisableChroma=1, HwPerfMs={SafeHwEnc444PerfThresholdMs}, FallbackFrames={SafeHwEncConsecFramesForFallback}, DisableSwMFT=0"
                : $"Tier={encodeTier}, HEVC=0, HWEncode=0, DisableSwMFT={(disableSoftwareMftEncode ? 1 : 0)}";
        string summary =
            $"增强会话自适应策略：{refreshDesc}, ImageQuality={imageQuality}, AVC444=1, {encodeDesc} " +
            $"(HostDisplay={hostHzDesc}, VMvCPU={vcpuDesc}, PrimaryGpu={input.PrimaryDisplayVendor}, HwAvcMft={(input.HasHardwareAvcEncoderMft ? 1 : 0)}, HwHevcMft={(input.HasHardwareHevcEncoderMft ? 1 : 0)}, GuestBuild={buildDesc})";

        return new EnhancedSessionPolicyRecommendation(
            UseDisplayRefreshRateKey: useDisplayRefreshRateKey,
            TargetRefreshRateHz: targetRefreshRateHz,
            LegacyFrameIntervalMs: legacyFrameIntervalMs,
            ImageQuality: imageQuality,
            PreferHardwareAvcEncode: preferHardwareAvcEncode,
            PreferAvc444: true,
            EnumerateHardwareBeforeSoftware: true,
            Summary: summary,
            GuestBuildKnown: input.GuestBuildNumber.HasValue,
            DisableSoftwareMftEncode: disableSoftwareMftEncode,
            DisableChromaForHwEncode: disableChromaForHwEncode,
            HwEnc444PerfThresholdMs: hwEnc444PerfThresholdMs,
            NumLowPerfConsecFramesForFallback: numLowPerfConsecFramesForFallback,
            PreferHardwareHevcEncode: preferHardwareHevcEncode,
            EncodeTier: encodeTier);
    }

    private static int ComputeTargetRefreshRateHz(
        int? hostDisplayRefreshRateHz,
        bool hasHighRefreshCpuHeadroom)
    {
        // 4 核及以下、未知核心数、60 Hz 屏或无头宿主均保守锁定 60 Hz，避免高刷编码抢占过多 CPU。
        if (!hasHighRefreshCpuHeadroom || !hostDisplayRefreshRateHz.HasValue || hostDisplayRefreshRateHz.Value <= 65)
            return StandardRefreshRateHz;

        int hostHz = hostDisplayRefreshRateHz.Value;
        if (hostHz <= MaxSweetSpotRefreshRateHz)
            return hostHz;

        // 高于 125 Hz 的高刷屏（144/165/180/200/240/360/480 Hz）：优先匹配 [90, 125] 内的最大整数分频，消除拍频抖动。
        for (int divisor = 2; divisor <= 8; divisor++)
        {
            if (hostHz % divisor != 0)
                continue;
            int candidate = hostHz / divisor;
            if (candidate is >= 90 and <= MaxSweetSpotRefreshRateHz)
                return candidate;
        }

        return HighRefreshSweetSpotHz;
    }

    /// <summary>
    /// 从已挂载的离线 SOFTWARE Hive 读取来宾 Windows Build 号（如 19041 / 22631 / 26100 / 26300 / 28000）。
    /// </summary>
    internal static int? TryReadGuestWindowsBuildNumber(RegistryKey mountedSoftwareRoot, string mountKeyName)
    {
        using var cvKey = SafeOfflineRegistry.OpenVerifiedSubKey(
            mountedSoftwareRoot,
            mountKeyName,
            WindowsCurrentVersionSubKey,
            writable: false);
        if (cvKey == null)
            return null;

        foreach (string valueName in new[] { "CurrentBuildNumber", "CurrentBuild" })
        {
            object? raw = cvKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (raw is int intBuild && intBuild > 0)
                return intBuild;
            if (raw is string strBuild &&
                int.TryParse(strBuild.Trim(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsed) &&
                parsed > 0)
            {
                return parsed;
            }
        }

        return null;
    }

    /// <summary>
    /// 按设备自适应推荐结果为部署了显示 GPU 的 Windows 来宾强制写入增强会话（RDP）软件策略，
    /// 严格维护硬编专属参数与软编内置 AvcSoftWareEncoder（DisableSoftwareMFTEncode=1）的互斥边界，
    /// 并显式清理反向切换时的残留旧键。
    /// </summary>
    internal static void ApplyEnhancedSessionSoftwarePolicies(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        using var tsPolicyKey = SafeOfflineRegistry.CreateVerifiedSubKey(
            mountedSoftwareRoot,
            mountKeyName,
            TerminalServicesPolicySubKey);

        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "bEnumerateHWBeforeSW",
            recommendation.EnumerateHardwareBeforeSoftware ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "AVC444ModePreferred",
            recommendation.PreferAvc444 ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "ImageQuality",
            recommendation.ImageQuality);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "AVCHardwareEncodePreferred",
            recommendation.PreferHardwareAvcEncode ? 1 : null);
        SetOrDeleteDwordPolicy(
            tsPolicyKey,
            "HEVCModePreferred",
            recommendation.PreferHardwareHevcEncode ? 1 : null);

        if (recommendation.PreferHardwareHevcEncode)
        {
            using var hevcKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesHevcEncodingSubKey);
            SetOrDeleteDwordPolicy(hevcKey, "EnableHevcHWEncode", 1);
        }
        else
        {
            using var hevcKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesHevcEncodingSubKey,
                writable: true);
            hevcKey?.DeleteValue("EnableHevcHWEncode", throwOnMissingValue: false);
        }

        // 严格互斥边界：
        // - 开启硬编时：写入 DisableChroma / HwEnc444PerfThresholdinMilliSec / NumLowPerfConsecFramesForFallback，
        //   并始终显式删除 DisableSoftwareMFTEncode（后者在 rdpcorets!AvcCompressor::InitializeHelper 中优先级更高，会覆盖硬编）。
        // - 软编兜底时：显式清理上述三项硬编专属子键以保留完整 4:4:4 清晰度，仅当策略要求启用内置 AvcSoftWareEncoder 时写入 DisableSoftwareMFTEncode=1。
        bool preferHardware = recommendation.PreferHardwareAvcEncode;
        int? disableSoftwareMftValue = !preferHardware && recommendation.DisableSoftwareMftEncode ? 1 : null;
        int? disableChromaValue = preferHardware && recommendation.DisableChromaForHwEncode ? 1 : null;
        int? perfThresholdValue = preferHardware ? recommendation.HwEnc444PerfThresholdMs : null;
        int? fallbackFramesValue = preferHardware ? recommendation.NumLowPerfConsecFramesForFallback : null;

        bool needH264SubKey =
            disableSoftwareMftValue.HasValue ||
            disableChromaValue.HasValue ||
            perfThresholdValue.HasValue ||
            fallbackFramesValue.HasValue;

        if (needH264SubKey)
        {
            using var h264Key = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesH264EncodingSubKey);
            SetOrDeleteDwordPolicy(h264Key, "DisableSoftwareMFTEncode", disableSoftwareMftValue);
            SetOrDeleteDwordPolicy(h264Key, "DisableChroma", disableChromaValue);
            SetOrDeleteDwordPolicy(h264Key, "HwEnc444PerfThresholdinMilliSec", perfThresholdValue);
            SetOrDeleteDwordPolicy(h264Key, "NumLowPerfConsecFramesForFallback", fallbackFramesValue);
        }
        else
        {
            using var h264Key = SafeOfflineRegistry.OpenVerifiedSubKey(
                mountedSoftwareRoot,
                mountKeyName,
                TerminalServicesH264EncodingSubKey,
                writable: true);
            if (h264Key != null)
            {
                h264Key.DeleteValue("DisableSoftwareMFTEncode", throwOnMissingValue: false);
                h264Key.DeleteValue("DisableChroma", throwOnMissingValue: false);
                h264Key.DeleteValue("HwEnc444PerfThresholdinMilliSec", throwOnMissingValue: false);
                h264Key.DeleteValue("NumLowPerfConsecFramesForFallback", throwOnMissingValue: false);
            }
        }
    }

    /// <summary>
    /// 按设备自适应推荐结果为部署了显示 GPU 的 Windows 来宾强制写入刷新率策略以解除默认 32 Hz 上限，
    /// 并清理另一版本分支的冲突旧键（Win11 保留 DisplayRefreshRate 并删除 DWMFRAMEINTERVAL，旧系统反之）。
    /// </summary>
    internal static void ApplyEnhancedSessionSystemPolicies(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        IReadOnlyCollection<string> controlSets = GetExistingOfflineControlSetNames(mountedSystemRoot, mountKeyName);
        foreach (string cs in controlSets)
        {
            using var winStationsKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                mountedSystemRoot,
                mountKeyName,
                $@"{cs}\Control\Terminal Server\WinStations");

            ApplyRefreshPolicy(winStationsKey, recommendation);

            string terminalServerPath = $@"{cs}\Control\Terminal Server";
            if (recommendation.PreferHardwareHevcEncode)
            {
                using var terminalServerKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    terminalServerPath);
                SetOrDeleteDwordPolicy(terminalServerKey, "AllowReverseConnectGraphicsCaps", 1);
            }
            else
            {
                using var terminalServerKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    terminalServerPath,
                    writable: true);
                terminalServerKey?.DeleteValue("AllowReverseConnectGraphicsCaps", throwOnMissingValue: false);
            }
        }
    }

    private static void SetOrDeleteDwordPolicy(RegistryKey targetKey, string valueName, int? desiredValue)
    {
        if (desiredValue.HasValue)
            targetKey.SetValue(valueName, desiredValue.Value, RegistryValueKind.DWord);
        else
            targetKey.DeleteValue(valueName, throwOnMissingValue: false);
    }

    private static void ApplyRefreshPolicy(
        RegistryKey winStationsKey,
        EnhancedSessionPolicyRecommendation recommendation)
    {
        // 若单次同步因 SOFTWARE Hive 挂载失败导致来宾 Build 未知，但来宾已存在 DisplayRefreshRate，
        // 保持 Win11 键名不误降级为 DWMFRAMEINTERVAL。
        bool existingDisplayRefresh =
            winStationsKey.GetValue("DisplayRefreshRate", null, RegistryValueOptions.DoNotExpandEnvironmentNames) != null &&
            winStationsKey.GetValueKind("DisplayRefreshRate") == RegistryValueKind.DWord;

        bool useDisplayRefreshRateKey = recommendation.GuestBuildKnown
            ? recommendation.UseDisplayRefreshRateKey
            : existingDisplayRefresh || recommendation.UseDisplayRefreshRateKey;

        if (useDisplayRefreshRateKey)
        {
            winStationsKey.DeleteValue("DWMFRAMEINTERVAL", throwOnMissingValue: false);
            winStationsKey.SetValue("DisplayRefreshRate", recommendation.TargetRefreshRateHz, RegistryValueKind.DWord);
        }
        else
        {
            winStationsKey.DeleteValue("DisplayRefreshRate", throwOnMissingValue: false);
            winStationsKey.SetValue("DWMFRAMEINTERVAL", recommendation.LegacyFrameIntervalMs, RegistryValueKind.DWord);
        }
    }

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
