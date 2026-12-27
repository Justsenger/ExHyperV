using System.Runtime.InteropServices;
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
    public void AddressWidth_TriesWhvFirstAndRetriesOnlyWithVid()
    {
        var calls = new List<string>();
        uint? Read(Func<(int, uint, uint)> query) => HypervisorAddressWidthInfo.ReadPhysicalAddressWidth(
            () => { calls.Add("WHP"); return query(); },
            () => { calls.Add("VID"); return (true, 40UL); });
        Assert.AreEqual(48u, Read(() => (0, 4, 48)));
        Assert.AreEqual(40u, Read(() => (unchecked((int)0x80370300), 4, 52)));
        Assert.AreEqual(40u, Read(() => throw new DllNotFoundException()));
        CollectionAssert.AreEqual(new[] { "WHP", "WHP", "VID", "WHP", "VID" }, calls);
    }

    [TestMethod]
    public void AddressWidth_ToHostMmioCeilingMiB_PreservesPhysicalWidth()
    {
        Assert.AreEqual(524288UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(39));
        Assert.AreEqual(1048576UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(40));
        Assert.AreEqual(16777216UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(44));
        Assert.AreEqual(268435456UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(48));
        Assert.AreEqual(4294967296UL, HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(52));

        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(0));
        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(31));
        Assert.IsNull(HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(53));
    }

    [TestMethod]
    [DataRow(Architecture.X64, 19045, 2, "9.2", false, 48)]
    [DataRow(Architecture.X64, 20348, 2, "9.2", false, 52)]
    [DataRow(Architecture.X64, 26100, 2, "12.0", false, 52)]
    [DataRow(Architecture.Arm64, 26100, 2, "12.0", false, 48)]
    [DataRow(Architecture.Arm64, 29683, 2, "9.2", false, 48)]
    [DataRow(Architecture.X64, 28000, 2, "9.1.1", true, 44)]
    [DataRow(Architecture.X64, 26100, 2, "9.0", false, 44)]
    [DataRow(Architecture.Arm64, 26100, 2, "8.0", true, 44)]
    [DataRow(Architecture.X64, 26100, 1, "9.0", false, 40)]
    [DataRow(Architecture.X64, 26100, 1, "9.0", true, 42)]
    [DataRow(Architecture.X64, 19045, 1, "8.0", true, 42)]
    [DataRow(Architecture.Arm64, 26100, 1, "7.9", true, 40)]
    [DataRow(Architecture.X64, 26100, 2, "7.9", false, 40)]
    public void VmwpGpaMatrixClampsHostWidth(Architecture arch, int build, int gen, string version, bool scaleUp, int bits)
    {
        var config = Version.Parse(version);
        Assert.AreEqual((uint)bits, HypervisorAddressWidthInfo.GetVmwpMaxGpaBits(arch, build, gen, config, scaleUp));
        foreach (int hostBits in new[] { 39, 48, 50, 52 })
        {
            ulong ceiling = VmMmioService.ClampCeilingForVm(1UL << (hostBits - 20), gen, config, null, false, arch, build, scaleUp);
            Assert.AreEqual(1UL << (Math.Min(hostBits, bits) - 20), ceiling);
            var plan = VmMmioService.ComputeMmioPlan(ceiling);
            Assert.AreEqual(ceiling, plan.CeilingMiB);
            Assert.IsTrue(VmMmioService.FitsHighMmio(plan.BaseMiB, plan.HighSizeMiB, ceiling));
        }
    }

    [TestMethod]
    public void VmWidthStartsAtVersion11Point1AndIsolationAppliesBeforeVersionCap()
    {
        static ulong Ceiling(Version? version, uint? width, bool isolated) =>
            VmMmioService.ClampCeilingForVm(1UL << 32, 2, version, width, isolated, Architecture.X64, 26100, false);
        Assert.AreEqual(1UL << 32, Ceiling(new Version(11, 0), 39, false));
        Assert.AreEqual(1UL << 19, Ceiling(new Version(11, 1), 39, false));
        Assert.AreEqual(1UL << 18, Ceiling(new Version(12, 0), 39, true));
        Assert.AreEqual(1UL << 24, Ceiling(new Version(9, 1), null, true));
        Assert.AreEqual(1UL << 20, Ceiling(null, null, false));
    }

    [TestMethod]
    public void ClampCeilingForVm_EnforcesVmwpGenerationVersionOverrideAndIsolationCaps()
    {
        const ulong host48 = 268435456UL;
        const ulong host39 = 524288UL;

        // A 48-bit host remains limited to 48 bits even on modern x64.
        Assert.AreEqual(host48, VmMmioService.ClampCeilingForVm(host48, 2, new Version(12, 2), null, false));
        Assert.AreEqual(host39, VmMmioService.ClampCeilingForVm(host39, 2, new Version(12, 2), null, false));

        // Gen 2 8.0..9.1 capped at 44-bit (16 TiB)
        Assert.AreEqual(16777216UL, VmMmioService.ClampCeilingForVm(host48, 2, new Version(9, 1), null, false));
        Assert.AreEqual(16777216UL, VmMmioService.ClampCeilingForVm(host48, 2, new Version(8, 0), null, false));

        // Gen 1 with the default policy or < 8.0 capped at 40-bit (1 TiB)
        Assert.AreEqual(1048576UL, VmMmioService.ClampCeilingForVm(host48, 1, new Version(12, 0), null, false, Architecture.X64, 26100, false));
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
        var plan = VmMmioService.ComputeMmioPlan(524288);
        // Public CheckMmioSpaceAsync contract: HighSizeMiB >= requiredMiB is Ok even when cache control is false.
        Assert.AreEqual(MmioCheckResultType.Ok, VmMmioService.EvaluateMmioRequirement(plan.BaseMiB, 258560UL, plan, false, requireGuestControlledCacheTypes: false));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, VmMmioService.EvaluateMmioRequirement(plan.BaseMiB, 258048UL, plan, true, requireGuestControlledCacheTypes: false));

        // PCIe static config check: missing GuestControlledCacheTypes must still trigger NeedsExpansion.
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, VmMmioService.EvaluateMmioRequirement(plan.BaseMiB, 258560UL, plan, false, requireGuestControlledCacheTypes: true));
        Assert.AreEqual(MmioCheckResultType.Ok, VmMmioService.EvaluateMmioRequirement(plan.BaseMiB, 258560UL, plan, true, requireGuestControlledCacheTypes: true));
    }

    [TestMethod]
    public async Task LegacyProbeSkipsCandidatesAboveVmLimitBeforeWriting()
    {
        const ulong cap = 1UL << 24;
        var candidates = new List<ulong>();
        ulong result = await VmMmioService.ProbeCeilingAsync(
            value => { candidates.Add(value); return Task.FromResult(ApiResponse.Ok()); },
            _ => Task.FromResult(ApiResponse.Ok()), cap);
        Assert.AreEqual(cap, result);
        CollectionAssert.AreEqual(new[] { cap }, candidates);
    }

    [TestMethod]
    public void HighMmioEndpointAllowsExactFitAndRejectsOverrunOrWraparound()
    {
        var plan = VmMmioService.ComputeMmioPlan(4294967296UL);
        ulong lastBase = plan.CeilingMiB - plan.HighSizeMiB;
        MmioCheckResultType Check(ulong start, ulong size) =>
            VmMmioService.EvaluateMmioRequirement(start, size, plan, true, false);
        Assert.AreEqual(MmioCheckResultType.Ok, Check(lastBase, plan.HighSizeMiB));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, Check(lastBase + 1, plan.HighSizeMiB));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, Check(lastBase, plan.HighSizeMiB + 1));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, Check(ulong.MaxValue, plan.HighSizeMiB));
        Assert.AreEqual(MmioCheckResultType.NeedsExpansion, Check(1, ulong.MaxValue));
    }

    [TestMethod]
    public void SingleFieldWriteValidatesAgainstCurrentCompanion()
    {
        const string start = "HighMmioGapBase", size = "HighMmioGapSize";
        static ulong? Read(string property) => property switch { start => 6000, size => 4000, _ => null };
        Assert.IsTrue(VmMmioService.IsHighMmioChangeValid(start, 6000, Read, 10000));
        Assert.IsTrue(VmMmioService.IsHighMmioChangeValid(size, 4000, Read, 10000));
        Assert.IsFalse(VmMmioService.IsHighMmioChangeValid(start, 6001, Read, 10000));
        Assert.IsFalse(VmMmioService.IsHighMmioChangeValid(size, 4001, Read, 10000));
        Assert.IsFalse(VmMmioService.IsHighMmioChangeValid(start, ulong.MaxValue, Read, 10000));
        Assert.IsFalse(VmMmioService.IsHighMmioChangeValid(size, 4000, _ => null, 10000));
    }

    [TestMethod]
    public void AddressWidth_LiveHostQueryDoesNotThrowAndValidatesRange()
    {
        uint? width = HypervisorAddressWidthInfo.ReadPhysicalAddressWidth();
        if (width is uint paw)
        {
            Assert.IsTrue(HypervisorAddressWidthInfo.IsValidPhysicalAddressWidth(paw), $"Unexpected PAW: {paw}");
            ulong? ceiling = HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(paw);
            Assert.IsTrue(ceiling is >= 4096UL and <= 4294967296UL, $"Unexpected ceiling: {ceiling}");
        }
    }
}
