using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ExHyperV.Services;

internal readonly record struct VerifiedPackageFile(
    string PackageName,
    string PackageRelativePath,
    string HostFullPath,
    string GuestRuntimePath,
    PeBinaryArchitecture Architecture);

/// <summary>
/// 从宿主机注册表与选中驱动包中只读提取并严格校验包内文件归属与二进制架构。
/// </summary>
internal static class GpuWindowsHostCollector
{
    internal const string VideoEncoderCategoryGuid = "{f79eac7d-e545-4387-bdee-d647d7bde42a}";
    internal const string VideoDecoderCategoryGuid = "{d6c02d4b-6833-45b4-971a-05a4b04bab91}";

    internal static GpuWindowsHostSnapshot CaptureHostSnapshot(GpuDriverPackagePlan packagePlan)
    {
        IReadOnlyList<GpuFilePromotionRule> regRules;
        try
        {
            regRules = GpuDriverPromotionBuilder.CollectRegistryPromotions(packagePlan, includeWow64: true);
        }
        catch (Exception ex)
        {
            Tools.CoreDiagnostics.Report("RegistryPromotionReadFailed", error: ex);
            regRules = Array.Empty<GpuFilePromotionRule>();
        }

        GpuNvidiaServiceSpec? nvidiaService = null;
        if (!packagePlan.IsComputeAccelerator && packagePlan.Vendor == GpuDriverVendor.Nvidia)
        {
            try
            {
                nvidiaService = ReadNvidiaServiceSpec(packagePlan);
            }
            catch (Exception ex)
            {
                Tools.CoreDiagnostics.Report("NvidiaServiceSpecReadFailed", error: ex);
            }
        }

        GpuIntelRuntimeSpec? intelRuntime = null;
        if (!packagePlan.IsComputeAccelerator && packagePlan.Vendor == GpuDriverVendor.Intel)
        {
            try
            {
                intelRuntime = ReadIntelRuntimeSpec(packagePlan);
            }
            catch (Exception ex)
            {
                Tools.CoreDiagnostics.Report("IntelRuntimeSpecReadFailed", error: ex);
            }
        }

        GpuIntelNpuRuntimeSpec? intelNpuRuntime = null;
        if (packagePlan.IsComputeAccelerator && packagePlan.Vendor == GpuDriverVendor.Intel)
        {
            try
            {
                intelNpuRuntime = ReadIntelNpuRuntimeSpec(packagePlan);
            }
            catch (Exception ex)
            {
                Tools.CoreDiagnostics.Report("IntelNpuRuntimeSpecReadFailed", error: ex);
            }
        }

        IReadOnlyList<GpuMftRegistrationSpec> mfts;
        try
        {
            mfts = CollectHostMfts(packagePlan);
        }
        catch (Exception ex)
        {
            Tools.CoreDiagnostics.Report("HostMftCollectionFailed", error: ex);
            mfts = Array.Empty<GpuMftRegistrationSpec>();
        }

        IReadOnlyList<GpuVulkanManifestSpec> vulkan;
        IReadOnlyList<GpuOpenClIcdSpec> openCl;
        IReadOnlySet<string> disabledKhronos;
        try
        {
            (vulkan, openCl, disabledKhronos) = CollectHostKhronosSpecsWithDisabled(packagePlan);
        }
        catch (Exception ex)
        {
            Tools.CoreDiagnostics.Report("HostKhronosCollectionFailed", error: ex);
            vulkan = Array.Empty<GpuVulkanManifestSpec>();
            openCl = Array.Empty<GpuOpenClIcdSpec>();
            disabledKhronos = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        IReadOnlyList<GpuVgpuDriverMetadataSpec> vgpuMetadata = CollectVgpuDriverMetadata(packagePlan);
        return new GpuWindowsHostSnapshot(regRules, nvidiaService, intelRuntime, mfts, vulkan, openCl,
            disabledKhronos, vgpuMetadata, IntelNpuRuntimeSpec: intelNpuRuntime);
    }

    private static IReadOnlyList<GpuVgpuDriverMetadataSpec> CollectVgpuDriverMetadata(GpuDriverPackagePlan packagePlan)
    {
        if (packagePlan.IsComputeAccelerator || string.IsNullOrWhiteSpace(packagePlan.DisplayClassSubKeyName))
            return Array.Empty<GpuVgpuDriverMetadataSpec>();

        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var adapter = machine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\{packagePlan.DisplayClassSubKeyName}",
                writable: false);
            if (adapter == null || adapter.GetValueKind("DriverDate") != RegistryValueKind.String ||
                adapter.GetValueKind("DriverDateData") != RegistryValueKind.Binary ||
                adapter.GetValueKind("DriverVersion") != RegistryValueKind.String)
                return Array.Empty<GpuVgpuDriverMetadataSpec>();

            string driverDate = adapter.GetValue("DriverDate", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
            string driverVersion = adapter.GetValue("DriverVersion", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
            byte[]? dateData = adapter.GetValue("DriverDateData", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as byte[];
            if (!IsValidHostDriverDateAndVersion(driverDate, dateData, driverVersion))
                return Array.Empty<GpuVgpuDriverMetadataSpec>();

            string? deviceDescription = TryNormalizeHostDeviceDescription(
                adapter.GetValue("DriverDesc", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string);

            return new[] { new GpuVgpuDriverMetadataSpec(
                packagePlan.Vendor,
                packagePlan.PrimaryPackageName,
                driverDate.Trim(),
                dateData!.ToArray(),
                driverVersion.Trim(),
                packagePlan.PartitionChannelGuid,
                packagePlan.HostInstanceId,
                deviceDescription) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Tools.CoreDiagnostics.Report("VgpuDriverMetadataReadFailed", error: ex);
            return Array.Empty<GpuVgpuDriverMetadataSpec>();
        }
    }

    internal static string? TryNormalizeHostDeviceDescription(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        string trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Length > 256)
            return null;

        foreach (char c in trimmed)
        {
            if (char.IsControl(c))
                return null;
        }

        if (trimmed.Equals("Microsoft Virtual Render Driver", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Microsoft Hyper-V Virtual Render Driver", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Microsoft Basic Display Adapter", StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals("Microsoft Remote Display Adapter", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed;
    }

    internal static bool IsValidHostDriverDateAndVersion(string? driverDate, byte[]? dateData, string? driverVersion)
    {
        if (string.IsNullOrWhiteSpace(driverDate) || string.IsNullOrWhiteSpace(driverVersion) ||
            dateData is not { Length: 8 } || dateData.All(b => b == 0))
            return false;

        if (!Version.TryParse(driverVersion.Trim(), out _))
            return false;

        long fileTime = BitConverter.ToInt64(dateData, 0);
        if (fileTime <= 0)
            return false;

        DateTime binaryUtcDate;
        try
        {
            binaryUtcDate = DateTime.FromFileTimeUtc(fileTime).Date;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        string[] formats = ["M-d-yyyy", "M/d/yyyy", "yyyy-M-d", "yyyy/M/d", "MM-dd-yyyy", "MM/dd/yyyy", "yyyy-MM-dd"];
        if (DateTime.TryParseExact(driverDate.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedDate) ||
            DateTime.TryParse(driverDate.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out parsedDate))
        {
            return parsedDate.Date == binaryUtcDate;
        }

        return false;
    }

    private static readonly string[] ControlledDriverStorePrefixes =
    {
        @"C:\Windows\System32\DriverStore\FileRepository\",
        @"%SystemRoot%\System32\DriverStore\FileRepository\",
        @"%windir%\System32\DriverStore\FileRepository\",
        @"\SystemRoot\System32\DriverStore\FileRepository\"
    };

    internal static bool TryResolveVerifiedPackageFile(
        string? rawPath,
        GpuDriverPackagePlan packagePlan,
        bool requirePeBinary,
        out VerifiedPackageFile resolved)
    {
        resolved = default;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string candidate = rawPath.Trim().Trim('"');
        if (candidate.Length == 0 || candidate.IndexOf('\0') >= 0)
            return false;

        // Reject UNC, device paths, and alternate data streams.
        if (candidate.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        string normalized = candidate.Replace('/', '\\');
        string? tailAfterRepo = null;
        foreach (string prefix in ControlledDriverStorePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                tailAfterRepo = normalized[prefix.Length..];
                break;
            }
        }

        if (tailAfterRepo == null)
        {
            string hostRepoPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packagePlan.HostFileRepository)) + @"\";
            if (normalized.StartsWith(hostRepoPrefix, StringComparison.OrdinalIgnoreCase))
                tailAfterRepo = normalized[hostRepoPrefix.Length..];
        }

        if (string.IsNullOrWhiteSpace(tailAfterRepo))
            return false;

        return TryVerifyTailInsidePackages(tailAfterRepo, packagePlan, requirePeBinary, out resolved);
    }

    internal static bool TryResolveVerifiedPackageDirectory(
        string? rawPath,
        GpuDriverPackagePlan packagePlan,
        out string guestDirectoryPath)
    {
        guestDirectoryPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawPath))
            return false;

        string candidate = rawPath.Trim().Trim('"');
        if (candidate.Length == 0 || candidate.IndexOf('\0') >= 0 || candidate.StartsWith(@"\\", StringComparison.Ordinal))
            return false;

        string normalized = Path.TrimEndingDirectorySeparator(candidate.Replace('/', '\\'));
        string? tailAfterRepo = null;
        foreach (string prefix in ControlledDriverStorePrefixes)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                tailAfterRepo = normalized[prefix.Length..];
                break;
            }
        }

        if (tailAfterRepo == null)
        {
            string hostRepoPrefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(packagePlan.HostFileRepository)) + @"\";
            if (normalized.StartsWith(hostRepoPrefix, StringComparison.OrdinalIgnoreCase))
                tailAfterRepo = normalized[hostRepoPrefix.Length..];
        }

        if (string.IsNullOrWhiteSpace(tailAfterRepo) || tailAfterRepo.IndexOf(':') >= 0)
            return false;

        string[] parts = tailAfterRepo.Split('\\');
        if (parts.Length == 0)
            return false;

        foreach (string part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }
        }

        string? canonicalPackageName = packagePlan.AllKnownPackageNames
            .FirstOrDefault(pkg => pkg.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (canonicalPackageName == null)
            return false;

        string repoFull = Path.GetFullPath(packagePlan.HostFileRepository);
        if (HasReparsePoint(repoFull))
            return false;

        parts[0] = canonicalPackageName;
        string currentPath = repoFull;
        for (int i = 0; i < parts.Length; i++)
        {
            currentPath = Path.Combine(currentPath, parts[i]);
            if (!Directory.Exists(currentPath) || HasReparsePoint(currentPath))
                return false;
        }

        guestDirectoryPath = $@"C:\Windows\System32\HostDriverStore\FileRepository\{string.Join(@"\", parts)}";
        return true;
    }

    internal static bool TryResolvePackageRelativeFile(
        string packageName,
        string relativeOrCurrentDirPath,
        GpuDriverPackagePlan packagePlan,
        bool requirePeBinary,
        out VerifiedPackageFile resolved)
    {
        resolved = default;
        if (string.IsNullOrWhiteSpace(packageName) || string.IsNullOrWhiteSpace(relativeOrCurrentDirPath))
            return false;

        string cleaned = relativeOrCurrentDirPath.Trim().Trim('"').Replace('/', '\\');
        while (cleaned.StartsWith(@".\", StringComparison.Ordinal))
            cleaned = cleaned[2..];

        if (cleaned.Length == 0 || Path.IsPathRooted(cleaned))
            return false;

        return TryVerifyTailInsidePackages($@"{packageName}\{cleaned}", packagePlan, requirePeBinary, out resolved);
    }

    internal static bool TryFindPackageFile(
        string packageName,
        string fileName,
        GpuDriverPackagePlan packagePlan,
        bool requirePeBinary,
        out VerifiedPackageFile resolved)
    {
        resolved = default;
        if (!packagePlan.AllKnownPackageNames.Any(p => p.Equals(packageName, StringComparison.OrdinalIgnoreCase))) return false;
        string root = Path.Combine(packagePlan.HostFileRepository, packageName);
        if (!Directory.Exists(root) || HasReparsePoint(root)) return false;
        try
        {
            FileInfo[] matches = new DirectoryInfo(root).GetFiles(fileName, new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true
            });
            return matches.Length == 1 && TryResolvePackageRelativeFile(packageName,
                Path.GetRelativePath(root, matches[0].FullName), packagePlan, requirePeBinary, out resolved);
        }
        catch { return false; }
    }

    private static bool TryVerifyTailInsidePackages(
        string tailAfterRepo,
        GpuDriverPackagePlan packagePlan,
        bool requirePeBinary,
        out VerifiedPackageFile resolved)
    {
        resolved = default;
        if (tailAfterRepo.IndexOf(':') >= 0)
            return false;

        string[] parts = tailAfterRepo.Split('\\');
        if (parts.Length < 2)
            return false;

        foreach (string part in parts)
        {
            if (string.IsNullOrWhiteSpace(part) || part is "." or ".." ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                return false;
            }
        }

        string? canonicalPackageName = packagePlan.AllKnownPackageNames
            .FirstOrDefault(pkg => pkg.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        if (canonicalPackageName == null)
            return false;

        string repoFull = Path.GetFullPath(packagePlan.HostFileRepository);
        string currentPath = repoFull;
        if (HasReparsePoint(currentPath))
            return false;

        // Walk each segment below HostFileRepository to reject reparse points anywhere in the package path.
        parts[0] = canonicalPackageName;
        for (int i = 0; i < parts.Length; i++)
        {
            currentPath = Path.Combine(currentPath, parts[i]);
            bool isLeaf = i == parts.Length - 1;
            if (isLeaf)
            {
                if (!File.Exists(currentPath))
                    return false;
            }
            else
            {
                if (!Directory.Exists(currentPath))
                    return false;
            }

            if (HasReparsePoint(currentPath))
                return false;
        }

        PeBinaryArchitecture arch = PeBinaryArchitecture.Unknown;
        if (requirePeBinary)
        {
            try { arch = PeArchitectureInspector.ReadMachine(currentPath); }
            catch { return false; }
            if (arch == PeBinaryArchitecture.Unknown)
                return false;
        }

        string packageRelativePath = string.Join(@"\", parts.Skip(1));
        string guestPath = $@"C:\Windows\System32\HostDriverStore\FileRepository\{canonicalPackageName}\{packageRelativePath}";
        resolved = new VerifiedPackageFile(
            canonicalPackageName,
            packageRelativePath,
            currentPath,
            guestPath,
            arch);
        return true;
    }

    private static bool HasReparsePoint(string path)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(path);
            return (attrs & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return true;
        }
    }

    internal static IReadOnlyList<GpuMftRegistrationSpec> CollectHostMfts(GpuDriverPackagePlan packagePlan)
    {
        var specsByKey = new Dictionary<string, GpuMftRegistrationSpec>(StringComparer.OrdinalIgnoreCase);

        void AddOrMergeMft(GpuMftRegistrationSpec spec)
        {
            string key = $"{spec.View}|{spec.Clsid}";
            if (!specsByKey.TryGetValue(key, out var existing))
            {
                specsByKey[key] = spec;
                return;
            }

            if (!string.Equals(existing.GuestDllPath, spec.GuestDllPath, StringComparison.OrdinalIgnoreCase))
                return;

            string[] mergedCategories = existing.CategoryGuids
                .Concat(spec.CategoryGuids)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] mergedAdapterClassCategories = existing.AdapterClassCategoryGuids
                .Concat(spec.AdapterClassCategoryGuids)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            specsByKey[key] = new GpuMftRegistrationSpec(
                existing.View,
                existing.Clsid,
                string.IsNullOrWhiteSpace(existing.FriendlyName) ? spec.FriendlyName : existing.FriendlyName,
                existing.PackageName,
                existing.PackageRelativeDllPath,
                existing.GuestDllPath,
                existing.BinaryArchitecture,
                existing.ThreadingModel ?? spec.ThreadingModel,
                existing.MftFlags ?? spec.MftFlags,
                existing.Attributes is { Length: > 0 } ? existing.Attributes : spec.Attributes,
                existing.InputTypes is { Length: > 0 } ? existing.InputTypes : spec.InputTypes,
                existing.OutputTypes is { Length: > 0 } ? existing.OutputTypes : spec.OutputTypes,
                mergedCategories,
                existing.IsEncoder || spec.IsEncoder,
                existing.IsDecoder || spec.IsDecoder,
                mergedAdapterClassCategories);
        }

        using (var machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
        {
            var software64 = new List<GpuMftRegistrationSpec>();
            CollectMftsFromSoftwareRoot(machine64, @"SOFTWARE\Classes", GpuRegistryView.Native64, packagePlan, software64);
            foreach (var item in software64) AddOrMergeMft(item);
        }

        using (var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
        {
            var software32 = new List<GpuMftRegistrationSpec>();
            CollectMftsFromSoftwareRoot(machine32, @"SOFTWARE\Classes", GpuRegistryView.Wow64X86, packagePlan, software32);
            foreach (var item in software32) AddOrMergeMft(item);
        }

        // Fallback: DCH display INFs (notably Intel iigd_dch.inf) declare MFTs under DisplayClass\<subKey>\Classes
        // and DisplayClass\<subKey>\[WOW6432Node\]MediaFoundation\Transforms.
        if (!string.IsNullOrWhiteSpace(packagePlan.DisplayClassSubKeyName))
        {
            using var machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var adapterKey = machine64.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Class\{packagePlan.ResolvedDeviceClassGuid}\{packagePlan.DisplayClassSubKeyName}",
                writable: false);
            if (adapterKey != null)
            {
                // dxgkrnl!DXGADAPTER::CopyRegistryKeys 按序镜像 "Classes" 与 "MediaFoundation\Transforms"，
                // 且每个子树受 VmBusGetRegistryKeys 硬编码上限（最多 42 个值、值名 <= 520 B、值数据 <= 2048 B）约束；
                // 可能静默截断或返回 STATUS_BUFFER_OVERFLOW。只有确认能完整镜像时才标记 AdapterClassCategory，
                // 避免 Win10 Build 19041..21999 的去重逻辑误删 64 位硬件 MFT 分类索引；同时 dxgkrnl 从不镜像 WOW6432Node\MediaFoundation。
                bool dxgkrnlMirrorsNativeMfts = CanDxgkrnlMirrorAdapterMediaFoundation(adapterKey);

                var hkr64 = new List<GpuMftRegistrationSpec>();
                CollectMftsFromAdapterClassKey(
                    adapterKey,
                    @"Classes\CLSID",
                    @"MediaFoundation\Transforms",
                    GpuRegistryView.Native64,
                    packagePlan,
                    hkr64,
                    markAdapterClassCategories: dxgkrnlMirrorsNativeMfts);
                foreach (var item in hkr64) AddOrMergeMft(item);
                MergeAdapterClassCategories(
                    adapterKey,
                    @"MediaFoundation\Transforms",
                    GpuRegistryView.Native64,
                    specsByKey,
                    markAsAdapterClassCategory: dxgkrnlMirrorsNativeMfts);

                var hkr32 = new List<GpuMftRegistrationSpec>();
                CollectMftsFromAdapterClassKey(
                    adapterKey,
                    @"Classes\WOW6432Node\CLSID",
                    @"WOW6432Node\MediaFoundation\Transforms",
                    GpuRegistryView.Wow64X86,
                    packagePlan,
                    hkr32,
                    markAdapterClassCategories: false);
                foreach (var item in hkr32) AddOrMergeMft(item);
                MergeAdapterClassCategories(
                    adapterKey,
                    @"WOW6432Node\MediaFoundation\Transforms",
                    GpuRegistryView.Wow64X86,
                    specsByKey,
                    markAsAdapterClassCategory: false);
            }
        }

        return specsByKey.Values.ToArray();
    }

    internal const int DxgkrnlVmBusMaxMirroredRegistryValues = 42;
    private const int DxgkrnlVmBusMaxKeyOrNameBytes = 0x208;
    private const int DxgkrnlVmBusMaxValueDataBytes = 0x800;

    /// <summary>
    /// 判断宿主机 <c>dxgkrnl!DXGADAPTER::CopyRegistryKeys</c> + <c>VmBusGetRegistryKeys</c>
    /// 能否将指定适配器 <c>DisplayClass</c> 下的 <c>Classes</c> 与 <c>MediaFoundation\Transforms</c>
    /// 完整镜像到 GPU-PV 来宾。任一子树缺失或触发固定槽位上限（超过 42 个值、名/路径超过 520 字节或数据超过 2048 字节）
    /// 均无法保证完整镜像。两棵子树分别计数，每个空叶子也占一条记录（E07 §2）。
    /// </summary>
    internal static bool CanDxgkrnlMirrorAdapterMediaFoundation(RegistryKey adapterKey) =>
        SubtreeFitsDxgkrnlVmBusBudget(adapterKey, "Classes") &&
        SubtreeFitsDxgkrnlVmBusBudget(adapterKey, @"MediaFoundation\Transforms");

    private static bool SubtreeFitsDxgkrnlVmBusBudget(RegistryKey adapterKey, string rootSubPath)
    {
        using var root = adapterKey.OpenSubKey(rootSubPath, writable: false);
        if (root == null)
            return false;

        int totalValues = 0;
        var pending = new Stack<(RegistryKey Key, string RelativePath, bool OwnsKey)>();
        pending.Push((root, rootSubPath, false));
        try
        {
            while (pending.Count > 0)
            {
                var (current, relativePath, ownsKey) = pending.Pop();
                try
                {
                    if ((relativePath.Length + 1) * 2 > DxgkrnlVmBusMaxKeyOrNameBytes)
                        return false;

                    string[] values = current.GetValueNames();
                    string[] children = current.GetSubKeyNames();
                    int records = values.Length == 0 && children.Length == 0 ? 1 : values.Length;
                    if (records > DxgkrnlVmBusMaxMirroredRegistryValues - totalValues)
                        return false;
                    totalValues += records;
                    foreach (string valueName in values)
                    {
                        if (valueName.Length * 2 > DxgkrnlVmBusMaxKeyOrNameBytes)
                            return false;
                        if (EstimateRegistryValueDataBytes(current, valueName) > DxgkrnlVmBusMaxValueDataBytes)
                            return false;
                    }

                    foreach (string childName in children)
                    {
                        RegistryKey? child = current.OpenSubKey(childName, writable: false);
                        if (child == null)
                            return false;
                        pending.Push((child, $@"{relativePath}\{childName}", true));
                    }
                }
                finally
                {
                    if (ownsKey)
                        current.Dispose();
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
        finally
        {
            while (pending.Count > 0)
            {
                var (leftover, _, ownsKey) = pending.Pop();
                if (ownsKey)
                    leftover.Dispose();
            }
        }
    }

    private static int EstimateRegistryValueDataBytes(RegistryKey key, string valueName)
    {
        object? value = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value == null)
            return 0;

        RegistryValueKind kind = key.GetValueKind(valueName);
        return kind switch
        {
            RegistryValueKind.Binary => value is byte[] bytes ? bytes.Length : 0,
            RegistryValueKind.DWord => 4,
            RegistryValueKind.QWord => 8,
            RegistryValueKind.String or RegistryValueKind.ExpandString =>
                value is string text ? (text.Length + 1) * 2 : 0,
            RegistryValueKind.MultiString =>
                value is string[] items ? (items.Sum(s => (s?.Length ?? 0) + 1) + 1) * 2 : 0,
            _ => value is byte[] raw ? raw.Length : 0
        };
    }

    internal static void MergeAdapterClassCategories(
        RegistryKey adapterKey,
        string transformsSubPath,
        GpuRegistryView view,
        IDictionary<string, GpuMftRegistrationSpec> specsByKey,
        bool markAsAdapterClassCategory = true)
    {
        if (specsByKey.Count == 0)
            return;

        using var categoriesRoot = adapterKey.OpenSubKey($@"{transformsSubPath}\Categories", writable: false);
        if (categoriesRoot == null)
            return;

        string[] categorySubKeys = categoriesRoot.GetSubKeyNames()
            .Where(IsCanonicalGuidString)
            .ToArray();
        if (categorySubKeys.Length == 0)
            return;

        foreach (string key in specsByKey.Keys.ToArray())
        {
            GpuMftRegistrationSpec existing = specsByKey[key];
            if (existing.View != view)
                continue;

            string? canonicalBraceClsid = NormalizeBraceClsid(existing.Clsid);
            if (canonicalBraceClsid == null)
                continue;
            string bareClsid = canonicalBraceClsid.Trim('{', '}');

            var foundCategories = new List<string>();
            foreach (string catName in categorySubKeys)
            {
                try
                {
                    string canonicalCat = NormalizeBraceClsid(catName)!;
                    using var catKey = categoriesRoot.OpenSubKey(catName, writable: false);
                    if (catKey == null) continue;
                    using var member = catKey.OpenSubKey(canonicalBraceClsid, writable: false)
                        ?? catKey.OpenSubKey(bareClsid, writable: false);
                    if (member != null && !existing.HasAdapterClassCategoryFor(canonicalCat))
                        foundCategories.Add(canonicalCat);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // Skip inaccessible unrelated category subkey.
                }
            }

            if (foundCategories.Count == 0)
                continue;

            string[] mergedCategories = existing.CategoryGuids
                .Concat(foundCategories)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            string[] mergedAdapterCategories = markAsAdapterClassCategory
                ? existing.AdapterClassCategoryGuids
                    .Concat(foundCategories)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : existing.AdapterClassCategoryGuids.ToArray();

            specsByKey[key] = new GpuMftRegistrationSpec(
                existing.View,
                existing.Clsid,
                existing.FriendlyName,
                existing.PackageName,
                existing.PackageRelativeDllPath,
                existing.GuestDllPath,
                existing.BinaryArchitecture,
                existing.ThreadingModel,
                existing.MftFlags,
                existing.Attributes,
                existing.InputTypes,
                existing.OutputTypes,
                mergedCategories,
                existing.IsEncoder || foundCategories.Contains(VideoEncoderCategoryGuid, StringComparer.OrdinalIgnoreCase),
                existing.IsDecoder || foundCategories.Contains(VideoDecoderCategoryGuid, StringComparer.OrdinalIgnoreCase),
                mergedAdapterCategories);
        }
    }

    internal static void CollectMftsFromSoftwareRoot(
        RegistryKey baseRoot,
        string classesRootSubPath,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        List<GpuMftRegistrationSpec> destination)
    {
        using var classesRoot = baseRoot.OpenSubKey(classesRootSubPath, writable: false);
        if (classesRoot == null) return;

        using var transformsKey = classesRoot.OpenSubKey(@"MediaFoundation\Transforms", writable: false);
        using var clsidRoot = classesRoot.OpenSubKey("CLSID", writable: false);
        CollectMftsFromTransformAndClsidKeys(transformsKey, clsidRoot, view, packagePlan, destination, fromAdapterClassKey: false);
    }

    internal static void CollectMftsFromAdapterClassKey(
        RegistryKey adapterKey,
        string clsidSubPath,
        string transformsSubPath,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        List<GpuMftRegistrationSpec> destination,
        bool markAdapterClassCategories = true)
    {
        using var transformsKey = adapterKey.OpenSubKey(transformsSubPath, writable: false);
        using var clsidRoot = adapterKey.OpenSubKey(clsidSubPath, writable: false);
        CollectMftsFromTransformAndClsidKeys(transformsKey, clsidRoot, view, packagePlan, destination, fromAdapterClassKey: markAdapterClassCategories);
    }

    private static void CollectMftsFromTransformAndClsidKeys(
        RegistryKey? transformsKey,
        RegistryKey? clsidRoot,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        List<GpuMftRegistrationSpec> destination,
        bool fromAdapterClassKey)
    {
        if (transformsKey == null || clsidRoot == null) return;

        using var categoriesRoot = transformsKey.OpenSubKey("Categories", writable: false);
        string[] categorySubKeys = categoriesRoot?.GetSubKeyNames()
            .Where(IsCanonicalGuidString)
            .ToArray() ?? Array.Empty<string>();

        foreach (string rawTransformName in transformsKey.GetSubKeyNames())
        {
            try
            {
                string? canonicalBraceClsid = NormalizeBraceClsid(rawTransformName);
                if (canonicalBraceClsid == null) continue;
                string bareClsid = canonicalBraceClsid.Trim('{', '}');

                using var clsidKey = clsidRoot.OpenSubKey(canonicalBraceClsid, writable: false)
                    ?? clsidRoot.OpenSubKey(bareClsid, writable: false);
                using var inprocKey = clsidKey?.OpenSubKey("InprocServer32", writable: false);
                if (inprocKey == null) continue;

                string? rawDllPath = inprocKey.GetValue(string.Empty, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString();
                if (!TryResolveVerifiedPackageFile(rawDllPath, packagePlan, requirePeBinary: true, out VerifiedPackageFile dllFile))
                    continue;

                if (view == GpuRegistryView.Wow64X86 && !PeArchitectureInspector.IsX86Compatible(dllFile.Architecture))
                    continue;
                if (view == GpuRegistryView.Native64 && PeArchitectureInspector.IsX86Compatible(dllFile.Architecture))
                    continue;

                using var txEntry = transformsKey.OpenSubKey(rawTransformName, writable: false);
                if (txEntry == null) continue;

                string friendlyName = txEntry.GetValue(string.Empty)?.ToString()
                    ?? clsidKey!.GetValue(string.Empty)?.ToString()
                    ?? canonicalBraceClsid;
                string? threadingModel = inprocKey.GetValue("ThreadingModel")?.ToString();
                int? mftFlags = txEntry.GetValue("MFTFlags") is int flags ? flags : null;
                byte[]? attributes = txEntry.GetValue("Attributes") as byte[];
                byte[]? inputTypes = txEntry.GetValue("InputTypes") as byte[];
                byte[]? outputTypes = txEntry.GetValue("OutputTypes") as byte[];

                var matchedCategories = new List<string>();
                if (categoriesRoot != null)
                {
                    foreach (string catName in categorySubKeys)
                    {
                        try
                        {
                            string canonicalCat = NormalizeBraceClsid(catName)!;
                            using var catKey = categoriesRoot.OpenSubKey(catName, writable: false);
                            if (catKey == null) continue;
                            using var member = catKey.OpenSubKey(canonicalBraceClsid, writable: false)
                                ?? catKey.OpenSubKey(bareClsid, writable: false);
                            if (member != null)
                                matchedCategories.Add(canonicalCat);
                        }
                        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                        {
                            // Skip inaccessible unrelated category subkey.
                        }
                    }
                }

                bool isEncoder = matchedCategories.Contains(VideoEncoderCategoryGuid, StringComparer.OrdinalIgnoreCase);
                bool isDecoder = matchedCategories.Contains(VideoDecoderCategoryGuid, StringComparer.OrdinalIgnoreCase);

                destination.Add(new GpuMftRegistrationSpec(
                    view,
                    canonicalBraceClsid,
                    friendlyName,
                    dllFile.PackageName,
                    dllFile.PackageRelativePath,
                    dllFile.GuestRuntimePath,
                    dllFile.Architecture,
                    threadingModel,
                    mftFlags,
                    attributes,
                    inputTypes,
                    outputTypes,
                    matchedCategories,
                    isEncoder,
                    isDecoder,
                    adapterClassCategoryGuids: fromAdapterClassKey ? matchedCategories : null));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                // Skip inaccessible unrelated COM/MFT registration.
            }
        }
    }

    internal static (IReadOnlyList<GpuVulkanManifestSpec> Vulkan, IReadOnlyList<GpuOpenClIcdSpec> OpenCl, IReadOnlySet<string> DisabledKeys) CollectHostKhronosSpecsWithDisabled(
        GpuDriverPackagePlan packagePlan)
    {
        var vulkanMap = new Dictionary<string, GpuVulkanManifestSpec>(StringComparer.OrdinalIgnoreCase);
        var openClMap = new Dictionary<string, GpuOpenClIcdSpec>(StringComparer.OrdinalIgnoreCase);
        var disabledKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using var machine64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var machine32 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);

        // 先同时扫描 64 位与 32 位 SOFTWARE\Khronos 以收集完整 disabledKeys，再扫描 DisplayClass，
        // 避免 Wow64X86 的禁用项在 DisplayClass 阶段漏过滤。
        CollectKhronosFromSoftwareKey(machine64, @"SOFTWARE\Khronos", GpuRegistryView.Native64, packagePlan, vulkanMap, openClMap, disabledKeys);
        CollectKhronosFromSoftwareKey(machine32, @"SOFTWARE\Khronos", GpuRegistryView.Wow64X86, packagePlan, vulkanMap, openClMap, disabledKeys);

        // Also inspect the selected adapter's DisplayClass registry key where modern DCH drivers
        // register per-adapter VulkanDriverName[Wow], VulkanImplicitLayers[Wow], and OpenCLDriverName[Wow].
        if (!string.IsNullOrWhiteSpace(packagePlan.DisplayClassSubKeyName))
        {
            using var adapterKey = machine64.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Control\Class\{packagePlan.ResolvedDeviceClassGuid}\{packagePlan.DisplayClassSubKeyName}",
                writable: false);
            if (adapterKey != null)
            {
                CollectKhronosFromDisplayClassKey(adapterKey, packagePlan, vulkanMap, openClMap, disabledKeys);
            }
        }

        return (vulkanMap.Values.ToArray(), openClMap.Values.ToArray(), disabledKeys);
    }

    internal static void CollectKhronosFromDisplayClassKey(
        RegistryKey adapterKey,
        GpuDriverPackagePlan packagePlan,
        Dictionary<string, GpuVulkanManifestSpec> vulkanMap,
        Dictionary<string, GpuOpenClIcdSpec> openClMap,
        ISet<string>? disabledKeys = null)
    {
        foreach (var (valueName, view, isVulkanSc) in new[]
        {
            ("VulkanDriverName", GpuRegistryView.Native64, false),
            ("VulkanImplicitLayers", GpuRegistryView.Native64, false),
            ("VulkanDriverNameWow", GpuRegistryView.Wow64X86, false),
            ("VulkanImplicitLayersWow", GpuRegistryView.Wow64X86, false),
            ("VulkanSCDriverName", GpuRegistryView.Native64, true),
            ("VulkanSCImplicitLayers", GpuRegistryView.Native64, true),
            ("VulkanSCDriverNameWow", GpuRegistryView.Wow64X86, true),
            ("VulkanSCImplicitLayersWow", GpuRegistryView.Wow64X86, true)
        })
        {
            // Qualcomm's driver values belong to this adapter in both registry views.
            // SOFTWARE registrations and implicit layers have separate discovery paths.
            if (packagePlan.Vendor == GpuDriverVendor.Qualcomm &&
                valueName is "VulkanDriverName" or "VulkanDriverNameWow") continue;
            foreach (string candidate in ReadStringOrMultiStringValues(adapterKey, valueName))
            {
                TryAddVerifiedVulkanManifest(candidate, view, packagePlan, vulkanMap, disabledKeys, isVulkanSc, adapterOnly: true);
            }
        }

        if (packagePlan.Vendor == GpuDriverVendor.Qualcomm) return;
        foreach (var (valueName, view) in new[]
        {
            ("OpenCLDriverName", GpuRegistryView.Native64),
            ("OpenCLDriverNameWow", GpuRegistryView.Wow64X86)
        })
        {
            foreach (string candidate in ReadStringOrMultiStringValues(adapterKey, valueName))
            {
                TryAddVerifiedOpenClIcd(candidate, view, packagePlan, openClMap, disabledKeys);
            }
        }
    }

    internal static void CollectKhronosFromSoftwareKey(
        RegistryKey baseRoot,
        string khronosSubPath,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        Dictionary<string, GpuVulkanManifestSpec> vulkanMap,
        Dictionary<string, GpuOpenClIcdSpec> openClMap,
        ISet<string>? disabledKeys = null)
    {
        using var khronos = baseRoot.OpenSubKey(khronosSubPath, writable: false);
        if (khronos == null) return;

        foreach (string subKey in new[] { @"Vulkan\Drivers", @"Vulkan\ImplicitLayers" })
        {
            using var vkKey = khronos.OpenSubKey(subKey, writable: false);
            if (vkKey == null) continue;
            foreach (string valueName in vkKey.GetValueNames())
            {
                if (vkKey.GetValue(valueName) is int enabledFlag && enabledFlag != 0)
                {
                    if (disabledKeys != null &&
                        TryResolveVerifiedPackageFile(valueName, packagePlan, requirePeBinary: false, out VerifiedPackageFile disabledJson))
                    {
                        disabledKeys.Add($"{view}|{disabledJson.GuestRuntimePath}");
                    }
                    continue;
                }
                TryAddVerifiedVulkanManifest(valueName, view, packagePlan, vulkanMap, disabledKeys);
            }
        }

        using var oclKey = khronos.OpenSubKey(@"OpenCL\Vendors", writable: false);
        if (oclKey != null)
        {
            foreach (string valueName in oclKey.GetValueNames())
            {
                if (oclKey.GetValue(valueName) is int enabledFlag && enabledFlag != 0)
                {
                    if (disabledKeys != null &&
                        TryResolveVerifiedPackageFile(valueName, packagePlan, requirePeBinary: true, out VerifiedPackageFile disabledOcl))
                    {
                        disabledKeys.Add($"{view}|{disabledOcl.GuestRuntimePath}");
                    }
                    continue;
                }
                TryAddVerifiedOpenClIcd(valueName, view, packagePlan, openClMap, disabledKeys);
            }
        }
    }

    internal static bool TryInspectVulkanJsonManifest(
        VerifiedPackageFile jsonFile,
        GpuDriverPackagePlan packagePlan,
        out bool hasValidDriverIcd,
        out bool hasValidImplicitLayer,
        out PeBinaryArchitecture detectedArchitecture)
    {
        hasValidDriverIcd = false;
        hasValidImplicitLayer = false;
        detectedArchitecture = PeBinaryArchitecture.Unknown;

        try
        {
            using var stream = new FileStream(jsonFile.HostFullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= 0 || stream.Length > 1024 * 1024)
                return false;

            using var doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            string jsonSubDir = Path.GetDirectoryName(jsonFile.PackageRelativePath) ?? string.Empty;

            bool TryVerifyManifestLibrary(JsonElement container, out PeBinaryArchitecture libArch)
            {
                libArch = PeBinaryArchitecture.Unknown;
                if (!container.TryGetProperty("library_path", out JsonElement libProp) ||
                    libProp.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                string rawLib = libProp.GetString() ?? string.Empty;
                if (string.IsNullOrWhiteSpace(rawLib))
                    return false;

                // Manifests copied unmodified into HostDriverStore must reference package-relative DLLs (never raw host DriverStore paths).
                string cleanedRel = rawLib.Trim().Replace('/', '\\');
                if (Path.IsPathRooted(cleanedRel) || cleanedRel.Contains(':'))
                    return false;
                while (cleanedRel.StartsWith(@".\", StringComparison.Ordinal))
                    cleanedRel = cleanedRel[2..];
                if (cleanedRel.Length == 0)
                    return false;

                string combinedInPkg = string.IsNullOrEmpty(jsonSubDir)
                    ? cleanedRel
                    : $@"{jsonSubDir}\{cleanedRel}";

                if (TryResolvePackageRelativeFile(jsonFile.PackageName, combinedInPkg, packagePlan, requirePeBinary: true, out VerifiedPackageFile verifiedDll))
                {
                    libArch = verifiedDll.Architecture;
                    return true;
                }

                return false;
            }

            if (root.TryGetProperty("ICD", out JsonElement icdObj))
            {
                if (icdObj.ValueKind != JsonValueKind.Object ||
                    !TryVerifyManifestLibrary(icdObj, out PeBinaryArchitecture icdArch))
                {
                    return false;
                }

                hasValidDriverIcd = true;
                detectedArchitecture = icdArch;
            }

            bool ValidateLayerElement(JsonElement layerObj, ref PeBinaryArchitecture archAcc)
            {
                if (layerObj.ValueKind != JsonValueKind.Object)
                    return false;
                if (!TryVerifyManifestLibrary(layerObj, out PeBinaryArchitecture layerArch))
                    return false;
                if (archAcc != PeBinaryArchitecture.Unknown && archAcc != layerArch)
                    return false;
                archAcc = layerArch;
                return true;
            }

            if (root.TryGetProperty("layer", out JsonElement singleLayer))
            {
                if (!ValidateLayerElement(singleLayer, ref detectedArchitecture))
                    return false;
                hasValidImplicitLayer = true;
            }

            if (root.TryGetProperty("layers", out JsonElement multiLayers))
            {
                if (multiLayers.ValueKind != JsonValueKind.Array)
                    return false;
                int layerCount = 0;
                foreach (JsonElement item in multiLayers.EnumerateArray())
                {
                    if (!ValidateLayerElement(item, ref detectedArchitecture))
                        return false;
                    layerCount++;
                }
                if (layerCount == 0)
                    return false;
                hasValidImplicitLayer = true;
            }

            return (hasValidDriverIcd || hasValidImplicitLayer) && detectedArchitecture != PeBinaryArchitecture.Unknown;
        }
        catch
        {
            return false;
        }
    }

    private static void TryAddVerifiedVulkanManifest(
        string rawJsonPath,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        Dictionary<string, GpuVulkanManifestSpec> vulkanMap,
        ISet<string>? disabledKeys = null,
        bool isVulkanSc = false,
        bool adapterOnly = false)
    {
        if (!rawJsonPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return;

        if (!TryResolveVerifiedPackageFile(rawJsonPath, packagePlan, requirePeBinary: false, out VerifiedPackageFile jsonFile))
            return;

        string disabledLookupKey = $"{view}|{jsonFile.GuestRuntimePath}";
        if (!isVulkanSc && disabledKeys?.Contains(disabledLookupKey) == true)
            return;

        if (!TryInspectVulkanJsonManifest(
                jsonFile,
                packagePlan,
                out bool isDriver,
                out bool isImplicitLayer,
                out PeBinaryArchitecture binaryArch))
        {
            return;
        }

        if (view == GpuRegistryView.Wow64X86 && !PeArchitectureInspector.IsX86Compatible(binaryArch))
            return;
        if (view == GpuRegistryView.Native64 && PeArchitectureInspector.IsX86Compatible(binaryArch))
            return;

        // Keep VulkanSC in a separate keyspace so adapter-scoped VulkanSC manifests never collide with or mutate global Khronos Vulkan entries.
        string mapKey = $"{(isVulkanSc ? "VKSC" : "VK")}|{view}|{jsonFile.GuestRuntimePath}";
        if (vulkanMap.TryGetValue(mapKey, out var existing))
        {
            vulkanMap[mapKey] = existing with
            {
                IsDriverIcd = isVulkanSc ? false : (existing.IsDriverIcd || isDriver),
                IsImplicitLayer = isVulkanSc ? false : (existing.IsImplicitLayer || isImplicitLayer),
                IsVulkanSc = existing.IsVulkanSc || isVulkanSc,
                AdapterOnly = existing.AdapterOnly && adapterOnly
            };
        }
        else
        {
            vulkanMap[mapKey] = new GpuVulkanManifestSpec(
                view,
                jsonFile.PackageName,
                jsonFile.PackageRelativePath,
                jsonFile.GuestRuntimePath,
                binaryArch,
                isVulkanSc ? false : isDriver,
                isVulkanSc ? false : isImplicitLayer,
                isVulkanSc,
                adapterOnly);
        }
    }

    private static void TryAddVerifiedOpenClIcd(
        string rawDllPath,
        GpuRegistryView view,
        GpuDriverPackagePlan packagePlan,
        Dictionary<string, GpuOpenClIcdSpec> openClMap,
        ISet<string>? disabledKeys = null)
    {
        if (!rawDllPath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            return;

        if (!TryResolveVerifiedPackageFile(rawDllPath, packagePlan, requirePeBinary: true, out VerifiedPackageFile dllFile))
            return;

        string mapKey = $"{view}|{dllFile.GuestRuntimePath}";
        if (disabledKeys?.Contains(mapKey) == true)
            return;

        if (view == GpuRegistryView.Wow64X86 && !PeArchitectureInspector.IsX86Compatible(dllFile.Architecture))
            return;
        if (view == GpuRegistryView.Native64 && PeArchitectureInspector.IsX86Compatible(dllFile.Architecture))
            return;

        openClMap[mapKey] = new GpuOpenClIcdSpec(
            view,
            dllFile.PackageName,
            dllFile.PackageRelativePath,
            dllFile.GuestRuntimePath,
            dllFile.Architecture);
    }

    private static IEnumerable<string> ReadStringOrMultiStringValues(RegistryKey key, string valueName)
    {
        object? raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return raw switch
        {
            string s when !string.IsNullOrWhiteSpace(s) => new[] { s },
            string[] arr => arr.Where(s => !string.IsNullOrWhiteSpace(s)),
            _ => Array.Empty<string>()
        };
    }

    internal static string? NormalizeBraceClsid(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate))
            return null;

        string trimmed = candidate.Trim();
        if (Guid.TryParseExact(trimmed, "B", out Guid g) || Guid.TryParseExact(trimmed, "D", out g))
            return g.ToString("B").ToUpperInvariant();

        return null;
    }

    private static bool IsCanonicalGuidString(string candidate) => NormalizeBraceClsid(candidate) != null;

    private static readonly string[] IntelGpuRuntimeRegistryValueNames =
    {
        "UserModeDriverName",
        "UserModeDriverNameWow",
        "UserModeDriverCompiler",
        "UserModeDriverCompilerWow",
        "OpenCLDriverName",
        "OpenCLDriverNameWow",
        "LevelZeroDriverPath",
        "IntelGfxDrvInstallPath",
        "DriverStorePathForComputeRuntime",
        "DriverStorePathForMediaSDK",
        "DriverStorePathForVPL",
        "DriverStorePathForMDF",
        "VulkanDriverName",
        "VulkanDriverNameWow",
        "OpenGLDriverName",
        "OpenGLDriverNameWow",
        "OpenGLFlags",
        "OpenGLFlagsWow",
        "OpenGLInstalled",
        "OpenGLVersion",
        "OpenGLVersionWow",
        "ContentProtectionDriverName",
        "ControlApiPath",
        "ControlApiPath32"
    };

    internal static GpuNvidiaServiceSpec? ReadNvidiaServiceSpec(GpuDriverPackagePlan packagePlan)
    {
        using RegistryKey hostBaseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hostServiceKey = hostBaseKey.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
        if (hostServiceKey == null) return null;

        string packageDirectory = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        string[] driverFiles = new DirectoryInfo(packageDirectory)
            .GetFiles("nvlddmkm.sys", new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true
            })
            .Select(f => f.FullName)
            .ToArray();
        if (driverFiles.Length != 1)
            throw new InvalidOperationException(
                $"The selected NVIDIA package must contain exactly one nvlddmkm.sys. Found {driverFiles.Length}: {packageDirectory}");

        string relativeDriverPath = Path.GetRelativePath(packagePlan.HostFileRepository, driverFiles[0]);
        if (relativeDriverPath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativeDriverPath))
            throw new InvalidOperationException($"The selected NVIDIA kernel driver is outside FileRepository: {driverFiles[0]}");

        var values = new List<GpuRegistryValueSpec>();
        foreach (string valueName in new[] { "Type", "Start", "ErrorControl", "Group" })
        {
            object? value = hostServiceKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null)
                throw new InvalidOperationException($"The host nvlddmkm service is missing the required value {valueName}.");
            values.Add(GpuDriverPromotionBuilder.ToRegistryValueSpec(valueName, value, hostServiceKey.GetValueKind(valueName)));
        }

        string guestImagePath = $@"\SystemRoot\System32\HostDriverStore\FileRepository\{relativeDriverPath}";
        values.Add(new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: guestImagePath));
        var subkeys = new List<GpuNvidiaServiceSubkeySpec>();
        foreach (string relativePath in new[] { "NGXCore", @"Global\DRS", @"Parameters\Global\DRS", @"Parameters\NGXCore" })
        {
            using RegistryKey? source = hostServiceKey.OpenSubKey(relativePath, writable: false);
            if (source == null) continue;
            var subkeyValues = new List<GpuRegistryValueSpec>();
            foreach (string name in source.GetValueNames())
            {
                object? raw = source.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw == null) continue;
                RegistryValueKind kind;
                try { kind = source.GetValueKind(name); } catch { continue; }
                if (raw is string text && IsNvidiaPathValue(name, text))
                {
                    if (!TryRebaseNvidiaServicePath(text, packagePlan, out string guestPath))
                    {
                        Tools.CoreDiagnostics.Report("NvidiaServicePathSkipped", details: $"{relativePath}:{name}");
                        continue;
                    }
                    raw = guestPath;
                    kind = RegistryValueKind.String;
                }
                subkeyValues.Add(GpuDriverPromotionBuilder.ToRegistryValueSpec(name, raw, kind));
            }
            if (subkeyValues.Count > 0) subkeys.Add(new GpuNvidiaServiceSubkeySpec(relativePath, subkeyValues));
        }
        return new GpuNvidiaServiceSpec(values, subkeys);
    }

    private static bool IsNvidiaPathValue(string name, string value) =>
        name.EndsWith("Path", StringComparison.OrdinalIgnoreCase) ||
        name.Equals("InstalledDisplayServers", StringComparison.OrdinalIgnoreCase) ||
        value.Contains(@"\DriverStore\FileRepository\", StringComparison.OrdinalIgnoreCase) ||
        Regex.IsMatch(value, @"[A-Za-z]:\\|\\SystemRoot\\|%SystemRoot%|%13%", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool TryRebaseNvidiaServicePath(string raw, GpuDriverPackagePlan plan, out string guestPath)
    {
        guestPath = string.Empty;
        string normalized = raw.Trim().Trim('"').Replace('/', '\\');
        int marker = normalized.IndexOf("FileRepository\\", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            string tail = normalized[(marker + "FileRepository\\".Length)..].TrimEnd('\\');
            if (string.IsNullOrWhiteSpace(tail))
                return false;
            string synth = $@"C:\Windows\System32\DriverStore\FileRepository\{tail}";
            if (TryResolveVerifiedPackageDirectory(synth, plan, out guestPath))
                return true;
            if (TryResolveVerifiedPackageFile(synth, plan, requirePeBinary: false, out VerifiedPackageFile file))
            {
                guestPath = file.GuestRuntimePath;
                return true;
            }
            return false;
        }

        int dirId13 = normalized.IndexOf("%13%", StringComparison.OrdinalIgnoreCase);
        if (dirId13 >= 0)
        {
            string suffix = normalized[(dirId13 + 4)..].Trim('\\');
            string synthDir = string.IsNullOrEmpty(suffix)
                ? $@"C:\Windows\System32\DriverStore\FileRepository\{plan.PrimaryPackageName}"
                : $@"C:\Windows\System32\DriverStore\FileRepository\{plan.PrimaryPackageName}\{suffix}";
            if (TryResolveVerifiedPackageDirectory(synthDir, plan, out guestPath))
                return true;
            if (!string.IsNullOrEmpty(suffix) &&
                TryResolvePackageRelativeFile(plan.PrimaryPackageName, suffix, plan, requirePeBinary: false, out VerifiedPackageFile relFile))
            {
                guestPath = relFile.GuestRuntimePath;
                return true;
            }
            return false;
        }

        return false;
    }

    internal static GpuIntelNpuRuntimeSpec? ReadIntelNpuRuntimeSpec(GpuDriverPackagePlan packagePlan)
    {
        const string staged = "LevelZeroStagedDriverPath";
        const string legacy = "LevelZeroDriverPath";
        string package = packagePlan.PrimaryPackageName;
        string slot = packagePlan.DisplayClassSubKeyName;

        GpuIntelNpuRuntimeSpec? Verify(VerifiedPackageFile file) =>
            file.PackageName.Equals(package, StringComparison.OrdinalIgnoreCase) &&
            file.Architecture is not (PeBinaryArchitecture.Unknown or PeBinaryArchitecture.Arm32) &&
            !PeArchitectureInspector.IsX86Compatible(file.Architecture)
                ? new(slot, package, file.GuestRuntimePath, file.Architecture, packagePlan.PartitionChannelGuid)
                : null;

        GpuIntelNpuRuntimeSpec? ResolvePath(string? raw) =>
            TryResolveVerifiedPackageFile(raw, packagePlan, requirePeBinary: true, out var file) ? Verify(file) : null;

        if (!string.IsNullOrWhiteSpace(slot))
        {
            try
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = machine.OpenSubKey(
                    $@"SYSTEM\CurrentControlSet\Control\Class\{GpuDriverPackageResolver.ComputeAcceleratorClassGuid}\{slot}",
                    writable: false);
                foreach (string name in new[] { staged, legacy })
                {
                    string? raw = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (ResolvePath(raw) is { } spec) return spec;
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Tools.CoreDiagnostics.Report("IntelNpuRuntimeSpecReadFailed", error: ex);
            }
        }

        string? relativeInf = packagePlan.PrimaryInfRelativePath;
        if (string.IsNullOrWhiteSpace(relativeInf))
        {
            var root = new DirectoryInfo(Path.Combine(packagePlan.HostFileRepository, package));
            if (!root.Exists || root.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            string path = GpuDriverClosureResolver.FindPrimaryInf(root, package);
            if (path.Length == 0) return null;
            relativeInf = Path.GetRelativePath(root.FullName, path);
        }
        if (!TryResolvePackageRelativeFile(package, relativeInf, packagePlan, requirePeBinary: false, out var inf))
            return null;

        GpuIntelNpuRuntimeSpec? ResolveRelative(string relative) =>
            TryResolvePackageRelativeFile(package, relative, packagePlan, requirePeBinary: true, out var file)
                ? Verify(file) : null;

        GpuIntelNpuRuntimeSpec? ResolveInfValue(string value)
        {
            string raw = value.Trim().Trim('"').Replace('/', '\\');
            // SetupAPI expands DIRID 13 to ".\" when reading an unstaged INF.
            const string dirId = @"%13%\";
            string suffix;
            if (raw.StartsWith(dirId, StringComparison.OrdinalIgnoreCase)) suffix = raw[dirId.Length..];
            else if (raw.StartsWith(@".\", StringComparison.Ordinal)) suffix = raw[2..];
            else return ResolvePath(raw);
            string? directory = Path.GetDirectoryName(inf.PackageRelativePath);
            if (!string.IsNullOrEmpty(directory) && ResolveRelative(Path.Combine(directory, suffix)) is { } nested)
                return nested;
            return ResolveRelative(suffix);
        }

        using var doc = new Tools.DriverInfFile(new FileInfo(inf.HostFullPath));
        bool bound = !string.IsNullOrWhiteSpace(packagePlan.PrimaryInfSection);
        IEnumerable<string[]> directives;
        if (bound)
        {
            var roots = GpuDriverPackageResolver.ResolveActiveInfSections(doc.ReadSectionNames(),
                packagePlan.PrimaryInfSection, packagePlan.PrimaryInfSectionExt, package);
            var active = GpuDriverPackageResolver.ExpandSectionsWithLocalNeeds(doc, roots, package, packagePlan.PrimaryInfSectionExt);
            directives = active.SelectMany(doc.ReadKeyValueSection)
                .Where(row => row.Key.Equals("AddReg", StringComparison.OrdinalIgnoreCase))
                .Select(row => row.Fields);
        }
        else
        {
            directives = doc.ReadAllFields("AddReg");
        }

        // Without a device binding even staged and legacy declarations must agree across models.
        var targets = directives.SelectMany(fields => fields).Select(name => name.Trim())
            .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(bool Staged, GpuIntelNpuRuntimeSpec Spec)>();
        foreach (string target in targets)
        {
            foreach (string[] row in doc.ReadListSection(target))
            {
                if (row.Length < 5 || !row[0].Equals("HKR", StringComparison.OrdinalIgnoreCase) ||
                    !string.IsNullOrWhiteSpace(row[1])) continue;
                bool isStaged = row[2].Equals(staged, StringComparison.OrdinalIgnoreCase);
                if (!isStaged && !row[2].Equals(legacy, StringComparison.OrdinalIgnoreCase)) continue;
                if (ResolveInfValue(row[4]) is { } spec) candidates.Add((isStaged, spec));
            }
        }

        bool preferStaged = bound && candidates.Any(c => c.Staged);
        var paths = candidates.Where(c => !preferStaged || c.Staged).Select(c => c.Spec)
            .DistinctBy(spec => spec.LevelZeroDriverPath, StringComparer.OrdinalIgnoreCase).ToArray();
        if (paths.Length <= 1) return paths.SingleOrDefault();
        Tools.CoreDiagnostics.Report("IntelNpuRuntimePathAmbiguous");
        return null;
    }

    internal static GpuIntelRuntimeSpec? ReadIntelRuntimeSpec(GpuDriverPackagePlan packagePlan)
    {
        if (string.IsNullOrWhiteSpace(packagePlan.DisplayClassSubKeyName))
            throw new InvalidOperationException("Unable to map the selected Intel GPU-PV instance to its display-class registry key.");

        using RegistryKey hostBaseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using RegistryKey? hostAdapterKey = hostBaseKey.OpenSubKey(
            $@"SYSTEM\CurrentControlSet\Control\Class\{GpuDriverPackageResolver.DisplayClassGuid}\{packagePlan.DisplayClassSubKeyName}");
        if (hostAdapterKey == null)
            throw new InvalidOperationException("The selected Intel display-class registry key does not exist.");

        var runtimeValues = new List<GpuRegistryValueSpec>();
        foreach (string valueName in IntelGpuRuntimeRegistryValueNames)
        {
            object? value = hostAdapterKey.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (value == null) continue;

            RegistryValueKind valueKind;
            try { valueKind = hostAdapterKey.GetValueKind(valueName); }
            catch { continue; }

            if (TryVerifyIntelRuntimeValue(valueName, value, valueKind, packagePlan, out GpuRegistryValueSpec? verifiedSpec) &&
                verifiedSpec != null)
            {
                runtimeValues.Add(verifiedSpec);
            }
        }

        if (runtimeValues.Count == 0)
            throw new InvalidOperationException("The selected Intel driver does not expose GPU runtime registry values.");

        string? levelZero = runtimeValues
            .FirstOrDefault(item => item.Name.Equals("LevelZeroDriverPath", StringComparison.OrdinalIgnoreCase))
            ?.StringValue;
        return new GpuIntelRuntimeSpec(packagePlan.DisplayClassSubKeyName, runtimeValues, levelZero, packagePlan.PartitionChannelGuid);
    }

    private static bool TryVerifyIntelRuntimeValue(
        string valueName,
        object rawValue,
        RegistryValueKind valueKind,
        GpuDriverPackagePlan packagePlan,
        out GpuRegistryValueSpec? verifiedSpec)
    {
        verifiedSpec = null;

        if (valueName is "OpenGLFlags" or "OpenGLFlagsWow" or "OpenGLInstalled" or "OpenGLVersion" or "OpenGLVersionWow")
        {
            if (valueKind == RegistryValueKind.DWord && rawValue is int dwordVal)
            {
                verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.DWord), DwordValue: dwordVal);
                return true;
            }
            return false;
        }

        if (valueName is "IntelGfxDrvInstallPath" or "DriverStorePathForComputeRuntime" or
            "DriverStorePathForMediaSDK" or "DriverStorePathForVPL" or "DriverStorePathForMDF")
        {
            if (rawValue is string dirText &&
                TryResolveVerifiedPackageDirectory(dirText, packagePlan, out string guestDir))
            {
                verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.String), StringValue: guestDir);
                return true;
            }
            return false;
        }

        bool isWow = valueName.EndsWith("Wow", StringComparison.OrdinalIgnoreCase) ||
                     valueName.EndsWith("32", StringComparison.OrdinalIgnoreCase);
        bool isVulkanJson = valueName.StartsWith("VulkanDriverName", StringComparison.OrdinalIgnoreCase);

        bool TryVerifySingleFileEntry(string entry, out string guestFilePath)
        {
            guestFilePath = string.Empty;
            string trimmedEntry = entry.Trim().Trim('"');
            if (trimmedEntry.Length == 0)
                return false;

            bool isBareFileName = !trimmedEntry.Contains('\\') && !trimmedEntry.Contains('/') && !trimmedEntry.Contains(':');
            if (isVulkanJson)
            {
                bool foundJson = TryResolveVerifiedPackageFile(trimmedEntry, packagePlan, requirePeBinary: false, out VerifiedPackageFile jsonFile) ||
                    (isBareFileName && (TryResolvePackageRelativeFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: false, out jsonFile) ||
                                        TryFindPackageFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: false, out jsonFile)));
                if (!foundJson ||
                    !TryInspectVulkanJsonManifest(jsonFile, packagePlan, out bool isIcd, out _, out PeBinaryArchitecture vkArch) ||
                    !isIcd)
                {
                    return false;
                }
                if (isWow && !PeArchitectureInspector.IsX86Compatible(vkArch)) return false;
                if (!isWow && PeArchitectureInspector.IsX86Compatible(vkArch)) return false;
                guestFilePath = jsonFile.GuestRuntimePath;
                return true;
            }

            bool foundPe = TryResolveVerifiedPackageFile(trimmedEntry, packagePlan, requirePeBinary: true, out VerifiedPackageFile peFile) ||
                (isBareFileName && (TryResolvePackageRelativeFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: true, out peFile) ||
                                    TryFindPackageFile(packagePlan.PrimaryPackageName, trimmedEntry, packagePlan, requirePeBinary: true, out peFile)));
            if (!foundPe)
                return false;
            if (isWow && !PeArchitectureInspector.IsX86Compatible(peFile.Architecture)) return false;
            if (!isWow && PeArchitectureInspector.IsX86Compatible(peFile.Architecture)) return false;
            guestFilePath = peFile.GuestRuntimePath;
            return true;
        }

        if (rawValue is string singlePath)
        {
            if (!TryVerifySingleFileEntry(singlePath, out string verifiedPath))
                return false;
            verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.String), StringValue: verifiedPath);
            return true;
        }

        if (rawValue is string[] multiPaths && multiPaths.Length > 0)
        {
            var verifiedList = new List<string>(multiPaths.Length);
            bool hasVerifiedRealEntry = false;
            foreach (string item in multiPaths)
            {
                if (string.IsNullOrWhiteSpace(item) || item.Trim() is "<>" or "< >")
                {
                    verifiedList.Add(item);
                    continue;
                }
                if (!TryVerifySingleFileEntry(item, out string verifiedPath))
                    return false;
                verifiedList.Add(verifiedPath);
                hasVerifiedRealEntry = true;
            }
            if (!hasVerifiedRealEntry)
                return false;
            verifiedSpec = new GpuRegistryValueSpec(valueName, nameof(RegistryValueKind.MultiString), MultiStringValue: verifiedList.ToArray());
            return true;
        }

        return false;
    }
}
