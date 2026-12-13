using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class RuntimeMemoryTests
{
    [TestMethod]
    [DataRow(50, 1024, 1024, 50)]
    [DataRow(120, 1024, 1024, -20)]
    [DataRow(50, 512, 1024, 75)]
    public void FixedMemoryUsesDemandAndPreservesOvercommit(int pressure, long visible, long physical, int expected)
    {
        var observed = DateTimeOffset.UtcNow;
        var assigned = new PerformanceSampleInfo(PerformanceSampleState.Valid, observed.AddSeconds(-1));
        var original = new VmQueryService.VmDynamicMemoryData { AssignedMiB = 1024, AssignedSample = assigned };
        var result = VmQueryService.MapFixedMemoryDemand(original, pressure, visible, physical, observed);
        Assert.AreEqual(expected, result.AvailablePercent);
        Assert.AreEqual(PerformanceSampleState.Valid, result.AvailableSample!.State);
        Assert.AreEqual(observed, result.AvailableSample.ObservedAtUtc);
        Assert.AreSame(assigned, result.AssignedSample);
        Assert.AreEqual(1024L, result.AssignedMiB);
    }

    [TestMethod]
    [DataRow(0, 1024, 1024)]
    [DataRow(50, 0, 1024)]
    [DataRow(50, 1024, 512)]
    public void MissingOrMismatchedDemandPreservesAssignedMemory(int pressure, long visible, long physical)
    {
        var observed = DateTimeOffset.UtcNow;
        var assigned = new PerformanceSampleInfo(PerformanceSampleState.Valid, observed);
        var original = new VmQueryService.VmDynamicMemoryData { AssignedMiB = 1024, AssignedSample = assigned };
        var result = VmQueryService.MapFixedMemoryDemand(original, pressure, visible, physical, observed);
        Assert.AreEqual(PerformanceSampleState.Unavailable, result.AvailableSample!.State);
        Assert.IsFalse(result.AvailableSample.IsValid);
        Assert.AreSame(assigned, result.AssignedSample);
        Assert.AreEqual(1024L, result.AssignedMiB);
    }

    [TestMethod]
    public void DynamicMemoryExtractsAvailableBufferDemandAndRejectsMaxValueSentinel()
    {
        var observed = DateTimeOffset.UtcNow;
        var ready = VmQueryService.MapRuntimeMemory(2048L, 30, 2, true, observed, 125);
        Assert.AreEqual(2048L, ready.AssignedMiB);
        Assert.AreEqual(30, ready.AvailablePercent);
        Assert.AreEqual(125, ready.AvailableBufferPercent);
        Assert.IsTrue(ready.AvailableBufferSample!.IsValid);
        Assert.AreEqual(1434L, ready.DemandMiB);
        Assert.IsTrue(ready.DemandSample!.IsValid);

        var notReady = VmQueryService.MapRuntimeMemory(2048L, 30, 2, true, observed, int.MaxValue);
        Assert.AreEqual(PerformanceSampleState.Unavailable, notReady.AvailableBufferSample!.State);
        Assert.AreEqual(0, notReady.AvailableBufferPercent);

        var fixedMem = VmQueryService.MapRuntimeMemory(2048L, null, 2, false, observed, 20);
        Assert.AreEqual(PerformanceSampleState.NotApplicable, fixedMem.AvailableBufferSample!.State);
    }

    [TestMethod]
    public void PausedVmReportsResidentAssignedMemoryWithoutGuestDemand()
    {
        var observed = DateTimeOffset.UtcNow;
        var paused = VmQueryService.MapRuntimeMemory(4968L, 20, 32768, true, observed, 40);
        Assert.IsTrue(paused.AssignedSample!.IsValid);
        Assert.AreEqual(4968L, paused.AssignedMiB);
        Assert.IsFalse(paused.AvailableSample!.IsValid);
        Assert.IsFalse(paused.DemandSample!.IsValid);
        Assert.IsFalse(paused.PressureSample!.IsValid);

        var waiting = VmQueryService.MapRuntimeMemory(4968L, 20, 32771, true, observed, 40);
        Assert.IsFalse(waiting.AssignedSample!.IsValid);
        Assert.AreEqual(0L, waiting.AssignedMiB);
    }

    [TestMethod]
    public void BalancerCountersPopulatePressureGuestSizesAndSmartPagingWithoutOverwritingDynamicSummary()
    {
        var observed = DateTimeOffset.UtcNow;
        var initial = VmQueryService.MapRuntimeMemory(2048L, 25, 2, true, observed, 40);
        var updated = VmQueryService.MapBalancerMemoryCounters(initial, 80, 2560L, 2048L, 720L, 64L, true, observed);
        Assert.AreEqual(80, updated.PressurePercent);
        Assert.IsTrue(updated.PressureSample!.IsValid);
        Assert.AreEqual(2560L, updated.GuestVisibleMiB);
        Assert.AreEqual(720L, updated.GuestAvailableMiB);
        Assert.AreEqual(64L, updated.SmartPagingMiB);
        Assert.AreEqual(25, updated.AvailablePercent);
        Assert.AreEqual(1536L, updated.DemandMiB);

        var fixedInitial = VmQueryService.MapRuntimeMemory(2048L, null, 2, false, observed, null);
        var fixedUpdated = VmQueryService.MapBalancerMemoryCounters(fixedInitial, 70, 2048L, 2048L, 614L, 0L, false, observed);
        Assert.AreEqual(70, fixedUpdated.PressurePercent);
        Assert.AreEqual(1434L, fixedUpdated.DemandMiB);
        Assert.AreEqual(30, fixedUpdated.AvailablePercent);
        Assert.AreEqual(614L, fixedUpdated.GuestAvailableMiB);
        Assert.AreEqual(0L, fixedUpdated.SmartPagingMiB);
        Assert.IsTrue(fixedUpdated.SmartPagingSample!.IsValid);
    }

    [TestMethod]
    public void BalancerCountersResolveParenthesizedVmNamesAndPreservePreOsAssignedMemory()
    {
        var observed = DateTimeOffset.UtcNow;
        var vmId = Guid.NewGuid();
        var summary = new VmQueryService.MemoryRuntimeSummary(vmId.ToString("D"), "NewVM (5)", 2, 4096L, int.MaxValue, 22000UL, int.MaxValue);
        var initial = VmQueryService.MapRuntimeMemory(4096L, int.MaxValue, 2, false, observed, int.MaxValue);

        var activeResult = new Dictionary<Guid, VmQueryService.VmDynamicMemoryData> { [vmId] = initial };
        var activeCounters = ApiResponse<List<VmQueryService.BalancerMemoryCounterRow>>.Ok([
            new("NewVM [5]", 45, 4096L, 2253L, 4096L, 0L)
        ]);
        VmQueryService.ApplyBalancerMemoryCounters(activeResult, [summary], [summary], [summary], activeCounters, true, _ => false, observed);
        Assert.AreEqual(PerformanceSampleState.Valid, activeResult[vmId].PressureSample!.State);
        Assert.AreEqual(45, activeResult[vmId].PressurePercent);
        Assert.AreEqual(55, activeResult[vmId].AvailablePercent);
        Assert.AreEqual(1843L, activeResult[vmId].DemandMiB);

        var biosResult = new Dictionary<Guid, VmQueryService.VmDynamicMemoryData> { [vmId] = initial };
        var biosCounters = ApiResponse<List<VmQueryService.BalancerMemoryCounterRow>>.Ok([
            new("NewVM [5]", 0, 4096L, 0L, 4096L, 0L)
        ]);
        VmQueryService.ApplyBalancerMemoryCounters(biosResult, [summary], [summary], [summary], biosCounters, true, _ => false, observed);
        Assert.IsTrue(biosResult[vmId].AssignedSample!.IsValid);
        Assert.AreEqual(4096L, biosResult[vmId].AssignedMiB);
        Assert.AreEqual(PerformanceSampleState.Unavailable, biosResult[vmId].AvailableSample!.State);
        Assert.AreEqual(PerformanceSampleState.Unavailable, biosResult[vmId].PressureSample!.State);
    }

    [TestMethod]
    public void BalancerCountersFlagNormalizedCollisionsAndDuplicateSuffixesAsAmbiguous()
    {
        var observed = DateTimeOffset.UtcNow;
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var first = new VmQueryService.MemoryRuntimeSummary(firstId.ToString("D"), "NewVM (5)", 2, 4096L, int.MaxValue, 22000UL, int.MaxValue);
        var second = new VmQueryService.MemoryRuntimeSummary(secondId.ToString("D"), "NewVM [5]", 3, 4096L, int.MaxValue, 0UL, int.MaxValue);
        var initial = VmQueryService.MapRuntimeMemory(4096L, int.MaxValue, 2, false, observed, int.MaxValue);

        var collisionResult = new Dictionary<Guid, VmQueryService.VmDynamicMemoryData> { [firstId] = initial };
        var counters = ApiResponse<List<VmQueryService.BalancerMemoryCounterRow>>.Ok([
            new("NewVM [5]", 50, 4096L, 2048L, 4096L, 0L)
        ]);
        VmQueryService.ApplyBalancerMemoryCounters(collisionResult, [first, second], [first, second], [first], counters, true, _ => false, observed);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, collisionResult[firstId].AvailableSample!.State);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, collisionResult[firstId].PressureSample!.State);

        var dupResult = new Dictionary<Guid, VmQueryService.VmDynamicMemoryData> { [firstId] = initial };
        var dupCounters = ApiResponse<List<VmQueryService.BalancerMemoryCounterRow>>.Ok([
            new("NewVM [5]", 50, 4096L, 2048L, 4096L, 0L),
            new("NewVM [5]#1", 10, 4096L, 3686L, 4096L, 0L)
        ]);
        VmQueryService.ApplyBalancerMemoryCounters(dupResult, [first], [first], [first], dupCounters, true, _ => false, observed);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, dupResult[firstId].AvailableSample!.State);
    }
}
