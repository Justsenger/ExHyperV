using System.ComponentModel;
using System.IO;
using ExHyperV.Models;
using ExHyperV.Properties;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class D2StorageSafetyRegressionTests
{
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private const long DiskSize = 64L << 20;

    [TestMethod]
    public async Task PurgeDisk_RechecksReferencesAfterWaitingForStorageConfiguration()
    {
        var candidate = PurgeCandidate();
        Assert.IsTrue(StringComparer.Ordinal.Compare(candidate.Identity, VmStorageService.StorageConfigurationLock) < 0);
        var retained = new HashSet<string>();
        var attachmentStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishAttachment = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool isAttached = false;
        var attach = VmStorageService.WithStorageConfigurationLock(async () =>
        {
            attachmentStarted.SetResult();
            await finishAttachment.Task.WaitAsync(LockTimeout);
            isAttached = true;
            return ApiResponse.Ok();
        });

        Task<ApiResponse> purge;
        try
        {
            await attachmentStarted.Task.WaitAsync(LockTimeout);
            purge = VmDeleteService.DeletePurgeDiskAsync(candidate, retained,
                () =>
                {
                    HostResourceLock.AssertHeld(candidate.Identity);
                    HostResourceLock.AssertHeld(VmStorageService.StorageConfigurationLock);
                    Assert.IsTrue(isAttached);
                    return Task.FromResult(ApiResponse<List<string>>.Ok([candidate.Path]));
                },
                _ => Task.FromResult(ApiResponse<string?>.Empty()),
                _ => ApiResponse<string>.Ok(candidate.Identity),
                _ => throw new AssertFailedException("The newly attached disk must be retained."));
        }
        finally { finishAttachment.TrySetResult(); }

        Assert.IsTrue((await attach.WaitAsync(LockTimeout)).Success);
        var result = await purge.WaitAsync(LockTimeout);
        Assert.IsTrue(result.Success, result.Error);
        CollectionAssert.AreEqual(new[] { candidate.Path }, retained.ToArray());
    }

    [TestMethod]
    public async Task PurgeDisk_HoldsStorageConfigurationThroughFileDeletion()
    {
        var candidate = PurgeCandidate();
        var deleting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishDeletion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool fileExists = true;
        var purge = VmDeleteService.DeletePurgeDiskAsync(candidate, new HashSet<string>(),
            () =>
            {
                HostResourceLock.AssertHeld(VmStorageService.StorageConfigurationLock);
                return Task.FromResult(ApiResponse<List<string>>.Ok([]));
            },
            _ => Task.FromResult(ApiResponse<string?>.Empty()),
            _ => ApiResponse<string>.Ok(candidate.Identity),
            async file =>
            {
                Assert.AreEqual(candidate, file);
                HostResourceLock.AssertHeld(candidate.Identity);
                HostResourceLock.AssertHeld(VmStorageService.StorageConfigurationLock);
                deleting.SetResult();
                await finishDeletion.Task.WaitAsync(LockTimeout);
                fileExists = false;
                return ApiResponse.Ok();
            });

        Task<ApiResponse> attach;
        try
        {
            await deleting.Task.WaitAsync(LockTimeout);
            attach = VmStorageService.WithStorageConfigurationLock(() =>
                Task.FromResult(fileExists ? ApiResponse.Ok() : ApiResponse.Fail("Media missing", kind: ApiErrorKind.NotFound)));
        }
        finally { finishDeletion.TrySetResult(); }

        Assert.IsTrue((await purge.WaitAsync(LockTimeout)).Success);
        Assert.AreEqual(ApiErrorKind.NotFound, (await attach.WaitAsync(LockTimeout)).ErrorKind);
    }

    [TestMethod]
    [DataRow(true, "absolute")]
    [DataRow(false, "absolute")]
    [DataRow(true, "neither")]
    [DataRow(false, "neither")]
    [DataRow(true, "both")]
    [DataRow(false, "both")]
    [DataRow(true, "no linkage")]
    [DataRow(false, "no linkage")]
    public void BinaryParentFallback_RejectsMismatchedOrAmbiguousParents(bool vhdx, string matchingLocators)
    {
        var directory = Directory.CreateTempSubdirectory("exhyperv-d2-parent-");
        try
        {
            string extension = vhdx ? ".vhdx" : ".vhd";
            string relativeName = "parent" + extension;
            string childPath = Path.Combine(directory.FullName, "child" + extension);
            string relativePath = Path.Combine(directory.FullName, relativeName);
            string absolutePath = Path.Combine(directory.CreateSubdirectory("original").FullName, relativeName);
            Guid linkage = Guid.NewGuid();
            Guid relativeId = matchingLocators == "both" ? linkage : Guid.NewGuid();
            Guid absoluteId = matchingLocators is "absolute" or "both" ? linkage : Guid.NewGuid();
            Guid? childLinkage = matchingLocators == "no linkage" ? null : linkage;

            if (vhdx)
            {
                DiskSettingsReaderTests.WriteMinimalVhdx(relativePath, DiskSize, false, false, null, null, dataWriteGuid: relativeId);
                DiskSettingsReaderTests.WriteMinimalVhdx(absolutePath, DiskSize, false, false, null, null, dataWriteGuid: absoluteId);
                DiskSettingsReaderTests.WriteMinimalVhdx(childPath, DiskSize, true, false, relativeName, absolutePath, parentLinkage: childLinkage);
            }
            else
            {
                DiskSettingsReaderTests.WriteMinimalVhd(relativePath, DiskSize, 2, null, null, uniqueId: relativeId);
                DiskSettingsReaderTests.WriteMinimalVhd(absolutePath, DiskSize, 2, null, null, uniqueId: absoluteId);
                DiskSettingsReaderTests.WriteMinimalVhd(childPath, DiskSize, 4, relativeName, absolutePath, parentUniqueId: childLinkage);
            }

            string? expectedPath = matchingLocators == "absolute" ? absolutePath : null;
            Assert.IsTrue(VirtualDiskLinkage.TryReadBinaryMetadata(childPath, out var metadata));
            Assert.AreEqual(expectedPath, metadata.ParentPath);

            // Force the sharing-violation fallback independently of VirtDisk and the host's Hyper-V installation.
            using var reader = new VirtualDiskMetadataReader(_ => throw new Win32Exception(32));
            Assert.AreEqual((extension, DiskSize, "Differencing"), reader.ReadGeometry(childPath));
            Assert.IsNull(reader.ReadParentPath(absolutePath));
            if (expectedPath != null)
            {
                Assert.AreEqual(expectedPath, reader.ReadParentLocator(childPath));
                Assert.AreEqual(expectedPath, reader.ReadParentPath(childPath));
            }
            else
            {
                Assert.AreEqual(32, Assert.ThrowsExactly<Win32Exception>(() => reader.ReadParentLocator(childPath)).NativeErrorCode);
                Assert.AreEqual(32, Assert.ThrowsExactly<Win32Exception>(() => reader.ReadParentPath(childPath)).NativeErrorCode);
            }
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    public async Task DeleteAttachedMediaFile_RejectsFileThatAppearedAfterQuery()
    {
        var directory = Directory.CreateTempSubdirectory("exhyperv-d2-media-");
        try
        {
            Guid vmId = Guid.NewGuid();
            string path = Path.Combine(directory.FullName, "media.iso");
            var media = Resource("media", 31, "slot", "Microsoft:Hyper-V:Virtual CD/DVD Disk", [path]);
            var selection = new VmStorageSelection(vmId, Controller(),
                Resource("slot", 16, "controller", "Microsoft:Hyper-V:Synthetic DVD Drive", []), [media]);
            var drive = new VmStorageAttachment
            {
                DriveType = "DvdDrive",
                DiskType = "Virtual",
                ControllerType = "SCSI",
                PathOrDiskNumber = path
            };
            drive.AttachSelection(selection);
            VmStorageService.ReadAttachmentMetadata(drive);
            Assert.AreEqual(VmDiskMetadataState.Missing, drive.MetadataState);
            Assert.IsNull(drive.MediaFileToken);
            Assert.IsTrue(selection.IsValid);
            Assert.AreEqual(selection.Token, drive.SelectionToken);
            File.WriteAllText(path, "Replacement media");

            int queries = 0;
            int writes = 0;
            using var querySource = WmiApi.UseQuerySource((_, _) => { queries++; return new(); });
            using var invokeSource = WmiApi.UseInvokeSource((_, _, _) => new(_ => null, () =>
            {
                writes++;
                return Task.FromResult(ApiResponse.Ok());
            }));
            var result = await VmStorageService.DeleteAttachedMediaFileAsync(vmId, drive);

            Assert.AreEqual(ApiErrorKind.Conflict, result.ErrorKind);
            Assert.AreEqual(SR.Storage_MediaFileReplacedSinceQuery, result.Error);
            Assert.AreEqual(0, queries);
            Assert.AreEqual(0, writes);
            Assert.AreSame(selection, drive.Selection);
            Assert.AreEqual(path, drive.PathOrDiskNumber);
            Assert.AreEqual("Replacement media", File.ReadAllText(path));
        }
        finally { directory.Delete(recursive: true); }
    }

    [TestMethod]
    [DataRow("SetAttributes")]
    [DataRow("Online")]
    public async Task RemoveSelectedDrive_BlocksReplacementDiskAtWmiSubmission(string blockedMethod)
    {
        Guid vmId = Guid.NewGuid();
        var original = new HostDiskSnapshot(314159, "ORIGINAL", "SERIAL", DiskSize, true, true, false, false);
        var replacement = original with { UniqueId = "REPLACEMENT" };
        var slot = Resource("slot", 17, "controller", "Microsoft:Hyper-V:Physical Disk Drive", ["physical-disk"]);
        var drive = new VmStorageAttachment
        {
            DriveType = "HardDisk",
            DiskType = "Physical",
            ControllerType = "SCSI",
            DiskNumber = original.Number
        };
        drive.AttachSelection(new VmStorageSelection(vmId, Controller(), slot, [], original));

        var lookedUp = new List<string>();
        var invoked = new List<string>();
        using var wmi = WmiApi.UseInvokeSource((wql, method, scope) =>
        {
            Assert.AreEqual(WmiScope.Storage, scope);
            Assert.AreEqual($"SELECT * FROM MSFT_Disk WHERE Number = {original.Number}", wql);
            lookedUp.Add(method);
            var target = method == blockedMethod ? replacement : original;
            return new(property => property switch
            {
                "Number" => target.Number,
                "UniqueId" => target.UniqueId,
                "SerialNumber" => target.SerialNumber,
                "Size" => target.SizeBytes,
                _ => throw new AssertFailedException("Unexpected property: " + property)
            }, () =>
            {
                invoked.Add(method);
                return Task.FromResult(ApiResponse.Ok());
            });
        });
        string? removedPath = null;
        int reads = 0;
        var result = await HostDiskService.WithDiskLockAsync(original.Number, () =>
            VmStorageService.RemoveSelectedDriveCoreAsync(vmId, drive,
                _ =>
                {
                    reads++;
                    return Task.FromResult(ApiResponse<HostDiskSnapshot>.Ok(original));
                },
                () => Task.FromResult(ApiResponse<int>.Ok(3)),
                () => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(removedPath == null ? [drive] : [])),
                path =>
                {
                    removedPath = path;
                    return Task.FromResult(ApiResponse.Ok());
                }));

        bool onlineBlocked = blockedMethod == "Online";
        Assert.AreEqual(slot.ObjectPath, removedPath);
        Assert.AreEqual(onlineBlocked ? 3 : 2, reads);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
        Assert.AreEqual(SR.HostStorage_SelectedDiskIdentityChanged, result.Error);
        CollectionAssert.AreEqual(onlineBlocked ? new[] { "SetAttributes", "Online" } : new[] { "SetAttributes" }, lookedUp);
        CollectionAssert.AreEqual(onlineBlocked ? new[] { "SetAttributes" } : Array.Empty<string>(), invoked);
    }

    private static VmPurgeDiskFile PurgeCandidate()
    {
        string name = Guid.NewGuid().ToString("N");
        return new(Path.Combine(Path.GetTempPath(), name + ".vhdx"), "0:image:" + name);
    }

    private static VmStorageResourceIdentity Controller() =>
        Resource("controller", 6, "config", "Microsoft:Hyper-V:Synthetic SCSI Controller", []);

    private static VmStorageResourceIdentity Resource(string id, int type, string parent, string subType, string[] paths) =>
        new(id, $"Msvm_ResourceAllocationSettingData.InstanceID=\"{id}\"", type, parent, "0", subType, paths);
}
