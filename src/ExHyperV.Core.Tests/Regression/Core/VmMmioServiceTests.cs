using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests.Regression.Core;

[TestClass]
[TestCategory("Regression")]
public class VmMmioServiceTests
{
    [TestMethod]
    public void AddressWidth_PrefersWhvAndSkipsVidWhenValid()
    {
        bool vidCalled = false;
        uint? width = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => (0, sizeof(uint), 39u),
            () => { vidCalled = true; return (true, 48UL); });

        Assert.AreEqual(39u, width);
        Assert.IsFalse(vidCalled);
    }

    [TestMethod]
    public void AddressWidth_FallsBackToVidWhenWhvUnavailableOrInvalid()
    {
        uint? fromError = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => (unchecked((int)0x80370300), 0u, 0u),
            () => (true, 46UL));
        Assert.AreEqual(46u, fromError);

        uint? fromThrow = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => throw new DllNotFoundException("WinHvPlatform.dll"),
            () => (true, 39UL));
        Assert.AreEqual(39u, fromThrow);

        uint? fromBadLength = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => (0, 8u, 48u),
            () => (true, 40UL));
        Assert.AreEqual(40u, fromBadLength);

        uint? bothInvalid = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => (0, sizeof(uint), 16u),
            () => (true, 64UL));
        Assert.IsNull(bothInvalid);
    }

    [TestMethod]
    public void AddressWidth_ToHostMmioCeilingMiB_MapsAndClampsAt48Bits()
    {
        Assert.AreEqual(524288UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(39));
        Assert.AreEqual(1048576UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(40));
        Assert.AreEqual(16777216UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(44));
        Assert.AreEqual(268435456UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(48));
        Assert.AreEqual(268435456UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(52));

        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(0));
        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(31));
        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(53));
    }

    [TestMethod]
    public void ClampCeilingForVm_EnforcesVmwpGenerationVersionOverrideAndIsolationCaps()
    {
        const ulong host48 = 268435456UL;
        const ulong host39 = 524288UL;

        // Gen 2 >= 9.2 uses full host ceiling (up to 48-bit)
        Assert.AreEqual(host48, VmMmioService.ClampCeilingForVm(host48, 2, new Version(12, 2), null, false));
        Assert.AreEqual(host39, VmMmioService.ClampCeilingForVm(host39, 2, new Version(12, 2), null, false));

        // Gen 2 8.0..9.1 capped at 44-bit (16 TiB)
        Assert.AreEqual(16777216UL, VmMmioService.ClampCeilingForVm(host48, 2, new Version(9, 1), null, false));
        Assert.AreEqual(16777216UL, VmMmioService.ClampCeilingForVm(host48, 2, new Version(8, 0), null, false));

        // Gen 1 or < 8.0 capped at 40-bit (1 TiB)
        Assert.AreEqual(1048576UL, VmMmioService.ClampCeilingForVm(host48, 1, new Version(12, 0), null, false));
        Assert.AreEqual(1048576UL, VmMmioService.ClampCeilingForVm(host48, 2, new Version(7, 0), null, false));

        // Per-VM PhysicalAddressWidth override (e.g. 37-bit = 131072 MiB)
        Assert.AreEqual(131072UL, VmMmioService.ClampCeilingForVm(host39, 2, new Version(12, 2), 37u, false));

        // Isolated VM reserves top GPA bit for SharedGpaBoundary
        Assert.AreEqual(host39 / 2, VmMmioService.ClampCeilingForVm(host39, 2, new Version(12, 2), null, true));
    }

    [TestMethod]
    public void ComputeMmioPlan_HandlesStandardAndSmallCeilingsWithoutUnderflow()
    {
        var p39 = VmMmioService.ComputeMmioPlan(524288UL);
        Assert.AreEqual(262144UL, p39.BaseMiB);
        Assert.AreEqual(258560UL, p39.HighSizeMiB);
        Assert.AreEqual(3584UL, p39.LowSizeMiB);
        Assert.AreEqual(262144UL, p39.LowSizeMiB + p39.HighSizeMiB);

        var p48 = VmMmioService.ComputeMmioPlan(268435456UL);
        Assert.AreEqual(134217728UL, p48.BaseMiB);
        Assert.AreEqual(258560UL, p48.HighSizeMiB);
        Assert.AreEqual(262144UL, p48.LowSizeMiB + p48.HighSizeMiB);

        var pTiny = VmMmioService.ComputeMmioPlan(1024UL);
        Assert.AreEqual(512UL, pTiny.BaseMiB);
        Assert.AreEqual(0UL, pTiny.HighSizeMiB);

        var pSmall4G = VmMmioService.ComputeMmioPlan(4096UL);
        Assert.AreEqual(2048UL, pSmall4G.BaseMiB);
        Assert.AreEqual(0UL, pSmall4G.HighSizeMiB);
        Assert.AreEqual(3584UL, pSmall4G.LowSizeMiB);

        // New (3584, 258560) and default-low (512, 259072 / 262144) pass readiness; legacy broken (3584, 261120 / 262144) trigger re-optimization.
        Assert.IsTrue(VmMmioService.IsGpuMmioReady(true, 3584UL, 258560UL, 258560UL));
        Assert.IsTrue(VmMmioService.IsGpuMmioReady(true, 512UL, 259072UL, 258560UL));
        Assert.IsTrue(VmMmioService.IsGpuMmioReady(true, 512UL, 262144UL, 258560UL));
        Assert.IsFalse(VmMmioService.IsGpuMmioReady(true, 3584UL, 261120UL, 258560UL));
        Assert.IsFalse(VmMmioService.IsGpuMmioReady(true, 3584UL, 262144UL, 258560UL));
        Assert.IsFalse(VmMmioService.IsGpuMmioReady(false, 3584UL, 258560UL, 258560UL));
        Assert.IsFalse(VmMmioService.IsGpuMmioReady(true, 3584UL, 258048UL, 258560UL));
    }

    [TestMethod]
    public void EvaluateMmioRequirement_PcieRequiresGuestControlledCacheTypes()
    {
        // Public CheckMmioSpaceAsync contract: HighSizeMiB >= requiredMiB is Ok even when cache control is false.
        Assert.AreEqual(MmioCheckResultType.Ok, VmMmioService.EvaluateMmioRequirement(258560UL, 258560UL, false, requireGuestControlledCacheTypes: false));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, VmMmioService.EvaluateMmioRequirement(258048UL, 258560UL, true, requireGuestControlledCacheTypes: false));

        // PCIe static config check: missing GuestControlledCacheTypes must still trigger NeedsExpansion.
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, VmMmioService.EvaluateMmioRequirement(258560UL, 258560UL, false, requireGuestControlledCacheTypes: true));
        Assert.AreEqual(MmioCheckResultType.Ok, VmMmioService.EvaluateMmioRequirement(258560UL, 258560UL, true, requireGuestControlledCacheTypes: true));
    }

    [TestMethod]
    public void AddressWidth_LiveHostQueryDoesNotThrowAndValidatesRange()
    {
        uint? width = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth();
        if (width is uint paw)
        {
            Assert.IsTrue(HypervisorAddressWidthInfo.IsValidPhysicalAddressWidth(paw), $"Unexpected PAW: {paw}");
            ulong? ceiling = HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(paw);
            Assert.IsTrue(ceiling is >= 4096UL and <= 268435456UL, $"Unexpected ceiling: {ceiling}");
        }
    }
}
