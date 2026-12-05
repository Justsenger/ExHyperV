using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class WindowsGpuPvCustomizationTests
{
    private static byte[] MakePeBinary(ushort machine)
    {
        byte[] bytes = new byte[256];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(0x80).CopyTo(bytes, 60); // e_lfanew = 0x80
        bytes[0x80] = (byte)'P';
        bytes[0x81] = (byte)'E';
        bytes[0x82] = 0;
        bytes[0x83] = 0;
        BitConverter.GetBytes(machine).CopyTo(bytes, 0x84);
        return bytes;
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "ExHyperV-WinGpuPvTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [TestMethod]
    public async Task PciIds_SeparatesBoardSubsystemVendorFromChipVendor()
    {
        var pciIds = new PciIds();
        await pciIds.EnsureInitializedAsync();

        const string intelNucRtx2060 = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030";

        // Public API contract: GetVendorFromInstanceId prioritizes board subsystem vendor (8086 = Intel).
        string boardVendor = pciIds.GetVendorFromInstanceId(intelNucRtx2060, string.Empty);
        // Internal chip helper: GetChipVendorFromInstanceId prioritizes silicon vendor (10DE = NVIDIA).
        string chipVendor = pciIds.GetChipVendorFromInstanceId(intelNucRtx2060, string.Empty);

        Assert.AreEqual("Intel Corporation", boardVendor);
        Assert.AreEqual("NVidia Corporation", chipVendor);

        // Zero/absent subsystem falls back cleanly on both paths.
        const string zeroSubsysAmd = @"PCI\VEN_1002&DEV_73BF&SUBSYS_00000000&REV_C1\4&11111111&0&0000";
        Assert.AreEqual("Advanced Micro Devices, Inc. [AMD/ATI]", pciIds.GetVendorFromInstanceId(zeroSubsysAmd, string.Empty));
        Assert.AreEqual("Advanced Micro Devices, Inc. [AMD/ATI]", pciIds.GetChipVendorFromInstanceId(zeroSubsysAmd, string.Empty));

        // Non-PCI Qualcomm ACPI instance preserves manufacturer / QCOM detection.
        const string qcomAcpi = @"ACPI\QCOM0D0A\2&DABA3FF&0";
        Assert.AreEqual("Qualcomm Incorporated", pciIds.GetChipVendorFromInstanceId(qcomAcpi, "Qualcomm Incorporated"));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(qcomAcpi, string.Empty));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(AdrenoDevice));
        Assert.AreEqual("Qualcomm", pciIds.GetChipVendorFromInstanceId(@"PCI\VEN_4D4F4351&DEV_36334330"));
    }

    [TestMethod]
    public void PackageVerifierAndVulkanManifest_EnforcesPackageContainmentPeArchAndJsonRole()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string selectedPkg = Path.Combine(repo, "nvinsi.inf_amd64_1111111111111111");
            string unselectedPkg = Path.Combine(repo, "nvinsi.inf_amd64_2222222222222222");
            Directory.CreateDirectory(selectedPkg);
            Directory.CreateDirectory(unselectedPkg);

            File.WriteAllBytes(Path.Combine(selectedPkg, "nvoglv64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(selectedPkg, "nvoglv32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(unselectedPkg, "nvoglv64.dll"), MakePeBinary(0x8664));

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = "nvinsi.inf_amd64_1111111111111111",
                PackageNames = new[] { "nvinsi.inf_amd64_1111111111111111" }
            };

            // Controlled %SystemRoot% and \SystemRoot prefixes map to selected package in HostFileRepository.
            Assert.IsTrue(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%SystemRoot%\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out VerifiedPackageFile resolved64));
            Assert.AreEqual(PeBinaryArchitecture.X64, resolved64.Architecture);
            Assert.AreEqual(
                @"C:\Windows\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                resolved64.GuestRuntimePath);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"\SystemRoot\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv32.dll",
                plan,
                requirePeBinary: true,
                out VerifiedPackageFile resolved32));
            Assert.AreEqual(PeBinaryArchitecture.X86, resolved32.Architecture);

            // Reject unselected package, traversal, unknown env vars, and UNC paths.
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"C:\Windows\System32\DriverStore\FileRepository\nvinsi.inf_amd64_2222222222222222\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%SystemRoot%\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\..\nvinsi.inf_amd64_2222222222222222\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"%APPDATA%\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));
            Assert.IsFalse(GpuWindowsHostCollector.TryResolveVerifiedPackageFile(
                @"\\localhost\c$\Windows\System32\DriverStore\FileRepository\nvinsi.inf_amd64_1111111111111111\nvoglv64.dll",
                plan,
                requirePeBinary: true,
                out _));

            // Vulkan JSON manifest role & DLL architecture inspection.
            string icdJsonPath = Path.Combine(selectedPkg, "nv-vk64.json");
            File.WriteAllText(icdJsonPath, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": ".\\nvoglv64.dll",
                "api_version": "1.4.351"
              }
            }
            """);

            string layerJsonPath = Path.Combine(selectedPkg, "nv-layer64.json");
            File.WriteAllText(layerJsonPath, """
            {
              "file_format_version": "1.0.0",
              "layer": {
                "name": "VK_LAYER_NV_optimus",
                "library_path": "nvoglv64.dll"
              }
            }
            """);

            string brokenJsonPath = Path.Combine(selectedPkg, "broken.json");
            File.WriteAllText(brokenJsonPath, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": "missing_driver.dll"
              }
            }
            """);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "nv-vk64.json", plan, requirePeBinary: false, out VerifiedPackageFile icdJson));
            Assert.IsTrue(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                icdJson, plan, out bool icdIsDriver, out bool icdIsLayer, out PeBinaryArchitecture icdArch));
            Assert.IsTrue(icdIsDriver);
            Assert.IsFalse(icdIsLayer);
            Assert.AreEqual(PeBinaryArchitecture.X64, icdArch);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "nv-layer64.json", plan, requirePeBinary: false, out VerifiedPackageFile layerJson));
            Assert.IsTrue(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                layerJson, plan, out bool layerIsDriver, out bool layerIsLayer, out PeBinaryArchitecture layerArch));
            Assert.IsFalse(layerIsDriver);
            Assert.IsTrue(layerIsLayer);
            Assert.AreEqual(PeBinaryArchitecture.X64, layerArch);

            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "broken.json", plan, requirePeBinary: false, out VerifiedPackageFile brokenJson));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                brokenJson, plan, out _, out _, out _));

            // Multi-layer JSON where one layer points to a missing DLL or absolute host DriverStore path must be rejected as a whole.
            string partialBadLayers = Path.Combine(selectedPkg, "partial_bad_layers.json");
            File.WriteAllText(partialBadLayers, """
            {
              "file_format_version": "1.0.1",
              "layers": [
                { "name": "VK_LAYER_OK", "library_path": ".\\nvoglv64.dll" },
                { "name": "VK_LAYER_BAD", "library_path": ".\\nvoglv32.dll" }
              ]
            }
            """);
            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "partial_bad_layers.json", plan, requirePeBinary: false, out VerifiedPackageFile partialBadFile));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                partialBadFile, plan, out _, out _, out _));

            string hostAbsoluteManifest = Path.Combine(selectedPkg, "abs_driverstore.json");
            File.WriteAllText(hostAbsoluteManifest, """
            {
              "file_format_version": "1.0.0",
              "ICD": {
                "library_path": "C:\\Windows\\System32\\DriverStore\\FileRepository\\nvinsi.inf_amd64_1111111111111111\\nvoglv64.dll"
              }
            }
            """);
            Assert.IsTrue(GpuWindowsHostCollector.TryResolvePackageRelativeFile(
                plan.PrimaryPackageName, "abs_driverstore.json", plan, requirePeBinary: false, out VerifiedPackageFile absManifestFile));
            Assert.IsFalse(GpuWindowsHostCollector.TryInspectVulkanJsonManifest(
                absManifestFile, plan, out _, out _, out _));

            // Verify Windows wow64.dll includes both \driverstore and \hostdriverstore in its file-system redirection exemption table on x64 hosts.
            string wow64Dll = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wow64.dll");
            if (File.Exists(wow64Dll))
            {
                string wowText = Encoding.Unicode.GetString(File.ReadAllBytes(wow64Dll));
                Assert.IsTrue(wowText.Contains(@"\driverstore", StringComparison.OrdinalIgnoreCase));
                Assert.IsTrue(wowText.Contains(@"\hostdriverstore", StringComparison.OrdinalIgnoreCase),
                    "Windows wow64.dll must exempt \\hostdriverstore for 32-bit WOW64 GPU-PV runtime access.");
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void NvidiaVendorProfile_PairsOptixVerifiesPtxArchAndProtectsGuestDrsSubtree()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string pkgName = "nvinsi.inf_amd64_optixtest";
            string pkgDir = Path.Combine(repo, pkgName);
            Directory.CreateDirectory(pkgDir);

            var plan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "9999", // Non-existent class subkey so host registry read is a clean no-op.
                HostFileRepository = repo,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName }
            };

            // 1. Unpaired nvoptix.dll (missing nvoptix.bin) + swapped-arch PTX must NOT be scheduled.
            File.WriteAllBytes(Path.Combine(pkgDir, "nvoptix.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler64.dll"), MakePeBinary(0x014C)); // Wrong arch!
            var profile = new NvidiaWindowsGpuProfile();
            GpuWindowsVendorPlan unpaired = profile.BuildVendorPlan(plan, GpuWindowsHostSnapshot.Empty);

            Assert.IsFalse(unpaired.VendorFileRules.Any(r => r.TargetName.Equals("nvoptix.dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsFalse(unpaired.VendorFileRules.Any(r => r.TargetName.Equals("nvptxJitCompiler64.dll", StringComparison.OrdinalIgnoreCase)));
            Assert.IsNull(unpaired.NvidiaNgxSpec);
            Assert.IsNull(unpaired.NvidiaDrsSpec);

            // 2. Complete pair + valid architectures + NGX + DRS database.
            File.WriteAllBytes(Path.Combine(pkgDir, "nvoptix.bin"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvptxJitCompiler32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(pkgDir, "_nvngx.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(pkgDir, "nvdrsdb.bin"), new byte[] { 0x4E, 0x56 });

            GpuWindowsVendorPlan complete = profile.BuildVendorPlan(plan, GpuWindowsHostSnapshot.Empty);
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvoptix.dll" && r.TargetSubDir == "System32"));
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvoptix.bin" && r.TargetSubDir == "System32"));
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvptxJitCompiler64.dll" && r.TargetSubDir == "System32"));
            Assert.IsTrue(complete.VendorFileRules.Any(r => r.TargetName == "nvptxJitCompiler32.dll" && r.TargetSubDir == "SysWOW64"));
            Assert.IsNotNull(complete.NvidiaNgxSpec);
            CollectionAssert.Contains(complete.NvidiaNgxSpec.VerifiedHostDllNames.ToList(), "_nvngx.dll");
            Assert.IsNotNull(complete.NvidiaDrsSpec);

            // 3. Host ProgramData\NVIDIA Corporation\Drs and nvtopps subtrees are skipped so guest DRS profiles survive and host live logs are excluded.
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\NVIDIA Corporation", "Drs"));
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData/NVIDIA Corporation", @"Drs\Sub"));
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\NVIDIA Corporation", "nvtopps"));
            Assert.IsFalse(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\NVIDIA Corporation", "NGX"));
            Assert.IsFalse(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"Program Files\NVIDIA Corporation", "Drs"));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void PlanMerger_IsOrderIndependentAcrossMultiGpuFiltersByGuestArchAndDetectsConflicts()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string intelPkg = "iigd_dch.inf_amd64_intel01";
            string nvidiaPkg = "nvinsi.inf_amd64_nvidia01";
            Directory.CreateDirectory(Path.Combine(repo, intelPkg));
            Directory.CreateDirectory(Path.Combine(repo, nvidiaPkg));

            string intelVk = Path.Combine(repo, intelPkg, "vulkan-1-intel.dll");
            string nvidiaVk = Path.Combine(repo, nvidiaPkg, "nv-vk64.dll");
            File.WriteAllBytes(intelVk, MakePeBinary(0x8664));
            File.WriteAllBytes(nvidiaVk, MakePeBinary(0x8664));
            File.SetLastWriteTimeUtc(intelVk, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(nvidiaVk, new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));

            var intelPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Intel,
                DisplayClassSubKeyName = "0001",
                HostFileRepository = repo,
                PrimaryPackageName = intelPkg,
                PackageNames = new[] { intelPkg }
            };
            var nvidiaPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0002",
                HostFileRepository = repo,
                PrimaryPackageName = nvidiaPkg,
                PackageNames = new[] { nvidiaPkg }
            };

            var intelVendorPlan = new GpuWindowsVendorPlan(
                intelPkgPlan,
                RegistryFileRules: Array.Empty<GpuFilePromotionRule>(),
                VendorFileRules: new[]
                {
                    new GpuFilePromotionRule("vulkan-1-intel.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkg }),
                    new GpuFilePromotionRule("igdumdim32.dll", "igdumdim32.dll", "SysWOW64", GpuFilePromotionMode.WhenNewer, new[] { intelPkg })
                },
                NvidiaServiceSpec: null,
                IntelRuntimeSpec: new GpuIntelRuntimeSpec(
                    "0001",
                    new[] { new GpuRegistryValueSpec("OpenCLDriverName", nameof(RegistryValueKind.String), StringValue: "igdrcl64.dll") },
                    @"C:\Windows\System32\HostDriverStore\FileRepository\iigd_dch.inf_amd64_intel01\ze_intel_gpu64.dll"),
                MftSpecs: Array.Empty<GpuMftRegistrationSpec>(),
                VulkanSpecs: new[]
                {
                    new GpuVulkanManifestSpec(GpuRegistryView.Native64, intelPkg, "igvk64.json", @"C:\Intel\igvk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: false)
                },
                OpenClSpecs: Array.Empty<GpuOpenClIcdSpec>(),
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            var nvidiaVendorPlan = new GpuWindowsVendorPlan(
                nvidiaPkgPlan,
                RegistryFileRules: Array.Empty<GpuFilePromotionRule>(),
                VendorFileRules: new[]
                {
                    new GpuFilePromotionRule("nv-vk64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { nvidiaPkg }),
                    new GpuFilePromotionRule("nvoglv32.dll", "nvoglv32.dll", "SysWOW64", GpuFilePromotionMode.WhenNewer, new[] { nvidiaPkg })
                },
                NvidiaServiceSpec: new GpuNvidiaServiceSpec(new[]
                {
                    new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_nvidia01\nvlddmkm.sys")
                }),
                IntelRuntimeSpec: null,
                MftSpecs: new[]
                {
                    new GpuMftRegistrationSpec(
                        GpuRegistryView.Wow64X86,
                        "{11111111-2222-3333-4444-555555555555}",
                        "NVIDIA H.264 Encoder MFT",
                        nvidiaPkg,
                        "nvEncMFTH264.dll",
                        @"C:\Windows\System32\HostDriverStore\FileRepository\nvinsi.inf_amd64_nvidia01\nvEncMFTH264.dll",
                        PeBinaryArchitecture.X86,
                        "Both",
                        4,
                        new byte[] { 1, 2 },
                        new byte[] { 3, 4 },
                        new byte[] { 5, 6 },
                        new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                        isEncoder: true,
                        isDecoder: false)
                },
                VulkanSpecs: new[]
                {
                    new GpuVulkanManifestSpec(GpuRegistryView.Native64, nvidiaPkg, "nv-vk64.json", @"C:\Nvidia\nv-vk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: true)
                },
                OpenClSpecs: Array.Empty<GpuOpenClIcdSpec>(),
                NvidiaNgxSpec: null,
                NvidiaDrsSpec: null);

            // Order independence: [Intel, Nvidia] vs [Nvidia, Intel] with WOW64 enabled.
            var fullGuest = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
            GpuWindowsMergedPlan mergeIN = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { intelVendorPlan, nvidiaVendorPlan });
            GpuWindowsMergedPlan mergeNI = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, intelVendorPlan });

            CollectionAssert.AreEqual(
                mergeIN.FilePromotions.Select(f => $"{f.PackagePlan.PrimaryPackageName}:{f.Rule.SourceName}->{f.Rule.TargetSubDir}\\{f.Rule.TargetName}").ToList(),
                mergeNI.FilePromotions.Select(f => $"{f.PackagePlan.PrimaryPackageName}:{f.Rule.SourceName}->{f.Rule.TargetSubDir}\\{f.Rule.TargetName}").ToList());

            GpuBoundFilePromotion vkWinner = mergeIN.FilePromotions.Single(f => f.Rule.TargetName == "vulkan-1.dll");
            Assert.AreEqual(nvidiaPkg, vkWinner.PackagePlan.PrimaryPackageName);
            Assert.AreEqual(2, mergeIN.VulkanSpecs.Count);

            var secondIntel = intelVendorPlan with
            {
                IntelRuntimeSpec = intelVendorPlan.IntelRuntimeSpec! with
                {
                    DisplayClassSubKeyName = "0003",
                    LevelZeroDriverPath = @"C:\Intel\second\ze_intel_gpu64.dll"
                }
            };
            var multiIntel = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, [secondIntel, intelVendorPlan]);
            CollectionAssert.AreEqual(new[] { intelVendorPlan.IntelRuntimeSpec!.LevelZeroDriverPath, secondIntel.IntelRuntimeSpec.LevelZeroDriverPath },
                multiIntel.IntelRuntimeSpecs.Select(spec => spec.LevelZeroDriverPath).ToArray());

            // Guest capability filtering: HasSysWow64 = false strips SysWOW64 file rules and Wow64X86 MFTs.
            var noWowGuest = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: false, HasSyChpe32: false, HasProgramData: true);
            GpuWindowsMergedPlan mergedNoWow = GpuWindowsPlanMergerAndExecutor.MergePlans(noWowGuest, new[] { intelVendorPlan, nvidiaVendorPlan });
            Assert.IsFalse(mergedNoWow.FilePromotions.Any(f => f.Rule.TargetSubDir.Contains("SysWOW64", StringComparison.OrdinalIgnoreCase)));
            Assert.AreEqual(0, mergedNoWow.MftSpecs.Count);

            // Dual identical GPUs merge without conflict or duplicate file rules.
            GpuWindowsMergedPlan dualSame = GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, nvidiaVendorPlan });
            Assert.AreEqual(2, dualSame.FilePromotions.Count);

            // Conflicting multi-NVIDIA ImagePath throws before writing.
            var conflictingNvidia = nvidiaVendorPlan with
            {
                NvidiaServiceSpec = new GpuNvidiaServiceSpec(new[]
                {
                    new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\other\nvlddmkm.sys")
                })
            };
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                GpuWindowsPlanMergerAndExecutor.MergePlans(fullGuest, new[] { nvidiaVendorPlan, conflictingNvidia }));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void IntelRuntime_RegistersAllDriversAcrossControlSetsWithoutHyperVVideo()
    {
        const string store = @"C:\Windows\System32\HostDriverStore\FileRepository";
        const string primaryPackage = store + @"\current";
        const string primary = primaryPackage + @"\ze_intel_gpu64.dll";
        const string secondary = store + @"\second\ze_intel_gpu64.dll";
        const string custom = @"C:\My Drivers\ze_intel_gpu64.dll";
        const string other = store + @"\custom\other.dll";
        const string variable = "ZE_ENABLE_ALT_DRIVERS";
        const string environmentPath = @"Control\Session Manager\Environment";
        var runtimeValue = new GpuRegistryValueSpec("DriverStorePathForComputeRuntime", nameof(RegistryValueKind.String), StringValue: primaryPackage);
        var plan = new GpuWindowsMergedPlan(new(GuestWindowsArchitecture.X64, true, false, true), [], null,
            [new("0001", [runtimeValue], primary), new("0002", [], secondary), new("0005", [], primary.ToUpperInvariant())],
            [], [], [], null, null);

        string scratch = @"Software\ExHyperVGpuTest_" + Guid.NewGuid().ToString("N");
        try
        {
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            string kernelRoot = SafeOfflineRegistry.QueryKernelKeyName(root.Handle, scratch);
            using var select = root.CreateSubKey("Select");
            select.SetValue("Current", 1);
            select.SetValue("Default", 2);
            string[] controlSets = ["ControlSet001", "ControlSet002", "ControlSet003"];
            foreach (string cs in controlSets)
            {
                using var adapters = root.CreateSubKey($@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}");
                using var indirect = adapters.CreateSubKey("0001");
                indirect.SetValue("MatchingDeviceId", cs == "ControlSet001" ? "RdpIdd_IndirectDisplay" : @"Root\VirtualDisplay");
                using var render = adapters.CreateSubKey("0002");
                render.SetValue("InfPath", "vrd.inf");
                using var additionalRender = adapters.CreateSubKey("0003");
                additionalRender.SetValue("MatchingDeviceId", @"PCI\VEN_1414&DEV_008E");
            }

            using var environment = root.CreateSubKey($@"ControlSet001\{environmentPath}");
            environment.SetValue(variable, $" {custom} , ,{other},{store.ToUpperInvariant()}\\OLD\\ZE_INTEL_GPU64.DLL,{primary.ToUpperInvariant()} ");
            var warnings = new List<string>();
            for (int application = 0; application < 2; application++)
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(root, kernelRoot, plan, warnings.Add);

            Assert.AreEqual(0, warnings.Count, string.Join(Environment.NewLine, warnings));
            foreach (string cs in controlSets)
            {
                using var env = root.OpenSubKey($@"{cs}\{environmentPath}")!;
                string expectedPaths = cs == "ControlSet001" ? $"{custom},{other},{primary},{secondary}" : $"{primary},{secondary}";
                Assert.AreEqual(expectedPaths, env.GetValue(variable));
                Assert.AreEqual(RegistryValueKind.String, env.GetValueKind(variable));
                using var adapters = root.OpenSubKey($@"{cs}\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}")!;
                using var indirect = adapters.OpenSubKey("0001")!;
                Assert.AreEqual(primaryPackage, indirect.GetValue("DriverStorePathForComputeRuntime"));
                using var render = adapters.OpenSubKey("0002")!;
                Assert.AreEqual(secondary, render.GetValue("LevelZeroDriverPath"));
                using var additionalRender = adapters.OpenSubKey("0003")!;
                Assert.AreEqual(primary, additionalRender.GetValue("LevelZeroDriverPath"));
                Assert.IsNull(adapters.OpenSubKey("0000"));
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task OfflineHiveExecutor_WritesSystemAndSoftwareViewsPreservesFlagsAndBlocksRegLinkAndStuckHive()
    {
        string scratchSubKey = @"Software\ExHyperVWinGpuPvTest_" + Guid.NewGuid().ToString("N");
        Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);

        try
        {
            using (RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!)
            {
                string kernelRoot = SafeOfflineRegistry.QueryKernelKeyName(scratchRoot.Handle, scratchSubKey);

                // Seed mock SYSTEM hive layout: Select (Current=1, Default=2) + Hyper-V Video anchor + stale DCHUVen.
                using (RegistryKey sysRoot = scratchRoot.CreateSubKey("MockSystem", writable: true)!)
                {
                    string sysKernelRoot = $"{kernelRoot}\\MockSystem";
                    using (var select = sysRoot.CreateSubKey("Select", writable: true)!)
                    {
                        select.SetValue("Current", 1, RegistryValueKind.DWord);
                        select.SetValue("Default", 2, RegistryValueKind.DWord);
                    }
                    using (var hvVideo1 = sysRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        hvVideo1.SetValue("DriverDesc", "Microsoft Hyper-V Video", RegistryValueKind.String);
                        hvVideo1.SetValue("ProviderName", "Microsoft", RegistryValueKind.String);
                    }
                    using (var staleNv = sysRoot.CreateSubKey(@"ControlSet001\Services\nvlddmkm", writable: true)!)
                    {
                        staleNv.SetValue("DCHUVen", 1, RegistryValueKind.DWord);
                    }

                    var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
                    var mergedPlan = new GpuWindowsMergedPlan(
                        guestCaps,
                        Array.Empty<GpuBoundFilePromotion>(),
                        new GpuNvidiaServiceSpec(new[]
                        {
                            new GpuRegistryValueSpec("Type", nameof(RegistryValueKind.DWord), DwordValue: 1),
                            new GpuRegistryValueSpec("Start", nameof(RegistryValueKind.DWord), DwordValue: 3),
                            new GpuRegistryValueSpec("ErrorControl", nameof(RegistryValueKind.DWord), DwordValue: 1),
                            new GpuRegistryValueSpec("Group", nameof(RegistryValueKind.String), StringValue: "Video"),
                            new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: @"\SystemRoot\System32\HostDriverStore\FileRepository\nv\nvlddmkm.sys")
                        }),
                        new[]
                        {
                            new GpuIntelRuntimeSpec(
                                "0001",
                                new[] { new GpuRegistryValueSpec("OpenCLDriverName", nameof(RegistryValueKind.String), StringValue: @"C:\Intel\igdrcl64.dll") },
                                @"C:\Intel\ze_intel_gpu64.dll")
                        },
                        new[]
                        {
                            new GpuMftRegistrationSpec(
                                GpuRegistryView.Native64,
                                "{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}",
                                "NVIDIA H.264 Encoder MFT",
                                "nv",
                                "nvEncMFTH264x.dll",
                                @"C:\Windows\System32\HostDriverStore\FileRepository\nv\nvEncMFTH264x.dll",
                                PeBinaryArchitecture.X64,
                                "Both",
                                4,
                                new byte[] { 0xAA },
                                new byte[] { 0xBB },
                                new byte[] { 0xCC },
                                new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                                isEncoder: true,
                                isDecoder: false),
                            new GpuMftRegistrationSpec(
                                GpuRegistryView.Wow64X86,
                                "{12345678-1234-1234-1234-1234567890AB}",
                                "NVIDIA H.264 Encoder MFT Wow64",
                                "nv",
                                "nvEncMFTH264.dll",
                                @"C:\Windows\System32\HostDriverStore\FileRepository\nv\nvEncMFTH264.dll",
                                PeBinaryArchitecture.X86,
                                "Both",
                                4,
                                null,
                                null,
                                null,
                                new[] { GpuWindowsHostCollector.VideoEncoderCategoryGuid },
                                isEncoder: true,
                                isDecoder: false)
                        },
                        new[]
                        {
                            new GpuVulkanManifestSpec(GpuRegistryView.Native64, "nv", "nv-vk64.json", @"C:\Nvidia\nv-vk64.json", PeBinaryArchitecture.X64, IsDriverIcd: true, IsImplicitLayer: true),
                            new GpuVulkanManifestSpec(GpuRegistryView.Wow64X86, "nv", "nv-vk32.json", @"C:\Nvidia\nv-vk32.json", PeBinaryArchitecture.X86, IsDriverIcd: true, IsImplicitLayer: false)
                        },
                        new[]
                        {
                            new GpuOpenClIcdSpec(GpuRegistryView.Wow64X86, "nv", "nvopencl32.dll", @"C:\Nvidia\nvopencl32.dll", PeBinaryArchitecture.X86)
                        },
                        new GpuNvidiaNgxSpec("nv", @"C:\Windows\System32\HostDriverStore\FileRepository\nv", new[] { "_nvngx.dll" }),
                        new GpuNvidiaDrsSpec("nv", @"C:\Windows\System32\drivers", @"C:\ProgramData"));

                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sysRoot, sysKernelRoot, mergedPlan);

                    using var nv1 = sysRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm")!;
                    Assert.IsNull(nv1.GetValue("DCHUVen"), "Active ControlSet DCHUVen must be removed.");
                    Assert.AreEqual(@"\SystemRoot\System32\HostDriverStore\FileRepository\nv\nvlddmkm.sys",
                        nv1.GetValue("ImagePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                    using var nv2 = sysRoot.OpenSubKey(@"ControlSet002\Services\nvlddmkm")!;
                    Assert.AreEqual(3, nv2.GetValue("Start"));
                    using var hv1 = sysRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.AreEqual(@"C:\Intel\ze_intel_gpu64.dll", hv1.GetValue("LevelZeroDriverPath"));
                    Assert.IsNull(sysRoot.OpenSubKey(@"ControlSet001\Control\GraphicsDrivers"), "TDR keys must not be mutated by default.");

                    // Test SOFTWARE hive execution: physical Classes\Wow6432Node, preserved 0 on EnableEncoders, preserved disabled Vulkan DWORD=1, NGX verification gate.
                    using (RegistryKey softRoot = scratchRoot.CreateSubKey("MockSoftware", writable: true)!)
                    {
                        string softKernelRoot = $"{kernelRoot}\\MockSoftware";
                        using (var hwMftPre = softRoot.CreateSubKey(@"Microsoft\Windows Media Foundation\HardwareMFT", writable: true)!)
                        {
                            hwMftPre.SetValue("EnableEncoders", 0, RegistryValueKind.DWord); // Explicit user 0 must be preserved!
                        }
                        using (var vkPre = softRoot.CreateSubKey(@"Khronos\Vulkan\Drivers", writable: true)!)
                        {
                            vkPre.SetValue(@"C:\Nvidia\nv-vk64.json", 1, RegistryValueKind.DWord); // Disabled user flag=1 must be preserved!
                        }

                        GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedPlan, ngxFilesVerifiedInGuest: false);

                        // 64-bit MFT in Classes\..., 32-bit MFT in physical Classes\Wow6432Node\... (NEVER Wow6432Node\Classes!).
                        // COM CLSID uses braced {GUID}, whereas MediaFoundation\Transforms and Categories use bare GUIDs without braces!
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\CLSID\{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}\InprocServer32"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"));
                        Assert.IsNull(softRoot.OpenSubKey(@"Classes\MediaFoundation\Transforms\{AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE}"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\CLSID\{12345678-1234-1234-1234-1234567890AB}\InprocServer32"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\MediaFoundation\Transforms\12345678-1234-1234-1234-1234567890ab"));
                        Assert.IsNotNull(softRoot.OpenSubKey(@"Classes\Wow6432Node\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\12345678-1234-1234-1234-1234567890ab"));
                        Assert.IsNull(softRoot.OpenSubKey(@"Wow6432Node\Classes"));

                        // Explicit EnableEncoders=0 preserved on 64-bit, while missing Wow64 EnableEncoders set to 1.
                        using var hw64 = softRoot.OpenSubKey(@"Microsoft\Windows Media Foundation\HardwareMFT")!;
                        Assert.AreEqual(0, hw64.GetValue("EnableEncoders"));
                        using var hw32 = softRoot.OpenSubKey(@"Wow6432Node\Microsoft\Windows Media Foundation\HardwareMFT")!;
                        Assert.AreEqual(1, hw32.GetValue("EnableEncoders"));
                        Assert.IsNull(hw32.GetValue("EnableDecoders"));

                        // Disabled Vulkan ICD DWORD=1 preserved; 32-bit Khronos under Wow6432Node\Khronos.
                        using var vk64 = softRoot.OpenSubKey(@"Khronos\Vulkan\Drivers")!;
                        Assert.AreEqual(1, vk64.GetValue(@"C:\Nvidia\nv-vk64.json"));
                        using var vk32 = softRoot.OpenSubKey(@"Wow6432Node\Khronos\Vulkan\Drivers")!;
                        Assert.AreEqual(0, vk32.GetValue(@"C:\Nvidia\nv-vk32.json"));
                        using var ocl32 = softRoot.OpenSubKey(@"Wow6432Node\Khronos\OpenCL\Vendors")!;
                        Assert.AreEqual(0, ocl32.GetValue(@"C:\Nvidia\nvopencl32.dll"));

                        // NGXCore & DrsPath skipped when guest directory/file gates are false, written when true.
                        using (RegistryKey softGated = scratchRoot.CreateSubKey("MockSoftwareGated", writable: true)!)
                        {
                            string gatedKernel = $"{kernelRoot}\\MockSoftwareGated";
                            GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(
                                softGated,
                                gatedKernel,
                                mergedPlan,
                                ngxFilesVerifiedInGuest: false,
                                drsDirectoryPreparedInGuest: false);
                            Assert.IsNull(softGated.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore"));
                            Assert.IsNull(softGated.OpenSubKey(@"NVIDIA Corporation\Global\DrsPath"));
                        }

                        Assert.IsNull(softRoot.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore"));
                        GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedPlan, ngxFilesVerifiedInGuest: true, drsDirectoryPreparedInGuest: true);
                        using var ngx = softRoot.OpenSubKey(@"NVIDIA Corporation\Global\NGXCore")!;
                        Assert.AreEqual(1, ngx.GetValue("Installed"));

                        // Inject genuine NT registry REG_LINKs (both cross-subtree to an isolated test canary AND intra-hive to another subtree)
                        // and verify SafeOfflineRegistry rejects both without mutating the target!
                        using var outsideCanary = scratchRoot.CreateSubKey("OutsideCanary", writable: true)!;
                        string outsideCanaryKernelPath = $"{kernelRoot}\\OutsideCanary";
                        string intraHiveTargetKernelPath = $"{softKernelRoot}\\Classes";
                        CreateRegistrySymbolicLink(softRoot.Handle, "EvilCrossLink", outsideCanaryKernelPath);
                        CreateRegistrySymbolicLink(softRoot.Handle, "EvilIntraLink", intraHiveTargetKernelPath);
                        try
                        {
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.OpenVerifiedSubKey(softRoot, softKernelRoot, @"EvilCrossLink\Sub", writable: false));
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.CreateVerifiedSubKey(softRoot, softKernelRoot, @"EvilCrossLink\Pwn"));
                            Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                                SafeOfflineRegistry.CreateVerifiedSubKey(softRoot, softKernelRoot, @"EvilIntraLink\Pwn"));
                            Assert.IsNull(outsideCanary.OpenSubKey("Pwn"), "Canary target must never be modified!");
                            Assert.IsNull(softRoot.OpenSubKey(@"Classes\Pwn"), "Intra-hive link target must never be modified!");
                        }
                        finally
                        {
                            DeleteRegistrySymbolicLink(softRoot.Handle, "EvilCrossLink");
                            DeleteRegistrySymbolicLink(softRoot.Handle, "EvilIntraLink");
                        }
                    }
                }

                // When running elevated, also test real RegLoadKeyW / RegUnLoadKeyW offline hive lifecycle:
                // 1) GuestVolumeBoundaryException piercing through GpuRegistryEnhancement.Apply while still unloading cleanly;
                // 2) Stuck subkey handle returning GpuRegistryApplyStatus.HiveStillMounted;
                // 3) Simultaneous GuestVolumeBoundaryException + stuck subkey handle invoking onHiveStillMounted BEFORE unwinding!
                using WindowsIdentity identity = WindowsIdentity.GetCurrent();
                if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))
                {
                    string tempDir = CreateTempDirectory();
                    try
                    {
                        using var canaryKey = scratchRoot.CreateSubKey("ElevatedCanary", writable: true)!;
                        string canaryKernelPath = $"{kernelRoot}\\ElevatedCanary";

                        string hiveFile = Path.Combine(tempDir, "OFFLINE_TEST_HIVE");
                        TemporaryPrivileges.Run(["SeBackupPrivilege"], () =>
                        {
                            int saveErr = RegSaveKeyW(scratchRoot.Handle, hiveFile, 0);
                            Assert.AreEqual(0, saveErr, $"RegSaveKeyW failed: {saveErr}");
                            return 0;
                        });

                        string mountKey1 = "ExHyperVTestHive_" + Guid.NewGuid().ToString("N");
                        Assert.ThrowsExactly<GuestVolumeBoundaryException>(() =>
                            GpuRegistryEnhancement.Apply(
                                hiveFile,
                                mountKey1,
                                mounted =>
                                {
                                    CreateRegistrySymbolicLink(mounted.Handle, "EscapeLink", canaryKernelPath);
                                    SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKey1, @"EscapeLink\Pwn");
                                },
                                _ => { }));
                        Assert.IsNull(canaryKey.OpenSubKey("Pwn"), "Elevated canary must remain untouched.");
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKey1), "Hive must be unloaded even when boundary exception aborts edit.");

                        // Simultaneous boundary exception + leaked subkey handle across TemporaryPrivileges thread + GpuRecoveryJournal LIFO chain:
                        // 1) OfflineRegistryHive MUST be registered in the explicitly captured GpuRecoveryJournal even though TemporaryPrivileges drops AsyncLocal;
                        // 2) RetryAsync() MUST NOT release outer ImageMount / DriveLetter while the hive handle remains open;
                        // 3) Once the leaked handle is closed, RetryAsync() unloads the hive first and then releases DriveLetter -> ImageMount in LIFO order!
                        string mountKeyBoth = "ExHyperVTestBoth_" + Guid.NewGuid().ToString("N");
                        RegistryKey? leakedDuringBoundary = null;
                        bool outerImageReleased = false;
                        bool driveLetterReleased = false;
                        var releaseOrder = new List<string>();
                        var journal = new GpuRecoveryJournal();
                        try
                        {
                            await Assert.ThrowsExactlyAsync<GuestVolumeBoundaryException>(async () =>
                                await journal.RunAsync("TestDualFailure", () =>
                                {
                                    journal.Register(
                                        "ImageMount",
                                        "test.vhdx",
                                        new Dictionary<string, string> { ["ImagePath"] = "test.vhdx" },
                                        () => Task.FromResult(ApiResponse<bool>.Ok(outerImageReleased)),
                                        () => { outerImageReleased = true; releaseOrder.Add("ImageMount"); return Task.FromResult(ApiResponse.Ok()); });
                                    journal.Register(
                                        "DriveLetter",
                                        "part1",
                                        new Dictionary<string, string> { ["AccessPath"] = @"T:\" },
                                        () => Task.FromResult(ApiResponse<bool>.Ok(driveLetterReleased)),
                                        () => { driveLetterReleased = true; releaseOrder.Add("DriveLetter"); return Task.FromResult(ApiResponse.Ok()); });

                                    var capturedJournal = GpuRecoveryJournal.Current;
                                    Assert.IsNotNull(capturedJournal);

                                    GpuRegistryEnhancement.Apply(
                                        hiveFile,
                                        mountKeyBoth,
                                        mounted =>
                                        {
                                            leakedDuringBoundary = SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKeyBoth, "HoldDuringBoundary");
                                            SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKeyBoth, @"EscapeLink\Pwn2");
                                        },
                                        _ => { },
                                        onHiveStillMounted: stuck =>
                                        {
                                            GpuDiskRecovery.OfflineHive(stuck.MountKey, stuck.HivePath, capturedJournal);
                                        });
                                    return Task.FromResult(0);
                                }));

                            Assert.IsNull(canaryKey.OpenSubKey("Pwn2"));
                            var hiveResource = journal.Resources.SingleOrDefault(r => r.Kind == "OfflineRegistryHive");
                            Assert.IsNotNull(hiveResource, "OfflineRegistryHive must be recorded in GpuRecoveryJournal even across TemporaryPrivileges thread!");
                            Assert.AreEqual($"HKLM\\{mountKeyBoth}", hiveResource.OriginalValues["MountKey"]);
                            Assert.AreEqual(hiveFile, hiveResource.OriginalValues["HivePath"]);

                            // First retry while handle is STILL open: must fail on OfflineRegistryHive and MUST NOT touch DriveLetter or ImageMount!
                            var blockedRetry = await journal.RetryAsync();
                            Assert.IsFalse(blockedRetry.Success);
                            Assert.IsFalse(driveLetterReleased, "DriveLetter must NOT be released while OfflineRegistryHive is still mounted!");
                            Assert.IsFalse(outerImageReleased, "VHDX ImageMount must NOT be dismounted while OfflineRegistryHive is still mounted!");

                            // Release leaked handle and retry: OfflineRegistryHive unloads first, then DriveLetter, then ImageMount!
                            leakedDuringBoundary!.Dispose();
                            leakedDuringBoundary = null;
                            var cleanRetry = await journal.RetryAsync();
                            Assert.IsTrue(cleanRetry.Success, $"RetryAsync after releasing handle failed: {cleanRetry.Error}");
                            Assert.IsTrue(driveLetterReleased);
                            Assert.IsTrue(outerImageReleased);
                            CollectionAssert.AreEqual(new[] { "DriveLetter", "ImageMount" }, releaseOrder,
                                "LIFO recovery must release DriveLetter strictly before ImageMount!");
                        }
                        finally
                        {
                            leakedDuringBoundary?.Dispose();
                            TemporaryPrivileges.Run(["SeRestorePrivilege"], () => Win32Api.UnloadHive(mountKeyBoth));
                        }
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKeyBoth));

                        string mountKey2 = "ExHyperVTestStuck_" + Guid.NewGuid().ToString("N");
                        RegistryKey? leakedHandle = null;
                        try
                        {
                            GpuRegistryApplyOutcome stuckOutcome = GpuRegistryEnhancement.Apply(
                                hiveFile,
                                mountKey2,
                                mounted =>
                                {
                                    leakedHandle = SafeOfflineRegistry.CreateVerifiedSubKey(mounted, mountKey2, "HoldOpen");
                                },
                                _ => { });
                            Assert.AreEqual(GpuRegistryApplyStatus.HiveStillMounted, stuckOutcome.Status);
                        }
                        finally
                        {
                            leakedHandle?.Dispose();
                            TemporaryPrivileges.Run(["SeRestorePrivilege"], () => Win32Api.UnloadHive(mountKey2));
                        }
                        Assert.IsNull(Registry.LocalMachine.OpenSubKey(mountKey2), "Stuck test hive must be cleaned up after releasing leaked handle.");
                    }
                    finally
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }
                }
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task CheckScriptFunctions_ExcludeIndirectDisplayAndPreserveDualIdenticalGpus()
    {
        var cursor = new DirectoryInfo(AppContext.BaseDirectory);
        while (cursor != null && !File.Exists(Path.Combine(cursor.FullName, "website", "public", "check.ps1")))
            cursor = cursor.Parent;
        Assert.IsNotNull(cursor, "Unable to locate repository root.");
        string repoRoot = cursor.FullName;

        string checkPs1 = Path.Combine(repoRoot, "website", "public", "check.ps1");
        Assert.IsTrue(File.Exists(checkPs1), $"Missing check.ps1 at {checkPs1}");

        string harnessPath = Path.Combine(Path.GetTempPath(), "ExHyperV-CheckTest-" + Guid.NewGuid().ToString("N") + ".ps1");
        try
        {
            File.WriteAllText(harnessPath, $$"""
            $ErrorActionPreference = 'Stop'
            $raw = Get-Content -LiteralPath '{{checkPs1.Replace("'", "''")}}' -Raw
            # Execute type compilation and pure helper definitions up to live ProbeAdapters invocation
            $cutMarker = '$dxgiAdapters = @(Select-VerifiedGpuAdapters'
            $idx = $raw.IndexOf($cutMarker)
            if ($idx -lt 0) { throw 'Cut marker not found in check.ps1' }
            $prefix = $raw.Substring(0, $idx)
            Invoke-Expression $prefix

            # 1. ParseInstanceIdFromHardwareKey validation
            $parsed = [ExHyperVGpuCheckV2]::ParseInstanceIdFromHardwareKey('\REGISTRY\MACHINE\SYSTEM\ControlSet001\Enum\PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\3&267A616&0&40\Device Parameters')
            if ($parsed -ne 'PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\3&267A616&0&40') { throw "Unexpected parsed ID: $parsed" }
            if ([ExHyperVGpuCheckV2]::ParseInstanceIdFromHardwareKey('\REGISTRY\USER\S-1-5-18\Device Parameters') -ne '') { throw 'Should reject HKU' }

            # 2. Indirect display adapter enumerated BEFORE and AFTER physical GPU
            $idd = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00001001'; KmtQuerySucceeded = $true; RenderSupported = $false;
              PnpInstanceId = 'SWD\RemoteDisplayEnum\RDPIDD_INDIRECTDISPLAY\0'; WddmVersion = '1.3'; DirectMlSupported = $false
            }
            $gpu1 = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002002'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_A'; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }
            $gpu2 = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002003'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_B'; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }

            $resFirst = @(Select-VerifiedGpuAdapters -RawAdapters @($idd, $gpu1))
            if ($resFirst.Count -ne 1 -or $resFirst[0].WddmVersion -ne '3.2' -or (-not $resFirst[0].DirectMlSupported)) {
              throw 'Failed when IDD enumerated first'
            }

            $resLast = @(Select-VerifiedGpuAdapters -RawAdapters @($gpu1, $idd))
            if ($resLast.Count -ne 1 -or $resLast[0].PnpInstanceId -ne 'PCI\VEN_1414&DEV_008E\INST_A') {
              throw 'Failed when IDD enumerated last'
            }

            # 3. Dual identical GPUs must retain BOTH rows and match distinct WMI controllers (including when first GPU lacks PnpInstanceId!)
            $gpuNoPnp = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00002004'; KmtQuerySucceeded = $false; RenderSupported = $true;
              PnpInstanceId = ''; WddmVersion = '3.2'; Dx12Supported = $true; DirectMlSupported = $true
            }
            $resMixed = @(Select-VerifiedGpuAdapters -RawAdapters @($gpuNoPnp, $gpu1))
            if ($resMixed.Count -ne 2) { throw "Expected 2 GPUs in mixed set, got $($resMixed.Count)" }

            $wmiList = @(
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_A'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 0 },
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_B'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 0 }
            )
            $reserved = Build-ReservedExactPnpSet -Adapters $resMixed
            $claimed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $mFirstFuzzy = Resolve-WmiControllerMatch -Adapter $resMixed[0] -Controllers $wmiList -MatchedPnpSet $claimed -ReservedExactPnpSet $reserved
            $mSecondExact = Resolve-WmiControllerMatch -Adapter $resMixed[1] -Controllers $wmiList -MatchedPnpSet $claimed -ReservedExactPnpSet $reserved
            if ($mFirstFuzzy.PNPDeviceID -ne 'PCI\VEN_1414&DEV_008E\INST_B' -or $mSecondExact.PNPDeviceID -ne 'PCI\VEN_1414&DEV_008E\INST_A') {
              throw "Exact reservation failed: fuzzy got $($mFirstFuzzy.PNPDeviceID), exact got $($mSecondExact.PNPDeviceID)"
            }

            # 4. Reverse scenario: adapter WITH explicit PnpInstanceId absent from WMI must NOT claim a sibling Code 43 WMI controller!
            $gpuMissingWmi = New-Object ExHyperVGpuCheckV2+AdapterInfo -Property @{
              Name = 'NVIDIA GeForce RTX 2060'; VendorId = '10DE'; DeviceId = '1F15';
              LuidKey = '00000000:00003001'; KmtQuerySucceeded = $true; RenderSupported = $true;
              PnpInstanceId = 'PCI\VEN_1414&DEV_008E\INST_OK_NO_WMI'; WddmVersion = '3.2'; Dx12Supported = $true
            }
            $wmiCode43Only = @(
              [PSCustomObject]@{ Name = 'NVIDIA GeForce RTX 2060'; PNPDeviceID = 'PCI\VEN_1414&DEV_008E\INST_CODE43'; DriverVersion = '32.0.16.1742'; ConfigManagerErrorCode = 43 }
            )
            $claimedRev = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $revMatch = Resolve-WmiControllerMatch -Adapter $gpuMissingWmi -Controllers $wmiCode43Only -MatchedPnpSet $claimedRev
            if ($null -ne $revMatch -or $claimedRev.Contains('PCI\VEN_1414&DEV_008E\INST_CODE43')) {
              throw 'Adapter with explicit PnpInstanceId stole sibling Code 43 WMI controller!'
            }

            # 5. Healthy DXGI adapter WITHOUT PnpInstanceId paired with a sibling Code 43 WMI controller must NOT claim the Code 43 row!
            $claimedNoPnp = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $noPnpVsCode43 = Resolve-WmiControllerMatch -Adapter $gpuNoPnp -Controllers $wmiCode43Only -MatchedPnpSet $claimedNoPnp
            if ($null -ne $noPnpVsCode43 -or $claimedNoPnp.Contains('PCI\VEN_1414&DEV_008E\INST_CODE43')) {
              throw 'Healthy adapter without PnpInstanceId stole sibling Code 43 WMI controller!'
            }
            Write-Output 'CHECK_PS1_OK'
            """);

            string shellExe = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"))
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe")
                : "pwsh";

            var psi = new ProcessStartInfo(shellExe)
            {
                Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{harnessPath}\"",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using Process proc = Process.Start(psi)!;
            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await proc.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { proc.Kill(entireProcessTree: true); } catch { }
                Assert.Fail("PowerShell check.ps1 test timed out.");
            }
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            Assert.AreEqual(0, proc.ExitCode, $"check.ps1 harness failed (stderr: {stderr}, stdout: {stdout})");
            StringAssert.Contains(stdout, "CHECK_PS1_OK");
        }
        finally
        {
            if (File.Exists(harnessPath))
                File.Delete(harnessPath);
        }
    }

    [TestMethod]
    public void IntelProfileAndDualGpuCoexistence_SuppressLoaderCollisionAndAllowHyperVVideo0000()
    {
        string tempRoot = CreateTempDirectory();
        string scratchSubKey = @"Software\ExHyperV_Tests\IntelGpuPv_" + Guid.NewGuid().ToString("N");
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string intelPkgName = "iigd_dch.inf_amd64_5c4e38fb27d0b8b3";
            string nvPkgName = "nvinsi.inf_amd64_bdbfdf54ab096b2b";
            string intelPkg = Path.Combine(repo, intelPkgName);
            string nvPkg = Path.Combine(repo, nvPkgName);
            Directory.CreateDirectory(intelPkg);
            Directory.CreateDirectory(nvPkg);

            // Populate Intel package with both mfx_loader_dll_hw* shims and monolithic libmfxhw* + OneVPL gen runtimes + CM MDF + VC++ redist + Khronos ICDs + HKR MFT DLLs.
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_loader_dll_hw64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfxhw64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfx64-gen.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_loader_dll_hw32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfxhw32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "libmfx32-gen.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "igfxcmrt64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igfxcmrt32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "msvcp140.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "vcruntime140.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "vcruntime140_1.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igvk64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igvk32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "igdrcl64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "igdrcl32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_mft_h264ve_64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "mfx_mft_h264ve_32.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(Path.Combine(intelPkg, "vulkan-1-64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(intelPkg, "Intel_OpenCL_ICD64.dll"), MakePeBinary(0x8664));
            File.WriteAllText(Path.Combine(intelPkg, "igvk64.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\igvk64.dll","api_version":"1.4.312"}}""");
            File.WriteAllText(Path.Combine(intelPkg, "igvk32.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\igvk32.dll","api_version":"1.4.312"}}""");

            File.WriteAllBytes(Path.Combine(nvPkg, "nvoglv64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "nvopencl64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "vulkan-1-x64.dll"), MakePeBinary(0x8664));
            File.WriteAllBytes(Path.Combine(nvPkg, "OpenCL64.dll"), MakePeBinary(0x8664));
            File.SetLastWriteTimeUtc(Path.Combine(intelPkg, "vulkan-1-64.dll"), new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(nvPkg, "vulkan-1-x64.dll"), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(intelPkg, "Intel_OpenCL_ICD64.dll"), new DateTime(2025, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            File.SetLastWriteTimeUtc(Path.Combine(nvPkg, "OpenCL64.dll"), new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc));
            File.WriteAllText(Path.Combine(nvPkg, "nv-vk64.json"), """{"file_format_version":"1.0.0","ICD":{"library_path":".\\nvoglv64.dll","api_version":"1.4.351"}}""");

            var intelPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Intel,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = intelPkgName,
                PackageNames = new[] { intelPkgName }
            };
            var nvPkgPlan = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0001",
                HostFileRepository = repo,
                PrimaryPackageName = nvPkgName,
                PackageNames = new[] { nvPkgName }
            };

            // 1. Verify ProgramData\Intel\GCC & GFXInstaller exclusion while preserving AGS.
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\Intel", "GCC"));
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\Intel", @"GCC\logs"));
            Assert.IsTrue(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\Intel", "GFXInstaller"));
            Assert.IsFalse(VmGpuService.ShouldSkipHostVendorProgramSubtree(@"ProgramData\Intel", "AGS"));

            // 2. Verify DisplayClass HKR MFT collection (64-bit & 32-bit WOW6432Node).
            using RegistryKey scratchRoot = Registry.CurrentUser.CreateSubKey(scratchSubKey, writable: true)!;
            using (var mockAdapterKey = scratchRoot.CreateSubKey("MockIntelClass0000", writable: true)!)
            {
                const string h264Clsid = "{4BE8D3C0-0515-4A37-AD55-E4BAE19AF471}";
                const string h264Bare = "4be8d3c0-0515-4a37-ad55-e4bae19af471";
                using (var c64 = mockAdapterKey.CreateSubKey($@"Classes\CLSID\{h264Clsid}\InprocServer32", writable: true)!)
                    c64.SetValue(string.Empty, $@"%SystemRoot%\System32\DriverStore\FileRepository\{intelPkgName}\mfx_mft_h264ve_64.dll", RegistryValueKind.ExpandString);
                using (var t64 = mockAdapterKey.CreateSubKey($@"MediaFoundation\Transforms\{h264Bare}", writable: true)!)
                    t64.SetValue(string.Empty, "Intel Quick Sync Video H.264 Encoder MFT");
                using (mockAdapterKey.CreateSubKey($@"MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\{h264Bare}", writable: true)) { }

                using (var c32 = mockAdapterKey.CreateSubKey($@"Classes\WOW6432Node\CLSID\{h264Clsid}\InprocServer32", writable: true)!)
                    c32.SetValue(string.Empty, $@"%SystemRoot%\System32\DriverStore\FileRepository\{intelPkgName}\mfx_mft_h264ve_32.dll", RegistryValueKind.ExpandString);
                using (var t32 = mockAdapterKey.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\{h264Bare}", writable: true)!)
                    t32.SetValue(string.Empty, "Intel Quick Sync Video H.264 Encoder MFT");
                using (mockAdapterKey.CreateSubKey($@"WOW6432Node\MediaFoundation\Transforms\Categories\f79eac7d-e545-4387-bdee-d647d7bde42a\{h264Bare}", writable: true)) { }

                var collectedHkrMfts = new List<GpuMftRegistrationSpec>();
                GpuWindowsHostCollector.CollectMftsFromAdapterClassKey(
                    mockAdapterKey, @"Classes\CLSID", @"MediaFoundation\Transforms", GpuRegistryView.Native64, intelPkgPlan, collectedHkrMfts);
                GpuWindowsHostCollector.CollectMftsFromAdapterClassKey(
                    mockAdapterKey, @"Classes\WOW6432Node\CLSID", @"WOW6432Node\MediaFoundation\Transforms", GpuRegistryView.Wow64X86, intelPkgPlan, collectedHkrMfts);

                Assert.AreEqual(2, collectedHkrMfts.Count);
                Assert.IsTrue(collectedHkrMfts.All(m => m.IsEncoder && m.GuestDllPath.StartsWith(@"C:\Windows\System32\HostDriverStore\FileRepository\", StringComparison.Ordinal)));

                // 3. Build Intel & NVIDIA plans, verifying CopyToVmOverwrite libmfxhw64/32 collision is suppressed in favor of mfx_loader_dll_hw64/32.
                var intelSnapshot = new GpuWindowsHostSnapshot(
                    new[]
                    {
                        new GpuFilePromotionRule("libmfxhw64.dll", "libmfxhw64.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }),
                        new GpuFilePromotionRule("libmfxhw32.dll", "libmfxhw32.dll", "SysWOW64", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }),
                        new GpuFilePromotionRule("vcruntime140.dll", "vcruntime140.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { intelPkgName }),
                        new GpuFilePromotionRule("vulkan-1-64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkgName }),
                        new GpuFilePromotionRule("Intel_OpenCL_ICD64.dll", "OpenCL.dll", "System32", GpuFilePromotionMode.WhenNewer, new[] { intelPkgName })
                    },
                    NvidiaServiceSpec: null,
                    new GpuIntelRuntimeSpec(
                        "0000",
                        new[]
                        {
                            new GpuRegistryValueSpec("LevelZeroDriverPath", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}\ze_intel_gpu64.dll"),
                            new GpuRegistryValueSpec("IntelGfxDrvInstallPath", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}"),
                            new GpuRegistryValueSpec("DriverStorePathForMediaSDK", nameof(RegistryValueKind.String), StringValue: $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}")
                        },
                        $@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}\ze_intel_gpu64.dll"),
                    collectedHkrMfts,
                    Array.Empty<GpuVulkanManifestSpec>(), // Empty host Khronos -> verifies package fallback populates igvk64/32.json & igdrcl64/32.dll!
                    Array.Empty<GpuOpenClIcdSpec>());

                var intelProfile = new IntelWindowsGpuProfile();
                var nvProfile = new NvidiaWindowsGpuProfile();
                Assert.AreEqual(GpuVendorVerificationTier.SiliconVerified, intelProfile.VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.SiliconVerified, nvProfile.VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.LegacyBaselinePendingSiliconAudit, new AmdWindowsGpuProfile().VerificationTier);
                Assert.AreEqual(GpuVendorVerificationTier.SiliconAuditedPendingOfflineDeployment, new QualcommWindowsGpuProfile().VerificationTier);

                GpuWindowsVendorPlan intelPlan = intelProfile.BuildVendorPlan(intelPkgPlan, intelSnapshot);
                Assert.IsFalse(intelPlan.RegistryFileRules.Any(r => r.SourceName.Equals("libmfxhw64.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.IsFalse(intelPlan.RegistryFileRules.Any(r => r.SourceName.Equals("libmfxhw32.dll", StringComparison.OrdinalIgnoreCase)));
                Assert.AreEqual(2, intelPlan.VulkanSpecs.Count, "Package fallback must discover both igvk64.json and igvk32.json.");
                Assert.AreEqual(2, intelPlan.OpenClSpecs.Count, "Package fallback must discover both igdrcl64.dll and igdrcl32.dll.");

                var nvSnapshot = new GpuWindowsHostSnapshot(
                    Array.Empty<GpuFilePromotionRule>(),
                    new GpuNvidiaServiceSpec(new[]
                    {
                        new GpuRegistryValueSpec("Start", nameof(RegistryValueKind.DWord), DwordValue: 3),
                        new GpuRegistryValueSpec("ImagePath", nameof(RegistryValueKind.ExpandString), StringValue: $@"\SystemRoot\System32\HostDriverStore\FileRepository\{nvPkgName}\nvlddmkm.sys")
                    }),
                    IntelRuntimeSpec: null,
                    Array.Empty<GpuMftRegistrationSpec>(),
                    Array.Empty<GpuVulkanManifestSpec>(),
                    Array.Empty<GpuOpenClIcdSpec>());
                GpuWindowsVendorPlan nvPlan = nvProfile.BuildVendorPlan(nvPkgPlan, nvSnapshot);

                var guestCaps = new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, HasSysWow64: true, HasSyChpe32: false, HasProgramData: true);
                GpuWindowsMergedPlan mergedIN = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { intelPlan, nvPlan });
                GpuWindowsMergedPlan mergedNI = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { nvPlan, intelPlan });

                var mfxRule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "libmfxhw64.dll");
                Assert.AreEqual("mfx_loader_dll_hw64.dll", mfxRule.Rule.SourceName);
                var vplGen64Rule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "libmfx64-gen.dll");
                Assert.AreEqual(GpuFilePromotionMode.WhenNewer, vplGen64Rule.Rule.Mode);
                var vplGen32Rule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "SysWOW64" && p.Rule.TargetName == "libmfx32-gen.dll");
                Assert.AreEqual(GpuFilePromotionMode.WhenNewer, vplGen32Rule.Rule.Mode);
                var vcRule = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "msvcp140.dll");
                Assert.AreEqual(GpuFilePromotionMode.PreserveExisting, vcRule.Rule.Mode, "Bundled VC++ runtime must use PreserveExisting so guest redistributables are never overwritten.");
                var vcRuntimeRules = mergedIN.FilePromotions.Where(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vcruntime140.dll").ToArray();
                Assert.IsTrue(vcRuntimeRules.All(r => r.Rule.Mode == GpuFilePromotionMode.PreserveExisting), "CopyToVmOverwrite on vcruntime140.dll must be clamped to PreserveExisting.");
                Assert.IsNotNull(mergedIN.IntelMdfSpecs);
                Assert.AreEqual(2, mergedIN.IntelMdfSpecs.Count);

                // Verify ARM64-only CM runtime is excluded on x64 guest, and distinct Intel packages in Native64 vs Wow64X86 coexist cleanly.
                string armIntelName = "iigd_arm64.inf_arm64_7777777777777777";
                string armIntelDir = Path.Combine(repo, armIntelName);
                Directory.CreateDirectory(armIntelDir);
                File.WriteAllBytes(Path.Combine(armIntelDir, "igfxcmrt64.dll"), MakePeBinary(0xAA64));
                var armIntelPkgPlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel,
                    DisplayClassSubKeyName = "0002",
                    HostFileRepository = repo,
                    PrimaryPackageName = armIntelName,
                    PackageNames = new[] { armIntelName }
                };
                GpuWindowsVendorPlan armIntelPlan = intelProfile.BuildVendorPlan(armIntelPkgPlan, GpuWindowsHostSnapshot.Empty);
                GpuWindowsMergedPlan armOnX64 = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { armIntelPlan });
                Assert.AreEqual(0, armOnX64.IntelMdfSpecs?.Count ?? 0, "ARM64-only CM runtime must not write MDF registration on an x64 guest.");
                var vkWinner1 = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll");
                var vkWinner2 = mergedNI.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll");
                Assert.AreEqual("vulkan-1-x64.dll", vkWinner1.Rule.SourceName);
                Assert.AreEqual("vulkan-1-x64.dll", vkWinner2.Rule.SourceName);
                var oclWinner = mergedIN.FilePromotions.Single(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "OpenCL.dll");
                Assert.AreEqual("OpenCL64.dll", oclWinner.Rule.SourceName);

                // Verify ApplySoftwareHivePlan writes Intel MDF DriverStorePath under both Classes\CLSID and Classes\Wow6432Node\CLSID.
                string currentUserSidForSoft = WindowsIdentity.GetCurrent().User!.Value;
                string softKernelRoot = $@"\REGISTRY\USER\{currentUserSidForSoft}\{scratchSubKey}\MockGuestSoftware";
                using (var softRoot = scratchRoot.CreateSubKey("MockGuestSoftware", writable: true)!)
                {
                    GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(softRoot, softKernelRoot, mergedIN, ngxFilesVerifiedInGuest: false);
                    using var mdf64 = softRoot.OpenSubKey(@"Classes\CLSID\{EB3C4B33-C93C-4A5C-91DE-43FDB945FF80}\MDF")!;
                    using var mdf32 = softRoot.OpenSubKey(@"Classes\Wow6432Node\CLSID\{EB3C4B33-C93C-4A5C-91DE-43FDB945FF80}\MDF")!;
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", mdf64.GetValue("DriverStorePath"));
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", mdf32.GetValue("DriverStorePath"));
                }

                // 4. Verify ApplySystemHivePlan succeeds when Intel DisplayClassSubKeyName == "0000" and guest 0000 is Microsoft Hyper-V Video!
                string currentUserSid = WindowsIdentity.GetCurrent().User!.Value;
                string kernelRoot = $@"\REGISTRY\USER\{currentUserSid}\{scratchSubKey}\MockGuestSystem";
                using (var sysRoot = scratchRoot.CreateSubKey("MockGuestSystem", writable: true)!)
                {
                    using (var sel = sysRoot.CreateSubKey("Select", writable: true)!)
                    {
                        sel.SetValue("Current", 1, RegistryValueKind.DWord);
                        sel.SetValue("Default", 1, RegistryValueKind.DWord);
                    }
                    using (var hv0000 = sysRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        hv0000.SetValue("DriverDesc", "Microsoft Hyper-V Video", RegistryValueKind.String);
                        hv0000.SetValue("ProviderName", "Microsoft", RegistryValueKind.String);
                        hv0000.SetValue("InfPath", "wvmbusvideo.inf", RegistryValueKind.String);
                    }

                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sysRoot, kernelRoot, mergedIN);

                    using var verify0000 = sysRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}", verify0000.GetValue("IntelGfxDrvInstallPath"));
                    Assert.AreEqual($@"C:\Windows\System32\HostDriverStore\FileRepository\{intelPkgName}\ze_intel_gpu64.dll", verify0000.GetValue("LevelZeroDriverPath"));
                    using var verifyNv = sysRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm")!;
                    Assert.AreEqual(3, verifyNv.GetValue("Start"));
                }

                // 5. Verify Intel conflict in CurrentControlSet or LastKnownGood NEVER blocks NVIDIA nvlddmkm when onWarning is provided.
                string conflictKernelRoot = $@"\REGISTRY\USER\{currentUserSid}\{scratchSubKey}\MockGuestConflict";
                using (var conflictRoot = scratchRoot.CreateSubKey("MockGuestConflict", writable: true)!)
                {
                    using (var sel = conflictRoot.CreateSubKey("Select", writable: true)!)
                    {
                        sel.SetValue("Current", 1, RegistryValueKind.DWord);
                        sel.SetValue("Default", 1, RegistryValueKind.DWord);
                        sel.SetValue("LastKnownGood", 2, RegistryValueKind.DWord);
                    }
                    using (var foreign0000 = conflictRoot.CreateSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000", writable: true)!)
                    {
                        foreign0000.SetValue("DriverDesc", "AMD Radeon RX 7900 (Intel Board)", RegistryValueKind.String);
                        foreign0000.SetValue("MatchingDeviceId", @"PCI\VEN_1002&DEV_744C", RegistryValueKind.String);
                    }

                    var warnings = new List<string>();
                    using var foreignBackup = conflictRoot.CreateSubKey($@"ControlSet002\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000");
                    foreignBackup.SetValue("MatchingDeviceId", @"Root\VEN_10DE&DEV_2684");
                    foreignBackup.SetValue("InfPath", "vrd.inf");
                    GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(conflictRoot, conflictKernelRoot, mergedIN, warnings.Add);

                    Assert.AreEqual(2, warnings.Count, string.Join(Environment.NewLine, warnings));
                    Assert.IsNull(foreignBackup.GetValue("IntelGfxDrvInstallPath"));
                    Assert.IsNull(foreignBackup.GetValue("LevelZeroDriverPath"));
                    using var verifyNvSurvives = conflictRoot.OpenSubKey(@"ControlSet001\Services\nvlddmkm");
                    Assert.IsNotNull(verifyNvSurvives, "NVIDIA nvlddmkm bootstrap MUST still be applied even if Intel slot conflicts!");
                    Assert.AreEqual(3, verifyNvSurvives.GetValue("Start"));
                    using var checkForeign = conflictRoot.OpenSubKey($@"ControlSet001\Control\Class\{GpuDriverPromotionBuilder.DisplayClassGuid}\0000")!;
                    Assert.IsNull(checkForeign.GetValue("IntelGfxDrvInstallPath"), "Foreign VEN_1002 slot must never be overwritten!");
                }

                // 6. Verify shimless legacy Intel package keeps CopyToVmOverwrite libmfxhw64.dll and schedules ZERO mfx_loader_dll_hw64.dll rule;
                //    verify DisabledKhronosKeys blocks package fallback from re-enabling a host-disabled ICD;
                //    and verify shared target with zero eligible host candidates is omitted.
                string legacyIntelName = "iigd_legacy.inf_amd64_9999999999999999";
                string legacyIntelDir = Path.Combine(repo, legacyIntelName);
                Directory.CreateDirectory(legacyIntelDir);
                File.WriteAllBytes(Path.Combine(legacyIntelDir, "libmfxhw64.dll"), MakePeBinary(0x8664));
                File.WriteAllBytes(Path.Combine(legacyIntelDir, "igdrcl64.dll"), MakePeBinary(0x8664));
                var legacyPkgPlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel,
                    DisplayClassSubKeyName = "0000",
                    HostFileRepository = repo,
                    PrimaryPackageName = legacyIntelName,
                    PackageNames = new[] { legacyIntelName }
                };
                string disabledOclKey = $@"Native64|C:\Windows\System32\HostDriverStore\FileRepository\{legacyIntelName}\igdrcl64.dll";
                var legacySnapshot = new GpuWindowsHostSnapshot(
                    new[] { new GpuFilePromotionRule("libmfxhw64.dll", "libmfxhw64.dll", "System32", GpuFilePromotionMode.Overwrite, new[] { legacyIntelName }) },
                    NvidiaServiceSpec: null,
                    IntelRuntimeSpec: null,
                    Array.Empty<GpuMftRegistrationSpec>(),
                    Array.Empty<GpuVulkanManifestSpec>(),
                    Array.Empty<GpuOpenClIcdSpec>(),
                    new HashSet<string>(new[] { disabledOclKey }, StringComparer.OrdinalIgnoreCase));

                GpuWindowsVendorPlan legacyPlan = intelProfile.BuildVendorPlan(legacyPkgPlan, legacySnapshot);
                Assert.IsTrue(legacyPlan.RegistryFileRules.Any(r => r.SourceName == "libmfxhw64.dll"));
                Assert.IsFalse(legacyPlan.VendorFileRules.Any(r => r.TargetName == "libmfxhw64.dll"));
                Assert.AreEqual(0, legacyPlan.OpenClSpecs.Count, "Host-disabled OpenCL ICD must not be re-enabled by package fallback!");

                // Zero eligible host candidates on shared target (missing vulkan-1-64.dll in legacyIntelDir vs broken x86 in System32 on another pkg):
                string emptyNvName = "nv_empty.inf_amd64_8888888888888888";
                Directory.CreateDirectory(Path.Combine(repo, emptyNvName));
                var emptyNvPlan = new GpuWindowsVendorPlan(
                    new GpuDriverPackagePlan
                    {
                        Vendor = GpuDriverVendor.Nvidia,
                        DisplayClassSubKeyName = "0001",
                        HostFileRepository = repo,
                        PrimaryPackageName = emptyNvName,
                        PackageNames = new[] { emptyNvName }
                    },
                    Array.Empty<GpuFilePromotionRule>(),
                    new[] { new GpuFilePromotionRule("vulkan-1-x64.dll", "vulkan-1.dll", "System32", GpuFilePromotionMode.WhenNewer) },
                    null, null, Array.Empty<GpuMftRegistrationSpec>(), Array.Empty<GpuVulkanManifestSpec>(), Array.Empty<GpuOpenClIcdSpec>(), null, null);
                GpuWindowsMergedPlan mergedMissingShared = GpuWindowsPlanMergerAndExecutor.MergePlans(guestCaps, new[] { legacyPlan, emptyNvPlan });
                Assert.IsFalse(mergedMissingShared.FilePromotions.Any(p => p.Rule.TargetSubDir == "System32" && p.Rule.TargetName == "vulkan-1.dll"),
                    "Shared destination with zero eligible host files must be omitted!");
            }
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratchSubKey, throwOnMissingSubKey: false);
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private const string AdrenoPackage = "qcdx8380.inf_arm64_be52f1b0c83c4f02";
    private const string AdrenoDevice = @"ACPI\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088";

    private static GpuDriverPackagePlan AdrenoPlan(string repo, string package = AdrenoPackage) => new()
    {
        Vendor = GpuDriverVendor.Qualcomm,
        DisplayClassSubKeyName = "0000",
        HostFileRepository = repo,
        PrimaryPackageName = package,
        PackageNames = [package]
    };

    [TestMethod]
    public void QualcommPromotions_MatchInfDestinationsAndArm64GuestDirectories()
    {
        string root = CreateTempDirectory();
        try
        {
            string windows = Path.Combine(root, "Windows");
            string system32 = Directory.CreateDirectory(Path.Combine(windows, "System32")).FullName;
            File.WriteAllBytes(Path.Combine(system32, "kernel32.dll"), MakePeBinary(0xAA64));
            var vendor = new QualcommWindowsGpuProfile().BuildVendorPlan(AdrenoPlan(root), GpuWindowsHostSnapshot.Empty);
            using var volume = new GuestVolumeFiles(root);
            var nativeOnly = GuestWindowsCapabilities.Inspect(volume);
            Assert.AreEqual(GuestWindowsArchitecture.Arm64, nativeOnly.NativeArchitecture);
            var native = GpuWindowsPlanMergerAndExecutor.MergePlans(nativeOnly, [vendor]);
            Assert.AreEqual(8, native.FilePromotions.Count);

            Directory.CreateDirectory(Path.Combine(windows, "SysWOW64"));
            Directory.CreateDirectory(Path.Combine(windows, "SyChpe32"));
            var caps = GuestWindowsCapabilities.Inspect(volume);
            Assert.IsTrue(caps.HasSysWow64 && caps.HasSyChpe32);
            var merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, [vendor, vendor]);
            var actual = merged.FilePromotions.ToDictionary(p => Path.Combine(p.Rule.TargetSubDir, p.Rule.TargetName), p => p.Rule);
            var expected = new (string Dir, string Source, string Target)[]
            {
                ("System32", "qchdcpumd8380.dll", "qchdcpumd8380.dll"),
                ("System32", "qcdxkmsuc8380.mbn", "qcdxkmsuc8380.mbn"),
                ("System32", "qcdxkmsucpurwa.mbn", "qcdxkmsucpurwa.mbn"),
                ("System32", "OpenCL.dll", "OpenCL.dll"),
                ("System32", "vulkan-1.dll", "vulkan-1.dll"),
                ("System32", "vulkan-1.dll", "vulkan-1-999-0-0-0.dll"),
                ("System32", "vulkaninfo.exe", "vulkaninfo.exe"),
                ("System32", "vulkaninfo.exe", "vulkaninfo-1-999-0-0-0.exe"),
                ("SysWOW64", "qcdx11x86um.dll", "qcdx11x86um.dll"),
                ("SysWOW64", "qcdxdmlx86.dll", "qcdxdmlx86.dll"),
                ("SysWOW64", "qcdx12x86um.dll", "qcdx12x86um.dll"),
                ("SysWOW64", "qcgpux86compilercore.DLL", "qcgpux86compilercore.DLL"),
                ("SysWOW64", "qcvidencx86um.DLL", "qcvidencum.DLL"),
                ("SysWOW64", "qcdxsdx86.dll", "qcdxsdx86.dll"),
                ("SysWOW64", "qcegpx86.dll", "qcegpx86.dll"),
                ("SyChpe32", "qcdx11chpeum.dll", "qcdx11x86um.dll"),
                ("SyChpe32", "qcdxdmlchpe.dll", "qcdxdmlx86.dll"),
                ("SyChpe32", "qcdx12chpeum.dll", "qcdx12x86um.dll"),
                ("SyChpe32", "qcgpuchpecompilercore.dll", "qcgpux86compilercore.DLL"),
                ("SyChpe32", "qcdxsdchpe.dll", "qcdxsdx86.dll"),
                ("SyChpe32", "qcegpchpe.dll", "qcegpx86.dll")
            };
            Assert.AreEqual(expected.Length, actual.Count);
            foreach (var (dir, source, target) in expected)
            {
                var rule = actual[Path.Combine(dir, target)];
                Assert.AreEqual(source, rule.SourceName);
                Assert.AreEqual(source.StartsWith("qc", StringComparison.Ordinal)
                    ? GpuFilePromotionMode.Overwrite : GpuFilePromotionMode.WhenNewer, rule.Mode);
                Assert.AreEqual(AdrenoPackage, rule.PreferredPackageNames!.Single());
                Assert.IsTrue(rule.RequirePreferredPackage && rule.AllowAbsentInPackage);
            }

            string hybrid = Path.Combine(system32, "qcdx11arm64xum.dll");
            string chpe = Path.Combine(windows, "SyChpe32", "qcdx11x86um.dll");
            File.WriteAllBytes(hybrid, MakePeBinary(0xAA64));
            File.WriteAllBytes(chpe, MakePeBinary(0x014C));
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("System32", hybrid));
            Assert.IsTrue(caps.MatchesTargetSubDirBinaryArchitecture("SyChpe32", chpe));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("SysWOW64", hybrid));
            Assert.IsFalse(caps.MatchesTargetSubDirBinaryArchitecture("System32", chpe));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [TestMethod]
    public void QualcommProfile_FiltersAuditedEncodersAndPreservesBothGuestHives()
    {
        var package = AdrenoPlan(Path.GetTempPath());
        var profile = new QualcommWindowsGpuProfile();
        var mfts = new List<GpuMftRegistrationSpec>();
        foreach (var (codec, clsid) in new[]
        {
            ("h264", "{7790EE16-08E3-426D-AADA-F96774308EA1}"),
            ("hevc", "{5AAFFE75-4EA4-424C-89E3-4A1E3F9A570D}"),
            ("AV1", "{0705AB91-0EC9-4D51-90E2-00C3360F41C4}")
        })
        {
            foreach (var view in new[] { GpuRegistryView.Native64, GpuRegistryView.Wow64X86 })
            {
                bool native = view == GpuRegistryView.Native64;
                string dll = $"qcvidenc{(native ? "arm64x" : "x86")}mft{codec}8380.DLL";
                mfts.Add(new(view, clsid, codec, AdrenoPackage, dll, $@"C:\Windows\System32\HostDriverStore\FileRepository\{AdrenoPackage}\{dll}",
                    native ? PeBinaryArchitecture.Arm64 : PeBinaryArchitecture.X86, "Both", 4, [1], [2], [3],
                    [GpuWindowsHostCollector.VideoEncoderCategoryGuid], true, false));
            }
        }
        var snapshot = GpuWindowsHostSnapshot.Empty with { MftSpecs = mfts };
        var limited = profile.BuildVendorPlan(package, snapshot);
        Assert.AreEqual(0, limited.MftSpecs.Count);
        // A newer 8380 package (different hash/version, no version hardcoding) still filters audited 8380 encoders.
        const string updated8380 = "qcdx8380.inf_arm64_abcdef0123456789";
        GpuMftRegistrationSpec EncoderFor(string pkg, string dll) => new(GpuRegistryView.Native64, mfts[0].Clsid, "Encoder",
            pkg, dll, $@"C:\Windows\System32\HostDriverStore\FileRepository\{pkg}\{dll}",
            PeBinaryArchitecture.Arm64, "Both", 4, null, null, null,
            [GpuWindowsHostCollector.VideoEncoderCategoryGuid], true, false);
        var updated8380Encoder = EncoderFor(updated8380, @"Codec\QcVidEncArm64xMftH2648380.DLL");
        var other8380Encoder = EncoderFor(updated8380, "otherencoder.dll");
        var updated8380Plan = profile.BuildVendorPlan(AdrenoPlan(package.HostFileRepository, updated8380),
            snapshot with { MftSpecs = [updated8380Encoder, other8380Encoder, mfts[0]] });
        CollectionAssert.AreEquivalent(new[] { other8380Encoder, mfts[0] }, updated8380Plan.MftSpecs.ToArray());

        // An unaudited future SoC package (purwa) is NOT preemptively suppressed.
        const string unauditedPurwa = "qcdxpurwa.inf_arm64_1234567812345678";
        var purwaEncoder = EncoderFor(unauditedPurwa, @"Codec\QcVidEncArm64xMftH264Purwa.DLL");
        var otherPurwaEncoder = EncoderFor(unauditedPurwa, "otherencoder.dll");
        var updatedPlan = profile.BuildVendorPlan(AdrenoPlan(package.HostFileRepository, unauditedPurwa),
            snapshot with { MftSpecs = [purwaEncoder, otherPurwaEncoder, mfts[0]] });
        CollectionAssert.AreEquivalent(new[] { purwaEncoder, otherPurwaEncoder, mfts[0] }, updatedPlan.MftSpecs.ToArray());
        Assert.IsTrue(updatedPlan.VendorFileRules.All(rule => rule.PreferredPackageNames!.Single() == unauditedPurwa));
        var decoder = new GpuMftRegistrationSpec(GpuRegistryView.Native64, "{23A4DB05-3465-4340-894B-58D98EF3D995}",
            "Decoder", AdrenoPackage, "other.dll", @"C:\driver\other.dll", PeBinaryArchitecture.Arm64, "Both", 4,
            null, null, null, [GpuWindowsHostCollector.VideoDecoderCategoryGuid], false, true);
        Assert.AreSame(decoder, profile.BuildVendorPlan(package, snapshot with { MftSpecs = [.. mfts, decoder] }).MftSpecs.Single());

        var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.Arm64, true, true, true);
        var otherPackage = new GpuDriverPackagePlan
        {
            Vendor = GpuDriverVendor.Intel, DisplayClassSubKeyName = "0002", HostFileRepository = package.HostFileRepository,
            PrimaryPackageName = "other", PackageNames = ["other"]
        };
        var otherDecoder = new GpuMftRegistrationSpec(GpuRegistryView.Native64, decoder.Clsid, "Second adapter", "other",
            "decode.dll", @"C:\driver\decode.dll", PeBinaryArchitecture.Arm64, "Both", 4, null, null, null,
            [GpuWindowsHostCollector.VideoDecoderCategoryGuid], false, true);
        var other = limited with { PackagePlan = otherPackage, VendorFileRules = [], MftSpecs = [otherDecoder] };
        var scratch = $@"Software\ExHyperV-Qualcomm-{Guid.NewGuid():N}";
        string kernel = $@"\REGISTRY\USER\{WindowsIdentity.GetCurrent().User!.Value}\{scratch}";
        try
        {
            using var sys = Registry.CurrentUser.CreateSubKey(scratch + @"\SYSTEM");
            using var soft = Registry.CurrentUser.CreateSubKey(scratch + @"\SOFTWARE");
            using var select = sys.CreateSubKey("Select");
            select.SetValue("Current", 1);
            foreach (string prefix in new[] { "", @"Wow6432Node\" })
            {
                using var store = soft.CreateSubKey(prefix + @"Khronos\Vulkan\Drivers");
                store.SetValue("existing.json", 1);
                using var existing = soft.CreateSubKey(@"Classes\" + prefix + @"CLSID\" + mfts[2].Clsid);
                existing.SetValue("", "Guest registration");
            }
            foreach (var ordered in new[] { new[] { limited, other }, new[] { other, limited } })
            {
                var merged = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, ordered);
                Assert.AreSame(otherDecoder, merged.MftSpecs.Single());
                Assert.IsFalse(GpuWindowsPlanMergerAndExecutor.HasSystemCustomizations(merged));
                GpuWindowsPlanMergerAndExecutor.ApplySystemHivePlan(sys, kernel + @"\SYSTEM", merged);
                GpuWindowsPlanMergerAndExecutor.ApplySoftwareHivePlan(soft, kernel + @"\SOFTWARE", merged, false);
            }
            Assert.IsNull(sys.OpenSubKey(@"ControlSet001\Services\QCDX"));
            foreach (string prefix in new[] { "", @"Wow6432Node\" })
            {
                using var store = soft.OpenSubKey(prefix + @"Khronos\Vulkan\Drivers")!;
                Assert.AreEqual(1, store.GetValue("existing.json"));
                Assert.AreEqual(1, store.ValueCount);
                Assert.IsNull(soft.OpenSubKey(@"Classes\" + prefix + @"CLSID\" + mfts[0].Clsid));
                using var existing = soft.OpenSubKey(@"Classes\" + prefix + @"CLSID\" + mfts[2].Clsid)!;
                Assert.AreEqual("Guest registration", existing.GetValue(""));
                using var hardware = soft.OpenSubKey(prefix + @"Microsoft\Windows Media Foundation\HardwareMFT");
                Assert.IsNull(hardware?.GetValue("EnableEncoders"));
            }
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(scratch, false); }
    }

    [TestMethod]
    public void QualcommKhronos_LeavesPerAdapterDiscoveryToWddmAndHonorsExplicitSoftwareEntries()
    {
        string repo = CreateTempDirectory();
        var scratch = $@"Software\ExHyperV-Qualcomm-{Guid.NewGuid():N}";
        try
        {
            var package = AdrenoPlan(repo);
            string dir = Directory.CreateDirectory(Path.Combine(repo, AdrenoPackage)).FullName;
            string json = Path.Combine(dir, "qcvk_icd_next.json");
            string cl = Path.Combine(dir, "OpenCL_adreno.dll");
            File.WriteAllText(json, """{"ICD":{"library_path":".\\qcvkarm64xum.dll","api_version":"1.3.260"}}""");
            File.WriteAllBytes(Path.Combine(dir, "qcvkarm64xum.dll"), MakePeBinary(0xAA64));
            File.WriteAllBytes(cl, MakePeBinary(0xAA64));
            string wowJson = Path.Combine(dir, "qcvk_icd_next32.json");
            string wowCl = Path.Combine(dir, "OpenCL_next32.dll");
            File.WriteAllText(wowJson, """{"ICD":{"library_path":".\\qcvk32um.dll","api_version":"1.3.260"}}""");
            File.WriteAllBytes(Path.Combine(dir, "qcvk32um.dll"), MakePeBinary(0x014C));
            File.WriteAllBytes(wowCl, MakePeBinary(0x014C));
            var vk = new Dictionary<string, GpuVulkanManifestSpec>();
            var ocl = new Dictionary<string, GpuOpenClIcdSpec>();
            using var root = Registry.CurrentUser.CreateSubKey(scratch);
            using var adapter = root.CreateSubKey("Adapter");
            adapter.SetValue("VulkanDriverName", json);
            adapter.SetValue("OpenCLDriverName", cl);
            adapter.SetValue("VulkanDriverNameWow", wowJson);
            adapter.SetValue("OpenCLDriverNameWow", wowCl);
            GpuWindowsHostCollector.CollectKhronosFromDisplayClassKey(adapter, package, vk, ocl);
            Assert.AreEqual(0, vk.Count);
            Assert.AreEqual(0, ocl.Count);
            using var vkKey = root.CreateSubKey(@"Khronos\Vulkan\Drivers");
            vkKey.SetValue(json, 0);
            vkKey.SetValue(@"C:\Program Files\WindowsApps\MappingLayers\dzn_icd.arm64.json", 0);
            using var clKey = root.CreateSubKey(@"Khronos\OpenCL\Vendors");
            clKey.SetValue(cl, 0);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, "Khronos", GpuRegistryView.Native64, package, vk, ocl);
            Assert.AreEqual("qcvk_icd_next.json", vk.Values.Single().PackageRelativeJsonPath);
            Assert.AreEqual("OpenCL_adreno.dll", ocl.Values.Single().PackageRelativeDllPath);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, "Khronos", GpuRegistryView.Wow64X86, package, vk, ocl);
            Assert.AreEqual(1, vk.Count);
            Assert.AreEqual(1, ocl.Count);
            using var wowVk = root.CreateSubKey(@"Wow\Khronos\Vulkan\Drivers");
            using var wowOcl = root.CreateSubKey(@"Wow\Khronos\OpenCL\Vendors");
            wowVk.SetValue(wowJson, 0);
            wowOcl.SetValue(wowCl, 0);
            GpuWindowsHostCollector.CollectKhronosFromSoftwareKey(root, @"Wow\Khronos", GpuRegistryView.Wow64X86, package, vk, ocl);
            Assert.AreEqual("qcvk_icd_next32.json", vk.Values.Single(v => v.View == GpuRegistryView.Wow64X86).PackageRelativeJsonPath);
            Assert.AreEqual("OpenCL_next32.dll", ocl.Values.Single(v => v.View == GpuRegistryView.Wow64X86).PackageRelativeDllPath);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(scratch, false);
            Directory.Delete(repo, true);
        }
    }

    [TestMethod]
    public void QualcommMerge_SelectsArm64SharedLoaderAndKeepsTheChpeAliasInItsOwnDirectory()
    {
        string repo = CreateTempDirectory();
        try
        {
            var qc = AdrenoPlan(repo);
            var caps = new GuestWindowsCapabilities(GuestWindowsArchitecture.Arm64, true, true, true);
            string qcDir = Directory.CreateDirectory(Path.Combine(repo, AdrenoPackage)).FullName;
            File.WriteAllBytes(Path.Combine(qcDir, "OpenCL.dll"), MakePeBinary(0xAA64));
            var plan = new QualcommWindowsGpuProfile().BuildVendorPlan(qc, GpuWindowsHostSnapshot.Empty);
            const string otherName = "other.inf_arm64_2222222222222222";
            string otherDir = Directory.CreateDirectory(Path.Combine(repo, otherName)).FullName;
            // A 32-bit loader cannot win the native System32 target, even if its rule requests Overwrite.
            File.WriteAllBytes(Path.Combine(otherDir, "opencl32.dll"), MakePeBinary(0x014C));
            var other = plan with
            {
                PackagePlan = new GpuDriverPackagePlan
                {
                    Vendor = GpuDriverVendor.Intel, HostFileRepository = repo, DisplayClassSubKeyName = "0001",
                    PrimaryPackageName = otherName, PackageNames = [otherName]
                },
                VendorFileRules = [],
                RegistryFileRules = [new("opencl32.dll", "OPENCL.DLL", "System32", GpuFilePromotionMode.Overwrite)]
            };
            foreach (var order in new[] { new[] { plan, other }, new[] { other, plan } })
            {
                var files = GpuWindowsPlanMergerAndExecutor.MergePlans(caps, order).FilePromotions;
                var loader = files.Single(f => f.Rule.TargetName.Equals("OpenCL.dll", StringComparison.OrdinalIgnoreCase));
                Assert.AreEqual(AdrenoPackage, loader.Rule.PreferredPackageNames!.Single());
                Assert.AreEqual(GpuFilePromotionMode.WhenNewer, loader.Rule.Mode);
                Assert.AreEqual("qcdx11chpeum.dll", files.Single(f => f.Rule.TargetSubDir == "SyChpe32" && f.Rule.TargetName == "qcdx11x86um.dll").Rule.SourceName);
                Assert.AreEqual("qcdx11x86um.dll", files.Single(f => f.Rule.TargetSubDir == "SysWOW64" && f.Rule.TargetName == "qcdx11x86um.dll").Rule.SourceName);
            }
        }
        finally { Directory.Delete(repo, true); }
    }

    private const int RegOptionCreateLink = 0x00000002;
    private const int RegOptionOpenLink = 0x00000008;
    private const int KeyCreateLink = 0x0020;
    private const int KeySetValue = 0x0002;
    private const int DeleteAccess = 0x00010000;
    private const uint RegLinkValueType = 6;

    private static unsafe void CreateRegistrySymbolicLink(SafeRegistryHandle parent, string linkName, string targetKernelPath)
    {
        int err = RegCreateKeyExW(
            parent,
            linkName,
            0,
            null,
            RegOptionCreateLink,
            KeySetValue | KeyCreateLink,
            0,
            out SafeRegistryHandle linkHandle,
            out _);
        using (linkHandle)
        {
            Assert.AreEqual(0, err, $"RegCreateKeyExW(REG_OPTION_CREATE_LINK) failed: {err}");
            byte[] bytes = Encoding.Unicode.GetBytes(targetKernelPath); // REG_LINK stores un-terminated UTF-16LE bytes!
            fixed (byte* p = bytes)
            {
                int setErr = RegSetValueExW(linkHandle, "SymbolicLinkValue", 0, RegLinkValueType, (nint)p, (uint)bytes.Length);
                Assert.AreEqual(0, setErr, $"RegSetValueExW(SymbolicLinkValue) failed: {setErr}");
            }
        }
    }

    private static void DeleteRegistrySymbolicLink(SafeRegistryHandle parent, string linkName)
    {
        int err = RegOpenKeyExW(parent, linkName, RegOptionOpenLink, DeleteAccess, out SafeRegistryHandle linkHandle);
        using (linkHandle)
        {
            if (err == 0)
                NtDeleteKey(linkHandle);
        }
    }

    [TestMethod]
    public void OrderGpusForDeployment_OrdersNvidiaBeforeNonNvidiaAndIgnoresSubsystemVendorId()
    {
        var intelOnNuc = new Models.HostGpuInfo
        {
            Name = "Intel(R) Iris(R) Xe Graphics",
            Manu = "Intel",
            Vendor = "Intel",
            InstanceId = @"PCI\VEN_8086&DEV_9A49&SUBSYS_000110DE&REV_01\3&11583659&0&10",
            PartitionableGpuPath = @"\\?\PCI#VEN_8086&DEV_9A49&SUBSYS_000110DE&REV_01#3&11583659&0&10#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV"
        };
        var nvidia2060OnNuc = new Models.HostGpuInfo
        {
            Name = "NVIDIA GeForce RTX 2060",
            Manu = "NVIDIA",
            Vendor = "Intel",
            InstanceId = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030",
            PartitionableGpuPath = @"\\?\PCI#VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1#4&2498e50c&0&0030#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV"
        };
        var nvidia4090 = new Models.HostGpuInfo
        {
            Name = "NVIDIA GeForce RTX 4090",
            Manu = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_2684&SUBSYS_165A10DE&REV_A1\4&11111111&0&0000"
        };
        var amdRadeon = new Models.HostGpuInfo
        {
            Name = "AMD Radeon RX 7900 XTX",
            Manu = "AMD",
            InstanceId = @"PCI\VEN_1002&DEV_744C&SUBSYS_0E3A1002&REV_C8\4&22222222&0&0000"
        };

        Assert.IsFalse(GpuDeploymentSession.IsNvidiaHostGpu(intelOnNuc));
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(nvidia2060OnNuc));

        var opaquePartWithPciInstance = new Models.HostGpuInfo
        {
            Name = "3D Video Controller",
            Manu = "Standard display types",
            PartitionableGpuPath = @"\\?\GPUPARAV#OPAQUE_TOKEN_01",
            InstanceId = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_20908086&REV_A1\4&2498E50C&0&0030"
        };
        var acpiNvidiaFallback = new Models.HostGpuInfo
        {
            Name = "NVIDIA Tegra Compute",
            Manu = "NVIDIA Corporation",
            PartitionableGpuPath = @"\\?\ACPI#VEN_NVDA&DEV_0001#0",
            InstanceId = @"ACPI\VEN_NVDA&DEV_0001\0"
        };
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(opaquePartWithPciInstance));
        Assert.IsTrue(GpuDeploymentSession.IsNvidiaHostGpu(acpiNvidiaFallback));

        var orderedHybrid = GpuDeploymentSession.OrderGpusForDeployment([intelOnNuc, nvidia2060OnNuc]);
        CollectionAssert.AreEqual(new[] { nvidia2060OnNuc, intelOnNuc }, orderedHybrid.ToArray());

        var orderedMulti = GpuDeploymentSession.OrderGpusForDeployment([intelOnNuc, nvidia2060OnNuc, amdRadeon, nvidia4090]);
        CollectionAssert.AreEqual(new[] { nvidia2060OnNuc, nvidia4090, intelOnNuc, amdRadeon }, orderedMulti.ToArray());
    }

    [TestMethod]
    public void ComputeAcceleratorPackagePlan_SkipsDisplayOnlyVendorPromotionsAndSpecs()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            string repo = Path.Combine(tempRoot, "FileRepository");
            string pkgName = "qcnspmcdm8380.inf_arm64_74c5c8b39c5c7d8a";
            Directory.CreateDirectory(Path.Combine(repo, pkgName));

            var defaultDisplay = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Qualcomm,
                DeviceClassGuid = " ",
                DisplayClassSubKeyName = "0000",
                HostFileRepository = repo,
                PrimaryPackageName = pkgName,
                PackageNames = new[] { pkgName }
            };
            Assert.IsFalse(defaultDisplay.IsComputeAccelerator);
            Assert.AreEqual(GpuDriverPackageResolver.DisplayClassGuid, defaultDisplay.ResolvedDeviceClassGuid);
            Assert.IsTrue(GpuDriverPromotionBuilder.GetVendorPromotions(defaultDisplay).Count > 0);

            foreach (GpuDriverVendor vendor in new[]
                     {
                         GpuDriverVendor.Nvidia,
                         GpuDriverVendor.Intel,
                         GpuDriverVendor.Amd,
                         GpuDriverVendor.Qualcomm
                     })
            {
                var npuPlan = new GpuDriverPackagePlan
                {
                    Vendor = vendor,
                    DeviceClassGuid = GpuDriverPackageResolver.ComputeAcceleratorClassGuid,
                    DisplayClassSubKeyName = "9999",
                    HostFileRepository = repo,
                    PrimaryPackageName = pkgName,
                    PackageNames = new[] { pkgName }
                };

                Assert.IsTrue(npuPlan.IsComputeAccelerator);
                Assert.AreEqual(GpuDriverPackageResolver.ComputeAcceleratorClassGuid, npuPlan.ResolvedDeviceClassGuid);
                Assert.AreEqual(0, GpuDriverPromotionBuilder.GetVendorPromotions(npuPlan).Count);

                GpuWindowsVendorPlan captured = GpuWindowsVendorProfileRegistry.CaptureHostPlan(npuPlan);
                Assert.AreEqual(0, captured.VendorFileRules.Count);
                Assert.IsNull(captured.NvidiaServiceSpec);
                Assert.IsNull(captured.IntelRuntimeSpec);
                Assert.IsNull(captured.NvidiaNgxSpec);
                Assert.IsNull(captured.NvidiaDrsSpec);
                Assert.IsNull(captured.IntelMdfSpecs);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int reserved,
        string? lpClass,
        int dwOptions,
        int samDesired,
        nint lpSecurityAttributes,
        out SafeRegistryHandle phkResult,
        out uint lpdwDisposition);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(
        SafeRegistryHandle hKey,
        string lpSubKey,
        int ulOptions,
        int samDesired,
        out SafeRegistryHandle phkResult);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(
        SafeRegistryHandle hKey,
        string lpValueName,
        int reserved,
        uint dwType,
        nint lpData,
        uint cbData);

    [DllImport("advapi32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int RegSaveKeyW(
        SafeRegistryHandle hKey,
        string lpFile,
        nint lpSecurityAttributes);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtDeleteKey(SafeRegistryHandle keyHandle);
}
