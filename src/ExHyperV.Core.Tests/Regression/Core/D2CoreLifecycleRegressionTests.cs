using System.IO;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Properties;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class D2CoreLifecycleRegressionTests
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan BlockedCheck = TimeSpan.FromMilliseconds(150);

    [TestMethod]
    [DataRow(true, false, false)]
    [DataRow(true, true, true)]
    [DataRow(false, false, true)]
    public async Task PcieDirectTransferRequiresOfflineDataDisksOnlyWhenLeavingHost(
        bool leavingHost, bool isOffline, bool canTransfer)
    {
        var disk = CreateControllerDisk(isOffline);
        int transfers = 0, offlineWrites = 0, restores = 0;
        var backend = new PcieControllerDiskBackend(
            _ => Task.FromResult(ApiResponse<List<ControllerDisk>>.Ok([disk])),
            (_, _) => { offlineWrites++; return Task.FromResult(ApiResponse.Ok()); },
            _ => { restores++; return Task.FromResult(ApiResponse.Ok()); });

        var result = await PcieControllerDiskOperation.ExecuteAsync(Guid.NewGuid().ToString(), expected: null,
            offlineApproved: false, leavingHost: leavingHost,
            transfer: () => { transfers++; return Task.FromResult(ApiResponse.Ok()); }, backend: backend);

        Assert.AreEqual(canTransfer, result.Success, result.Error);
        if (!canTransfer)
        {
            Assert.AreEqual(ApiErrorKind.Conflict, result.ErrorKind);
            Assert.AreEqual(SR.Pcie_OfflineDisksChanged, result.Error);
        }
        Assert.AreEqual(canTransfer ? 1 : 0, transfers);
        Assert.AreEqual(0, offlineWrites);
        Assert.AreEqual(0, restores);
    }

    [TestMethod]
    public async Task PcieDirectTransferRejectsDiskThatComesOnlineBeforeTransfer()
    {
        var disk = CreateControllerDisk(isOffline: true);
        int reads = 0, transfers = 0;
        var backend = new PcieControllerDiskBackend(
            _ => Task.FromResult(ApiResponse<List<ControllerDisk>>.Ok(
                [++reads < 3 ? disk : disk with { IsOffline = false }])),
            (_, _) => throw new AssertFailedException("Unexpected offlining."),
            _ => throw new AssertFailedException("Unexpected restore."));

        var result = await PcieControllerDiskOperation.ExecuteAsync(Guid.NewGuid().ToString(), expected: null,
            offlineApproved: false, leavingHost: true,
            transfer: () => { transfers++; return Task.FromResult(ApiResponse.Ok()); }, backend: backend);

        Assert.AreEqual(ApiErrorKind.Conflict, result.ErrorKind);
        Assert.AreEqual(SR.Pcie_OfflineDisksChanged, result.Error);
        Assert.AreEqual(0, transfers);
    }

    [TestMethod]
    public async Task ClassicAffinitySaveWaitsForProcessorSettingsWriter()
    {
        Guid vmId = Guid.NewGuid();
        var holding = NewSignal();
        var release = NewSignal();
        var entered = NewSignal();
        var writer = HoldVmWriteLockAsync(vmId, holding, release);
        Task<ApiResponse<CpuAffinityService.SaveResult>> save;
        try
        {
            await holding.Task.WaitAsync(Deadline);
            save = CpuAffinityService.RunClassicAffinitySaveAsync(vmId, () =>
            {
                HostResourceLock.AssertHeld("CpuAffinity:HcsGroups");
                HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(vmId));
                entered.SetResult();
                return Task.FromResult(new CpuAffinityService.SaveResult(CpuAffinityService.SaveStatus.Applied, true));
            });
            Assert.AreNotSame(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(BlockedCheck)),
                "The affinity transaction must wait for the VM write lock.");
        }
        finally { release.TrySetResult(); }

        Assert.IsTrue((await writer.WaitAsync(Deadline)).Success);
        var result = await save.WaitAsync(Deadline);
        Assert.IsTrue(result.HasData, result.Error);
        Assert.IsTrue(result.Data!.MetadataSaved);
        Assert.IsTrue(entered.Task.IsCompletedSuccessfully);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task PcieTransferWaitsForBootSettingsWriterAndLocksEveryInvolvedVm(bool twoVms)
    {
        var ids = new[] { Guid.NewGuid(), Guid.NewGuid() }.OrderBy(VmSettingsWriteLock.Resource, StringComparer.Ordinal).ToArray();
        Guid target = ids[1], source = ids[0];
        string controller = Guid.NewGuid().ToString();
        var disk = CreateControllerDisk(isOffline: true);
        var backend = new PcieControllerDiskBackend(
            _ => Task.FromResult(ApiResponse<List<ControllerDisk>>.Ok([disk])),
            (_, _) => throw new AssertFailedException("Unexpected offlining."),
            _ => throw new AssertFailedException("Unexpected restore."));
        var holding = NewSignal();
        var release = NewSignal();
        var transferRequested = NewSignal();
        var entered = NewSignal();
        var writer = HoldVmWriteLockAsync(target, holding, release);
        Task<ApiResponse> transfer;
        try
        {
            await holding.Task.WaitAsync(Deadline);
            transfer = PcieControllerDiskOperation.ExecuteAsync(controller, expected: null, offlineApproved: false,
                leavingHost: !twoVms, transfer: () =>
                {
                    transferRequested.SetResult();
                    return HostPcieService.RunVmTransferAsync(target.ToString("B"),
                        twoVms ? source.ToString("D") : HostPcieService.HostKey, () =>
                        {
                            HostResourceLock.AssertHeld(PcieControllerDiskOperation.Resource(controller));
                            HostResourceLock.AssertHeld(HostDiskResource.Disk(disk.Number));
                            HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(target));
                            if (twoVms) HostResourceLock.AssertHeld(VmSettingsWriteLock.Resource(source));
                            entered.SetResult();
                            return Task.FromResult(ApiResponse.Ok());
                        });
                }, backend: backend);
            await transferRequested.Task.WaitAsync(Deadline);
            Assert.AreNotSame(entered.Task, await Task.WhenAny(entered.Task, Task.Delay(BlockedCheck)));
        }
        finally { release.TrySetResult(); }

        Assert.IsTrue((await writer.WaitAsync(Deadline)).Success);
        var result = await transfer.WaitAsync(Deadline);
        Assert.IsTrue(result.Success, result.Error);
        Assert.IsTrue(entered.Task.IsCompletedSuccessfully);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task MemoryTimeoutOnlyRestoresNumaAfterObservedVmmsRestart(bool serviceStopped)
    {
        var before = new VmMemorySettings { Startup = 4096 };
        var selection = SettingsSelection<VmMemorySettings>.Capture(
            new VmMemorySettings { DynamicMemoryEnabled = true }, [nameof(VmMemorySettings.DynamicMemoryEnabled)]);
        var timeout = WmiJobWaiter.Unknown("Synthetic memory job timeout", exception: new TimeoutException())
            .WithDiagnostic(CoreErrorCode.OperationTimedOut);
        int stateReads = 0, starts = 0, probes = 0, memoryReads = 0, numaWrites = 0;
        var backend = new VmmsServiceRecovery.Backend
        {
            QueryState = () => ++stateReads == 1 && serviceStopped ? VmmsServiceState.Stopped : VmmsServiceState.Running,
            StartService = () => { starts++; return 0; },
            ClearWmiCache = () => { },
            ProbeHyperVWmi = () => { probes++; return true; },
            SleepMs = _ => { }
        };
        var result = await VmMemoryService.CompleteMemoryWriteFailureAsync(Guid.NewGuid(), before, selection, timeout,
            numaDisabled: true, steps: [OperationStepResult.From("Memory", timeout)], recoveryBackend: backend,
            readMemory: _ =>
            {
                memoryReads++;
                return Task.FromResult(ApiResponse<VmSettingsSnapshot<VmMemorySettings>>.Ok(
                    new(before, new Dictionary<string, VmQueryValueState>(), settings => settings.Clone())));
            },
            setVirtualNuma: (_, enabled) =>
            {
                Assert.IsTrue(enabled);
                numaWrites++;
                return Task.FromResult(ApiResponse.Ok());
            });

        int expectedRecoveryCalls = serviceStopped ? 1 : 0;
        Assert.AreEqual(expectedRecoveryCalls, starts);
        Assert.AreEqual(expectedRecoveryCalls, probes);
        Assert.AreEqual(expectedRecoveryCalls, memoryReads);
        Assert.AreEqual(expectedRecoveryCalls, numaWrites);
        Assert.AreEqual(serviceStopped ? ApiErrorKind.OperationFailed : ApiErrorKind.OutcomeUnknown, result.ErrorKind);
        if (!serviceStopped)
        {
            Assert.AreEqual(CoreErrorCode.OperationTimedOut, result.DiagnosticCode);
            Assert.AreEqual(OperationStepState.OutcomeUnknown, result.Steps.Single().State);
        }
    }

    [TestMethod]
    [DoNotParallelize]
    public async Task EtwGlobalStopWaitsForNativeStartAndStopsTheRegisteredSessionOnce()
    {
        var nativeStarting = NewSignal();
        var allowStartToReturn = NewSignal();
        IntPtr startProperties = IntPtr.Zero, stopProperties = IntPtr.Zero;
        ulong stoppedSession = 0;
        int stops = 0;
        using var trace = new HostCpuEtwNative.RealTimeKernelThreadTrace("controlled-etw", 1, 1,
            (out ulong session, string _, IntPtr properties) =>
            {
                startProperties = properties;
                nativeStarting.SetResult();
                allowStartToReturn.Task.WaitAsync(Deadline).GetAwaiter().GetResult();
                session = 51;
                return 0;
            },
            (session, _, properties) =>
            {
                stoppedSession = session;
                stopProperties = properties;
                Interlocked.Increment(ref stops);
                return 0;
            });
        var start = Task.Run(trace.Initialize);
        Task stop;
        try
        {
            await nativeStarting.Task.WaitAsync(Deadline);
            stop = Task.Run(HostCpuEtwNative.StopAllActiveTraces);
            Assert.IsTrue(await Task.Run(() => SpinWait.SpinUntil(() => trace.IsStopping, Deadline)));
            Assert.IsFalse(stop.IsCompleted);
            Assert.AreEqual(0, Volatile.Read(ref stops));
        }
        finally { allowStartToReturn.TrySetResult(); }

        await stop.WaitAsync(Deadline);
        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => start.WaitAsync(Deadline));
        HostCpuEtwNative.StopAllActiveTraces();
        Assert.AreEqual(1, stops);
        Assert.AreEqual(51UL, stoppedSession);
        Assert.AreNotEqual(IntPtr.Zero, startProperties);
        Assert.AreEqual(startProperties, stopProperties);
    }

    [TestMethod]
    public async Task ConcurrentImportConflictCannotCleanWinningDirectory()
    {
        string parent = Directory.CreateTempSubdirectory("ExHyperV-D2-Import-").FullName;
        string target = Path.Combine(parent, "imported-vm");
        string disk = Path.Combine(target, "winner.vhdx");
        var start = NewSignal();
        var written = NewSignal();
        var firstReady = NewSignal();
        var secondReady = NewSignal();
        var attemptsFinished = NewSignal();
        int attempts = 0;
        try
        {
            var first = AttemptImportAsync(firstReady);
            var second = AttemptImportAsync(secondReady);
            await Task.WhenAll(firstReady.Task, secondReady.Task).WaitAsync(Deadline);
            start.SetResult();
            var results = await Task.WhenAll(first, second).WaitAsync(Deadline);

            CollectionAssert.AreEquivalent(new[] { ApiErrorKind.None, ApiErrorKind.Conflict }, results);
            Assert.IsTrue(Directory.Exists(target));
            Assert.AreEqual("winning import", File.ReadAllText(disk));
        }
        finally
        {
            start.TrySetResult();
            if (Directory.Exists(target))
            {
                File.Delete(disk);
                Directory.Delete(target);
            }
            Directory.Delete(parent);
        }

        async Task<ApiErrorKind> AttemptImportAsync(TaskCompletionSource ready)
        {
            var session = new VmImportSession
            {
                SourcePath = "synthetic-source", SourceKind = VmImportSourceKind.Folder,
                PlacementMode = VmImportPlacementMode.HostDirectories
            };
            ready.SetResult();
            await start.Task;
            ApiErrorKind outcome = ApiErrorKind.None;
            try { VmImportService.CreateOwnedTargetDirectory(target, session.OwnedCreatedPaths); }
            catch (CoreOperationException error) { outcome = error.Result.ErrorKind; }
            if (Interlocked.Increment(ref attempts) == 2) attemptsFinished.SetResult();
            await attemptsFinished.Task.WaitAsync(Deadline);
            if (outcome != ApiErrorKind.None)
            {
                await written.Task.WaitAsync(Deadline);
                await session.DisposeAsync();
                Assert.AreEqual(VmImportCleanupState.Completed, session.CleanupState);
                return outcome;
            }
            File.WriteAllText(disk, "winning import");
            written.TrySetResult();
            return ApiErrorKind.None;
        }
    }

    [TestMethod]
    public async Task ImportRollbackKeepsUntrackedFilesInOwnedDirectory()
    {
        string parent = Directory.CreateTempSubdirectory("ExHyperV-D2-Import-").FullName;
        string target = Path.Combine(parent, "imported-vm");
        string copied = Path.Combine(target, "copied.vhdx");
        string unrelated = Path.Combine(target, "unrelated.vhdx");
        try
        {
            var owned = new List<string>();
            VmImportService.CreateOwnedTargetDirectory(target, owned);
            File.WriteAllText(copied, "import file");
            owned.Add(copied);
            File.WriteAllText(unrelated, "another caller's file");

            var remaining = await VmImportService.CleanupCreatedPathsAsync(owned);

            CollectionAssert.AreEqual(new[] { target }, remaining.ToArray());
            Assert.IsFalse(File.Exists(copied));
            Assert.AreEqual("another caller's file", File.ReadAllText(unrelated));
        }
        finally
        {
            if (Directory.Exists(target))
            {
                File.Delete(copied);
                File.Delete(unrelated);
                Directory.Delete(target);
            }
            Directory.Delete(parent);
        }
    }

    [TestMethod]
    public async Task GpuRecoveryRejectsImageRemountedUnderAnotherDiskNumberAfterUnknownDetach()
    {
        const string path = "controlled.vhdx";
        var journal = new GpuRecoveryJournal();
        int currentNumber = 41;
        var detachedNumbers = new List<int>();
        WmiOperationReceipt? detach = null;
        var record = GpuDiskRecovery.RegisterImageMount(journal, path, "test-image",
            () => Task.FromResult(ApiResponse<HostDiskService.ImageState>.Ok(new(true, currentNumber))),
            () => Task.FromResult(ApiResponse.Ok()), number =>
            {
                detachedNumbers.Add(number);
                detach = WmiOperationCapture.Start("DetachVirtualHardDisk", path, WmiScope.HyperV, null);
                var unknown = WmiJobWaiter.Unknown("Synthetic detach timeout");
                Assert.IsNotNull(detach);
                detach.Complete(unknown);
                return Task.FromResult(unknown);
            });
        record(new(path, true, 41, true, ""));

        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, (await journal.RetryAsync()).ErrorKind);
        currentNumber = 42;
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, (await journal.RetryAsync()).ErrorKind);
        detach!.Complete(ApiResponse.Ok());
        var conflict = await journal.RetryAsync();

        Assert.AreEqual(ApiErrorKind.Conflict, conflict.ErrorKind);
        Assert.AreEqual(SR.Gpu_MountedImageIdentityChanged, conflict.Error);
        CollectionAssert.AreEqual(new[] { 41 }, detachedNumbers);
    }

    [TestMethod]
    public async Task GpuRecoveryCannotClaimMountWithoutOwnedAttachRecord()
    {
        var journal = new GpuRecoveryJournal();
        int dismounts = 0;
        var record = GpuDiskRecovery.RegisterImageMount(journal, "controlled.vhdx", "test-image",
            () => Task.FromResult(ApiResponse<HostDiskService.ImageState>.Ok(new(true, 42))),
            () => Task.FromResult(ApiResponse.Ok()), _ => { dismounts++; return Task.FromResult(ApiResponse.Ok()); });
        record(new("controlled.vhdx", null, null, false, "Synthetic attach timeout"));

        var result = await journal.RetryAsync();

        Assert.AreEqual(ApiErrorKind.Conflict, result.ErrorKind);
        Assert.AreEqual(0, dismounts);
    }

    [TestMethod]
    [DataRow("Save", 0, 0)]
    [DataRow("Apply", 1, 0)]
    [DataRow("Start", 1, 1)]
    [DataRow("RestoreStart", 1, 1)]
    public async Task CheckpointUnknownStepStopsPowerAndGpuCompensation(string unknownStep, int applies, int starts)
    {
        int stateReads = 0, saves = 0, applyCalls = 0, startCalls = 0, reattaches = 0;
        var unknown = WmiJobWaiter.Unknown($"Synthetic {unknownStep} timeout");
        var result = await VmCheckpointService.ExecuteApplySnapshotAsync(new(
            () => Task.FromResult(ApiResponse<ushort>.Ok(++stateReads == 1 ? (ushort)2 : (ushort)6)),
            action =>
            {
                if (action == VmPowerAction.Save)
                {
                    saves++;
                    return Task.FromResult(unknownStep == "Save" ? unknown : ApiResponse.Ok());
                }
                Assert.AreEqual(VmPowerAction.Start, action);
                startCalls++;
                return Task.FromResult(unknown);
            },
            () =>
            {
                applyCalls++;
                return Task.FromResult(unknownStep switch
                {
                    "Apply" => unknown,
                    "RestoreStart" => ApiResponse.Fail("Synthetic apply failure", kind: ApiErrorKind.OperationFailed),
                    _ => ApiResponse.Ok()
                });
            },
            _ => Task.CompletedTask,
            () => Task.FromResult(ApiResponse<int>.Ok(1)),
            _ => { reattaches++; return Task.FromResult(ApiResponse.Ok()); }));

        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
        Assert.AreEqual(unknown.Error, result.Error);
        Assert.AreEqual(1, saves);
        Assert.AreEqual(applies, applyCalls);
        Assert.AreEqual(starts, startCalls);
        Assert.AreEqual(0, reattaches);
        Assert.AreEqual("DetachGpuPartitions", result.Steps[0].Name);
        Assert.AreEqual(unknownStep, result.Steps[^1].Name);
        Assert.AreEqual(OperationStepState.OutcomeUnknown, result.Steps[^1].State);
    }

    [TestMethod]
    public async Task LinuxIsoMountTimeoutKeepsNewGpuAdapterForReconciliation()
    {
        var backend = new LinuxIsoBackend();
        var session = new GpuDeploymentSession(backend);
        var pending = await session.StartAsync();
        Assert.AreEqual(GpuDecisionKind.SelectLinuxBundle, pending.PendingDecision!.Kind);
        var result = await session.SubmitDecisionAsync(
            new GpuLinuxBundleSelection(pending.PendingDecision.Id, GpuLinuxBundleSource.Online));

        Assert.AreEqual(1, backend.MountWrites);
        Assert.IsTrue(result.OutcomeUnknown);
        Assert.AreEqual(GpuDeploymentState.CleanupRequired, result.State);
        Assert.AreEqual("test-adapter", result.PendingCleanupAdapterId);
        Assert.IsFalse(result.AllowedActions.Contains(GpuDeploymentAction.RetryCleanup));
        Assert.AreEqual(0, backend.Removals);
    }

    [TestMethod]
    public async Task UnknownInstallBootOrderWritePersistsAndBlocksMediaCleanup()
    {
        var journal = NewInstallJournal();
        string? saved = null;
        void Save(InstallJournal value) => saved = JsonSerializer.Serialize(value, InstallJson.Default.InstallJournal);
        var timeout = WmiJobWaiter.Unknown("Synthetic firmware write timeout");
        var error = await Assert.ThrowsExactlyAsync<OperationOutcomeUnknownException>(() =>
            WindowsUnattendedInstallService.ApplyInstallBootAndRecordAsync(journal, () =>
            {
                Assert.IsNotNull(saved);
                Assert.IsTrue(JsonSerializer.Deserialize(saved, InstallJson.Default.InstallJournal)!.BootOrderPending);
                return Task.FromResult(timeout);
            }, Save));

        Assert.AreSame(timeout, error.Result);
        var recovered = JsonSerializer.Deserialize(saved!, InstallJson.Default.InstallJournal)!;
        var status = await WindowsUnattendedInstallService.RecoverAsync(recovered, true,
            _ => throw new AssertFailedException("No cold boot was submitted."), Save,
            _ => throw new AssertFailedException("Unknown firmware write must retain the media."));
        Assert.IsTrue(recovered.ExitRequested);
        Assert.IsFalse(status.ColdBootStarted);
        Assert.AreEqual(WindowsInstallPhase.OutcomeUnknown, status.Phase);
        Assert.IsFalse(status.AnswerIsoDeleted);
    }

    [TestMethod]
    [DataRow(false, true, false)]
    [DataRow(true, false, false)]
    [DataRow(true, true, true)]
    public async Task UnconfirmedInstallColdBootRequiresDefinitiveFailureBeforeExitCleanup(
        bool powerRejected, bool isOff, bool mayCleanup)
    {
        var journal = NewInstallJournal();
        journal.ColdBootStarted = true;
        journal.PowerOnRejected = powerRejected;
        journal.Phase = WindowsInstallPhase.OutcomeUnknown;
        int cleanups = 0, saves = 0, powerReads = 0;
        var status = await WindowsUnattendedInstallService.RecoverAsync(journal, true,
            _ => Task.FromResult(false), _ => saves++,
            j => { cleanups++; j.Phase = WindowsInstallPhase.Exited; return Task.CompletedTask; },
            () => { powerReads++; return Task.FromResult(isOff); });

        Assert.IsTrue(journal.ExitRequested);
        Assert.AreEqual(1, saves);
        Assert.AreEqual(powerRejected ? 1 : 0, powerReads);
        Assert.AreEqual(mayCleanup ? 1 : 0, cleanups);
        Assert.AreEqual(mayCleanup ? WindowsInstallPhase.Exited : WindowsInstallPhase.OutcomeUnknown, status.Phase);
        Assert.AreEqual("Pending", status.SystemDvd);
        Assert.IsFalse(status.AnswerIsoDeleted);
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static Task<ApiResponse> HoldVmWriteLockAsync(Guid vmId, TaskCompletionSource holding, TaskCompletionSource release) =>
        VmSettingsWriteLock.RunAsync(vmId, async () =>
        {
            holding.SetResult();
            await release.Task.WaitAsync(Deadline);
            return ApiResponse.Ok();
        });

    private static ControllerDisk CreateControllerDisk(bool isOffline)
    {
        int number = Random.Shared.Next(10000, int.MaxValue);
        return new(number, "controlled data disk", false, false, isOffline)
        {
            Snapshot = new(number, Guid.NewGuid().ToString(), "disk-test", 4096, isOffline, false, false, false)
        };
    }

    private static InstallJournal NewInstallJournal() => new()
    {
        Disk = new(Guid.NewGuid(), 2, "target.vhdx", "file-id", 10, "digest"),
        System = new("setup.iso", "file", "device", "media", "empty"),
        RunToken = Guid.NewGuid()
    };

    private sealed class LinuxIsoBackend : IGpuDeploymentBackend
    {
        private readonly GpuRecoveryJournal recovery = new();
        private bool assigned;

        internal int MountWrites { get; private set; }
        internal int Removals { get; private set; }
        public bool HasRecovery => recovery.HasRecords;
        public Task VerifyTargetAsync() => Task.CompletedTask;
        public Task PrepareHostAsync() => Task.CompletedTask;
        public Task<bool> CheckConfigurationAsync() => Task.FromResult(true);
        public Task<(bool IsOff, string State)> IsPoweredOffAsync() => Task.FromResult((true, "Off"));
        public Task PowerAsync(string action) => throw new AssertFailedException("Unexpected power change.");
        public Task<bool> OptimizeAsync() => Task.FromResult(true);
        public Task<(bool Success, List<(string Id, string InstancePath)> Adapters)> GetAdaptersAsync() =>
            Task.FromResult<(bool, List<(string, string)>)>((true, assigned ? [("test-adapter", "gpu")] : []));
        public Task<GpuAssignmentAttempt> AssignAsync()
        {
            assigned = true;
            return Task.FromResult(new GpuAssignmentAttempt(ApiResponse.Ok(), "test-adapter"));
        }
        public Task<bool> RemoveAsync(string adapterId)
        {
            Removals++;
            assigned = false;
            return Task.FromResult(true);
        }
        public Task<List<DiskPartitionInfo>> GetPartitionsAsync() => Task.FromResult<List<DiskPartitionInfo>>(
            [new(1, 1024, OperatingSystemType.Linux, "OS") { DiskPath = "linux.vhdx" }]);
        public Task<(bool Success, string Message)> SyncWindowsAsync(DiskPartitionInfo partition, Action<string> log) =>
            throw new AssertFailedException("Unexpected Windows deployment.");
        public Task<string> DownloadLinuxBundleAsync(Action<int, string> progress, CancellationToken cancellationToken) =>
            Task.FromResult("controlled.zip");
        public Task<string> SynthesizeLinuxIsoAsync(string? bundlePath, Action<int, string> progress, CancellationToken cancellationToken) =>
            Task.FromResult(@"C:\vm\exhyperv-gpupv.iso");
        public Task MountLinuxIsoAsync(string isoPath, CancellationToken cancellationToken) =>
            recovery.RunAsync("LinuxMountIso", async () =>
            {
                await LinuxGpuPvRuntimeService.MountIsoCoreAsync(Guid.NewGuid(), isoPath,
                    _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(
                        [new() { DriveType = "DvdDrive", DiskType = "Virtual", PathOrDiskNumber = @"C:\old\exhyperv-gpupv.iso" }])),
                    (_, _, _) =>
                    {
                        MountWrites++;
                        return Task.FromResult(WmiJobWaiter.Unknown("Synthetic ISO attachment timeout"));
                    });
                return true;
            });
    }
}
