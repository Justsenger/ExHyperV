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

        // Verify OptiX runtime in the selected primary package (supports root & nested layouts).
        // R512+ drivers split kernel archives into nvoptix.bin (pair-verified), whereas pre-R512 legacy drivers
        // (e.g., 472.12 / 475.14 / 497.29) ship a self-contained monolithic nvoptix.dll without nvoptix.bin.
        bool foundOptixDll =
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvoptix.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile optixDll) ||
            GpuWindowsHostCollector.TryFindPackageFile(
                packagePlan.PrimaryPackageName,
                "nvoptix.dll",
                packagePlan,
                requirePeBinary: true,
                out optixDll);

        if (foundOptixDll &&
            optixDll.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
        {
            string? optixDir = Path.GetDirectoryName(optixDll.PackageRelativePath);
            string siblingBinRel = string.IsNullOrEmpty(optixDir) ? "nvoptix.bin" : Path.Combine(optixDir, "nvoptix.bin");
            bool foundOptixBin =
                GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    siblingBinRel,
                    packagePlan,
                    requirePeBinary: false,
                    out VerifiedPackageFile optixBin) ||
                (!siblingBinRel.Equals("nvoptix.bin", StringComparison.OrdinalIgnoreCase) &&
                 GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    "nvoptix.bin",
                    packagePlan,
                    requirePeBinary: false,
                    out optixBin)) ||
                GpuWindowsHostCollector.TryFindPackageFile(
                    packagePlan.PrimaryPackageName,
                    "nvoptix.bin",
                    packagePlan,
                    requirePeBinary: false,
                    out optixBin);

            if (foundOptixBin)
            {
                vendorRules.Add(new GpuFilePromotionRule(
                    optixDll.PackageRelativePath,
                    "nvoptix.dll",
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    RequirePreferredPackage: true,
                    AllowAbsentInPackage: true));
                vendorRules.Add(new GpuFilePromotionRule(
                    optixBin.PackageRelativePath,
                    "nvoptix.bin",
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    RequirePreferredPackage: true,
                    AllowAbsentInPackage: true));
            }
            else if (IsStandaloneLegacyOptixConfirmedByInf(packagePlan))
            {
                Tools.CoreDiagnostics.Report(
                    "NvidiaOptixStandaloneLegacy",
                    details: $"{packagePlan.PrimaryPackageName}:{optixDll.PackageRelativePath}");
                vendorRules.Add(new GpuFilePromotionRule(
                    optixDll.PackageRelativePath,
                    "nvoptix.dll",
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    RequirePreferredPackage: true,
                    AllowAbsentInPackage: true));
            }
            else
            {
                Tools.CoreDiagnostics.Report(
                    "NvidiaOptixMissingCompanionBin",
                    details: $"{packagePlan.PrimaryPackageName}:{optixDll.PackageRelativePath}");
            }
        }

        // Verify PTX runtime JIT compilers by PE architecture before scheduling promotion.
        bool foundPtx64 =
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler64.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile ptx64) ||
            GpuWindowsHostCollector.TryFindPackageFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler64.dll",
                packagePlan,
                requirePeBinary: true,
                out ptx64);

        if (foundPtx64 &&
            ptx64.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                ptx64.PackageRelativePath,
                "nvptxJitCompiler64.dll",
                "System32",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                AllowAbsentInPackage: true));
        }

        bool foundPtx32 =
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler32.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile ptx32) ||
            GpuWindowsHostCollector.TryFindPackageFile(
                packagePlan.PrimaryPackageName,
                "nvptxJitCompiler32.dll",
                packagePlan,
                requirePeBinary: true,
                out ptx32);

        if (foundPtx32 &&
            PeArchitectureInspector.IsX86Compatible(ptx32.Architecture))
        {
            vendorRules.Add(new GpuFilePromotionRule(
                ptx32.PackageRelativePath,
                "nvptxJitCompiler32.dll",
                "SysWOW64",
                GpuFilePromotionMode.WhenNewer,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                AllowAbsentInPackage: true));
        }

        // Verify NGX / DLSS / DirectSR binaries directly in the selected primary package (never blindly from host registry).
        var ngxVerifiedCoreDlls = new List<string>();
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
                ngxVerifiedCoreDlls.Add(ngxFile.PackageRelativePath);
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

        // Track optional driver-bundled NGX feature snippets separately so a missing optional snippet
        // never blocks core HKLM\SOFTWARE\NVIDIA Corporation\Global\NGXCore registration.
        var ngxOptionalBuiltins = new List<string>();
        if (ngxVerifiedCoreDlls.Count > 0)
        {
            foreach ((string preferredRel, string fileName) in new[]
            {
                (@"ngx-builtins\nvngx_dlssd.dll", "nvngx_dlssd.dll"),
                ("nvngx_dlss.dll", "nvngx_dlss.dll"),
                ("nvngxdlss.dll", "nvngxdlss.dll"),
                ("nvngx_dlssg.dll", "nvngx_dlssg.dll")
            })
            {
                bool foundBuiltin =
                    GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                        packagePlan.PrimaryPackageName,
                        preferredRel,
                        packagePlan,
                        requirePeBinary: true,
                        out VerifiedPackageFile builtinFile) ||
                    GpuWindowsHostCollector.TryFindPackageFile(
                        packagePlan.PrimaryPackageName,
                        fileName,
                        packagePlan,
                        requirePeBinary: true,
                        out builtinFile);

                if (foundBuiltin &&
                    builtinFile.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X &&
                    !ngxOptionalBuiltins.Contains(builtinFile.PackageRelativePath, StringComparer.OrdinalIgnoreCase))
                {
                    ngxOptionalBuiltins.Add(builtinFile.PackageRelativePath);
                }
            }
        }

        foreach (string optionalNgxTool in new[] { "nvngx_update.exe", "nvdirectsr.dll" })
        {
            bool foundTool =
                GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                    packagePlan.PrimaryPackageName,
                    optionalNgxTool,
                    packagePlan,
                    requirePeBinary: true,
                    out VerifiedPackageFile toolFile) ||
                GpuWindowsHostCollector.TryFindPackageFile(
                    packagePlan.PrimaryPackageName,
                    optionalNgxTool,
                    packagePlan,
                    requirePeBinary: true,
                    out toolFile);

            if (foundTool &&
                toolFile.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X)
            {
                vendorRules.Add(new GpuFilePromotionRule(
                    toolFile.PackageRelativePath,
                    optionalNgxTool,
                    "System32",
                    GpuFilePromotionMode.WhenNewer,
                    packagePlan.PrimaryPackageNames,
                    RequirePreferredPackage: true,
                    AllowAbsentInPackage: true));
            }
        }

        GpuNvidiaNgxSpec? ngxSpec = ngxVerifiedCoreDlls.Count > 0
            ? new GpuNvidiaNgxSpec(
                packagePlan.PrimaryPackageName,
                $@"C:\Windows\System32\HostDriverStore\FileRepository\{packagePlan.PrimaryPackageName}",
                ngxVerifiedCoreDlls,
                ngxOptionalBuiltins)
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

    private static bool IsStandaloneLegacyOptixConfirmedByInf(GpuDriverPackagePlan packagePlan)
    {
        if (string.IsNullOrWhiteSpace(packagePlan.HostFileRepository) ||
            string.IsNullOrWhiteSpace(packagePlan.PrimaryPackageName))
        {
            return false;
        }

        string pkgDir = Path.Combine(packagePlan.HostFileRepository, packagePlan.PrimaryPackageName);
        if (!Directory.Exists(pkgDir) || (File.GetAttributes(pkgDir) & FileAttributes.ReparsePoint) != 0)
            return false;

        try
        {
            string[] infFiles = Directory.GetFiles(pkgDir, "*.inf", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                AttributesToSkip = FileAttributes.ReparsePoint,
                MatchCasing = MatchCasing.CaseInsensitive,
                IgnoreInaccessible = true
            });
            if (infFiles.Length == 0)
                return false;

            bool referencesDll = false;
            foreach (string infPath in infFiles)
            {
                if ((File.GetAttributes(infPath) & FileAttributes.ReparsePoint) != 0)
                    continue;
                if (!TryScanInfForOptixTokens(infPath, ref referencesDll))
                    return false;
            }
            return referencesDll;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryScanInfForOptixTokens(string infPath, ref bool referencesDll)
    {
        try
        {
            using var doc = new Tools.DriverInfFile(new FileInfo(infPath));
            foreach (string section in doc.ReadSectionNames())
            {
                foreach (var (key, fields) in doc.ReadKeyValueSection(section))
                {
                    if (ContainsInfFileToken(key, "nvoptix.bin") || fields.Any(f => ContainsInfFileToken(f, "nvoptix.bin")))
                        return false;
                    if (ContainsInfFileToken(key, "nvoptix.dll") || fields.Any(f => ContainsInfFileToken(f, "nvoptix.dll")))
                        referencesDll = true;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException { InnerException: System.ComponentModel.Win32Exception } or System.ComponentModel.Win32Exception or IOException)
        {
            // 兼容无 [Version] 头的精简/遗留 INF 片段：按行剥离引号外 ';' 注释后再做词元匹配。
            foreach (string rawLine in File.ReadLines(infPath))
            {
                string line = StripInfComment(rawLine);
                if (line.Length == 0 || line[0] == '[') continue;
                if (ContainsInfFileToken(line, "nvoptix.bin")) return false;
                if (ContainsInfFileToken(line, "nvoptix.dll")) referencesDll = true;
            }
            return true;
        }
    }

    private static string StripInfComment(string line)
    {
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"') inQuotes = !inQuotes;
            else if (c == ';' && !inQuotes) return line[..i].Trim();
        }
        return line.Trim();
    }

    private static bool ContainsInfFileToken(string value, string fileName) =>
        !string.IsNullOrWhiteSpace(value) && value.Contains(fileName, StringComparison.OrdinalIgnoreCase);
}

internal sealed class IntelWindowsGpuProfile : IGpuWindowsVendorProfile
{
    public GpuDriverVendor Vendor => GpuDriverVendor.Intel;
    public GpuVendorVerificationTier VerificationTier => GpuVendorVerificationTier.SiliconVerified;

    public GpuWindowsVendorPlan BuildVendorPlan(GpuDriverPackagePlan packagePlan, GpuWindowsHostSnapshot hostSnapshot)
    {
        var vendorRules = new List<GpuFilePromotionRule>(GpuDriverPromotionBuilder.GetVendorPromotions(packagePlan));

        // Real Hyper-V GPU-PV silicon verification (Intel Iris Xe 32.0.101.6876) proved that Intel's bare-metal
        // mfx_loader_dll_hw64/32.dll loader shim (~946 KB / ~709 KB) scans PnP IDs for VEN_8086 and returns
        // MFX_ERR_UNSUPPORTED (-3) inside GPU-PV guests (where the vGPU PnP ID is PCI\VEN_1414&DEV_008E), even
        // when DriverStorePathForMediaSDK/VPL are present on the vGPU class subkey. By contrast, the monolithic
        // libmfxhw64/32.dll (~28 MB) listed by Intel in CopyToVMOverwrite initializes cleanly (ver 1.35, x64 & x86).
        // Therefore, prefer direct libmfxhw64/32.dll whenever present in the package (preserving CopyToVM* physical
        // copy semantics), and fall back to mfx_loader_dll_hw* only on packages that omit direct libmfxhw*.dll.
        bool hasDirect64 = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "libmfxhw64.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile direct64) &&
            direct64.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X;

        VerifiedPackageFile loader64 = default;
        bool hasLoader64 = !hasDirect64 &&
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "mfx_loader_dll_hw64.dll",
                packagePlan,
                requirePeBinary: true,
                out loader64) &&
            loader64.Architecture is PeBinaryArchitecture.X64 or PeBinaryArchitecture.Arm64 or PeBinaryArchitecture.Arm64Ec or PeBinaryArchitecture.Arm64X;

        bool hasCopyToVmMfx64 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase));

        bool hasDirectCopyToVm64 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(rule.SourceName).Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase));

        if (hasDirect64 && !hasDirectCopyToVm64)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                direct64.PackageRelativePath,
                "libmfxhw64.dll",
                "System32",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: hasCopyToVmMfx64));
        }
        else if (hasLoader64 && !hasCopyToVmMfx64)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                loader64.PackageRelativePath,
                "libmfxhw64.dll",
                "System32",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: false));
        }

        bool hasDirect32 = GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "libmfxhw32.dll",
                packagePlan,
                requirePeBinary: true,
                out VerifiedPackageFile direct32) &&
            PeArchitectureInspector.IsX86Compatible(direct32.Architecture);

        VerifiedPackageFile loader32 = default;
        bool hasLoader32 = !hasDirect32 &&
            GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                packagePlan.PrimaryPackageName,
                "mfx_loader_dll_hw32.dll",
                packagePlan,
                requirePeBinary: true,
                out loader32) &&
            PeArchitectureInspector.IsX86Compatible(loader32.Architecture);

        bool hasCopyToVmMfx32 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase));

        bool hasDirectCopyToVm32 = hostSnapshot.RegistryFileRules.Any(rule =>
            rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) &&
            rule.TargetName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(rule.SourceName).Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase));

        if (hasDirect32 && !hasDirectCopyToVm32)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                direct32.PackageRelativePath,
                "libmfxhw32.dll",
                "SysWOW64",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: hasCopyToVmMfx32));
        }
        else if (hasLoader32 && !hasCopyToVmMfx32)
        {
            vendorRules.Add(new GpuFilePromotionRule(
                loader32.PackageRelativePath,
                "libmfxhw32.dll",
                "SysWOW64",
                GpuFilePromotionMode.Overwrite,
                packagePlan.PrimaryPackageNames,
                RequirePreferredPackage: true,
                UsePhysicalCopy: false));
        }

        IReadOnlyList<GpuFilePromotionRule> filteredRegRules = hostSnapshot.RegistryFileRules
            .Where(rule =>
            {
                if (hasDirect64 &&
                    rule.TargetSubDir.Equals("System32", StringComparison.OrdinalIgnoreCase) &&
                    rule.TargetName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(rule.SourceName).Equals("mfx_loader_dll_hw64.dll", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (hasDirect32 &&
                    rule.TargetSubDir.Equals("SysWOW64", StringComparison.OrdinalIgnoreCase) &&
                    rule.TargetName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase) &&
                    Path.GetFileName(rule.SourceName).Equals("mfx_loader_dll_hw32.dll", StringComparison.OrdinalIgnoreCase))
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
