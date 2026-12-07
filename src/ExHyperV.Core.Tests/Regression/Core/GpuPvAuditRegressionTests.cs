using System.Globalization;
using System.IO;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class GpuPvAuditRegressionTests
{
    [TestMethod]
    public void GpuDeviceId_IsCultureInvariantUnderTurkishLocale()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            const string raw = @"\\?\pci#ven_10de&dev_2684#4&1a2i3#{064092b3-625e-43bf-9eb5-dc845897dd59}\gpuparav";
            Assert.AreEqual("PCI#VEN_10DE&DEV_2684#4&1A2I3", GpuDeviceId.NormalizeHash(raw));
            Assert.AreEqual(@"PCI\VEN_10DE&DEV_2684\4&1A2I3", GpuDeviceId.NormalizeInstancePath(raw));
            Assert.AreEqual("PCIVEN_10DE&DEV_26844&1A2I3", GpuDeviceId.NormalizeCompact(raw));
            Assert.DoesNotContain("\u0130", GpuDeviceId.NormalizeHash(raw));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public async Task PciIds_ReusesStaticCacheAndIsCultureInvariant()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            var first = new PciIds();
            await first.EnsureInitializedAsync();
            string vendor1 = first.GetVendorFromInstanceId(@"PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&123");
            Assert.Contains("NVIDIA", vendor1, StringComparison.OrdinalIgnoreCase);

            // Second instance immediately picks up static FrozenDictionary cache without calling EnsureInitializedAsync.
            var second = new PciIds();
            string vendor2 = second.GetVendorFromInstanceId(@"PCI\VEN_10DE&DEV_2684&SUBSYS_00000000&REV_A1\4&123");
            Assert.AreEqual(vendor1, vendor2);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void FindRebindCandidates_RejectsEmptyAndDeduplicatesDualInterfaceToGpuParav()
    {
        const string source = @"\\?\PCI#VEN_8086&DEV_56A0&SUBSYS_10298086&REV_08#6&1111111&0&00080008#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV";
        const string bareSriov = @"\\?\PCI#VEN_8086&DEV_56A0&SUBSYS_10298086&REV_08#6&2222222&0&00080008#{064092b3-625e-43bf-9eb5-dc845897dd59}";
        const string gpuParav = bareSriov + @"\GPUPARAV";

        Assert.AreEqual(0, VmGpuRepairService.FindRebindCandidates(string.Empty, [bareSriov, gpuParav]).Count);
        Assert.AreEqual(0, VmGpuRepairService.FindRebindCandidates("not-a-pci-path", [bareSriov, gpuParav]).Count);

        var candidates = VmGpuRepairService.FindRebindCandidates(source, [bareSriov, gpuParav]);
        Assert.AreEqual(1, candidates.Count);
        Assert.AreEqual(gpuParav, candidates[0].Id);
    }

    [TestMethod]
    public void IsConfirmedHostDriverLinkTarget_RejectsUncAndAcceptsLocalDriveRoot()
    {
        string guestRoot = @"Z:\";
        string linkPath = @"Z:\Windows\System32\nvapi64.dll";
        Assert.IsFalse(VmGpuService.IsConfirmedHostDriverLinkTarget(
            linkPath,
            @"\\evil\share\Windows\System32\HostDriverStore\FileRepository\nv_dispi.inf_amd64_1234\nvapi64.dll",
            guestRoot));
        Assert.IsTrue(VmGpuService.IsConfirmedHostDriverLinkTarget(
            linkPath,
            @"C:\Windows\System32\HostDriverStore\FileRepository\nv_dispi.inf_amd64_1234\nvapi64.dll",
            guestRoot));
    }

    [TestMethod]
    public void ToRegistryValueSpec_PreservesQWordKindAndValue()
    {
        const long expected = 0x1_2345_6789_ABCDL;
        var spec = GpuDriverPromotionBuilder.ToRegistryValueSpec("FeatureMask", expected, RegistryValueKind.QWord);
        Assert.AreEqual(nameof(RegistryValueKind.QWord), spec.Kind);
        Assert.AreEqual(RegistryValueKind.QWord, spec.ToRegistryValueKind());
        Assert.AreEqual(expected, spec.QwordValue);
        Assert.AreEqual(expected, spec.ToRegistryObject());
    }

    [TestMethod]
    public void BuildGpuAssignments_MatchesNormalizedDeviceIdExactlyWithoutSubstringCollision()
    {
        var gpu1 = new HostGpuInfo { InstanceId = @"PCI\VEN_10DE&DEV_2684\1", Name = "GPU One", Manu = "NVIDIA" };
        var gpu10 = new HostGpuInfo { InstanceId = @"PCI\VEN_10DE&DEV_2684\10", Name = "GPU Ten", Manu = "NVIDIA" };

        var assignments = VmGpuService.BuildGpuAssignments(
            [("adapter-10", @"\\?\PCI#VEN_10DE&DEV_2684#10#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV")],
            [gpu1, gpu10]);
        Assert.AreEqual(1, assignments.Count);
        Assert.AreEqual("GPU Ten", assignments[0].Name);
        Assert.AreEqual(@"PCI\VEN_10DE&DEV_2684\10", assignments[0].HostDeviceInstanceId);
    }

    [TestMethod]
    public void ClosureResolver_WalksBothSectionsOfSharedInfAndIncludesMultiStringPackages()
    {
        string tempRepo = Path.Combine(Path.GetTempPath(), "ExHyperV-ClosureAudit-" + Guid.NewGuid().ToString("N"));
        try
        {
            string mainPkg = "shared.inf_amd64_1111111111111111";
            string depAPkg = "depa.inf_amd64_2222222222222222";
            string depBPkg = "depb.inf_amd64_3333333333333333";
            string multiPkg = "multistr.inf_amd64_4444444444444444";

            Directory.CreateDirectory(Path.Combine(tempRepo, mainPkg));
            Directory.CreateDirectory(Path.Combine(tempRepo, depAPkg));
            Directory.CreateDirectory(Path.Combine(tempRepo, depBPkg));
            Directory.CreateDirectory(Path.Combine(tempRepo, multiPkg));

            File.WriteAllText(Path.Combine(tempRepo, mainPkg, "shared.inf"),
                """
                [Version]
                Signature="$WINDOWS NT$"
                Class=Display
                DriverVer=01/01/2026,32.0.1.1

                [SecA.NTamd64]
                Include=depa.inf
                Needs=DepA_Install.NT

                [SecB.NTamd64]
                Include=depb.inf
                Needs=DepB_Install.NT
                """);
            File.WriteAllText(Path.Combine(tempRepo, depAPkg, "depa.inf"),
                """
                [Version]
                Signature="$WINDOWS NT$"
                DriverVer=01/01/2026,32.0.1.1

                [DepA_Install.NT]
                """);
            File.WriteAllText(Path.Combine(tempRepo, depBPkg, "depb.inf"),
                """
                [Version]
                Signature="$WINDOWS NT$"
                DriverVer=01/01/2026,32.0.1.1

                [DepB_Install.NT]
                """);
            File.WriteAllText(Path.Combine(tempRepo, multiPkg, "multistr.inf"),
                """
                [Version]
                Signature="$WINDOWS NT$"
                DriverVer=01/01/2026,32.0.1.1
                """);

            var planA = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0000",
                HostFileRepository = tempRepo,
                PrimaryPackageName = mainPkg,
                PackageNames = [mainPkg],
                PrimaryInfSection = "SecA.NTamd64",
                HostPnpExtensionsProbed = true
            };
            var planB = new GpuDriverPackagePlan
            {
                Vendor = GpuDriverVendor.Nvidia,
                DisplayClassSubKeyName = "0001",
                HostFileRepository = tempRepo,
                PrimaryPackageName = mainPkg,
                PackageNames = [mainPkg],
                PrimaryInfSection = "SecB.NTamd64",
                HostPnpExtensionsProbed = true
            };
            var merged = new GpuWindowsMergedPlan(
                new GuestWindowsCapabilities(GuestWindowsArchitecture.X64, true, false, true),
                Array.Empty<GpuBoundFilePromotion>(),
                new GpuNvidiaServiceSpec([
                    new GpuRegistryValueSpec(
                        "ExtraPaths",
                        nameof(RegistryValueKind.MultiString),
                        MultiStringValue: [$@"C:\Windows\System32\HostDriverStore\FileRepository\{multiPkg}\helper.dll"])
                ]),
                Array.Empty<GpuIntelRuntimeSpec>(),
                Array.Empty<GpuMftRegistrationSpec>(),
                Array.Empty<GpuVulkanManifestSpec>(),
                Array.Empty<GpuOpenClIcdSpec>(),
                null,
                null);

            var result = GpuDriverClosureResolver.Resolve(tempRepo, [planA, planB], merged);
            Assert.IsTrue(result.IsMinimal, $"Expected minimal closure, got {result.ReasonCode}: {result.Reason}");
            var pkgs = result.SelectedPackageDirectories.Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains(mainPkg, pkgs);
            Assert.Contains(depAPkg, pkgs);
            Assert.Contains(depBPkg, pkgs);
            Assert.Contains(multiPkg, pkgs);
        }
        finally
        {
            if (Directory.Exists(tempRepo))
                Directory.Delete(tempRepo, recursive: true);
        }
    }

    [TestMethod]
    public void ScheduleVgpuMetadataOnce_SkipsCompileAndRegistrationWhenNoValidChannelGuidExists()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV-MetaOnceSkip-" + Guid.NewGuid().ToString("N"));
        string regSubKey = @"Software\ExHyperV.Tests\" + Guid.NewGuid().ToString("N");
        bool compiled = false;
        try
        {
            Directory.CreateDirectory(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore"));
            using var systemRoot = Registry.CurrentUser.CreateSubKey(regSubKey, writable: true)!;
            using (var select = systemRoot.CreateSubKey("Select", writable: true)!)
                select.SetValue("Current", 1, RegistryValueKind.DWord);
            using (var cs = systemRoot.CreateSubKey(@"ControlSet001\Services", writable: true)!)
            {
            }

            var volume = new GuestVolumeFiles(tempRoot);
            var invalidMetadata = new[]
            {
                new GpuVgpuDriverMetadataSpec(GpuDriverVendor.Nvidia, "nv_dispi.inf_amd64_1", "01-01-2026", new byte[8], "32.0.15.6636", null),
                new GpuVgpuDriverMetadataSpec(GpuDriverVendor.Nvidia, "nv_dispi.inf_amd64_2", "01-01-2026", new byte[8], "32.0.15.6636", "not-a-guid")
            };

            VmGpuService.ScheduleVgpuMetadataOnce(
                volume,
                systemRoot,
                "TestMount",
                invalidMetadata,
                updatedSlots: 0,
                binaryProvider: () => { compiled = true; return [1, 2, 3]; });

            Assert.IsFalse(compiled);
            Assert.IsNull(systemRoot.OpenSubKey(@"ControlSet001\Services\ExHyperVVgpuMetaOnce"));
            Assert.IsFalse(File.Exists(Path.Combine(tempRoot, "Windows", "System32", "HostDriverStore", ".exhyperv-vgpu-meta-once.exe")));
        }
        finally
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(regSubKey, throwOnMissingSubKey: false); } catch { }
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
