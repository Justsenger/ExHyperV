using ExHyperV.Tools;
using System.Diagnostics;
using System.IO;

namespace ExHyperV.Services;

/// <summary>
/// 在写入前合并多卡计划、校验单实例冲突并按来宾能力确定性地执行文件与双离线 Hive 定制。
/// </summary>
internal static partial class GpuWindowsPlanMergerAndExecutor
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

        // Compute and display slots may have the same number in different device classes.
        var intelNpuSpecs = orderedPlans.Select(plan => plan.IntelNpuRuntimeSpec is { } spec
                ? spec with { PartitionChannelGuid = spec.PartitionChannelGuid ?? plan.PackagePlan.PartitionChannelGuid }
                : null).OfType<GpuIntelNpuRuntimeSpec>()
            .Where(spec => PeArchitectureInspector.MatchesRegistryView(spec.BinaryArchitecture,
                guestCapabilities.NativeArchitecture, GpuRegistryView.Native64))
            .OrderBy(spec => spec.DisplayClassSubKeyName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(spec => spec.PrimaryPackageName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(spec => spec.LevelZeroDriverPath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(spec => spec.DisplayClassSubKeyName, StringComparer.Ordinal)
            .ThenBy(spec => spec.PrimaryPackageName, StringComparer.Ordinal)
            .ThenBy(spec => spec.LevelZeroDriverPath, StringComparer.Ordinal)
            .ThenBy(spec => spec.BinaryArchitecture)
            .GroupBy(spec => spec.DisplayClassSubKeyName, StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                if (group.Any(spec => !spec.LevelZeroDriverPath.Equals(first.LevelZeroDriverPath, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException($"Conflicting Intel Level Zero driver paths for ComputeAccelerator slot {group.Key}.");
                return first;
            }).ToArray();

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
            string? channel = spec.PartitionChannelGuid ?? plan.PackagePlan.PartitionChannelGuid;
            if (channel == null && plan.VgpuMetadataSpecs is [ { Vendor: GpuDriverVendor.Intel } metadata ])
                channel = metadata.PartitionChannelGuid;
            spec = spec with { PartitionChannelGuid = channel };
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
                        IsVulkanSc = prevVk.IsVulkanSc || vk.IsVulkanSc,
                        AdapterOnly = prevVk.AdapterOnly && vk.AdapterOnly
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
            var infTargets = plan.VendorFileRules.Where(rule => rule.FromInfCopyFiles)
                .ToLookup(rule => NormalizeDestinationKey(rule.TargetSubDir, rule.TargetName), StringComparer.OrdinalIgnoreCase);
            foreach (GpuFilePromotionRule regRule in plan.RegistryFileRules)
            {
                if (guestCapabilities.SupportsTargetSubDir(regRule.TargetSubDir))
                {
                    string target = NormalizeDestinationKey(regRule.TargetSubDir, regRule.TargetName);
                    physicalCopyDestinations.Add(target);
                    var rule = BindCopyToVmSource(plan.PackagePlan, regRule, infTargets[target], guestCapabilities);
                    allBoundRules.Add(new GpuBoundFilePromotion(
                        plan.PackagePlan,
                        ClampProtectedRedistributableMode(rule with { UsePhysicalCopy = true })));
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
                .ToArray(),
            IntelNpuRuntimeSpecs: intelNpuSpecs,
            MultipleDisplayAdapters: orderedPlans.Count(p => !p.PackagePlan.IsComputeAccelerator) > 1,
            MultipleComputeAdapters: orderedPlans.Count(p => p.PackagePlan.IsComputeAccelerator) > 1);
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
             normSubDir.Equals("SysArm32", StringComparison.OrdinalIgnoreCase) ||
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

    private static GpuFilePromotionRule BindCopyToVmSource(GpuDriverPackagePlan package, GpuFilePromotionRule rule,
        IEnumerable<GpuFilePromotionRule> infRules, GuestWindowsCapabilities caps)
    {
        var scopes = rule.PreferredPackageNames ?? package.PackageNames;
        if (scopes.Count != 1 || Path.GetFileName(rule.SourceName) != rule.SourceName ||
            string.IsNullOrWhiteSpace(rule.SourceName) || rule.SourceName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return rule;

        string scope = scopes.Single();
        var declarations = infRules.Where(candidate => candidate.PreferredPackageNames is { Count: 1 } names &&
                names.Contains(scope, StringComparer.OrdinalIgnoreCase))
            .DistinctBy(candidate => candidate.SourceName, StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        if (declarations.Length != 1 || string.Equals(rule.SourceName, declarations[0].SourceName, StringComparison.OrdinalIgnoreCase))
            return rule;

        // Preserve a working CopyToVm source. Only a proven absence permits using the active INF's rename.
        TryFindSingleHostSourceFile(new(package, rule), out bool sourceMissing, requireCompleteSearch: true);
        if (!sourceMissing) return rule;
        var declared = TryFindSingleHostSourceFile(new(package, declarations[0]), out _, requireCompleteSearch: true);
        if (declared == null || !caps.MatchesTargetSubDirBinaryArchitecture(rule.TargetSubDir, declared.Value.File.FullName))
            return rule;
        return rule with { SourceName = declared.Value.PackageRelativePath, RequirePreferredPackage = true };
    }

    private static (FileInfo File, string PackageName, string PackageRelativePath)? TryFindSingleHostSourceFile(GpuBoundFilePromotion item)
        => TryFindSingleHostSourceFile(item, out _, requireCompleteSearch: false);

    private static (FileInfo File, string PackageName, string PackageRelativePath)? TryFindSingleHostSourceFile(
        GpuBoundFilePromotion item, out bool sourceMissing, bool requireCompleteSearch)
    {
        sourceMissing = false;
        try
        {
            IReadOnlyCollection<string> scopes = item.Rule.PreferredPackageNames ?? item.PackagePlan.PackageNames;
            string normalized = item.Rule.SourceName.Replace('/', Path.DirectorySeparatorChar);
            string relDir = Path.GetDirectoryName(normalized) ?? string.Empty;
            string pattern = Path.GetFileName(normalized);
            var matches = new List<(FileInfo File, string PackageName, string PackageRelativePath)>();

            int searchedScopes = 0;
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
                        IgnoreInaccessible = !requireCompleteSearch
                    }))
                {
                    string relInPkg = Path.GetRelativePath(pkgRoot, f.FullName);
                    if (!relInPkg.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relInPkg))
                        matches.Add((f, pkg, relInPkg));
                }
                searchedScopes++;
            }

            sourceMissing = searchedScopes == scopes.Count && matches.Count == 0;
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
            catch (Exception ex)
            {
                CoreDiagnostics.Report("GpuFileVersionComparisonFailed", TraceEventType.Verbose, error: ex);
                // Fall back to timestamp and canonical path tie-breaker.
            }
        }

        int timeCmp = leftFile.LastWriteTimeUtc.CompareTo(rightFile.LastWriteTimeUtc);
        if (timeCmp != 0) return timeCmp;

        return StringComparer.OrdinalIgnoreCase.Compare(
            $"{leftRule.PackagePlan.PrimaryPackageName}|{leftFile.FullName}",
            $"{rightRule.PackagePlan.PrimaryPackageName}|{rightFile.FullName}");
    }
}
