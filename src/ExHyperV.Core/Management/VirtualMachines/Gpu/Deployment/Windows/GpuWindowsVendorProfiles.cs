using System.IO;

namespace ExHyperV.Services;

internal enum GpuVendorVerificationTier
{
    LegacyBaselinePendingSiliconAudit,
    SiliconVerified,
    SiliconAuditedPendingOfflineDeployment
}

internal interface IGpuWindowsVendorProfile
{
    GpuDriverVendor Vendor { get; }
    GpuVendorVerificationTier VerificationTier { get; }
    GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot);
}

internal static class GpuWindowsVendorProfileRegistry
{
    private static readonly IReadOnlyDictionary<GpuDriverVendor, IGpuWindowsVendorProfile> Profiles =
        new Dictionary<GpuDriverVendor, IGpuWindowsVendorProfile>
        {
            [GpuDriverVendor.Nvidia] = new NvidiaWindowsGpuProfile(),
            [GpuDriverVendor.Intel] = new IntelWindowsGpuProfile(),
            [GpuDriverVendor.Amd] = new AmdWindowsGpuProfile(),
            [GpuDriverVendor.Qualcomm] = new QualcommWindowsGpuProfile()
        };

    internal static GpuWindowsVendorPlan CaptureHostPlan(GpuDriverPackagePlan packagePlan)
    {
        GpuWindowsHostSnapshot snapshot = GpuWindowsHostCollector.CaptureHostSnapshot(packagePlan);
        if (!packagePlan.IsComputeAccelerator && Profiles.TryGetValue(packagePlan.Vendor, out IGpuWindowsVendorProfile? profile))
            return profile.BuildVendorPlan(packagePlan, snapshot);

        return new GpuWindowsVendorPlan(
            packagePlan,
            snapshot.RegistryFileRules,
            Array.Empty<GpuFilePromotionRule>(),
            NvidiaServiceSpec: null,
            IntelRuntimeSpec: null,
            snapshot.MftSpecs,
            snapshot.VulkanSpecs,
            snapshot.OpenClSpecs,
            NvidiaNgxSpec: null,
            NvidiaDrsSpec: null,
            VgpuMetadataSpecs: snapshot.VgpuMetadataSpecsOrEmpty);
    }
}

internal sealed class NvidiaWindowsGpuProfile : IGpuWindowsVendorProfile
{
    public GpuDriverVendor Vendor => GpuDriverVendor.Nvidia;
    public GpuVendorVerificationTier VerificationTier => GpuVendorVerificationTier.SiliconVerified;

    public GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot)
    {
        var vendorRules = new List<GpuFilePromotionRule>(GpuDriverPromotionBuilder.GetVendorPromotions(packagePlan));

        // Pair-verify OptiX DLL + BIN in the selected primary package before scheduling promotion.
        if (GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvoptix.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile optixDll) &&
        optixDll.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X &&
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvoptix.bin",
                packagePlan,
                requirePeBinary: false,
                out _))
        {
            vendorRules.Add(new GpuFilePromotionRule(
                "nvoptix.dll",
                "nvoptix.dll",
                "System32",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                AllowAbsentInPackage: true));
            vendorRules.Add(new GpuFilePromotionRule(
                "nvoptix.bin",
                "nvoptix.bin",
                "System32",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                AllowAbsentInPackage: true));
        }

        // Verify PTX runtime JIT compilers by PE architecture before scheduling promotion.
        if (GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler64.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile ptx64) &&
            ptx64.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                "nvptxJitCompiler64.dll",
                "nvptxJitCompiler64.dll",
                "System32",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                AllowAbsentInPackage: true));
        }

        if (GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler32.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile ptx32) &&
            PeArchitectureInspector.IsX86Compatible(ptx32.Architecture))
        {
            vendorRules.Add(new GpuFilePromotionRule(
                "nvptxJitCompiler32.dll",
                "nvptxJitCompiler32.dll",
                "SysWOW64",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                AllowAbsentInPackage: true));
        }

        // Verify NGX / DLSS / DirectSR binaries directly in the selected primary package (never blindly from host registry).
        var ngxVerifiedDlls = new List<string>();
        foreach (string ngxDllName in new[] { "_nvngx.dll", "nvngx.dll" })
        {
            bool foundNgx = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    ngxDllName,
                    packagePlan,
                    requirePeBinary: true,
                    out VerifiedPackageFile ngxFile) ||
                GpuWindowsHostCollector.TryFindPackageFile(
                    packagePlan.PrimaryPackageName,
                    ngxDllName,
                    packagePlan,
                    requirePeBinary: true,
                    out ngxFile);

            if (foundNgx &&
                ngxFile.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
            {
                ngxVerifiedDlls.Add(ngxFile.PackageRelativePath);
                vendorRules.Add(new GpuFilePromotionRule(
                    ngxFile.PackageRelativePath,
                    ngxDllName,
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    RequirePreferredPackage: true,
                    AllowAbsentInPackage: true));
            }
        }

        if (ngxVerifiedDlls.Count > 0 &&
            (GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                @"ngx-builtins\nvngx_dlssd.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile dlssd) ||
             GpuWindowsHostCollector.TryFindPackageFile(
                packagePlan.PrimaryPackageName,
                "nvngx_dlssd.dll",
                packagePlan,
                requirePeBinary: true,
                out dlssd)) &&
            dlssd.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
        {
            ngxVerifiedDlls.Add(dlssd.PackageRelativePath);
        }

        foreach (string optionalNgxTool in new[] { "nvngx_update.exe", "nvdirectsr.dll" })
        {
            if (GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    optionalNgxTool,
                    packagePlan,
                    requirePeBinary: true,
                    out VerifiedPackageFile toolFile) &&
        toolFile.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
            {
                vendorRules.Add(new GpuFilePromotionRule(
                    optionalNgxTool,
                    optionalNgxTool,
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    AllowAbsentInPackage: true));
            }
        }

        GpuNvidiaNgxSpec? ngxSpec = ngxVerifiedDlls.Count > 0
            ? new GpuNvidiaNgxSpec(
                packagePlan.PrimaryPackageName,
                $@"C:\Windows\System32\HostDriverStore\FileRepository\{packagePlan.PrimaryPackageName}",
                ngxVerifiedDlls)
            : null;

        GpuNvidiaDrsSpec? drsSpec = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvdrsdb.bin",
                packagePlan,
                requirePeBinary: false,
                out _)
            ? new GpuNvidiaDrsSpec(
                packagePlan.PrimaryPackageName,
                @"C:\Windows\System32\drivers",
                @"C:\ProgramData")
            : null;

        (IReadOnlyList<GpuVulkanManifestSpec> vulkanSpecs, IReadOnlyList<GpuOpenClIcdSpec> openClSpecs) =
            GpuVendorKhronosFallbackHelper.WithPackageFallbacks(
                packagePlan,
                hostSnapshot.VulkanSpecs,
                hostSnapshot.OpenClSpecs,
                hostSnapshot.DisabledKhronosKeys,
                vulkanCandidates: new[]
                {
                    ("nv-vk64.json", GpuRegistryView.Native64),
                    ("nv-vk32.json", GpuRegistryView.Wow64X86)
                },
                openClCandidates: new[]
                {
                    ("nvopencl64.dll", GpuRegistryView.Native64),
                    ("nvopencl32.dll", GpuRegistryView.Wow64X86)
                });

        return new GpuWindowsVendorPlan(
            packagePlan,
            hostSnapshot.RegistryFileRules,
            vendorRules,
            hostSnapshot.NvidiaServiceSpec,
            IntelRuntimeSpec: null,
            hostSnapshot.MftSpecs,
            vulkanSpecs,
            openClSpecs,
            ngxSpec,
            drsSpec,
            VgpuMetadataSpecs: hostSnapshot.VgpuMetadataSpecsOrEmpty);
    }
}

internal sealed class IntelWindowsGpuProfile : IGpuWindowsVendorProfile
{
    public GpuDriverVendor Vendor => GpuDriverVendor.Intel;
    public GpuVendorVerificationTier VerificationTier => GpuVendorVerificationTier.SiliconVerified;

    public GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot)
    {
        var vendorRules = new List<GpuFilePromotionRule>(GpuDriverPromotionBuilder.GetVendorPromotions(packagePlan));

        // Intel's iigd_dch.inf installs mfx_loader_dll_hw64.dll -> System32\libmfxhw64.dll (946 KB loader shim)
        // on bare metal, while also shipping a 28 MB internal implementation DLL named libmfxhw64.dll inside
        // DriverStore AND erroneously listing "libmfxhw64.dll" in CopyToVMOverwrite (MSDKLib64/32).
        // When the package contains the mfx_loader_dll_hw* shim, suppress the colliding CopyToVm* direct-implementation
        // rule and bind the verified package-relative shim; when absent on legacy shimless packages, omit the shim rule
        // completely so CopyToVmOverwrite's direct libmfxhw*.dll remains authoritative.
        bool hasLoader64 = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "mfx_loader_dll_hw64.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile loader64) &&
        loader64.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X;

        bool hasCopyToVmMfx64 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase));

        if (hasLoader64)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                loader64.PackageRelativePath,
                "libmfxhw64.dll",
                "System32",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: hasCopyToVmMfx64));
        }

        bool hasLoader32 = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "mfx_loader_dll_hw32.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile loader32) &&
            PeArchitectureInspector.IsX86Compatible(loader32.Architecture);

        bool hasCopyToVmMfx32 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase));

        if (hasLoader32)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                loader32.PackageRelativePath,
                "libmfxhw32.dll",
                "SysWOW64",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: hasCopyToVmMfx32));
        }

        IReadOnlyList<GpuFilePromotionRule> filteredRegRules = hostSnapshot.RegistryFileRules
            .Where(rule =>
            {
                if (hasLoader64 &&
                    rule.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
                    rule.TargetName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(rule.SourceName).Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (hasLoader32 &&
                    rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) &&
                    rule.TargetName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(rule.SourceName).Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return true;
            })
            .ToArray();

        (IReadOnlyList<GpuVulkanManifestSpec> vulkanSpecs, IReadOnlyList<GpuOpenClIcdSpec> openClSpecs) =
            GpuVendorKhronosFallbackHelper.WithPackageFallbacks(
                packagePlan,
                hostSnapshot.VulkanSpecs,
                hostSnapshot.OpenClSpecs,
                hostSnapshot.DisabledKhronosKeys,
                vulkanCandidates: new[]
                {
                    ("igvk64.json", GpuRegistryView.Native64),
                    ("igvk32.json", GpuRegistryView.Wow64X86)
                },
                openClCandidates: new[]
                {
                    ("igdrcl64.dll", GpuRegistryView.Native64),
                    ("igdrcl32.dll", GpuRegistryView.Wow64X86)
                });

        var mdfSpecs = new List<GpuIntelMdfSpec>(2);
        string guestPackagePath = $@"C:\Windows\System32\HostDriverStore\FileRepository\{packagePlan.PrimaryPackageName}";
        if (TryFindVerifiedCmRuntime(packagePlan, new[] { "igfxcmrt64.dll", "igfx11cmrt64.dll" }, expectWow64: false, out PeBinaryArchitecture mdfArch64))
        {
            mdfSpecs.Add(new GpuIntelMdfSpec(GpuRegistryView.Native64, packagePlan.PrimaryPackageName, guestPackagePath, mdfArch64));
        }

        if (TryFindVerifiedCmRuntime(packagePlan, new[] { "igfxcmrt32.dll", "igfx11cmrt32.dll" }, expectWow64: true, out PeBinaryArchitecture mdfArch32))
        {
            mdfSpecs.Add(new GpuIntelMdfSpec(GpuRegistryView.Wow64X86, packagePlan.PrimaryPackageName, guestPackagePath, mdfArch32));
        }

        return new GpuWindowsVendorPlan(
            packagePlan,
            filteredRegRules,
            vendorRules,
            NvidiaServiceSpec: null,
            hostSnapshot.IntelRuntimeSpec,
            hostSnapshot.MftSpecs,
            vulkanSpecs,
            openClSpecs,
            NvidiaNgxSpec: null,
            NvidiaDrsSpec: null,
            IntelMdfSpecs: mdfSpecs,
            VgpuMetadataSpecs: hostSnapshot.VgpuMetadataSpecsOrEmpty);
    }

    private static bool TryFindVerifiedCmRuntime(
        GpuDriverPackagePlan packagePlan,
        IReadOnlyList<string> candidateDlls,
        bool expectWow64,
        out PeBinaryArchitecture architecture)
    {
        architecture = PeBinaryArchitecture.Unknown;
        foreach (string dll in candidateDlls)
        {
            if (!GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    dll,
                    packagePlan,
                    requirePeBinary: true,
                    out VerifiedPackageFile resolved))
            {
                continue;
            }

            if (expectWow64 && PeArchitectureInspector.IsX86Compatible(resolved.Architecture))
            {
                architecture = resolved.Architecture;
                return true;
            }

        if (!expectWow64 && resolved.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
            {
                architecture = resolved.Architecture;
                return true;
            }
        }

        return false;
    }
}

/// <summary>
/// AMD Windows GPU-PV profile (legacy mapping baseline preserved; pending physical AMD GPU silicon audit).
/// </summary>
internal sealed class AmdWindowsGpuProfile : IGpuWindowsVendorProfile
{
    public GpuDriverVendor Vendor => GpuDriverVendor.Amd;
    public GpuVendorVerificationTier VerificationTier => GpuVendorVerificationTier.LegacyBaselinePendingSiliconAudit;

    public GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot) =>
        new(
            packagePlan,
            hostSnapshot.RegistryFileRules,
            GpuDriverPromotionBuilder.GetVendorPromotions(packagePlan),
            NvidiaServiceSpec: null,
            IntelRuntimeSpec: null,
            hostSnapshot.MftSpecs,
            hostSnapshot.VulkanSpecs,
            hostSnapshot.OpenClSpecs,
            NvidiaNgxSpec: null,
            NvidiaDrsSpec: null,
            VgpuMetadataSpecs: hostSnapshot.VgpuMetadataSpecsOrEmpty);
}

/// <summary>
/// The X1-85 live partition and user-mode runtimes have been exercised on silicon.
/// The elevated offline install and subsequent boot still need independent verification.
/// </summary>
internal sealed class QualcommWindowsGpuProfile : IGpuWindowsVendorProfile
{
    public GpuDriverVendor Vendor => GpuDriverVendor.Qualcomm;
    public GpuVendorVerificationTier VerificationTier => GpuVendorVerificationTier.SiliconAuditedPendingOfflineDeployment;

    public GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot)
    {
        // The silicon-audited 8380 encoder family exports a class factory but failed IMFTransform
        // creation on GPU-P (E_FAIL). Suppress only primary-package encoder-only 8380 transforms
        // across driver versions without preemptively blocking unaudited future Qualcomm SoCs.
        var mfts = hostSnapshot.MftSpecs.Where(m => !(
            m.IsEncoder && !m.IsDecoder &&
            m.PackageName.Equals(packagePlan.PrimaryPackageName, StringComparison.OrdinalIgnoreCase) &&
            System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(
                "qcvidenc*mft*8380.dll", Path.GetFileName(m.PackageRelativeDllPath), ignoreCase: true))).ToArray();

        // The native ICDs are already discoverable through WDDM. Appx supplies the mapped
        // runtimes independently in each view. Neither source needs a synthetic global ICD.
        return new(
            packagePlan,
            hostSnapshot.RegistryFileRules,
            GpuDriverPromotionBuilder.GetVendorPromotions(packagePlan),
            NvidiaServiceSpec: null,
            IntelRuntimeSpec: null,
            mfts,
            hostSnapshot.VulkanSpecs,
            hostSnapshot.OpenClSpecs,
            NvidiaNgxSpec: null,
            NvidiaDrsSpec: null,
            VgpuMetadataSpecs: hostSnapshot.VgpuMetadataSpecsOrEmpty);
    }
}

internal static class GpuVendorKhronosFallbackHelper
{
    internal static (IReadOnlyList<GpuVulkanManifestSpec> Vulkan, IReadOnlyList<GpuOpenClIcdSpec> OpenCl) WithPackageFallbacks(
        GpuDriverPackagePlan packagePlan,
        IReadOnlyList<GpuVulkanManifestSpec> existingVulkan,
        IReadOnlyList<GpuOpenClIcdSpec> existingOpenCl,
        IReadOnlySet<string>? disabledKhronosKeys,
        IReadOnlyList<(string RelativeJsonName, GpuRegistryView View)> vulkanCandidates,
        IReadOnlyList<(string RelativeDllName, GpuRegistryView View)> openClCandidates)
    {
        var vulkanByKey = existingVulkan.ToDictionary(
            v => $"{(v.IsVulkanSc ? "VKSC" : "VK")}|{v.View}|{v.GuestJsonPath}",
            v => v,
            StringComparer.OrdinalIgnoreCase);

        foreach (var (relJson, view) in vulkanCandidates)
        {
            if (!GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    relJson,
                    packagePlan,
                    requirePeBinary: false,
                    out VerifiedPackageFile jsonFile))
            {
                continue;
            }

            string disabledKey = $"{view}|{jsonFile.GuestRuntimePath}";
            string key = $"VK|{disabledKey}";
            if (vulkanByKey.ContainsKey(key) || disabledKhronosKeys?.Contains(disabledKey) == true) continue;

            if (!GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                    jsonFile,
                    packagePlan,
                    out bool isDriver,
                    out bool isImplicitLayer,
                    out PeBinaryArchitecture arch))
            {
                continue;
            }

            if (view == GpuRegistryView.Wow64X86 && !PeArchitectureInspector.IsX86Compatible(arch)) continue;
            if (view == GpuRegistryView.Native64 && PeArchitectureInspector.IsX86Compatible(arch)) continue;

            vulkanByKey[key] = new GpuVulkanManifestSpec(
                view,
                jsonFile.PackageName,
                jsonFile.PackageRelativePath,
                jsonFile.GuestRuntimePath,
                arch,
                isDriver,
                isImplicitLayer);
        }

        var openClByKey = existingOpenCl.ToDictionary(
            o => $"{o.View}|{o.GuestDllPath}",
            o => o,
            StringComparer.OrdinalIgnoreCase);

        foreach (var (relDll, view) in openClCandidates)
        {
            if (!GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    relDll,
                    packagePlan,
                    requirePeBinary: true,
                    out VerifiedPackageFile dllFile))
            {
                continue;
            }

            if (view == GpuRegistryView.Wow64X86 && !PeArchitectureInspector.IsX86Compatible(dllFile.Architecture)) continue;
            if (view == GpuRegistryView.Native64 && PeArchitectureInspector.IsX86Compatible(dllFile.Architecture)) continue;

            string key = $"{view}|{dllFile.GuestRuntimePath}";
            if (openClByKey.ContainsKey(key) || disabledKhronosKeys?.Contains(key) == true) continue;

            openClByKey[key] = new GpuOpenClIcdSpec(
                view,
                dllFile.PackageName,
                dllFile.PackageRelativePath,
                dllFile.GuestRuntimePath,
                dllFile.Architecture);
        }

        return (vulkanByKey.Values.ToArray(), openClByKey.Values.ToArray());
    }
}
