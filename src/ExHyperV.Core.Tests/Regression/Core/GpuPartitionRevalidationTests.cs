using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class GpuPartitionRevalidationTests
{
    private readonly Guid partition = Guid.NewGuid();
    private DiskPartitionInfo Windows(string disk = "test.vhdx", bool locked = false, ulong size = 8192, Guid? id = null) =>
        new(3, size, OperatingSystemType.Windows, "Windows")
        {
            DiskPath = disk, ScannedDiskPath = disk, PartitionGuid = id ?? partition, StartLba = 1024, IsBitLocker = locked
        };

    [TestMethod]
    public async Task TransientMountAndUnlockReturnOnlyTheOriginalPartition()
    {
        var scans = new Queue<List<DiskPartitionInfo>>();
        scans.Enqueue([]);
        scans.Enqueue([Windows(locked: true)]);
        scans.Enqueue([Windows("other.vhdx"), Windows("TEST.vhdx")]);
        var logs = new List<string>();
        var result = await GpuDeploymentSession.RevalidateWindowsPartitionAsync(Windows(),
            () => Task.FromResult(scans.Dequeue()), logs.Add, default);
        Assert.AreEqual("TEST.vhdx", result.DiskPath);
        Assert.AreEqual(partition, result.PartitionGuid);
        Assert.HasCount(2, logs);
    }

    [TestMethod]
    public async Task CompletedCheckpointMergeRequiresConfirmedParentAndGptIdentity()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid() + ".avhdx");
        var original = Windows(path);
        var parent = Windows("base.vhdx");
        original.ScannedVmId = parent.ScannedVmId = Guid.NewGuid();
        original.ScannedImageIdentity = "child";
        original.ScannedParentIdentity = parent.ScannedImageIdentity = "parent";
        var result = await GpuDeploymentSession.RevalidateWindowsPartitionAsync(original,
            () => Task.FromResult<List<DiskPartitionInfo>>([parent]), _ => { }, default);
        Assert.AreEqual(parent.DiskPath, result.DiskPath);
        Assert.AreEqual(parent.ScannedImageIdentity, result.ScannedImageIdentity);
        parent.ScannedImageIdentity = "unrelated";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            GpuDeploymentSession.RevalidateWindowsPartitionAsync(original,
                () => Task.FromResult<List<DiskPartitionInfo>>([parent]), _ => { }, default));
    }

    [TestMethod]
    public async Task DiskAtSamePathWithNewFileIdentityIsRejected()
    {
        var original = Windows();
        var replacement = Windows();
        original.ScannedImageIdentity = "original";
        replacement.ScannedImageIdentity = "replacement";
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            GpuDeploymentSession.RevalidateWindowsPartitionAsync(original,
                () => Task.FromResult<List<DiskPartitionInfo>>([replacement]), _ => { }, default));
    }

    [TestMethod]
    [DataRow("same-size-replacement")]
    [DataRow("resized")]
    [DataRow("duplicate")]
    [DataRow("other-disk")]
    [DataRow("locked")]
    public async Task RevalidationNeverSelectsAnotherTarget(string reason)
    {
        List<DiskPartitionInfo> found = reason switch
        {
            "same-size-replacement" => [Windows(id: Guid.NewGuid())],
            "resized" => [Windows(size: 4096)],
            "duplicate" => [Windows(), Windows()],
            "other-disk" => [Windows("other.vhdx")],
            _ => [Windows(locked: true)]
        };
        int calls = 0;
        var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            GpuDeploymentSession.RevalidateWindowsPartitionAsync(Windows(), () =>
            {
                calls++;
                return Task.FromResult(found);
            }, _ => { }, default));
        Assert.Contains("[GPU Partition]", ex.Message);
        Assert.AreEqual(reason is "other-disk" or "locked" ? 3 : 1, calls);
    }
}
