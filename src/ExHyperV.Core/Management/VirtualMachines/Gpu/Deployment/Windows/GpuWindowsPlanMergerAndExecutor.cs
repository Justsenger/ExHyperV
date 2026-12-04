using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal sealed record GpuWindowsOfflineExecutionResult(
    string PrimaryStatusMessage,
    IReadOnlyList<GpuRegistryApplyOutcome> StuckHives);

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
                    $"多张 NVIDIA 显卡要求不同的内核驱动路径（{mergedNvidiaImagePath} 与 {imagePath}），无法同时写入同一来宾服务键。");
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
                    $"多张 NVIDIA 显卡要求不同的 NGXCore 路径（{mergedNgx.GuestPackagePath} 与 {plan.NvidiaNgxSpec.GuestPackagePath}），已中止冲突写入。");
            }
        }

        // 3. Validate & merge NVIDIA DrsPath singleton.
        GpuNvidiaDrsSpec? mergedDrs = orderedPlans.Select(p => p.NvidiaDrsSpec).FirstOrDefault(d => d != null);

        // Merge Intel runtime values by display-class slot and MDF COM paths by registry view.
        var intelBySubKey = new Dictionary<string, GpuIntelRuntimeSpec>(StringComparer.OrdinalIgnoreCase);
        var intelMdfByView = new Dictionary<GpuRegistryView, GpuIntelMdfSpec>();
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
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
                                $"多张 Intel 显卡在同一注册表视图 {mdf.View} 下要求不同的 MDF 驱动库路径（{existingMdf.GuestPackagePath} 与 {mdf.GuestPackagePath}），已中止冲突写入。");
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
                    throw new InvalidOperationException($"Intel 显示类子键 {spec.DisplayClassSubKeyName} 存在多卡运行时配置冲突。");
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
                            $"多个驱动包在同一注册表视图 {mft.View} 下争夺同一 MFT CLSID {mft.Clsid}（{existingMft.GuestDllPath} 与 {mft.GuestDllPath}）。");
                    }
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

                string key = $"{vk.View}|{vk.GuestJsonPath}";
                if (vulkanByViewAndPath.TryGetValue(key, out var prevVk))
                {
                    vulkanByViewAndPath[key] = prevVk with
                    {
                        IsDriverIcd = prevVk.IsDriverIcd || vk.IsDriverIcd,
                        IsImplicitLayer = prevVk.IsImplicitLayer || vk.IsImplicitLayer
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
        //    and deterministically resolve multi-GPU shared targets (e.g., System32\vulkan-1.dll, OpenCL.dll) so GPU order never changes the winning binary.
        var allBoundRules = new List<GpuBoundFilePromotion>();
        foreach (GpuWindowsVendorPlan plan in orderedPlans)
        {
            foreach (GpuFilePromotionRule regRule in plan.RegistryFileRules)
            {
                if (guestCapabilities.SupportsTargetSubDir(regRule.TargetSubDir))
                    allBoundRules.Add(new GpuBoundFilePromotion(plan.PackagePlan, ClampProtectedRedistributableMode(regRule)));
            }

            foreach (GpuFilePromotionRule vendorRule in plan.VendorFileRules)
            {
                if (guestCapabilities.SupportsTargetSubDir(vendorRule.TargetSubDir))
                    allBoundRules.Add(new GpuBoundFilePromotion(plan.PackagePlan, ClampProtectedRedistributableMode(vendorRule)));
            }
        }

        IReadOnlyList<GpuBoundFilePromotion> resolvedPromotions = ResolveSharedTargetWinners(guestCapabilities, allBoundRules);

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
            intelMdfByView.Values.OrderBy(m => m.View).ToArray());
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

    private static IReadOnlyList<GpuBoundFilePromotion> ResolveSharedTargetWinners(
        GuestWindowsCapabilities guestCapabilities,
        IReadOnlyList<GpuBoundFilePromotion> candidates)
    {
        // Within a single package scope, CopyToVm* registry rules run before fixed vendor rules; preserve that intra-plan order
        // unless multiple distinct package scopes compete for the exact same destination path.
        var byDestination = new Dictionary<string, List<GpuBoundFilePromotion>>(StringComparer.OrdinalIgnoreCase);
        var destinationOrder = new List<string>();

        foreach (GpuBoundFilePromotion item in candidates)
        {
            string destKey = $@"{item.Rule.TargetSubDir.Trim('\\')}\{item.Rule.TargetName}";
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
            List<GpuBoundFilePromotion> group = byDestination[destKey];
            if (group.Count == 1)
            {
                finalList.Add(group[0]);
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
                        finalList.Add(item);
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
                        RequirePreferredPackage = true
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
                string searchDir = Path.Combine(pkgRoot, relDir);
                if (!Directory.Exists(searchDir)) continue;
                foreach (FileInfo f in new DirectoryInfo(searchDir).GetFiles(
                    pattern,
                    new EnumerationOptions
                    {
                        MatchCasing = MatchCasing.CaseInsensitive,
                        RecurseSubdirectories = string.IsNullOrEmpty(relDir)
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

    internal static void ApplySystemHivePlan(
        RegistryKey mountedSystemRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        Action<string>? onWarning = null)
    {
        IReadOnlyCollection<string> controlSets = GetOfflineControlSetNames(mountedSystemRoot, mountKeyName);
        string currentControlSet = GetOfflineCurrentControlSetName(mountedSystemRoot, mountKeyName);

        void HandleVendorSystemWarning(string message)
        {
            if (onWarning != null)
            {
                onWarning($"[GPU 注册表增强警告] {message}");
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
                        HandleVendorSystemWarning($"来宾离线服务键 {cs}\\Services\\nvlddmkm 已被非 NVIDIA 驱动占用（{existingImage}），已跳过覆盖。");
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

                    // Only remove bare-metal DCH marker DCHUVen in active control set.
                    if (cs.Equals(currentControlSet, StringComparison.OrdinalIgnoreCase) &&
                        svcKey.GetValue("DCHUVen") != null)
                    {
                        svcKey.DeleteValue("DCHUVen", throwOnMissingValue: false);
                    }
                }
            }
        }

        if (plan.IntelRuntimeSpecs.Count == 0) return;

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
            foreach (GpuIntelRuntimeSpec intelSpec in plan.IntelRuntimeSpecs)
            {
                using (var existingRuntimeKey = SafeOfflineRegistry.OpenVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    $@"{classRoot}\{intelSpec.DisplayClassSubKeyName}",
                    writable: false))
                {
                    if (existingRuntimeKey != null && !IsCompatibleIntelRuntimeTarget(existingRuntimeKey))
                    {
                        string conflictMsg = $"来宾离线显示类子键 {cs}\\{intelSpec.DisplayClassSubKeyName} 属于其他显示驱动，未写入 Intel 运行时注册表值。";
                        if (isCurrentCs)
                            HandleVendorSystemWarning(conflictMsg);
                        else
                            onWarning?.Invoke($"[GPU 注册表增强警告] {conflictMsg}");
                        continue;
                    }
                }

                using (var runtimeKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSystemRoot,
                    mountKeyName,
                    $@"{classRoot}\{intelSpec.DisplayClassSubKeyName}"))
                {
                    foreach (GpuRegistryValueSpec val in intelSpec.RuntimeValues)
                        runtimeKey.SetValue(val.Name, val.ToRegistryObject(), val.ToRegistryValueKind());
                }
            }
        }
    }

    internal static void ApplySoftwareHivePlan(
        RegistryKey mountedSoftwareRoot,
        string mountKeyName,
        GpuWindowsMergedPlan plan,
        bool ngxFilesVerifiedInGuest,
        bool drsDirectoryPreparedInGuest = true)
    {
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
                using var memberKey = SafeOfflineRegistry.CreateVerifiedSubKey(
                    mountedSoftwareRoot,
                    mountKeyName,
                    $@"{classesPrefix}\MediaFoundation\Transforms\Categories\{bareCategory}\{bareClsid}");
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
        plan.IntelRuntimeSpecs.Count > 0;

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

    private static string GetOfflineCurrentControlSetName(RegistryKey mountedSystemRoot, string mountKeyName)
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
