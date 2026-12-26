using System.Globalization;
using System.IO;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal enum GpuDriverClosureMode
{
    MinimalClosure,
    FullRepositoryFallback,
    Unresolved
}

internal sealed record GpuDriverClosureResult(
    GpuDriverClosureMode Mode,
    IReadOnlyList<string> SelectedPackageDirectories,
    string ReasonCode,
    string Reason,
    IReadOnlyList<string> Diagnostics)
{
    internal IReadOnlyDictionary<GpuDriverPackagePlan, string[]> PackagesByAdapter { get; init; } =
        new Dictionary<GpuDriverPackagePlan, string[]>();

    internal bool IsMinimal => Mode == GpuDriverClosureMode.MinimalClosure;

    /// <summary>为 true 表示精准闭包受阻但宿主机驱动库与主驱动包未触发硬拦截，可在用户明确确认后降级为全量同步。</summary>
    internal bool AllowsFullRepositoryFallback { get; init; }
}

/// <summary>从已验证的 Windows 驱动计划计算 FileRepository 目录闭包，区分候选歧义与无法复制的依赖。</summary>
internal static class GpuDriverClosureResolver
{
    // Windows 内置系统 INF（随来宾操作系统提供，不位于宿主第三方 FileRepository 包内）。
    private static readonly HashSet<string> InboxOsInfs = new(StringComparer.OrdinalIgnoreCase)
    {
        "basicdisplay.inf",
        "basicrender.inf",
        "c_display.inf",
        "c_extension.inf",
        "c_swcomponent.inf",
        "display.inf",
        "displayoverride.inf",
        "hdaudbus.inf",
        "hdaudio.inf",
        "hidserv.inf",
        "ks.inf",
        "kscaptur.inf",
        "ksfilter.inf",
        "machine.inf",
        "msdv.inf",
        "msports.inf",
        "ntprint.inf",
        "pci.inf",
        "umpass.inf",
        "usb.inf",
        "wdmaudio.inf",
        "wdma_usb.inf",
        "wpdmtp.inf",
        "wudfrd.inf"
    };

    internal static GpuDriverClosureResult Resolve(
        string hostFileRepository,
        IReadOnlyList<GpuDriverPackagePlan> packagePlans,
        GpuWindowsMergedPlan? mergedPlan = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostFileRepository);
        ArgumentNullException.ThrowIfNull(packagePlans);

        var diagnostics = new List<string>();
        var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walkedInfs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string repository = Path.GetFullPath(hostFileRepository);
        if (!Directory.Exists(repository))
            return Unresolved("REPOSITORY_MISSING", SR.Gpu_FileRepositoryNotFound(repository), diagnostics, allowsFullFallback: false);
        if (IsReparsePoint(repository))
            return Unresolved("REPARSE_POINT", SR.Gpu_FileRepositoryIsReparsePoint(repository), diagnostics, allowsFullFallback: false);
        if (packagePlans.Count == 0)
            return Unresolved("NO_GPU_PLAN", SR.Gpu_DriverPlanUnavailable, diagnostics, allowsFullFallback: false);

        if (packagePlans.Any(plan => !plan.HostPnpExtensionsProbed))
            return Unresolved("HOST_EXTENSIONS_UNPROBED", SR.Gpu_PnpDependencyDiscoveryIncomplete, diagnostics, allowsFullFallback: true);

        var primaryPackageNames = packagePlans
            .Select(plan => plan.PrimaryPackageName)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ownership = new Dictionary<GpuDriverPackagePlan, string[]>();
        foreach (GpuDriverPackagePlan plan in packagePlans)
        {
            var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (plan.Vendor == GpuDriverVendor.Unknown)
                return Unresolved("UNKNOWN_VENDOR", SR.Gpu_UnknownVendorRefusingCopy, diagnostics, allowsFullFallback: true);

            string rootName = plan.PrimaryPackageName;
            if (!TryGetPackageDirectory(repository, rootName, out DirectoryInfo? root, out string failure, out _))
                return Unresolved("PRIMARY_PACKAGE_INVALID", failure, diagnostics, allowsFullFallback: false);

            string primaryInf = FindPrimaryInf(root!, rootName);
            if (primaryInf.Length == 0)
                return Unresolved("PRIMARY_INF_UNPARSEABLE", SR.Gpu_PrimaryInfNotUnique(rootName), diagnostics, allowsFullFallback: true);

            var knownPackages = new HashSet<string>(
                plan.PackageNames
                    .Concat(plan.ExtensionPackageNames)
                    .Concat(plan.SoftwareComponentPackageNames)
                    .Where(x => !string.IsNullOrWhiteSpace(x)),
                StringComparer.OrdinalIgnoreCase);

            // CopyINF 是宿主安装时的暂存声明。仅在已绑定的主包上核对成功安装记录；
            Lazy<DriverImportRecord>? installed = null;
            if (!string.IsNullOrWhiteSpace(plan.PrimaryInfRelativePath) &&
                primaryInf.Equals(Path.Combine(root!.FullName, plan.PrimaryInfRelativePath), StringComparison.OrdinalIgnoreCase))
                installed = new(() => ReadInstallationRecord(repository, rootName, primaryInf));
            if (!WalkPackage(repository, root!, primaryInf, plan.PrimaryInfSection, plan.PrimaryInfSectionExt, knownPackages, owned, visited, diagnostics, out failure, out WalkFailureKind primaryWalkFailure, installed))
                return UnresolvedFromWalk(primaryWalkFailure, failure, diagnostics);

            foreach (string packageName in knownPackages)
            {
                if (packageName.Equals(rootName, StringComparison.OrdinalIgnoreCase) || primaryPackageNames.Contains(packageName))
                    continue;
                if (!TryGetPackageDirectory(repository, packageName, out DirectoryInfo? package, out failure, out bool companionMissingOnly))
                    return Unresolved("PACKAGE_INVALID", failure, diagnostics, allowsFullFallback: companionMissingOnly);
                if (!WalkPackage(repository, package!, FindPrimaryInf(package!, packageName), null, null, knownPackages, owned, visited, diagnostics, out failure, out WalkFailureKind companionWalkFailure))
                    return UnresolvedFromWalk(companionWalkFailure, failure, diagnostics);
            }
            selected.UnionWith(owned);
            ownership[plan] = owned.ToArray();
        }

        var emptyKnown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string packageName in (mergedPlan == null ? Enumerable.Empty<string>() : GetMergedPackageNames(mergedPlan)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            // 已由 packagePlans 按精确激活节（或依赖遍历）校验并纳入闭包的包不再以 activeSection=null 全表重扫，
            // 避免把无关 SKU 节（如笔记本专用 CopyINF=nvpcf.inf）误判为缺失依赖而触发全量回退。
            if (selected.Contains(packageName))
                continue;

            if (!TryGetPackageDirectory(repository, packageName, out DirectoryInfo? package, out string mergedFailure, out bool missingOnly))
            {
                if (missingOnly)
                    return Unresolved("STALE_UNVERIFIED", SR.Gpu_MergePlanPackageDirectoryMissing(packageName), diagnostics, allowsFullFallback: true);
                return Unresolved("MERGED_REFERENCE_UNSAFE", mergedFailure, diagnostics, allowsFullFallback: false);
            }

            if (!WalkPackage(repository, package!, FindPrimaryInf(package!, packageName), null, null, emptyKnown, selected, walkedInfs, diagnostics, out mergedFailure, out WalkFailureKind mergedWalkFailure))
                return Unresolved("MERGED_REFERENCE_UNSAFE", mergedFailure, diagnostics, allowsFullFallback: mergedWalkFailure != WalkFailureKind.SecurityViolation);
        }

        return new GpuDriverClosureResult(
            GpuDriverClosureMode.MinimalClosure,
            selected.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray(),
            "CLOSURE_COMPLETE",
            SR.Gpu_DriverClosureComplete,
            diagnostics) { PackagesByAdapter = ownership };
    }

    private static string ReferenceKey(string reference) =>
        (reference.StartsWith(@".\", StringComparison.Ordinal) ? reference[2..] : reference).ToLowerInvariant();

    private enum WalkFailureKind
    {
        Missing,
        Ambiguous,
        SecurityViolation
    }

    private static GpuDriverClosureResult UnresolvedFromWalk(WalkFailureKind kind, string failure, List<string> diagnostics) =>
        kind switch
        {
            WalkFailureKind.SecurityViolation => Unresolved("REPARSE_POINT", failure, diagnostics, allowsFullFallback: false),
            WalkFailureKind.Ambiguous => Unresolved("DEPENDENCY_AMBIGUOUS", failure, diagnostics, allowsFullFallback: true),
            _ => Unresolved("DEPENDENCY_MISSING", failure, diagnostics, allowsFullFallback: true)
        };

    private static bool WalkPackage(
        string repository,
        DirectoryInfo package,
        string infPath,
        string? activeSection,
        string? activeSectionExt,
        IReadOnlySet<string> knownHostPackages,
        HashSet<string> selected,
        HashSet<string> walkedInfs,
        List<string> diagnostics,
        out string failure,
        out WalkFailureKind failureKind,
        Lazy<DriverImportRecord>? installed = null,
        string sourcePrefix = "")
    {
        failure = string.Empty;
        failureKind = WalkFailureKind.Missing;
        if (infPath.Length == 0)
        {
            failure = SR.Gpu_PackageInfParseFailed(package.Name);
            return false;
        }
        if (IsReparsePoint(package.FullName) || !IsWithin(repository, package.FullName))
        {
            failure = SR.Gpu_ReparsePackageDirectoryInvalid(package.FullName);
            failureKind = WalkFailureKind.SecurityViolation;
            return false;
        }

        selected.Add(package.Name);
        string fullInfPath = Path.GetFullPath(infPath);
        string wholeInfKey = $"{fullInfPath}|*";
        if (walkedInfs.Contains(wholeInfKey)) return true;
        string walkKey = string.IsNullOrWhiteSpace(activeSection)
            ? wholeInfKey
            : $"{fullInfPath}|{activeSection.Trim()}|{activeSectionExt?.Trim() ?? string.Empty}";
        if (!walkedInfs.Add(walkKey)) return true;

        try
        {
            using var inf = new DriverInfFile(new FileInfo(fullInfPath));
            string? sourceDriverVer = GpuDriverPackageResolver.ReadNormalizedDriverVersion(inf);
            var localSections = inf.ReadSectionNames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var references = new List<(string Kind, string Value, bool OptionalIfInbox)>();
            var seenReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 若已知当前适配器激活安装节（含 InfSectionExt 装饰），沿激活节、其标准子节及同文件递归 Needs 节追踪，
            // 避免把其他无关 SKU 节的 CopyINF（如笔记本专用组件或异架构节）误判为缺失依赖。
            IReadOnlyList<string> rootSections = GpuDriverPackageResolver.ResolveActiveInfSections(
                localSections,
                activeSection,
                activeSectionExt,
                package.Name);
            IReadOnlyList<string> sectionsToScan = GpuDriverPackageResolver.ExpandSectionsWithLocalNeeds(
                inf,
                rootSections,
                package.Name,
                activeSectionExt);

            foreach (string section in sectionsToScan)
            {
                var sectionIncludes = new List<string>();
                var sectionNeeds = new List<string>();
                foreach ((string key, string[] fields) in inf.ReadKeyValueSection(section))
                {
                    if (key.Equals("CopyINF", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string field in fields.Where(IsInf))
                        {
                            string norm = field.Trim().Trim('"').Replace('/', '\\');
                            if (seenReferences.Add($"CopyINF|{norm}"))
                                references.Add(("CopyINF", norm, false));
                        }
                    }
                    else if (key.Equals("Include", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string field in fields.Where(IsInf))
                        {
                            string norm = field.Trim().Trim('"').Replace('/', '\\');
                            sectionIncludes.Add(norm);
                            if (seenReferences.Add($"Include|{norm}"))
                                references.Add(("Include", norm, true));
                        }
                    }
                    else if (key.Equals("Needs", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (string need in fields.Where(x => !string.IsNullOrWhiteSpace(x)))
                            sectionNeeds.Add(need.Trim().Trim('"'));
                    }
                }

                // 在 INF 语义中 Needs 指向同节 Include 引入的目标节（或本文件内的节）；
                // 仅当既不在本节 Include 对应 INF 范围内、也不在本文件内时才按未知未决边拒绝。
                if (sectionNeeds.Count > 0 && sectionIncludes.Count == 0)
                {
                    foreach (string need in sectionNeeds)
                    {
                        bool matchedLocal = localSections.Contains(need) ||
                                            localSections.Any(s => s.StartsWith(need + ".", StringComparison.OrdinalIgnoreCase));
                        if (!matchedLocal && !need.Contains('%'))
                        {
                            failure = SR.Gpu_InfNeedsMissingInclude(package.Name,section,need);
                            return false;
                        }
                    }
                }
            }

            foreach ((string kind, string value, bool optionalIfInbox) in references)
            {
                string relativeValue = value.Trim().Trim('"').Replace('/', '\\');
                string name = Path.GetFileName(relativeValue);
                if (string.IsNullOrWhiteSpace(name)) continue;

                // 内置系统 INF 属于来宾操作系统自身，不在 FileRepository 闭包范围内（先于 FileRepository 扫描过滤）。
                if (optionalIfInbox && !name.StartsWith("oem", StringComparison.OrdinalIgnoreCase) &&
                    (InboxOsInfs.Contains(name) || IsSystemInboxInfPresent(name)))
                {
                    diagnostics.Add(SR.Gpu_SkippingInboxIncludeInf(name));
                    continue;
                }

                var candidates = new List<string>();
                if (relativeValue.Contains('\\'))
                {
                    string relativePath = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fullInfPath)!, relativeValue));
                    if (IsWithin(repository, relativePath) && File.Exists(relativePath))
                    {
                        if (IsReparsePoint(relativePath))
                        {
                            failure = SR.Gpu_ReparseDependencyFile(relativePath);
                            failureKind = WalkFailureKind.SecurityViolation;
                            return false;
                        }
                        candidates.Add(relativePath);
                    }
                }

                if (candidates.Count == 0)
                {
                    // 先在当前包目录内查找同包伴随 INF，再向全 FileRepository 检索。
                    candidates = FindInfCandidatesInDirectory(package.FullName, name);
                }

                if (candidates.Count == 0)
                {
                    candidates = FindInfCandidates(repository, name);
                    if (kind == "CopyINF")
                    {
                        string referenceKey = Path.Combine(sourcePrefix, ReferenceKey(relativeValue));
                        if (installed?.Value.Omitted.Contains(referenceKey) == true &&
                            !installed.Value.CopiedTo.ContainsKey(referenceKey))
                        {
                            // A separately bound package can still supply a component omitted by
                            // the original installer. An unrelated package with the same name cannot.
                            candidates = candidates.Where(c =>
                                TryGetTopLevelPackageDirectory(repository, c, out var pkg, out _) &&
                                knownHostPackages.Contains(pkg!.Name)).ToList();
                            if (candidates.Count == 0)
                            {
                                diagnostics.Add($"[CopyINF] {package.Name} | {relativeValue} | omitted during successful host install");
                                continue;
                            }
                        }
                    }
                }

                // CopyINF 声明中常包含伴随安装的独立硬件设备驱动（如 HDMI 音频 Class=MEDIA、USB-C 控制器 Class=UCM/USB 等），
                // GPU-PV 仅虚拟化渲染设备，不会加载这类非显卡设备类包；仅当全部候选均明确属于非显卡独立硬件设备类时跳过。
                if (kind.Equals("CopyINF", StringComparison.OrdinalIgnoreCase) &&
                    candidates.Count > 0 &&
                    candidates.All(IsNonGpuHardwareClassInf))
                {
                    diagnostics.Add(SR.Gpu_SkippingNonDisplayCopyInf(name));
                    continue;
                }

                // 当宿主升级残留多个历史版本或跨架构伴随包时，依次按 PnP 探测集合、同代 DriverVer、父包架构与最高 DriverVer 消歧。
                if (candidates.Count > 1 && knownHostPackages.Count > 0)
                {
                    var pnpMatched = candidates
                        .Where(c => TryGetTopLevelPackageDirectory(repository, c, out DirectoryInfo? pkg, out _) &&
                                    knownHostPackages.Contains(pkg!.Name))
                        .ToList();
                    if (pnpMatched.Count > 0)
                        candidates = pnpMatched;
                }

                if (kind == "CopyINF" && candidates.Count > 1 && installed != null &&
                    installed.Value.CopiedTo.TryGetValue(Path.Combine(sourcePrefix, ReferenceKey(relativeValue)), out var destinations))
                {
                    candidates = candidates.Where(path => destinations.Contains(Path.GetRelativePath(repository, path))).ToList();
                }

                if (candidates.Count > 1 && !string.IsNullOrWhiteSpace(sourceDriverVer))
                {
                    var verMatched = candidates
                        .Where(c => string.Equals(ReadNormalizedDriverVersion(c), sourceDriverVer, StringComparison.OrdinalIgnoreCase))
                        .ToList();
                    if (verMatched.Count > 0)
                        candidates = verMatched;
                }

                if (candidates.Count > 1)
                {
                    string? parentArch = GpuDriverPackageResolver.InferInfArchToken(package.Name, activeSectionExt);
                    if (!string.IsNullOrEmpty(parentArch))
                    {
                        var archMatched = candidates
                            .Where(c => TryGetTopLevelPackageDirectory(repository, c, out DirectoryInfo? pkg, out _) &&
                                        string.Equals(
                                            GpuDriverPackageResolver.InferInfArchToken(pkg!.Name, null),
                                            parentArch,
                                            StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        if (archMatched.Count > 0)
                            candidates = archMatched;
                    }
                }

                if (candidates.Count > 1 && TrySelectUniqueHighestDriverVerCandidate(candidates, out string? newestCandidate))
                {
                    candidates = [newestCandidate!];
                }

                if (candidates.Count != 1)
                {
                    failure = SR.Gpu_DriverCandidateAmbiguous(kind,name,candidates.Count);
                    if (candidates.Count > 1)
                    {
                        failure = "AMBIGUOUS: " + failure;
                        failureKind = WalkFailureKind.Ambiguous;
                    }
                    return false;
                }

                string targetInf = candidates[0];
                if (!TryGetTopLevelPackageDirectory(repository, targetInf, out DirectoryInfo? targetPackage, out string topFailure, out bool isSecurityViolation))
                {
                    failure = topFailure;
                    failureKind = isSecurityViolation ? WalkFailureKind.SecurityViolation : WalkFailureKind.Missing;
                    return false;
                }

                Lazy<DriverImportRecord>? childRecord = null;
                string childPrefix = "";
                if (kind == "CopyINF" && installed != null)
                {
                    string source = Path.Combine(sourcePrefix, ReferenceKey(relativeValue));
                    if (installed.Value.CopiedTo.TryGetValue(source, out var copied) &&
                        copied.Contains(Path.GetRelativePath(repository, targetInf)))
                    {
                        childRecord = installed;
                        childPrefix = Path.GetDirectoryName(source) ?? "";
                    }
                }
                if (!WalkPackage(repository, targetPackage!, targetInf, null, null, knownHostPackages, selected, walkedInfs,
                        diagnostics, out failure, out failureKind, childRecord, childPrefix))
                    return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            failure = SR.Gpu_InfParseFailed(fullInfPath,ex.Message);
            return false;
        }
    }

    internal sealed class DriverImportRecord
    {
        internal HashSet<string> Omitted { get; } = new(StringComparer.OrdinalIgnoreCase);
        internal Dictionary<string, HashSet<string>> CopiedTo { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private static DriverImportRecord ReadInstallationRecord(string repository, string packageName, string primaryInf)
    {
        var store = new DirectoryInfo(repository);
        var windows = store.Parent?.Parent?.Parent;
        if (windows == null || !Path.Combine(windows.FullName, "System32", "DriverStore", "FileRepository")
                .Equals(store.FullName, StringComparison.OrdinalIgnoreCase))
            return new();
        // Use logs from the same Windows image as the store. A standalone archive has no installation history.
        var latest = new DriverImportRecord();
        string logs = Path.Combine(windows.FullName, "INF");
        if (!Directory.Exists(logs)) return latest;
        IEnumerable<string> history;
        try
        {
            history = Directory.GetFiles(logs, "setupapi.*.log").Where(path =>
                Path.GetFileName(path).StartsWith("setupapi.dev.", StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(path).StartsWith("setupapi.offline.", StringComparison.OrdinalIgnoreCase))
                .OrderBy(File.GetLastWriteTimeUtc).ThenBy(path => path, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return latest; }
        foreach (string log in history)
        {
            try
            {
                // SetupAPI emits the system ANSI code page on Windows, or a BOM for Unicode logs.
                var encoding = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(0) ?? System.Text.Encoding.UTF8;
                latest = ReadImportRecord(File.ReadLines(log, encoding), packageName, primaryInf) ?? latest;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return latest;
    }

    internal static DriverImportRecord? ReadImportRecord(IEnumerable<string> lines, string packageName, string primaryInf)
    {
        string[] headers = [">>>  [Driver Install (DrvSetupInstallDriver) - ", ">>>  [Import Driver Package - "];
        const string missing = "CopyINF driver package '";
        const string suffix = "' does not exist";
        const string copyStart = "Copying '";
        const string separator = "' to '";
        const string storeMarker = @"\System32\DriverStore\FileRepository\";
        DriverImportRecord? latest = null;
        var transaction = new DriverImportRecord();
        string? prefix = null;
        bool registered = false;
        foreach (string line in lines)
        {
            if (line.StartsWith(">>>  [", StringComparison.Ordinal))
            {
                prefix = null;
                registered = false;
                string? header = Array.Find(headers, h => line.StartsWith(h, StringComparison.Ordinal));
                if (header != null && line.EndsWith(']'))
                {
                    string source = line[header.Length..^1];
                    if (Path.IsPathFullyQualified(source) &&
                        Path.GetFileName(source).Equals(Path.GetFileName(primaryInf), StringComparison.OrdinalIgnoreCase))
                    {
                        prefix = Path.GetDirectoryName(source) + Path.DirectorySeparatorChar;
                        transaction = new();
                    }
                }
                continue;
            }
            if (prefix == null) continue;
            if (line.StartsWith("<<<  [Exit status:", StringComparison.Ordinal))
            {
                if (registered && line.TrimEnd() is "<<<  [Exit status: SUCCESS]" or "<<<  [Exit status: SUCCESS (REBOOT_REQUIRED)]")
                    latest = transaction;
                prefix = null;
                continue;
            }
            if (line.Contains($"Registered driver package '{packageName}' with '", StringComparison.OrdinalIgnoreCase))
                registered = true;
            int start = line.IndexOf(missing, StringComparison.Ordinal);
            if (start >= 0 && line.EndsWith(suffix, StringComparison.Ordinal))
            {
                string path = line[(start + missing.Length)..^suffix.Length];
                if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    transaction.Omitted.Add(ReferenceKey(path[prefix.Length..]));
                continue;
            }
            if (!line.EndsWith(".inf'.", StringComparison.OrdinalIgnoreCase)) continue;
            int copy = line.IndexOf(copyStart, StringComparison.Ordinal);
            int split = line.IndexOf(separator, StringComparison.Ordinal);
            if (copy < 0 || split < copy + copyStart.Length) continue;
            string from = line[(copy + copyStart.Length)..split];
            string to = line[(split + separator.Length)..^2];
            int marker = to.IndexOf(storeMarker, StringComparison.OrdinalIgnoreCase);
            if (marker < 0 || !from.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(from).Equals(Path.GetFileName(to), StringComparison.OrdinalIgnoreCase)) continue;
            string key = ReferenceKey(from[prefix.Length..]);
            if (!transaction.CopiedTo.TryGetValue(key, out var set))
                transaction.CopiedTo[key] = set = new(StringComparer.OrdinalIgnoreCase);
            set.Add(to[(marker + storeMarker.Length)..]);
        }
        return latest;
    }
    private static readonly HashSet<string> NonGpuHardwareClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "MEDIA",
        "AudioEndpoint",
        "AudioProcessingObject",
        "USB",
        "USBDevice",
        "USBConnectorManager",
        "UCM",
        "HIDClass",
        "Bluetooth",
        "Sensor",
        "Camera",
        "Image",
        "Monitor"
    };

    internal static bool IsNonGpuHardwareClassInf(string infPath)
    {
        try
        {
            using var inf = new DriverInfFile(new FileInfo(infPath));
            string[]? cls = inf.ReadFields("Version", "Class");
            if (cls == null || cls.Length == 0) return false;
            string className = cls[0].Trim().Trim('"');
            return NonGpuHardwareClasses.Contains(className);
        }
        catch
        {
            return false;
        }
    }

    private static string? ReadNormalizedDriverVersion(string infPath)
    {
        try
        {
            using var inf = new DriverInfFile(new FileInfo(infPath));
            return ReadNormalizedDriverVersion(inf);
        }
        catch
        {
            return null;
        }
    }

    private static readonly EnumerationOptions SafeRecursiveInfEnumeration = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        MatchCasing = MatchCasing.CaseInsensitive,
        IgnoreInaccessible = true
    };

    private static string? ReadNormalizedDriverVersion(DriverInfFile inf)
        => GpuDriverPackageResolver.ReadNormalizedDriverVersion(inf);

    internal readonly record struct ParsedDriverVer(uint V0, uint V1, uint V2, uint V3, DateOnly Date) : IComparable<ParsedDriverVer>
    {
        public int CompareTo(ParsedDriverVer other)
        {
            int c = V0.CompareTo(other.V0);
            if (c != 0) return c;
            c = V1.CompareTo(other.V1);
            if (c != 0) return c;
            c = V2.CompareTo(other.V2);
            if (c != 0) return c;
            c = V3.CompareTo(other.V3);
            if (c != 0) return c;
            return Date.CompareTo(other.Date);
        }
    }

    internal static bool TryParseDriverVer(string? normalizedDriverVer, out ParsedDriverVer parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(normalizedDriverVer))
            return false;

        string[] parts = normalizedDriverVer.Split(',');
        if (parts.Length is < 1 or > 2)
            return false;

        string dateText = parts[0].Trim();
        string[] dateFormats = ["M/d/yyyy", "MM/dd/yyyy", "M-d-yyyy", "MM-dd-yyyy", "yyyy-MM-dd", "yyyy/MM/dd"];
        if (!DateOnly.TryParseExact(dateText, dateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            return false;

        uint v0 = 0, v1 = 0, v2 = 0, v3 = 0;
        if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[1]))
        {
            string[] segs = parts[1].Trim().Split('.');
            if (segs.Length is < 1 or > 4)
                return false;

            Span<uint> vals = stackalloc uint[4];
            for (int i = 0; i < segs.Length; i++)
            {
                if (!uint.TryParse(segs[i], NumberStyles.None, CultureInfo.InvariantCulture, out vals[i]))
                    return false;
            }
            v0 = vals[0];
            v1 = vals[1];
            v2 = vals[2];
            v3 = vals[3];
        }

        parsed = new ParsedDriverVer(v0, v1, v2, v3, date);
        return true;
    }

    private static bool TrySelectUniqueHighestDriverVerCandidate(IReadOnlyList<string> candidates, out string? winner)
    {
        winner = null;
        if (candidates.Count < 2)
            return false;

        string? bestCandidate = null;
        ParsedDriverVer bestVer = default;
        bool tied = false;

        foreach (string candidate in candidates)
        {
            if (!TryParseDriverVer(ReadNormalizedDriverVersion(candidate), out ParsedDriverVer ver))
                return false;

            if (bestCandidate == null)
            {
                bestCandidate = candidate;
                bestVer = ver;
                continue;
            }

            int cmp = ver.CompareTo(bestVer);
            if (cmp > 0)
            {
                bestCandidate = candidate;
                bestVer = ver;
                tied = false;
            }
            else if (cmp == 0)
            {
                tied = true;
            }
        }

        if (bestCandidate == null || tied)
            return false;

        winner = bestCandidate;
        return true;
    }

    private static bool IsSystemInboxInfPresent(string infName)
    {
        if (Path.GetFileName(infName) != infName) return false;
        string windowsInf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", infName);
        return File.Exists(windowsInf);
    }

    private static List<string> FindInfCandidatesInDirectory(string directory, string infName)
    {
        if (IsReparsePoint(directory)) return [];
        return Directory.EnumerateFiles(directory, infName, SafeRecursiveInfEnumeration)
            .Where(f => !IsReparsePoint(f))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> FindInfCandidates(string repository, string infName)
    {
        var results = new List<string>();
        foreach (string dir in Directory.EnumerateDirectories(repository))
        {
            if (IsReparsePoint(dir)) continue;
            try
            {
                foreach (string file in Directory.EnumerateFiles(dir, infName, SafeRecursiveInfEnumeration))
                {
                    if (!IsReparsePoint(file)) results.Add(file);
                }
            }
            catch (UnauthorizedAccessException)
            {
                // 跳过宿主无权读取的非关联驱动目录。
            }
        }
        return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool TryGetTopLevelPackageDirectory(string repository, string filePath, out DirectoryInfo? packageDir, out string failure)
        => TryGetTopLevelPackageDirectory(repository, filePath, out packageDir, out failure, out _);

    private static bool TryGetTopLevelPackageDirectory(
        string repository,
        string filePath,
        out DirectoryInfo? packageDir,
        out string failure,
        out bool isSecurityViolation)
    {
        packageDir = null;
        failure = string.Empty;
        isSecurityViolation = false;
        string fullRepo = Path.GetFullPath(repository).TrimEnd(Path.DirectorySeparatorChar);
        string fullFile = Path.GetFullPath(filePath);
        if (!IsWithin(fullRepo, fullFile))
        {
            failure = SR.Gpu_ReparseDependencyPathEscapes(fullFile);
            isSecurityViolation = true;
            return false;
        }

        string relative = Path.GetRelativePath(fullRepo, fullFile);
        int firstSep = relative.IndexOf(Path.DirectorySeparatorChar);
        if (firstSep <= 0)
        {
            failure = SR.Gpu_DependencyOutsidePackageDirectory(fullFile);
            isSecurityViolation = true;
            return false;
        }

        string topPackageName = relative[..firstSep];
        string topPackagePath = Path.Combine(fullRepo, topPackageName);
        if (!Directory.Exists(topPackagePath) || IsReparsePoint(topPackagePath))
        {
            failure = SR.Gpu_ReparseTopLevelPackageDirectoryInvalid(topPackagePath);
            isSecurityViolation = true;
            return false;
        }

        packageDir = new DirectoryInfo(topPackagePath);
        return true;
    }

    internal static string FindPrimaryInf(DirectoryInfo package, string packageName)
    {
        // FileRepository 包目录命名遵循 <infName>_<arch>_<hash>（如 nv_dispi.inf_amd64_xxxx），
        // 不能按首个下划线拆分，必须精确截取到 ".inf_"。
        int infMarker = packageName.IndexOf(".inf_", StringComparison.OrdinalIgnoreCase);
        if (infMarker > 0)
        {
            string expectedInfName = packageName[..(infMarker + 4)];
            string[] exact = Directory.EnumerateFiles(package.FullName, expectedInfName, SafeRecursiveInfEnumeration)
                .Where(f => !IsReparsePoint(f))
                .ToArray();
            if (exact.Length == 1) return exact[0];
        }

        string[] all = Directory.EnumerateFiles(package.FullName, "*.inf", SafeRecursiveInfEnumeration)
            .Where(f => !IsReparsePoint(f))
            .ToArray();
        return all.Length == 1 ? all[0] : string.Empty;
    }

    private static IEnumerable<string> ExtractPackagesFromRegistryValue(GpuRegistryValueSpec value)
    {
        if (value.StringValue != null && TryExtractPackageName(value.StringValue, out string singlePkg))
            yield return singlePkg;
        if (value.MultiStringValue != null)
        {
            foreach (string entry in value.MultiStringValue)
                if (!string.IsNullOrWhiteSpace(entry) && TryExtractPackageName(entry, out string multiPkg))
                    yield return multiPkg;
        }
    }

    private static IEnumerable<string> GetMergedPackageNames(GpuWindowsMergedPlan plan)
    {
        foreach (GpuBoundFilePromotion x in plan.FilePromotions)
            foreach (string p in x.Rule.PreferredPackageNames ?? Array.Empty<string>())
                yield return p;
        foreach (GpuMftRegistrationSpec x in plan.MftSpecs) yield return x.PackageName;
        foreach (GpuVulkanManifestSpec x in plan.VulkanSpecs) yield return x.PackageName;
        foreach (GpuOpenClIcdSpec x in plan.OpenClSpecs) yield return x.PackageName;
        foreach (GpuIntelMdfSpec x in plan.IntelMdfSpecs ?? Array.Empty<GpuIntelMdfSpec>()) yield return x.PrimaryPackageName;
        if (plan.NvidiaNgxSpec != null) yield return plan.NvidiaNgxSpec.PrimaryPackageName;
        if (plan.NvidiaDrsSpec != null) yield return plan.NvidiaDrsSpec.PrimaryPackageName;
        if (plan.NvidiaServiceSpec != null)
        {
            foreach (GpuRegistryValueSpec value in plan.NvidiaServiceSpec.Values)
                foreach (string pkg in ExtractPackagesFromRegistryValue(value))
                    yield return pkg;
            foreach (GpuNvidiaServiceSubkeySpec subkey in plan.NvidiaServiceSpec.Subkeys ?? Array.Empty<GpuNvidiaServiceSubkeySpec>())
                foreach (GpuRegistryValueSpec value in subkey.Values)
                    foreach (string pkg in ExtractPackagesFromRegistryValue(value))
                        yield return pkg;
        }
        foreach (GpuIntelRuntimeSpec runtime in plan.IntelRuntimeSpecs)
            foreach (GpuRegistryValueSpec value in runtime.RuntimeValues)
                foreach (string pkg in ExtractPackagesFromRegistryValue(value))
                    yield return pkg;
        foreach (GpuIntelNpuRuntimeSpec npuRuntime in plan.IntelNpuRuntimeSpecsOrEmpty)
        {
            yield return npuRuntime.PrimaryPackageName;
            if (TryExtractPackageName(npuRuntime.LevelZeroDriverPath, out string npuPkg))
                yield return npuPkg;
        }
    }

    private static bool TryExtractPackageName(string value, out string package)
    {
        package = string.Empty;
        string normalized = value.Replace('/', '\\');
        int marker = normalized.IndexOf(@"\FileRepository\", StringComparison.OrdinalIgnoreCase);
        if (marker < 0) return false;
        string remainder = normalized[(marker + @"\FileRepository\".Length)..];
        int slash = remainder.IndexOf('\\');
        package = slash < 0 ? remainder : remainder[..slash];
        return !string.IsNullOrWhiteSpace(package);
    }

    private static bool TryGetPackageDirectory(
        string repository,
        string name,
        out DirectoryInfo? directory,
        out string failure,
        out bool missingOnly)
    {
        directory = null;
        failure = string.Empty;
        missingOnly = false;
        if (Path.GetFileName(name) != name || name.Contains("..", StringComparison.Ordinal))
        {
            failure = SR.Gpu_PackageDirectoryNameInvalid(name);
            return false;
        }
        string path = Path.Combine(repository, name);
        if (!IsWithin(repository, path))
        {
            failure = SR.Gpu_PackageDirectoryEscapesBoundary(path);
            return false;
        }
        if (!Directory.Exists(path))
        {
            missingOnly = true;
            failure = SR.Gpu_PackageDirectoryNotFound(path);
            return false;
        }
        if (IsReparsePoint(path))
        {
            failure = SR.Gpu_PackageDirectoryIsReparsePoint(path);
            return false;
        }
        directory = new DirectoryInfo(path);
        return true;
    }

    private static bool IsInf(string value) => value.Trim().Trim('"').EndsWith(".inf", StringComparison.OrdinalIgnoreCase);
    private static bool IsReparsePoint(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch { return true; }
    }
    private static bool IsWithin(string root, string path) =>
        Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    private static GpuDriverClosureResult Unresolved(string code, string reason, List<string> diagnostics, bool allowsFullFallback = false) =>
        new(GpuDriverClosureMode.Unresolved,
            Array.Empty<string>(), code, reason, diagnostics)
        {
            AllowsFullRepositoryFallback = allowsFullFallback
        };
}
