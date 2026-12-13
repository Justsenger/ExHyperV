using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using R = ExHyperV.Properties.Resources;

internal static class GpuWorkflowChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        static Task<GpuDeploymentSnapshot> Yes(GpuDeploymentSession s) =>
            s.SubmitDecisionAsync(new GpuConfirmation(s.GetStatus().PendingDecision!.Id, true));
        static async Task<bool> Rejected(Func<Task> action)
        {
            try { await action(); return false; }
            catch (InvalidOperationException) { return true; }
            catch (ArgumentException) { return true; }
        }

        var noDriver = new Backend { Off = false };
        var noDriverSession = new GpuDeploymentSession(noDriver, GpuDeploymentMode.AddWithoutDrivers);
        var first = await noDriverSession.StartAsync();
        check(first.State == GpuDeploymentState.Completed && !noDriver.Calls.Contains("TurnOff") && !noDriver.Calls.Contains("Optimize")
            && noDriver.MetadataRecordedCount == 0,
            "GPU without drivers leaves a running VM running and does not write guest driver metadata");
        check(first.Steps.Select(s => s.Type).SequenceEqual([GpuDeploymentStepKind.Optimization, GpuDeploymentStepKind.Assign])
            && first.Steps.All(s => s.Status == GpuDeploymentStepStatus.Success),
            "AddWithoutDrivers uses the 2-step flow (Optimization, Assign)");
        await noDriverSession.CancelAsync();
        check(noDriver.Removed.Count == 0 && first.PendingCleanupAdapterId == null, "Cancelling a completed deployment cannot remove its GPU");
        check(await Rejected(() => noDriverSession.StartAsync()), "A session cannot be started twice");

        var windows = new Backend { Off = false };
        var session = new GpuDeploymentSession(windows);
        var pending = await session.StartAsync();
        check(pending.Steps.Select(s => s.Type).SequenceEqual([
                GpuDeploymentStepKind.PowerCheck,
                GpuDeploymentStepKind.Optimization,
                GpuDeploymentStepKind.Assign,
                GpuDeploymentStepKind.Driver]),
            "AddWithDrivers exposes the 4-step workflow");
        check(pending.PendingDecision?.Kind == GpuDecisionKind.PowerOff && !windows.Calls.Contains("TurnOff") && !windows.Calls.Contains("Assign"),
            "Running VM requires a power-off decision before assignment");
        check(pending.AllowedActions.Contains(GpuDeploymentAction.SubmitDecision) && pending.State == GpuDeploymentState.WaitingForDecision,
            "Core exposes the pending decision and allowed actions");
        var powerRequest = pending.PendingDecision!;
        check(await Rejected(() => session.SubmitDecisionAsync(new GpuConfirmation(Guid.NewGuid(), true)))
            && session.GetStatus().PendingDecision?.Id == powerRequest.Id, "A stale decision leaves the pending operation intact");
        check(await Rejected(() => session.SubmitDecisionAsync(new GpuDriverFallbackSelection(powerRequest.Id, GpuDriverFallbackAction.SkipDriver)))
            && windows.Calls.Count == 0, "A caller cannot skip power confirmation by submitting fallback input");
        var finished = await Yes(session);
        check(finished.State == GpuDeploymentState.Completed && windows.Calls.Count(c => c == "Windows") == 1
            && windows.MetadataRecordedCount == 1,
            "Power-off confirmation proceeds directly through single Windows partition sync without a second confirmation");
        check(windows.Calls.IndexOf("TurnOff") < windows.Calls.IndexOf("Assign")
            && windows.Calls.IndexOf("Assign") < windows.Calls.IndexOf("Windows"),
            "Power, assignment and driver stages preserve their order");
        check(await Rejected(() => session.SubmitDecisionAsync(new GpuConfirmation(powerRequest.Id, true))),
            "A consumed confirmation cannot be replayed");
        check(pending.State == GpuDeploymentState.WaitingForDecision
            && finished.Steps.Last().Status == GpuDeploymentStepStatus.Success,
            "Published snapshots remain unchanged after later transitions");
        check(pending.Steps is System.Collections.Generic.IList<GpuDeploymentStep> readOnlySteps && readOnlySteps.IsReadOnly
            && pending.PendingDecision!.Partitions is System.Collections.Generic.IList<GpuDeploymentPartition> readOnlyParts && readOnlyParts.IsReadOnly,
            "Step and partition collections are read-only");
        check(finished.AddedAdapterId == "new-adapter" && finished.AddedAdapterIds.SequenceEqual(["new-adapter"])
            && finished.PendingCleanupAdapterId == null, "Success keeps history but releases cleanup intent");

        var declined = new Backend { Off = false };
        var declinedSession = new GpuDeploymentSession(declined);
        var decline = await declinedSession.StartAsync();
        var declinedResult = await declinedSession.SubmitDecisionAsync(new GpuConfirmation(decline.PendingDecision!.Id, false));
        check(declinedResult.State == GpuDeploymentState.Cancelled && !declined.Calls.Contains("TurnOff") && !declined.Calls.Contains("Assign"),
            "Declining confirmation stops before the unapproved operation");

        var manual = new Backend { MultiplePartitions = true };
        var manualSession = new GpuDeploymentSession(manual);
        var selection = await manualSession.StartAsync();
        check(selection.PendingDecision?.Kind == GpuDecisionKind.SelectPartition && selection.PendingCleanupAdapterId == "new-adapter",
            "Multiple partitions pause the same deployment session");
        var selectionId = selection.PendingDecision!.Id;
        check(await Rejected(() => manualSession.SubmitDecisionAsync(new GpuPartitionSelection(selectionId, "arbitrary.vhdx")))
            && manualSession.GetStatus().PendingDecision?.Id == selectionId, "A caller cannot inject a disk path instead of an issued partition ID");
        manual.FailDrivers = true;
        var failed = await manualSession.SubmitDecisionAsync(new GpuPartitionSelection(selectionId, selection.PendingDecision.Partitions[0].Id));
        check(failed.State == GpuDeploymentState.Failed && failed.Error == "failed" && manual.Removed.SequenceEqual(["new-adapter"])
            && manual.MetadataRecordedCount == 0,
            "Selecting Windows executes sync immediately. Driver failure removes this deployment's adapter without recording metadata");

        foreach (var os in new[] { OperatingSystemType.Unknown, OperatingSystemType.EFI })
        {
            var unsupported = new GpuDeploymentSession(new Backend { Os = os });
            var choice = await unsupported.StartAsync();
            check(choice.State == GpuDeploymentState.WaitingForDecision
                && choice.PendingDecision?.Kind == GpuDecisionKind.SelectPartition
                && choice.PendingDecision?.Message == R.Msg_Gpu_NoUsableWindowsPart
                && await Rejected(() => unsupported.SubmitDecisionAsync(new GpuPartitionSelection(choice.PendingDecision!.Id, choice.PendingDecision.Partitions[0].Id))),
                "Unsupported non-OS partition cannot be reported as successful: " + os);
            await unsupported.CancelAsync();
        }
        var singleLinuxAuto = new GpuDeploymentSession(new Backend { Os = OperatingSystemType.Linux });
        var singleLinuxDecision = await singleLinuxAuto.StartAsync();
        check(singleLinuxDecision.State == GpuDeploymentState.WaitingForDecision
            && singleLinuxDecision.PendingDecision?.Kind == GpuDecisionKind.SelectLinuxBundle
            && singleLinuxDecision.PendingDecision.CanGoBack,
            "Single Linux partition automatically advances to Linux bundle source selection");
        var linuxOnline = await singleLinuxAuto.SubmitDecisionAsync(
            new GpuLinuxBundleSelection(singleLinuxDecision.PendingDecision!.Id, GpuLinuxBundleSource.Online));
        check(linuxOnline.State == GpuDeploymentState.Completed
            && linuxOnline.GuestSetupCommand == LinuxGpuPvBundleService.GuestSetupCommand
            && linuxOnline.LinuxDriverVersion == "32.0.15.6636"
            && linuxOnline.Steps.Select(s => s.Type).SequenceEqual([
                GpuDeploymentStepKind.PowerCheck,
                GpuDeploymentStepKind.Optimization,
                GpuDeploymentStepKind.Assign,
                GpuDeploymentStepKind.Driver,
                GpuDeploymentStepKind.SelectBundle,
                GpuDeploymentStepKind.DownloadBundle,
                GpuDeploymentStepKind.SynthesizeBundle,
                GpuDeploymentStepKind.MountIso]),
            "Online Linux deployment downloads, synthesizes, mounts ISO and records guest driver version");

        var encryptedSession = new GpuDeploymentSession(new Backend { BitLocker = true });
        var encrypted = await encryptedSession.StartAsync();
        string? bitlockerError = null;
        try { await encryptedSession.SubmitDecisionAsync(new GpuPartitionSelection(encrypted.PendingDecision!.Id, encrypted.PendingDecision.Partitions[0].Id)); }
        catch (ArgumentException ex) { bitlockerError = ex.Message; }
        check(bitlockerError == R.Error_Gpu_BitLocker
            && encrypted.PendingDecision?.Message == R.Msg_Gpu_BitLockerRequired,
            "Core rejects encrypted partitions and prompts to remove BitLocker first");
        var skippedResult = await encryptedSession.SubmitDecisionAsync(
            new GpuDriverFallbackSelection(encrypted.PendingDecision!.Id, GpuDriverFallbackAction.SkipDriver));
        check(skippedResult.State == GpuDeploymentState.Completed && skippedResult.IsDriverSkipped,
            "BitLocker partition selection allows SkipDriver fallback cleanly");

        var mixedLinux = new Backend { Os = OperatingSystemType.Linux, MultiplePartitions = true };
        var mixedLinuxSession = new GpuDeploymentSession(mixedLinux);
        var mixedLinuxWaiting = await mixedLinuxSession.StartAsync();
        check(mixedLinuxWaiting.PendingDecision?.Kind == GpuDecisionKind.SelectPartition
            && mixedLinuxWaiting.PendingDecision.Message == R.Msg_Gpu_SelectPartWithLinux,
            "Mixed Windows and Linux partitions prompt clearly to choose target partition");
        var mixedLinuxPick = await mixedLinuxSession.SubmitDecisionAsync(
            new GpuPartitionSelection(mixedLinuxWaiting.PendingDecision!.Id, mixedLinuxWaiting.PendingDecision.Partitions[0].Id));
        check(mixedLinuxPick.PendingDecision?.Kind == GpuDecisionKind.SelectLinuxBundle
            && mixedLinuxPick.PendingDecision.CanGoBack,
            "Choosing Linux partition enters Linux bundle selection with go-back support");
        var mixedBackToPart = await mixedLinuxSession.SubmitDecisionAsync(new GpuBackToPartitions(mixedLinuxPick.PendingDecision!.Id));
        check(mixedBackToPart.PendingDecision?.Kind == GpuDecisionKind.SelectPartition,
            "Linux bundle selection can return cleanly to partition selection");
        await mixedLinuxSession.CancelAsync();

        var mixedLinuxAndBitlocker = new Backend { Os = OperatingSystemType.Linux, BitLocker = true, ExtraWindowsPartition = false };
        var mixedAllSession = new GpuDeploymentSession(mixedLinuxAndBitlocker);
        var mixedAllWaiting = await mixedAllSession.StartAsync();
        check(mixedAllWaiting.PendingDecision?.Kind == GpuDecisionKind.SelectPartition
            && mixedAllWaiting.PendingDecision.Message == R.Msg_Gpu_LinuxAndBitLockerUnsupported,
            "Linux and BitLocker partitions without usable Windows prompt both reasons cleanly");
        await mixedAllSession.CancelAsync();

        var mountTimeBitlocker = new Backend { BitLockerAtSync = true };
        var mountTimeSession = new GpuDeploymentSession(mountTimeBitlocker);
        var mountTimeWaiting = await mountTimeSession.StartAsync();
        check(mountTimeWaiting.State == GpuDeploymentState.WaitingForDecision
            && mountTimeWaiting.PendingDecision?.Kind == GpuDecisionKind.DriverFallback,
            "BitLocker detected at Windows offline mount time falls back to DriverFallback");
        await mountTimeSession.CancelAsync();

        var invalidPartBackend = new Backend { MultiplePartitions = true, InvalidSystemPartAtSync = true };
        var invalidPartSession = new GpuDeploymentSession(invalidPartBackend);
        var invalidPartSelect = await invalidPartSession.StartAsync();
        var invalidPartFallback = await invalidPartSession.SubmitDecisionAsync(
            new GpuPartitionSelection(invalidPartSelect.PendingDecision!.Id, invalidPartSelect.PendingDecision.Partitions[0].Id));
        check(invalidPartFallback.State == GpuDeploymentState.WaitingForDecision
            && invalidPartFallback.PendingDecision?.Kind == GpuDecisionKind.DriverFallback
            && invalidPartFallback.PendingDecision.CanGoBack
            && invalidPartBackend.Removed.Count == 0,
            "Non-OS data partition detected at mount time enters DriverFallback without rolling back the GPU");
        var invalidBack = await invalidPartSession.SubmitDecisionAsync(new GpuBackToPartitions(invalidPartFallback.PendingDecision!.Id));
        check(invalidBack.State == GpuDeploymentState.WaitingForDecision
            && invalidBack.PendingDecision?.Kind == GpuDecisionKind.SelectPartition,
            "DriverFallback with multiple partitions allows going back to partition selection");
        invalidPartBackend.InvalidSystemPartAtSync = false;
        var invalidRetryDone = await invalidPartSession.SubmitDecisionAsync(
            new GpuPartitionSelection(invalidBack.PendingDecision!.Id, invalidBack.PendingDecision.Partitions[1].Id));
        check(invalidRetryDone.State == GpuDeploymentState.Completed && invalidPartBackend.MetadataRecordedCount == 1,
            "Retrying a valid partition after InvalidSystemPart completes driver sync cleanly");

        var efiPlusWindows = new Backend { IncludeEfiPartition = true };
        var efiSession = new GpuDeploymentSession(efiPlusWindows);
        var efiDone = await efiSession.StartAsync();
        check(efiDone.State == GpuDeploymentState.Completed && efiPlusWindows.Calls.Count(c => c == "Windows") == 1,
            "Single usable non-BitLocker Windows partition alongside EFI auto-proceeds without prompting");

        var multiGpu = new Backend { GpuCount = 2 };
        var multiSession = new GpuDeploymentSession(multiGpu);
        var multiDone = await multiSession.StartAsync();
        check(multiDone.State == GpuDeploymentState.Completed && multiGpu.Calls.Count(c => c == "Assign") == 2
            && multiDone.AddedAdapterIds.SequenceEqual(["new-adapter-1", "new-adapter-2"])
            && multiDone.AddedAdapterId == "new-adapter-2",
            "Multi-GPU deployment assigns every selected GPU sequentially");

        var multiPartialFail = new Backend { GpuCount = 2, FailAssignAtIndex = 1 };
        var multiFailDone = await new GpuDeploymentSession(multiPartialFail).StartAsync();
        check(multiFailDone.State == GpuDeploymentState.Failed && multiPartialFail.Removed.SequenceEqual(["new-adapter-1"]),
            "Partial multi-GPU assignment failure rolls back all previously created adapters");

        var diskChanged = new Backend { MultiplePartitions = true };
        var changedDiskSession = new GpuDeploymentSession(diskChanged);
        var diskWait = await changedDiskSession.StartAsync();
        diskChanged.DiskPath = "replacement.vhdx";
        var changedDisk = await changedDiskSession.SubmitDecisionAsync(
            new GpuPartitionSelection(diskWait.PendingDecision!.Id, diskWait.PendingDecision.Partitions[0].Id));
        check(changedDisk.State == GpuDeploymentState.Failed && !diskChanged.Calls.Contains("Windows"),
            "Changed disk identity is rejected before driver writes");

        var restarted = new Backend { MultiplePartitions = true };
        var restartSession = new GpuDeploymentSession(restarted);
        var restartWait = await restartSession.StartAsync();
        restarted.Off = false;
        var powerAgain = await restartSession.SubmitDecisionAsync(
            new GpuPartitionSelection(restartWait.PendingDecision!.Id, restartWait.PendingDecision.Partitions[0].Id));
        check(powerAgain.PendingDecision?.Kind == GpuDecisionKind.PowerOff && !restarted.Calls.Contains("Windows"),
            "VM restarted before driver injection requires renewed power-off consent");
        var completedAfterRestart = await Yes(restartSession);
        check(completedAfterRestart.State == GpuDeploymentState.Completed && restarted.Calls.Count(c => c == "Windows") == 1,
            "Power-off consent after VM restart completes the deferred Windows driver write");

        var ambiguous = new Backend { UnidentifiedAssignment = true, ConcurrentAssignment = true };
        var ambiguousSession = new GpuDeploymentSession(ambiguous);
        var ambiguousResult = await ambiguousSession.StartAsync();
        check(ambiguousResult.State == GpuDeploymentState.CleanupRequired && ambiguous.Removed.Count == 0 && !ambiguous.Calls.Contains("Windows"),
            "Ambiguous adapter ownership stops deployment without removing an unrelated adapter");
        var stillAmbiguous = await ambiguousSession.RetryCleanupAsync();
        check(stillAmbiguous.State == GpuDeploymentState.CleanupRequired && ambiguous.Removed.Count == 0,
            "Cleanup retry does not turn an unidentified assignment into an inferred owner");

        var unrelated = new Backend { FailAssignmentBeforeCreation = true, ConcurrentAssignment = true };
        var unrelatedResult = await new GpuDeploymentSession(unrelated).StartAsync();
        check(unrelatedResult.State == GpuDeploymentState.Failed && unrelated.Removed.Count == 0
            && unrelatedResult.AddedAdapterId == null && unrelated.AdapterReads == 0,
            "An assignment rejected before creation never claims another caller's new adapter");

        var overlapping = new Backend { ConcurrentAssignment = true, FailDrivers = true, MultiplePartitions = true };
        var overlappingSession = new GpuDeploymentSession(overlapping);
        var overlappingPending = await overlappingSession.StartAsync();
        check(overlappingPending.State == GpuDeploymentState.WaitingForDecision && overlapping.AdapterReads == 0,
            "An exact creation receipt remains usable when another caller adds an adapter concurrently");
        var overlappingFailure = await overlappingSession.SubmitDecisionAsync(
            new GpuPartitionSelection(overlappingPending.PendingDecision!.Id, overlappingPending.PendingDecision.Partitions[0].Id));
        check(overlappingFailure.State == GpuDeploymentState.Failed
            && overlapping.Removed.SequenceEqual(["new-adapter"]),
            "Failure cleans only the receipt's adapter and preserves the concurrent adapter");

        var partialAssignment = new Backend { FailAssignmentAfterCreation = true, ConcurrentAssignment = true };
        var partialAssignmentResult = await new GpuDeploymentSession(partialAssignment).StartAsync();
        check(partialAssignmentResult.State == GpuDeploymentState.Failed
            && partialAssignment.Removed.SequenceEqual(["new-adapter"]),
            "A failed assignment retains its exact created identity for cleanup");

        var thrownAssignment = new Backend { ThrowAssignment = true, ConcurrentAssignment = true };
        var thrownSession = new GpuDeploymentSession(thrownAssignment);
        var thrownResult = await thrownSession.StartAsync();
        check(thrownResult.State == GpuDeploymentState.CleanupRequired && thrownAssignment.Removed.Count == 0
            && (await thrownSession.RetryCleanupAsync()).State == GpuDeploymentState.CleanupRequired,
            "An exception without a creation receipt never authorizes cleanup, including on retry");

        var incompleteReceipt = new Backend { OmitCreatedIdentity = true };
        var incompleteResult = await new GpuDeploymentSession(incompleteReceipt).StartAsync();
        check(incompleteResult.State == GpuDeploymentState.CleanupRequired && incompleteReceipt.Removed.Count == 0,
            "Successful assignment without a created identity is not treated as clean success");

        var unfinishedAssignment = new Backend { OutcomeUnknown = true };
        var unfinishedResult = await new GpuDeploymentSession(unfinishedAssignment).StartAsync();
        check(unfinishedResult.State == GpuDeploymentState.CleanupRequired && unfinishedAssignment.Removed.Count == 0
            && unfinishedResult.PendingCleanupAdapterId == "new-adapter",
            "A known adapter is not removed while the creating operation may still be running");

        var changed = new Backend { TargetChanged = true };
        var rejected = await new GpuDeploymentSession(changed).StartAsync();
        check(rejected.State == GpuDeploymentState.Failed && changed.Calls.Count == 0, "Changed VM identity is rejected before any action");

        var single = new Backend { IncludeEfiPartition = true };
        var singleUpdate = new GpuDeploymentSession(single, GpuDeploymentMode.UpdateDrivers);
        var progress = new List<GpuDeploymentSnapshot>();
        single.WindowsPause = () =>
        {
            check(singleUpdate.GetStatus().Steps.Last().Name == R.Task_Gpu_Driver,
                "The installation title is published before Windows sync emits its first log");
            return Task.CompletedTask;
        };
        var singleResult = await singleUpdate.StartAsync(progress.Add);
        check(singleResult.State == GpuDeploymentState.Completed
            && progress.Any(s => s.Steps.Last().Name == R.Task_Gpu_DetectPartition
                && s.Steps.Last().Status == GpuDeploymentStepStatus.Running)
            && progress.All(s => s.Steps.Last().Name != R.Task_Gpu_SelectPartition && s.PendingDecision == null),
            "Driver-only update detects the sole Windows partition without prompting for selection");

        var update = new Backend { FailDrivers = true, MultiplePartitions = true };
        var updateSession = new GpuDeploymentSession(update, GpuDeploymentMode.UpdateDrivers);
        var updating = await updateSession.StartAsync();
        check(updating.PendingDecision?.Kind == GpuDecisionKind.SelectPartition
            && updating.Steps.Last().Name == R.Task_Gpu_SelectPartition,
            "Multiple systems show the selection title while waiting for input");
        await updateSession.SubmitDecisionAsync(new GpuPartitionSelection(updating.PendingDecision!.Id, updating.PendingDecision.Partitions[0].Id));
        check(updating.Steps.Select(s => s.Type).SequenceEqual([GpuDeploymentStepKind.PowerCheck, GpuDeploymentStepKind.Driver])
            && !update.Calls.Contains("Assign") && update.Removed.Count == 0, "Driver-only update neither adds nor rolls back an existing GPU");

        var linux = new Backend { Os = OperatingSystemType.Linux, GpuCount = 2, FailNextBundleOnce = true };
        var linuxSession = new GpuDeploymentSession(linux);
        var linuxPending = await linuxSession.StartAsync();
        check(linuxPending.PendingDecision?.Kind == GpuDecisionKind.SelectLinuxBundle
            && linuxPending.PendingDecision.CanGoBack,
            "Linux VM proceeds cleanly to Linux bundle source selection with multi-GPU support");
        check(await Rejected(() => linuxSession.SubmitDecisionAsync(new GpuLinuxBundleSelection(linuxPending.PendingDecision!.Id, GpuLinuxBundleSource.LocalFile, @"C:\not-a-zip.txt"))),
            "Non-.zip local bundle path is rejected cleanly");
        var recoveredPause = await linuxSession.SubmitDecisionAsync(
            new GpuLinuxBundleSelection(linuxPending.PendingDecision!.Id, GpuLinuxBundleSource.LocalFile, @"C:\dummy\bad-once.zip"));
        check(recoveredPause.State == GpuDeploymentState.WaitingForDecision
            && recoveredPause.PendingDecision?.Kind == GpuDecisionKind.SelectLinuxBundle
            && !string.IsNullOrWhiteSpace(recoveredPause.BundleError)
            && linux.Removed.Count == 0,
            "Recoverable Linux bundle error returns to bundle selection without removing GPU adapters");
        var linuxLocalDone = await linuxSession.SubmitDecisionAsync(
            new GpuLinuxBundleSelection(recoveredPause.PendingDecision!.Id, GpuLinuxBundleSource.LocalFile, @"C:\dummy\linuxpv-bundle.zip"));
        check(linuxLocalDone.State == GpuDeploymentState.Completed
            && linux.MetadataRecordedCount == 1
            && linuxLocalDone.GuestSetupCommand == LinuxGpuPvBundleService.GuestSetupCommand
            && linuxLocalDone.Steps.Select(s => s.Type).SequenceEqual([
                GpuDeploymentStepKind.PowerCheck,
                GpuDeploymentStepKind.Optimization,
                GpuDeploymentStepKind.Assign,
                GpuDeploymentStepKind.Driver,
                GpuDeploymentStepKind.SelectBundle,
                GpuDeploymentStepKind.SynthesizeBundle,
                GpuDeploymentStepKind.MountIso]),
            "Retry with valid local bundle skips download step, synthesizes ISO, mounts disc and records metadata");

        var assigned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelBackend = new Backend { ConcurrentAssignment = true, AssignPause = async () => { assigned.SetResult(); await release.Task; } };
        var cancelSession = new GpuDeploymentSession(cancelBackend);
        var running = cancelSession.StartAsync();
        await assigned.Task.WaitAsync(TimeSpan.FromSeconds(10));
        check(cancelSession.GetStatus().State == GpuDeploymentState.Running, "Polling state remains available during a native call");
        var cancelling = cancelSession.CancelAsync();
        check(!cancelling.IsCompleted, "Cancellation waits for active assignment to identify its cleanup target");
        release.SetResult();
        var cancelled = await running;
        await cancelling;
        check(cancelled.State == GpuDeploymentState.Cancelled && !cancelBackend.Calls.Contains("Windows")
            && cancelBackend.Removed.SequenceEqual(["new-adapter"]), "Cancellation skips later stages and cleans the exact adapter once");

        var cleanup = new Backend { FailRemoval = true, ConcurrentAssignment = true, MultiplePartitions = true };
        var cleanupSession = new GpuDeploymentSession(cleanup);
        await cleanupSession.StartAsync();
        var dirty = await cleanupSession.CancelAsync();
        check(dirty.State == GpuDeploymentState.CleanupRequired && dirty.PendingCleanupAdapterId == "new-adapter"
            && dirty.CleanupError != null && dirty.PendingDecision == null, "Failed cancellation retains its cleanup target and exposes the failure");
        cleanup.FailRemoval = false;
        var clean = await cleanupSession.RetryCleanupAsync();
        check(clean.State == GpuDeploymentState.Cancelled && clean.PendingCleanupAdapterId == null && cleanup.Calls.Count(c => c == "Assign") == 1,
            "Retry performs cleanup only and never repeats assignment");

        var manuallyCleaned = new Backend { FailRemoval = true, MultiplePartitions = true };
        var manualCleanupSession = new GpuDeploymentSession(manuallyCleaned);
        await manualCleanupSession.StartAsync();
        await manualCleanupSession.CancelAsync();
        manuallyCleaned.FailRemoval = false;
        await manuallyCleaned.RemoveAsync("new-adapter");
        int removals = manuallyCleaned.Removed.Count;
        var reconciled = await manualCleanupSession.RetryCleanupAsync();
        check(reconciled.State == GpuDeploymentState.Cancelled && manuallyCleaned.Removed.Count == removals,
            "Cleanup retry recognizes an already-removed target without issuing another removal");

        var callbackBackend = new Backend();
        var callbackSession = new GpuDeploymentSession(callbackBackend, GpuDeploymentMode.AddWithoutDrivers);
        var callbackResult = await callbackSession.StartAsync(_ => throw new InvalidOperationException("UI gone"));
        check(callbackResult.State == GpuDeploymentState.Completed && callbackBackend.Removed.Count == 0,
            "A presentation callback failure cannot derail native deployment");

        var concurrent = new Backend { MultiplePartitions = true };
        var concurrentSession = new GpuDeploymentSession(concurrent);
        var concurrentPending = await concurrentSession.StartAsync();
        var enter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        concurrent.WindowsPause = async () => { enter.SetResult(); await finish.Task; };
        var same = new GpuPartitionSelection(concurrentPending.PendingDecision!.Id, concurrentPending.PendingDecision.Partitions[0].Id);
        var one = concurrentSession.SubmitDecisionAsync(same);
        await enter.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var two = Rejected(() => concurrentSession.SubmitDecisionAsync(same));
        finish.SetResult();
        await one;
        check(await two && concurrent.Calls.Count(c => c == "Windows") == 1,
            "Concurrent duplicate submissions execute the native operation exactly once");

        var cancelledByProgress = new Backend();
        var progressSession = new GpuDeploymentSession(cancelledByProgress);
        var progressResult = await progressSession.StartAsync(s =>
        {
            if (s.Steps.Any(step => step.Type == GpuDeploymentStepKind.Assign && step.Status == GpuDeploymentStepStatus.Running))
                progressSession.RequestCancellation();
        });
        check(progressResult.State == GpuDeploymentState.Cancelled && !cancelledByProgress.Calls.Contains("Assign"),
            "Cancellation from a progress callback prevents the next native action");

        // ISO filesystem selection checks (< 4 GiB hybrid ISO9660+UDF, >= 4 GiB UDF-only)
        check(!IsoBuilderService.ShouldUseUdfOnly(1024, 1024),
            "ISO builder keeps ISO9660+UDF compatibility below 4 GiB");
        check(IsoBuilderService.ShouldUseUdfOnly(4L * 1024 * 1024 * 1024, 1024),
            "ISO builder switches to pure UDF when total payload reaches 4 GiB");
        check(IsoBuilderService.ShouldUseUdfOnly(1024, 4L * 1024 * 1024 * 1024),
            "ISO builder switches to pure UDF when a single file reaches 4 GiB");

        // Guest driver metadata parsing & assignment update flag checks
        string gpuKey = VmMetadataService.NormalizeGpuDriverKey(@"\\?\pci#ven_10de&dev_2684#4&123#{86e0d1e0-8089-11d0-9ce4-08003e301f73}");
        check(gpuKey == VmMetadataService.NormalizeGpuDriverKey(@"PCI\VEN_10DE&DEV_2684\4&123"),
            "VmMetadataService GPU driver key normalization matches device instance ID normalization");
        var metaMap = VmMetadataService.ParseGpuDriversMap(new Dictionary<string, string>
        {
            [VmMetadataService.GpuDriversKey] = $"{{\"{gpuKey}\":\"32.0.15.6094\"}}"
        });
        var hostGpu = new HostGpuInfo
        {
            InstanceId = @"PCI\VEN_10DE&DEV_2684\4&123",
            Name = "GPU",
            Manu = "NVIDIA",
            DriverVersion = "32.0.15.7200"
        };
        var updatedAssignments = VmGpuService.BuildGpuAssignments([("a1", @"PCI\VEN_10DE&DEV_2684\4&123")], [hostGpu], metaMap);
        check(updatedAssignments[0].GuestDriverVersion == "32.0.15.6094" && updatedAssignments[0].HasDriverUpdate,
            "BuildGpuAssignments marks HasDriverUpdate when guest version differs from host driver version");
        var matchingMap = VmMetadataService.ParseGpuDriversMap(new Dictionary<string, string>
        {
            [VmMetadataService.GpuDriversKey] = $"{{\"{gpuKey}\":\"32.0.15.7200\"}}"
        });
        var upToDateAssignments = VmGpuService.BuildGpuAssignments([("a1", @"PCI\VEN_10DE&DEV_2684\4&123")], [hostGpu], matchingMap);
        check(upToDateAssignments[0].GuestDriverVersion == "32.0.15.7200" && !upToDateAssignments[0].HasDriverUpdate,
            "BuildGpuAssignments clears HasDriverUpdate when guest and host driver versions match");

        // P0 #1 & #2: ReconcileAsync clears unidentifiedAssignment when confirmed failed with 0 adapters
        var reconZero = new Backend
        {
            UnidentifiedAssignment = true,
            CustomReconcile = () => new GpuAssignmentAttempt(ApiResponse.Fail("no adapter created", kind: ApiErrorKind.OperationFailed))
        };
        var reconZeroSession = new GpuDeploymentSession(reconZero);
        var reconZeroStart = await reconZeroSession.StartAsync();
        check(reconZeroStart.State == GpuDeploymentState.CleanupRequired
            && reconZeroStart.AllowedActions.Contains(GpuDeploymentAction.Reconcile)
            && !reconZeroStart.AllowedActions.Contains(GpuDeploymentAction.RetryCleanup),
            "Unidentified assignment exposes Reconcile and blocks blind RetryCleanup");
        var reconZeroAfter = await reconZeroSession.ReconcileAsync();
        check(reconZeroAfter.State == GpuDeploymentState.Failed
            && !reconZeroAfter.OutcomeUnknown
            && !reconZeroAfter.AllowedActions.Contains(GpuDeploymentAction.Reconcile),
            "ReconcileAsync confirmed failure with 0 adapters clears CleanupRequired on single-GPU deployment");

        // Multi-GPU batch: GPU #2 unidentified -> ReconcileAsync confirms 0 created -> RetryCleanup removes GPU #1
        var reconMulti = new Backend
        {
            GpuCount = 2,
            UnidentifiedAssignmentAtIndex = 1,
            CustomReconcile = () => new GpuAssignmentAttempt(ApiResponse.Fail("second adapter not created", kind: ApiErrorKind.OperationFailed))
        };
        var reconMultiSession = new GpuDeploymentSession(reconMulti);
        var reconMultiStart = await reconMultiSession.StartAsync();
        check(reconMultiStart.State == GpuDeploymentState.CleanupRequired
            && reconMultiStart.AllowedActions.Contains(GpuDeploymentAction.Reconcile)
            && !reconMultiStart.AllowedActions.Contains(GpuDeploymentAction.RetryCleanup),
            "Multi-GPU unidentified assignment requires Reconcile before RetryCleanup");
        var reconMultiAfter = await reconMultiSession.ReconcileAsync();
        check(reconMultiAfter.State == GpuDeploymentState.CleanupRequired
            && reconMultiAfter.AllowedActions.Contains(GpuDeploymentAction.RetryCleanup)
            && !reconMultiAfter.AllowedActions.Contains(GpuDeploymentAction.Reconcile),
            "Multi-GPU ReconcileAsync confirmed 0 created unlocks RetryCleanup for earlier GPU");
        var reconMultiCleaned = await reconMultiSession.RetryCleanupAsync();
        check(reconMultiCleaned.State == GpuDeploymentState.Failed
            && reconMulti.Removed.SequenceEqual(["new-adapter-1"]),
            "RetryCleanup removes confirmed earlier GPU after second GPU reconciles empty");

        // P0 #9: AttachTransientObserver delivers snapshots during SubmitDecisionAsync and stops after Dispose
        var obsBackend = new Backend { Off = false };
        var obsSession = new GpuDeploymentSession(obsBackend);
        var obsPending = await obsSession.StartAsync();
        var observed = new List<GpuDeploymentSnapshot>();
        using (var sub = obsSession.AttachTransientObserver(s => observed.Add(s)))
        {
            await obsSession.SubmitDecisionAsync(new GpuConfirmation(obsPending.PendingDecision!.Id, true));
        }
        int countAfterDispose = observed.Count;
        await obsSession.CancelAsync();
        check(countAfterDispose > 0 && observed.Last().State == GpuDeploymentState.Completed
            && observed.Count == countAfterDispose,
            "AttachTransientObserver streams snapshots during SubmitDecisionAsync and detaches on Dispose");

        // Linux RecordGuestDriverVersionsAsync failure fails MountIso step instead of reporting Success
        var linuxMetaFail = new Backend { Os = OperatingSystemType.Linux, FailRecordMetadata = true };
        var linuxMetaSession = new GpuDeploymentSession(linuxMetaFail);
        var linuxMetaPending = await linuxMetaSession.StartAsync();
        var linuxMetaResult = await linuxMetaSession.SubmitDecisionAsync(
            new GpuLinuxBundleSelection(linuxMetaPending.PendingDecision!.Id, GpuLinuxBundleSource.Online));
        var mountStep = linuxMetaResult.Steps.Single(s => s.Type == GpuDeploymentStepKind.MountIso);
        check(linuxMetaResult.State == GpuDeploymentState.Failed && mountStep.Status == GpuDeploymentStepStatus.Failed,
            "Linux metadata write failure marks MountIso step Failed rather than Success");

        // Plan B: Tier-2 closure blocker pauses for explicit confirmation and retries with full fallback on acceptance.
        var fullFallbackBackend = new Backend { RequireFullFallback = true };
        var fullFallbackSession = new GpuDeploymentSession(fullFallbackBackend);
        var fullFallbackWait = await fullFallbackSession.StartAsync();
        check(fullFallbackWait.State == GpuDeploymentState.WaitingForDecision
            && fullFallbackWait.PendingDecision?.Kind == GpuDecisionKind.DriverFallback
            && fullFallbackWait.PendingDecision.AllowFullRepositoryFallback
            && fullFallbackWait.PendingDecision.AllowSkipDriver
            && !fullFallbackWait.PendingDecision.CanGoBack
            && fullFallbackWait.PendingDecision.FallbackReasonCode == "DEPENDENCY_AMBIGUOUS"
            && fullFallbackWait.PendingDecision.Message == R.Gpu_ConfirmFullDriverFallback
            && fullFallbackBackend.Removed.Count == 0,
            "Tier-2 closure blocker pauses in DriverFallback with AllowFullRepositoryFallback and AllowSkipDriver");
        var fullFallbackDone = await fullFallbackSession.SubmitDecisionAsync(
            new GpuDriverFallbackSelection(fullFallbackWait.PendingDecision!.Id, GpuDriverFallbackAction.FullRepositoryFallback));
        check(fullFallbackDone.State == GpuDeploymentState.Completed
            && fullFallbackBackend.WindowsFullFallbackCalls == 1
            && fullFallbackBackend.MetadataRecordedCount == 1,
            "Confirming FullRepositoryFallback retries Windows driver sync with full fallback and completes");

        // Plan B: UpdateDrivers hides SkipDriver and rejects it while allowing FullRepositoryFallback.
        var updateFallbackBackend = new Backend { RequireFullFallback = true };
        var updateFallbackSession = new GpuDeploymentSession(updateFallbackBackend, GpuDeploymentMode.UpdateDrivers);
        var updateFallbackWait = await updateFallbackSession.StartAsync();
        check(updateFallbackWait.State == GpuDeploymentState.WaitingForDecision
            && updateFallbackWait.PendingDecision?.Kind == GpuDecisionKind.DriverFallback
            && updateFallbackWait.PendingDecision.AllowFullRepositoryFallback
            && !updateFallbackWait.PendingDecision.AllowSkipDriver,
            "UpdateDrivers full fallback exposes Continue without AllowSkipDriver");
        check(await Rejected(() => updateFallbackSession.SubmitDecisionAsync(
                new GpuDriverFallbackSelection(updateFallbackWait.PendingDecision!.Id, GpuDriverFallbackAction.SkipDriver))),
            "UpdateDrivers rejects SkipDriver when AllowSkipDriver is false");
        var updateFallbackDone = await updateFallbackSession.SubmitDecisionAsync(
            new GpuDriverFallbackSelection(updateFallbackWait.PendingDecision!.Id, GpuDriverFallbackAction.FullRepositoryFallback));
        check(updateFallbackDone.State == GpuDeploymentState.Completed && updateFallbackBackend.WindowsFullFallbackCalls == 1,
            "UpdateDrivers completes after confirming FullRepositoryFallback");

        // Plan B: BitLocker fallback rejects FullRepositoryFallback because AllowFullRepositoryFallback is false.
        var bitLockerRejectFull = new Backend { BitLockerAtSync = true };
        var bitLockerRejectSession = new GpuDeploymentSession(bitLockerRejectFull);
        var bitLockerWait = await bitLockerRejectSession.StartAsync();
        check(bitLockerWait.PendingDecision?.Kind == GpuDecisionKind.DriverFallback
            && !bitLockerWait.PendingDecision.AllowFullRepositoryFallback,
            "Mount-time BitLocker fallback does not allow FullRepositoryFallback");
        check(await Rejected(() => bitLockerRejectSession.SubmitDecisionAsync(
                new GpuDriverFallbackSelection(bitLockerWait.PendingDecision!.Id, GpuDriverFallbackAction.FullRepositoryFallback))),
            "Submitting FullRepositoryFallback on BitLocker DriverFallback is rejected");
        await bitLockerRejectSession.CancelAsync();

        // Plan B: VM restarted while waiting for full-fallback confirmation still preserves full fallback after renewed power-off.
        var powerRaceFallback = new Backend { RequireFullFallback = true };
        var powerRaceSession = new GpuDeploymentSession(powerRaceFallback);
        var powerRaceWait = await powerRaceSession.StartAsync();
        powerRaceFallback.Off = false;
        var powerRacePrompt = await powerRaceSession.SubmitDecisionAsync(
            new GpuDriverFallbackSelection(powerRaceWait.PendingDecision!.Id, GpuDriverFallbackAction.FullRepositoryFallback));
        check(powerRacePrompt.PendingDecision?.Kind == GpuDecisionKind.PowerOff,
            "Accepting FullRepositoryFallback on a restarted VM re-prompts PowerOff first");
        var powerRaceDone = await Yes(powerRaceSession);
        check(powerRaceDone.State == GpuDeploymentState.Completed && powerRaceFallback.WindowsFullFallbackCalls == 1,
            "Renewed power-off consent preserves approved FullRepositoryFallback");
    }

    internal sealed class Backend : IGpuDeploymentBackend
    {
        public List<string> Calls { get; } = new();
        public List<string> Removed { get; } = new();
        public int GpuCount { get; set; } = 1;
        public int FailAssignAtIndex { get; set; } = -1;
        public int UnidentifiedAssignmentAtIndex { get; set; } = -1;
        public int MetadataRecordedCount { get; private set; }
        public bool FailDrivers, FailRecordMetadata, MultiplePartitions, IncludeEfiPartition, UnidentifiedAssignment, TargetChanged, FailRemoval, BitLocker, BitLockerAtSync, InvalidSystemPartAtSync, RequireFullFallback;
        public int WindowsFullFallbackCalls { get; private set; }
        public bool FailNextBundleOnce;
        public bool ExtraWindowsPartition { get; set; } = true;
        public bool ConcurrentAssignment, FailAssignmentBeforeCreation, FailAssignmentAfterCreation, ThrowAssignment;
        public bool OmitCreatedIdentity, OutcomeUnknown;
        public int AdapterReads;
        public bool Off = true;
        public OperatingSystemType Os = OperatingSystemType.Windows;
        public string DiskPath = "owned.vhdx";
        public Func<Task>? AssignPause, WindowsPause;
        private readonly HashSet<string> assignedIds = new(StringComparer.OrdinalIgnoreCase);
        private bool unrelatedAssigned;
        internal bool ReconciliationComplete;
        internal Func<GpuAssignmentAttempt>? CustomReconcile;

        public Task<GpuAssignmentAttempt> ReconcileAssignmentAsync() => Task.FromResult(
            CustomReconcile != null
                ? CustomReconcile()
                : ReconciliationComplete
                    ? new GpuAssignmentAttempt(ApiResponse.Ok(), "new-adapter")
                    : new GpuAssignmentAttempt(ApiResponse.Fail("controlled-pending", kind: ApiErrorKind.OutcomeUnknown), OwnershipUncertain: true));
        public Task VerifyTargetAsync() => TargetChanged ? Task.FromException(new InvalidOperationException("changed")) : Task.CompletedTask;
        public Task PrepareHostAsync() { Calls.Add("Prepare"); return Task.CompletedTask; }
        public Task<bool> CheckConfigurationAsync() => Task.FromResult(false);
        public Task<(bool IsOff, string State)> IsPoweredOffAsync() => Task.FromResult((Off, Off ? "Off" : "Running"));
        public Task PowerAsync(string action) { Calls.Add(action); Off = action == "TurnOff"; return Task.CompletedTask; }
        public Task<bool> OptimizeAsync() { Calls.Add("Optimize"); return Task.FromResult(true); }
        public Task<(bool Success, List<(string Id, string InstancePath)> Adapters)> GetAdaptersAsync()
        {
            AdapterReads++;
            var entries = new List<(string, string)> { ("existing", "gpu") };
            foreach (string id in assignedIds) entries.Add((id, "gpu"));
            if (unrelatedAssigned) entries.Add(("unrelated-new-adapter", "gpu"));
            return Task.FromResult((true, entries));
        }
        public Task<GpuAssignmentAttempt> AssignAsync() => AssignAtAsync(0);
        public async Task<GpuAssignmentAttempt> AssignAtAsync(int index)
        {
            Calls.Add("Assign");
            string createdId = GpuCount == 1 ? "new-adapter" : $"new-adapter-{index + 1}";
            bool failThis = FailAssignmentBeforeCreation || (FailAssignAtIndex >= 0 && index == FailAssignAtIndex);
            if (!failThis) assignedIds.Add(createdId);
            unrelatedAssigned = ConcurrentAssignment;
            if (AssignPause != null) await AssignPause();
            if (ThrowAssignment) throw new InvalidOperationException("assignment receipt lost");
            if (failThis) return new(ApiResponse.Fail("assignment rejected"));
            if (UnidentifiedAssignment || (UnidentifiedAssignmentAtIndex >= 0 && index == UnidentifiedAssignmentAtIndex))
                return new(ApiResponse.Fail("assignment identity unknown"), OwnershipUncertain: true);
            if (OutcomeUnknown) return new(ApiResponse.Fail("job status unknown"), createdId, true);
            return new(FailAssignmentAfterCreation ? ApiResponse.Fail("post-create verification failed") : ApiResponse.Ok(),
                OmitCreatedIdentity ? null : createdId);
        }
        public Task<bool> RemoveAsync(string id)
        {
            Removed.Add(id);
            if (!FailRemoval) assignedIds.Remove(id);
            return Task.FromResult(!FailRemoval);
        }
        public Task<List<DiskPartitionInfo>> GetPartitionsAsync()
        {
            if (!Off) throw new InvalidOperationException("Cannot mount a running guest disk");
            var parts = new List<DiskPartitionInfo> { new(1, 1024, Os, "OS") { DiskPath = DiskPath, IsBitLocker = BitLocker } };
            if (IncludeEfiPartition) parts.Add(new(0, 100, OperatingSystemType.EFI, "EFI") { DiskPath = DiskPath });
            if (MultiplePartitions) parts.Add(new(2, 1024, OperatingSystemType.Windows, "OS") { DiskPath = DiskPath });
            else if (Os == OperatingSystemType.Linux && BitLocker && !ExtraWindowsPartition)
                parts.Add(new(2, 1024, OperatingSystemType.Windows, "OS") { DiskPath = DiskPath, IsBitLocker = true });
            return Task.FromResult(parts);
        }
        public async Task<(bool Success, string Message)> SyncWindowsAsync(DiskPartitionInfo partition, Action<string> log)
        {
            var outcome = await SyncWindowsExAsync(partition, log, allowFullRepositoryFallback: false);
            return (outcome.Success, outcome.Message);
        }
        public async Task<GpuWindowsSyncOutcome> SyncWindowsExAsync(DiskPartitionInfo partition, Action<string> log, bool allowFullRepositoryFallback)
        {
            Calls.Add("Windows");
            if (allowFullRepositoryFallback) WindowsFullFallbackCalls++;
            if (WindowsPause != null) await WindowsPause();
            if (BitLockerAtSync) return new(false, R.Error_Gpu_BitLocker);
            if (InvalidSystemPartAtSync) return new(false, string.Format(R.Error_Gpu_InvalidSystemPart, @"Z:\"));
            if (RequireFullFallback && !allowFullRepositoryFallback)
                return new(false, "[GPU DriverStore] DEPENDENCY_AMBIGUOUS: ambiguous", RequiresFullFallback: true, FallbackReasonCode: "DEPENDENCY_AMBIGUOUS");
            return new(!FailDrivers, FailDrivers ? "failed" : "OK");
        }
        public Task RecordGuestDriverVersionsAsync()
        {
            if (FailRecordMetadata)
                return Task.FromException(new InvalidOperationException("metadata write failed"));
            MetadataRecordedCount++;
            return Task.CompletedTask;
        }
        public string? GetPrimaryDriverVersion() => "32.0.15.6636";
        public Task<string> DownloadLinuxBundleAsync(Action<int, string> progress, CancellationToken cancellationToken)
        {
            Calls.Add("LinuxDownload");
            progress(50, "Downloading 50%");
            progress(100, "Downloading 100%");
            return Task.FromResult(@"C:\cache\linuxpv-bundle-v0.1.1.zip");
        }
        public Task<string> SynthesizeLinuxIsoAsync(string? bundlePath, Action<int, string> progress, CancellationToken cancellationToken)
        {
            Calls.Add("LinuxSynthesize");
            if (FailNextBundleOnce)
            {
                FailNextBundleOnce = false;
                throw new LinuxBundleException("Controlled invalid bundle error");
            }
            progress(100, "Synthesizing 100%");
            return Task.FromResult(@"C:\vms\exhyperv-gpupv.iso");
        }
        public Task MountLinuxIsoAsync(string isoPath, CancellationToken cancellationToken)
        {
            Calls.Add("LinuxMountIso");
            return Task.CompletedTask;
        }
    }
}
