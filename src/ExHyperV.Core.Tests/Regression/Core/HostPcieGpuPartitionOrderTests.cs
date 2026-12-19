using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostPcieGpuPartitionOrderTests
{
    private static VmGpuPartitionHotSwap.CapturedGpuPartition SamplePartition(string id = "gpu-1") => new(
        WmiPath: $@"\\.\root\virtualization\v2:Msvm_GpuPartitionSettingData.InstanceID=""Microsoft:vm\{id}""",
        HostResource: [@"\\?\PCI#VEN_8086&DEV_9A49#GPUPARAV"],
        VirtualSystemIdentifiers: ["{11111111-2222-3333-4444-555555555555}"],
        MinPartitionVRAM: 1, MaxPartitionVRAM: 2, OptimalPartitionVRAM: 2,
        MinPartitionEncode: 1, MaxPartitionEncode: 2, OptimalPartitionEncode: 2,
        MinPartitionDecode: 1, MaxPartitionDecode: 2, OptimalPartitionDecode: 2,
        MinPartitionCompute: 1, MaxPartitionCompute: 2, OptimalPartitionCompute: 2);

    [TestMethod]
    public async Task NoGpuPartitions_AddsPcieDirectlyWithoutReattach()
    {
        var steps = new List<string>();
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () =>
            {
                steps.Add("detach");
                return Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                    (ApiResponse.Ok(), Array.Empty<VmGpuPartitionHotSwap.CapturedGpuPartition>()));
            },
            () =>
            {
                steps.Add("add-pcie");
                return Task.FromResult(ApiResponse.Ok());
            },
            _ =>
            {
                steps.Add("reattach");
                return Task.FromResult(ApiResponse.Ok());
            });

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "detach", "add-pcie" }, steps);
    }

    [TestMethod]
    public async Task ExistingGpuPartitions_DetachesAddsPcieThenReattachesInOrder()
    {
        var steps = new List<string>();
        var sample = new[] { SamplePartition("gpu-1"), SamplePartition("gpu-2") };
        IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>? reattached = null;

        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () =>
            {
                steps.Add("detach");
                return Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                    (ApiResponse.Ok(), sample));
            },
            () =>
            {
                steps.Add("add-pcie");
                return Task.FromResult(ApiResponse.Ok());
            },
            items =>
            {
                steps.Add("reattach");
                reattached = items;
                return Task.FromResult(ApiResponse.Ok());
            });

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "detach", "add-pcie", "reattach" }, steps);
        Assert.IsNotNull(reattached);
        Assert.AreEqual(2, reattached.Count);
    }

    [TestMethod]
    public async Task DetachFails_AbortsBeforeAddingPcie()
    {
        var steps = new List<string>();
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () =>
            {
                steps.Add("detach");
                return Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                    (ApiResponse.Fail("detach failed", kind: ApiErrorKind.OperationFailed), Array.Empty<VmGpuPartitionHotSwap.CapturedGpuPartition>()));
            },
            () =>
            {
                steps.Add("add-pcie");
                return Task.FromResult(ApiResponse.Ok());
            },
            _ =>
            {
                steps.Add("reattach");
                return Task.FromResult(ApiResponse.Ok());
            });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("detach failed", result.Error);
        CollectionAssert.AreEqual(new[] { "detach" }, steps);
    }

    [TestMethod]
    public async Task AddPcieFails_RollsBackGpuPartitionsAndReturnsOriginalError()
    {
        var steps = new List<string>();
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () =>
            {
                steps.Add("detach");
                return Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                    (ApiResponse.Ok(), new[] { SamplePartition() }));
            },
            () =>
            {
                steps.Add("add-pcie");
                return Task.FromResult(ApiResponse.Fail("pcie add failed", kind: ApiErrorKind.OperationFailed));
            },
            _ =>
            {
                steps.Add("reattach");
                return Task.FromResult(ApiResponse.Ok());
            });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("pcie add failed", result.Error);
        Assert.AreEqual(ApiErrorKind.OperationFailed, result.ErrorKind);
        CollectionAssert.AreEqual(new[] { "detach", "add-pcie", "reattach" }, steps);
    }

    [TestMethod]
    public async Task AddPcieFailsAndRollbackFails_ReturnsCleanupRequired()
    {
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () => Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                (ApiResponse.Ok(), new[] { SamplePartition() })),
            () => Task.FromResult(ApiResponse.Fail("pcie add failed", kind: ApiErrorKind.OperationFailed)),
            _ => Task.FromResult(ApiResponse.Fail("reattach failed", kind: ApiErrorKind.OperationFailed)));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
        StringAssert.Contains(result.Error, "pcie add failed");
        StringAssert.Contains(result.Error, "reattach failed");
    }

    [TestMethod]
    public async Task AddPcieSucceedsButReattachFails_ReturnsCleanupRequired()
    {
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () => Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                (ApiResponse.Ok(), new[] { SamplePartition() })),
            () => Task.FromResult(ApiResponse.Ok()),
            _ => Task.FromResult(ApiResponse.Fail("reattach failed", kind: ApiErrorKind.OperationFailed)));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
        Assert.AreEqual("reattach failed", result.Error);
    }

    [TestMethod]
    public async Task AddPcieOutcomeUnknown_DoesNotReattach()
    {
        var steps = new List<string>();
        var result = await HostPcieService.AddPcieResourceKeepingGpuPartitionsAfterAsync(
            () =>
            {
                steps.Add("detach");
                return Task.FromResult<(ApiResponse, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>)>(
                    (ApiResponse.Ok(), new[] { SamplePartition() }));
            },
            () =>
            {
                steps.Add("add-pcie");
                return Task.FromResult(ApiResponse.Fail("timeout", kind: ApiErrorKind.OutcomeUnknown));
            },
            _ =>
            {
                steps.Add("reattach");
                return Task.FromResult(ApiResponse.Ok());
            });

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
        CollectionAssert.AreEqual(new[] { "detach", "add-pcie" }, steps);
    }
}
