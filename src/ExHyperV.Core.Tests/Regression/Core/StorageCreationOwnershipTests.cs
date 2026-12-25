using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class StorageCreationOwnershipTests
{
    [TestMethod]
    public async Task DifferencingCreationRejectsRelativePathsExistingTargetsAndPreCancellation()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string target = Path.Combine(folder, "LabRun-target.vhdx");
            File.WriteAllText(target, "original");
            Assert.IsFalse((await VmStorageService.CreateDifferencingDiskAsync(target, target)).Success);
            Assert.IsFalse((await VmStorageService.CreateDifferencingDiskAsync("relative.vhdx", target)).Success);
            await Assert.ThrowsAsync<OperationCanceledException>(() =>
                VmStorageService.CreateDifferencingDiskAsync(target, target, new CancellationToken(true)));
            Assert.AreEqual("original", File.ReadAllText(target));
        }
        finally { Directory.Delete(folder, true); }
    }

    private static VmCreatedStorageResource Resource(string id, int type = 17, string parent = "") =>
        new(id, $"Msvm_ResourceAllocationSettingData.InstanceID=\"{id}\"", type, parent);

    private static WmiCreationResult Created(VmCreatedStorageResource resource) =>
        new(ApiResponse.Ok(), [resource.Path], false);

    [TestMethod]
    public async Task FailedCall_DoesNotClaimConcurrentCreation()
    {
        var foreign = Resource("foreign");
        var ownership = new VmStorageCreationOwnership();
        Assert.IsNull(ownership.RecordCreation(new(ApiResponse.Fail("failed before create"), [], false), [foreign], 17));
        var removed = new List<string>();
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok([foreign])),
            path => { removed.Add(path); return Task.FromResult(ApiResponse.Ok()); },
            _ => throw new AssertFailedException("没有创建文件，不应删除。"));
        Assert.IsTrue(result.Success);
        Assert.IsEmpty(removed);
    }

    [TestMethod]
    public async Task ConcurrentResources_OnlyReceiptIdentityIsRemoved()
    {
        var owned = Resource("owned");
        var foreign = Resource("foreign");
        var inventory = new List<VmCreatedStorageResource> { foreign, owned };
        var ownership = new VmStorageCreationOwnership();
        Assert.AreEqual(owned, ownership.RecordCreation(Created(owned), inventory, 17));
        var removed = new List<string>();
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok(inventory.ToList())),
            path => { removed.Add(path); inventory.RemoveAll(item => item.Path == path); return Task.FromResult(ApiResponse.Ok()); },
            _ => Task.CompletedTask);
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { owned.Path }, removed);
        CollectionAssert.AreEqual(new[] { foreign }, inventory);
    }

    [TestMethod]
    public async Task RemovedOriginal_DoesNotRemoveReplacementAtItsSlot()
    {
        var original = Resource("original");
        var replacement = Resource("replacement");
        var ownership = new VmStorageCreationOwnership();
        ownership.RecordCreation(Created(original), [original], 17);
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok([replacement])),
            _ => throw new AssertFailedException("原资源消失后不能寻找同槽位替代品。"),
            _ => Task.CompletedTask);
        Assert.IsTrue(result.Success);
    }

    [TestMethod]
    [DataRow("HostResource")]
    [DataRow("Parent")]
    [DataRow("ResourceSubType")]
    [DataRow("AddressOnParent")]
    public async Task ReusedIdentityWithChangedConfiguration_IsPreserved(string changedField)
    {
        var original = Resource("same-id", 31, Resource("slot").Path) with
        {
            ResourceSubType = "Microsoft:Hyper-V:Virtual Hard Disk",
            AddressOnParent = "0", HostResources = ["original.vhdx"]
        };
        var replacement = changedField switch
        {
            "HostResource" => original with { HostResources = ["foreign.vhdx"] },
            "Parent" => original with { Parent = Resource("foreign-slot").Path },
            "ResourceSubType" => original with { ResourceSubType = "Microsoft:Hyper-V:Virtual CD/DVD Disk" },
            _ => original with { AddressOnParent = "1" }
        };
        var ownership = new VmStorageCreationOwnership { VhdPath = "original.vhdx" };
        ownership.RecordCreation(Created(original), [original], 31);
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok([replacement])),
            _ => throw new AssertFailedException("同 ID 但配置已变化的对象不再属于本次清理。"),
            _ => throw new AssertFailedException("资源归属变化时保留磁盘。"));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
    }

    [TestMethod]
    public async Task UnknownCreate_PreservesResourcesAndDisk()
    {
        var ownership = new VmStorageCreationOwnership { VhdPath = "owned.vhdx" };
        ownership.RecordCreation(new(ApiResponse.Fail("job still running"), [], true), [], 17);
        var result = await ownership.RollbackAsync(
            () => throw new AssertFailedException("未知作业不能靠扫描认领。"),
            _ => throw new AssertFailedException("未知作业不能删除资源。"),
            _ => throw new AssertFailedException("未知作业不能删除磁盘。"));
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
    }

    [TestMethod]
    public async Task FailedDetach_PreservesDisk()
    {
        var owned = Resource("owned");
        var ownership = new VmStorageCreationOwnership { VhdPath = "owned.vhdx" };
        ownership.RecordCreation(Created(owned), [owned], 17);
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok([owned])),
            _ => Task.FromResult(ApiResponse.Fail("busy")),
            _ => throw new AssertFailedException("未确认卸载时不能删除磁盘。"));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
    }

    [TestMethod]
    public async Task ForeignChild_PreservesCreatedControllerAndDisk()
    {
        var controller = Resource("owned-controller", 6);
        var foreignChild = Resource("foreign-slot", 17, controller.Path);
        var ownership = new VmStorageCreationOwnership { VhdPath = "owned.vhdx" };
        ownership.RecordCreation(Created(controller), [controller], 6);
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok([controller, foreignChild])),
            _ => throw new AssertFailedException("不能连带删除外来子资源。"),
            _ => throw new AssertFailedException("资源仍在时不清理磁盘。"));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
    }

    [TestMethod]
    public async Task VerifiedCleanup_RemovesMediaThenSlotThenControllerBeforeFile()
    {
        var controller = Resource("controller", 6);
        var slot = Resource("slot", 17, controller.Path);
        var media = Resource("media", 31, slot.Path);
        var inventory = new List<VmCreatedStorageResource> { controller, slot, media };
        var ownership = new VmStorageCreationOwnership { VhdPath = "owned.vhdx" };
        foreach (var item in inventory) ownership.RecordCreation(Created(item), inventory, item.ResourceType);
        var removed = new List<string>();
        var result = await ownership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok(inventory.ToList())),
            path => { removed.Add(path); inventory.RemoveAll(item => item.Path == path); return Task.FromResult(ApiResponse.Ok()); },
            path => { Assert.IsEmpty(inventory); removed.Add(path); return Task.CompletedTask; });
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { media.Path, slot.Path, controller.Path, "owned.vhdx" }, removed);
    }

    [TestMethod]
    public async Task ReceiptOutsideTargetVm_IsNotClaimed()
    {
        var foreign = Resource("other-vm");
        var ownership = new VmStorageCreationOwnership();
        Assert.IsNull(ownership.RecordCreation(Created(foreign), [], 17));
        var result = await ownership.RollbackAsync(
            () => throw new AssertFailedException("无归属证据不能回查猜测。"),
            _ => throw new AssertFailedException("不能删除其他 VM 资源。"),
            _ => Task.CompletedTask);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
    }

    [TestMethod]
    public async Task DismountImageWithReadAsync_DiscoveredNumberAcquiresDiskLockAndChangedNumberFailsCleanupRequired()
    {
        string imagePath = Path.Combine(Path.GetTempPath(), $"exhyperv-dismount-{Guid.NewGuid():N}.vhdx");
        File.WriteAllBytes(imagePath, []);
        try
        {
            // 1. expectedDiskNumber == null discovers disk 7 -> acquires disk lock 7 -> re-reads 7 -> detaches cleanly.
            var events = new List<string>();
            int reads = 0;
            var okResult = await HostDiskService.WithImageLockAsync(imagePath, () =>
                HostDiskService.DismountImageWithReadAsync(
                    imagePath,
                    expectedDiskNumber: null,
                    readImage: _ =>
                    {
                        reads++;
                        return Task.FromResult(ApiResponse<HostDiskService.ImageState>.Ok(new(true, 7, imagePath)));
                    },
                    withDiskLock: async (number, action) =>
                    {
                        events.Add($"lock:{number}");
                        return await HostDiskService.WithDiskLockAsync(number, action);
                    },
                    detach: state =>
                    {
                        HostResourceLock.AssertHeld(HostDiskResource.Disk(7));
                        events.Add($"detach:{state.Number}");
                        return Task.FromResult(ApiResponse.Ok());
                    }));

            Assert.IsTrue(okResult.Success, okResult.Error);
            Assert.AreEqual(2, reads);
            CollectionAssert.AreEqual(new[] { "lock:7", "detach:7" }, events);

            // 2. expectedDiskNumber == null discovers disk 7 -> inside lock re-reads 9 -> fails CleanupRequired without detaching.
            reads = 0;
            var raceResult = await HostDiskService.WithImageLockAsync(imagePath, () =>
                HostDiskService.DismountImageWithReadAsync(
                    imagePath,
                    expectedDiskNumber: null,
                    readImage: _ => Task.FromResult(ApiResponse<HostDiskService.ImageState>.Ok(new(true, ++reads == 1 ? 7 : 9, imagePath))),
                    withDiskLock: (number, action) => HostDiskService.WithDiskLockAsync(number, action),
                    detach: _ => throw new AssertFailedException("Changed disk number inside lock must not detach.")));

            Assert.IsFalse(raceResult.Success);
            Assert.AreEqual(ApiErrorKind.CleanupRequired, raceResult.ErrorKind);

            // 3. expectedDiskNumber == 7 already known, read reports 9 -> fails CleanupRequired immediately.
            var mismatchResult = await HostResourceLock.RunAsync(
                new[] { HostDiskResource.Image(imagePath), HostDiskResource.Disk(7) },
                () => HostDiskService.DismountImageWithReadAsync(
                    imagePath,
                    expectedDiskNumber: 7,
                    readImage: _ => Task.FromResult(ApiResponse<HostDiskService.ImageState>.Ok(new(true, 9, imagePath))),
                    withDiskLock: (_, _) => throw new AssertFailedException("Known mismatch must not re-acquire disk lock."),
                    detach: _ => throw new AssertFailedException("Known mismatch must not detach.")));

            Assert.IsFalse(mismatchResult.Success);
            Assert.AreEqual(ApiErrorKind.CleanupRequired, mismatchResult.ErrorKind);
        }
        finally
        {
            if (File.Exists(imagePath)) File.Delete(imagePath);
        }
    }

    [TestMethod]
    public async Task CreatedIsoOwnership_DeletesIsoAfterResourcesAndHonorsExternalTransactionHandoff()
    {
        var controller = Resource("controller", 6);
        var slot = Resource("dvd-slot", 16, controller.Path);
        var media = Resource("iso-media", 31, slot.Path);
        var inventory = new List<VmCreatedStorageResource> { controller, slot, media };

        var standaloneOwnership = new VmStorageCreationOwnership();
        VmStorageService.RegisterCreatedFileOwnership(standaloneOwnership, @"D:\Temp\generated.iso", onCreated: null);
        foreach (var item in inventory) standaloneOwnership.RecordCreation(Created(item), inventory, item.ResourceType);

        var removed = new List<string>();
        var result = await standaloneOwnership.RollbackAsync(
            () => Task.FromResult(ApiResponse<List<VmCreatedStorageResource>>.Ok(inventory.ToList())),
            path => { removed.Add(path); inventory.RemoveAll(item => item.Path == path); return Task.FromResult(ApiResponse.Ok()); },
            path => { Assert.IsEmpty(inventory); removed.Add(path); return Task.CompletedTask; });
        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { media.Path, slot.Path, controller.Path, @"D:\Temp\generated.iso" }, removed);

        string? handedOff = null;
        var delegatedOwnership = new VmStorageCreationOwnership();
        VmStorageService.RegisterCreatedFileOwnership(delegatedOwnership, @"D:\Temp\vmcreate.iso", path => handedOff = path);
        Assert.AreEqual(@"D:\Temp\vmcreate.iso", handedOff);
        Assert.IsNull(delegatedOwnership.VhdPath);
    }

    [TestMethod]
    public void PhysicalDiskHostResourceMatch_RequiresExactDeviceIdWithoutPrefixCollision()
    {
        const string slot10HostResource =
            @"\\WIN-HOST\root\virtualization\v2:Msvm_DiskDrive.DeviceID=""Microsoft:353B3BE8-310C-4CF4-839E-4E1B14616136\\0\\0\\10""";
        const string disk1DeviceId = @"Microsoft:353B3BE8-310C-4CF4-839E-4E1B14616136\0\0\1";
        const string disk10DeviceId = @"Microsoft:353B3BE8-310C-4CF4-839E-4E1B14616136\0\0\10";

        Assert.IsFalse(VmStorageService.MatchesPhysicalDiskHostResource(slot10HostResource, disk1DeviceId));
        Assert.IsTrue(VmStorageService.MatchesPhysicalDiskHostResource(slot10HostResource, disk10DeviceId));
        Assert.IsFalse(VmStorageService.MatchesPhysicalDiskHostResource(@"D:\VMs\Plain.vhdx", disk1DeviceId));
    }
}
