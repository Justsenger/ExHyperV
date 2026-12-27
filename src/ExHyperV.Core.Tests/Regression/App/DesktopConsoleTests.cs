using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ExHyperV.App;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.ConsoleIpc;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed partial class DesktopConsoleTests
{
    [TestMethod]
    public unsafe void WaveHeaderStaysOwnedUntilUnprepareSucceeds()
    {
        nint header = (nint)NativeMemory.AllocZeroed(32);
        nint unplugged = (nint)NativeMemory.AllocZeroed(32);
        nint original = header;
        try
        {
            Assert.IsFalse(ConsoleWaveBuffers.TryReleaseHeader(ref header, 33));
            Assert.IsFalse(ConsoleWaveBuffers.DriverReleased(33));
            Assert.AreEqual(original, header);
            Assert.IsTrue(ConsoleWaveBuffers.TryReleaseHeader(ref header, 0));
            Assert.AreEqual((nint)0, header);
            Assert.IsTrue(ConsoleWaveBuffers.TryReleaseHeader(ref unplugged, 6));
            Assert.AreEqual((nint)0, unplugged);
        }
        finally
        {
            NativeMemory.Free((void*)header);
            NativeMemory.Free((void*)unplugged);
        }
    }

    [TestMethod]
    public unsafe void ReadbackReleasesBothReferencesAfterRenderWorkerStops()
    {
        using var worker = new ConsoleRenderWorker();
        var renderGate = new Lock();
        var gateBox = new System.Runtime.CompilerServices.StrongBox<Lock>(renderGate);
        var gateHandle = GCHandle.Alloc(gateBox);
        nint* vtable = stackalloc nint[3];
        vtable[2] = (nint)(delegate* unmanaged[Stdcall]<nint, uint>)&OnReadbackRelease;
        nint* context = stackalloc nint[] { (nint)vtable, GCHandle.ToIntPtr(gateHandle), 0, 0 };
        nint* texture = stackalloc nint[] { (nint)vtable, GCHandle.ToIntPtr(gateHandle), 0, 0 };
        try
        {
            using var readback = new ConsoleSwapChainRenderer.Readback((nint)context, (nint)texture, 1, 1, renderGate,
                () => throw new InvalidOperationException("A disposed readback must skip mapping."));
            worker.Dispose();

            readback.Dispose();
            readback.Dispose();

            Assert.AreEqual((nint)1, context[2]);
            Assert.AreEqual((nint)1, texture[2]);
            Assert.AreEqual((nint)1, context[3]);
            Assert.AreEqual((nint)1, texture[3]);
            Assert.IsNull(readback.Read());
        }
        finally
        {
            gateHandle.Free();
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static unsafe uint OnReadbackRelease(nint instance)
    {
        nint* reference = (nint*)instance;
        var gate = ((System.Runtime.CompilerServices.StrongBox<Lock>)GCHandle.FromIntPtr(reference[1]).Target!).Value!;
        reference[2]++;
        reference[3] = gate.IsHeldByCurrentThread ? 1 : 0;
        return 0;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void MailboxCompletionOutlivesStoppedReader(bool complete)
    {
        using var section = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view = section.CreateViewAccessor();
        using var ready = new AutoResetEvent(false);
        using var ack = new AutoResetEvent(false);
        using var map = new Microsoft.Win32.SafeHandles.SafeFileHandle(section.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var notify = new Microsoft.Win32.SafeHandles.SafeFileHandle(ready.SafeWaitHandle.DangerousGetHandle(), false);
        using var released = new Microsoft.Win32.SafeHandles.SafeFileHandle(ack.SafeWaitHandle.DangerousGetHandle(), false);
        var mailbox = new ConsoleGpuMailbox(map, notify, released);
        using var token = mailbox.RetainCompletion(9);
        mailbox.MarkInFlight(9);
        Assert.AreEqual(9L, view.ReadInt64(5 * sizeof(long)));
        mailbox.Stop();
        mailbox.Read(1, (_, _) => Assert.Fail(), () => { });
        if (complete) token.Complete();
        else token.Abandon();
        token.Complete();
        Assert.AreEqual(complete ? 9L : 0L, view.ReadInt64(4 * sizeof(long)));
        Assert.AreEqual(complete, ack.WaitOne(0));
        Assert.IsFalse(ack.WaitOne(0));
    }

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, true)]
    public void MailboxReportsResizePendingOnlyForRolloverMarker(int marker, bool expectedResize)
    {
        using var section = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view = section.CreateViewAccessor();
        using var ready = new AutoResetEvent(false);
        using var ack = new AutoResetEvent(false);
        using var map = new Microsoft.Win32.SafeHandles.SafeFileHandle(section.SafeMemoryMappedFileHandle.DangerousGetHandle(), false);
        using var notify = new Microsoft.Win32.SafeHandles.SafeFileHandle(ready.SafeWaitHandle.DangerousGetHandle(), false);
        using var released = new Microsoft.Win32.SafeHandles.SafeFileHandle(ack.SafeWaitHandle.DangerousGetHandle(), false);
        var mailbox = new ConsoleGpuMailbox(map, notify, released);
        view.Write(28, marker);
        ready.Set();
        bool? reported = null;
        mailbox.Read(1, (_, _) => Assert.Fail(), resize => reported = resize);
        Assert.AreEqual(expectedResize, reported);
    }

    [TestMethod]
    public void FramePresenterDropsPreFailureCpuFrameWhenActiveGpuFallsBack()
    {
        using var harness = new RecoverySession();
        harness.SendGpuFrame();
        Assert.AreEqual(1, harness.GpuFrames);

        // Once GPU frames have been presented, any CPU frame racing into fallback is dropped.
        using var staleCpu = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        harness.Presenter.Receive(staleCpu);
        harness.Current.Ended = true;
        harness.Current.Publish();
        harness.Drain();

        Assert.AreEqual(1, harness.CpuNotifications);
        Assert.AreEqual(0, harness.CpuFrames, "Stale CPU frame received while showing GPU must be dropped.");

        harness.SendCpuFrame();
        Assert.AreEqual(1, harness.CpuFrames);
    }

    [TestMethod]
    public void GpuDeliveryHoldsResizeRolloverForReplacementEpochBeforeFallback()
    {
        using var section1 = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view1 = section1.CreateViewAccessor();
        using var ready1 = new AutoResetEvent(false);
        using var ack1 = new AutoResetEvent(false);
        using var tex1 = new AutoResetEvent(false);
        using var delivery = new ConsoleIpcGpuDelivery(1, _ => 99, _ => { });
        using var available = new AutoResetEvent(false);
        delivery.Available += () => available.Set();

        static Microsoft.Win32.SafeHandles.SafeFileHandle Borrow(System.Runtime.InteropServices.SafeHandle handle) =>
            new(handle.DangerousGetHandle(), ownsHandle: false);

        using var texHandle = Borrow(tex1.SafeWaitHandle);
        using var map1 = Borrow(section1.SafeMemoryMappedFileHandle);
        using var notify1 = Borrow(ready1.SafeWaitHandle);
        using var released1 = Borrow(ack1.SafeWaitHandle);
        delivery.Attach(1, 0, 0x100, 64, 64, texHandle);
        delivery.AttachLease(1, map1, notify1, released1);

        view1.Write(28, 2); // Clean source-generation rollover marker.
        ready1.Set();
        Assert.IsFalse(available.WaitOne(120), "Resize rollover must not immediately fail the GPU delivery.");
        Assert.IsNull(delivery.TakeLatest());

        // Replacement epoch arrives seamlessly on the same delivery without triggering RequestCpu.
        using var section2 = System.IO.MemoryMappedFiles.MemoryMappedFile.CreateNew(null, 8192);
        using var view2 = section2.CreateViewAccessor();
        using var ready2 = new AutoResetEvent(false);
        using var ack2 = new AutoResetEvent(false);
        using var map2 = Borrow(section2.SafeMemoryMappedFileHandle);
        using var notify2 = Borrow(ready2.SafeWaitHandle);
        using var released2 = Borrow(ack2.SafeWaitHandle);
        delivery.Attach(2, 0, 0x100, 128, 72, texHandle);
        delivery.AttachLease(2, map2, notify2, released2);
        view2.Write(0, 1L);
        view2.Write(8, 2UL);
        view2.Write(16, 1L);
        view2.Write(24, 0);
        view2.Write(0, 2L);
        ready2.Set();
        Assert.IsTrue(available.WaitOne(1000));
        using var frame = delivery.TakeLatest();
        Assert.IsNotNull(frame);
        Assert.AreEqual(2UL, frame.Epoch);
        Assert.AreEqual(128, frame.Width);
        Assert.AreEqual(72, frame.Height);
    }

    [TestMethod]
    public void ClassifiesGpuStatusAndFailuresAtTheirReportedStage()
    {
        const int timeout = unchecked((int)0x800705B4);
        Assert.AreEqual(ConsoleGpuPresentResult.UnresolvedReadTimeout,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", leased: true));
        Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", leased: false));
        Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure,
            ConsoleSwapChainRenderer.ClassifyGpuPresentError(timeout, "CopyShared", true, unchecked((int)0x887A0005)));
        foreach (int hr in new[] { 0, 0x087A0001, 0x087A0002, 0x087A0008 })
            Assert.AreEqual(ConsoleGpuPresentResult.Presented, ConsoleSwapChainRenderer.ClassifyGpuPresentError(hr, "Present"));

        foreach (uint hr in new uint[] { 0x800705B4, 0x80070006, 0x887A0002, 0x887A0005, 0x887A0006,
            0x887A0007, 0x887A000A, 0x887A0020, 0x887A0027, 0x887A0001 })
            Assert.AreEqual(ConsoleGpuPresentResult.TransientFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)hr), "ResizeOutput"));

        foreach (string stage in new[] { "Validate", "AdapterMismatch", "Sequence", "SlotLimit" })
            Assert.AreEqual(ConsoleGpuPresentResult.PermanentFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)0x887A0001), stage));

        foreach (uint hr in new uint[] { 0x80070057, 0x887A0004, 0x80004002, 0x80070005 })
            Assert.AreEqual(ConsoleGpuPresentResult.PermanentFailure, ConsoleSwapChainRenderer.ClassifyGpuPresentError(unchecked((int)hr), "OpenSlot"));
    }

    [TestMethod]
    [DataRow("\"RdpBasic\"", 0)]
    [DataRow("\"RdpEnhanced\"", 1)]
    [DataRow("\"External\"", 2)]
    [DataRow("0", 0)]
    [DataRow("1", 1)]
    [DataRow("2", 2)]
    [DataRow("\"FutureBackend\"", 0)]
    [DataRow("-1", 0)]
    [DataRow("3.5", 0)]
    [DataRow("\"RdpEnhanced, External\"", 0)]
    [DataRow("null", 0)]
    [DataRow("true", 0)]
    [DataRow("{\"nested\":[1,2]}", 0)]
    public void SessionPreferenceReadsIndependently(string field, int expected)
    {
        string json = $$"""{"Theme":2,"AccentColor":"#ABCDEF","DefaultConsoleSession":{{field}},"Language":"zh-CN","LoggingEnabled":false}""";
        var type = DesktopJson.Default.AppearanceSettings;
        var prefs = JsonSerializer.Deserialize(json, type)!;
        Assert.AreEqual((ConsoleSessionMode)expected, prefs.DefaultConsoleSession);
        Assert.AreEqual((2, "#ABCDEF", "zh-CN", false), (prefs.ThemeValue, prefs.AccentColor, prefs.Language, prefs.LoggingEnabled));
        var roundTrip = JsonSerializer.Serialize(prefs, type);
        StringAssert.Contains(roundTrip, $"\"DefaultConsoleSession\":\"{(ConsoleSessionMode)expected}\"");
        Assert.AreEqual(prefs, JsonSerializer.Deserialize(roundTrip, type));
    }

    [TestMethod]
    [DataRow(2560, 1424, 3840, 2160, 2560, 1424)]
    [DataRow(1734, 1106, 3840, 2160, 1734, 1106)]
    [DataRow(1735, 1107, 3840, 2160, 1734, 1106)]
    [DataRow(200, 100, 3840, 2160, 640, 480)]
    [DataRow(4000, 3000, 2561, 1441, 2560, 1440)]
    [DataRow(9000, 9000, 8192, 8192, 4094, 4094)]
    [DataRow(8192, 4096, 8192, 4096, 5792, 2896)]
    [DataRow(5000, 3000, 0, -1, 3840, 2160)]
    public void DynamicDisplaySizeFitsModeAndFrameBuffer(int w, int h, int maxW, int maxH, int expectedW, int expectedH)
    {
        var size = ConsoleDisplayPolicy.ComputeDynamicDisplaySize(w, h, maxW, maxH);
        Assert.AreEqual((expectedW, expectedH), size);
        Assert.IsTrue((long)size.Width * size.Height * 4 <= 64L * 1024 * 1024 - 64);
    }

    [TestMethod]
    [DataRow(2560, 1598, 2560, 1600)]
    [DataRow(1920, 1078, 1920, 1080)]
    [DataRow(2048, 1150, 2048, 1152)]
    [DataRow(1880, 1410, 1880, 1410)]
    public void DynamicDisplaySnapsNearbyPresets(int width, int height, int expectedWidth, int expectedHeight)
    {
        Assert.AreEqual((expectedWidth, expectedHeight), ConsoleDisplayPolicy.SnapDynamicDisplaySize(
            width, height, [(2560, 1600), (1920, 1080), (2048, 1152)]));
    }

    [TestMethod]
    public void DynamicDisplayRanksPresetsAndRespectsLimits()
    {
        Assert.AreEqual((1002, 1000), ConsoleDisplayPolicy.SnapDynamicDisplaySize(1000, 1000,
            [(1002, 1002), (998, 1000), (1002, 1000)]));
        Assert.AreEqual((1010, 1000), ConsoleDisplayPolicy.SnapDynamicDisplaySize(1000, 1000,
            [(1006, 1008), (1010, 1000)], tolerance: 10));
        Assert.AreEqual((2560, 1598), ConsoleDisplayPolicy.SnapDynamicDisplaySize(2560, 1598,
            [(2560, 1599), (2560, 1600)], maxHeight: 1599));
        Assert.AreEqual((640, 480), ConsoleDisplayPolicy.SnapDynamicDisplaySize(639, 479, [(638, 478)]));
        Assert.AreEqual((4094, 4094), ConsoleDisplayPolicy.SnapDynamicDisplaySize(4096, 4096, [(4096, 4096)]));
    }

    private static readonly ConsoleFrameRegion A = new(0, 0, 1, 1), B = new(3, 1, 1, 1);
    private static ConsoleFrame Frame(long sequence, long basis, ConsoleFrameUpdateKind kind,
        ConsoleFrameRegion[]? dirty = null, ConsoleFrameMove[]? moves = null) =>
        new(4, 2, 16, new byte[32], sequence, basis, kind, dirty, moves);

    private static ConsoleDamageAccumulator Begin()
    {
        var merge = new ConsoleDamageAccumulator();
        using var full = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        merge.Add(full);
        Assert.IsTrue(merge.Take().Full);
        return merge;
    }

    [TestMethod]
    public void CoalescedFramesKeepDamageSinceRenderedSequence()
    {
        var merge = Begin();
        using var second = Frame(2, 1, ConsoleFrameUpdateKind.Delta, [A]);
        using var third = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [B]);
        merge.Add(second);
        merge.Add(third);
        var result = merge.Take();
        Assert.IsFalse(result.Full);
        Assert.AreEqual(1L, result.BaseSequence);
        CollectionAssert.AreEqual(new[] { A, B }, result.Dirty);
        using var idle = Frame(4, 3, ConsoleFrameUpdateKind.Unchanged);
        merge.Add(idle);
        Assert.IsEmpty(merge.Take().Dirty);
    }

    [TestMethod]
    public void OnlyConsecutiveSingleFrameMovesCanBeReplayed()
    {
        var merge = Begin();
        using var moving = Frame(2, 1, ConsoleFrameUpdateKind.Delta, [A], [new(0, 0, B)]);
        using var dirty = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [B]);
        merge.Add(moving);
        Assert.HasCount(1, merge.Take().Moves);
        merge = Begin();
        merge.Add(moving);
        merge.Add(dirty);
        Assert.IsTrue(merge.Take().Full);
    }

    [TestMethod]
    public void MissingBaseSequenceSizeLimitAndFullFrameForceFullUpload()
    {
        static void Check(ConsoleFrame frame)
        {
            using (frame)
            {
                var merge = Begin();
                merge.Add(frame);
                Assert.IsTrue(merge.Take().Full);
            }
        }
        Check(Frame(3, 2, ConsoleFrameUpdateKind.Delta, [A]));
        Check(Frame(4, 1, ConsoleFrameUpdateKind.Delta, [A]));
        Check(Frame(2, 1, ConsoleFrameUpdateKind.Full));
        Check(Frame(2, 1, ConsoleFrameUpdateKind.Delta, Enumerable.Repeat(A, ConsoleDamageAccumulator.RegionLimit + 1).ToArray()));
    }

    [TestMethod]
    public void ViewersCannotSendOrReleaseInputsOrEscalateByFallingBack()
    {
        var state = new ConsoleSessionState { Preference = ConsoleSessionMode.External };
        var caps = ConsoleCapabilities.Video | ConsoleCapabilities.Input;
        state.Activate("External", caps, caps, new(true, false, 8));
        Assert.IsFalse(state.CanInput);
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.BackendUnavailable, true));
        Assert.IsFalse(state.StopInputs());
        state.Activate("External", caps, caps, new(true, true, 9));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.ViewDenied, true));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.Unknown, true));
        Assert.IsFalse(state.TryFallback(ConsoleBackendFailure.ProtocolIncompatible, false));
        state.SetTransport(ConsoleTransportKind.GpuShared);
        state.SetTransport(ConsoleTransportKind.CpuShared);
        Assert.AreEqual("External", state.ActiveBackend);
        Assert.AreEqual(ConsoleSessionMode.External, state.Target);
        Assert.AreEqual(9ul, state.Control.Generation);
        Assert.IsTrue(state.CanInput);
        Assert.IsTrue(state.TryFallback(ConsoleBackendFailure.ProtocolIncompatible, true));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, state.Target);
        Assert.IsTrue(state.StopInputs());
        Assert.IsFalse(state.CanInput);
        Assert.IsFalse(state.StopInputs());
        state.Clear();
        Assert.IsNull(state.ActiveBackend);
        state.Activate("RdpEnhanced", caps, caps, new(true, true, 1));
        foreach (uint transientCode in new uint[] { 0x00010019, 0x0002000D, 0xFFFFFFFE })
            Assert.AreEqual(ConsoleBackendFailure.BackendUnavailable, ConsoleSessionState.Classify("RdpEnhanced", transientCode));
        foreach (uint terminalCode in new uint[] { 0x00010005, 0x0001000C, 0x0002000C })
            Assert.AreEqual(ConsoleBackendFailure.Unknown, ConsoleSessionState.Classify("RdpEnhanced", terminalCode));
        Assert.IsTrue(state.TryFallback(ConsoleBackendFailure.BackendUnavailable, true));
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, state.Target);
        Assert.AreEqual(ConsoleSessionMode.External, state.Preference);
    }

    [TestMethod]
    public void ConsoleTransitionPolicyMapsAllSevenTransitionsAndStationaryStates()
    {
        Assert.AreEqual("Console_Starting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Starting, null, null));
        Assert.AreEqual("Console_Starting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.WaitingToStart, null, null));
        Assert.AreEqual("Console_Resuming", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Resuming, null, null));
        Assert.AreEqual("Console_Restarting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.ForceRestarting, null, null));
        Assert.AreEqual("Console_ShuttingDown", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.ShuttingDown, null, null));
        Assert.AreEqual("Console_ShuttingDown", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.ForceShuttingDown, null, null));
        Assert.AreEqual("Console_ShuttingDown", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Stopping, null, null));
        Assert.AreEqual("Console_Saving", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Saving, null, null));
        Assert.AreEqual("Console_Saving", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.FastSaving, null, null));
        Assert.AreEqual("Console_Suspending", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Suspending, null, null));
        Assert.AreEqual("Console_Connecting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, null, null));

        // Dashboard/console in-flight power handoff before WMI state flips
        Assert.AreEqual("Console_Starting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.PoweredOff, VmPowerAction.Start, VmState.PoweredOff));
        Assert.AreEqual("Console_Resuming", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Saved, VmPowerAction.Start, VmState.Saved));
        Assert.AreEqual("Console_Resuming", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.FastSaved, VmPowerAction.Start, VmState.FastSaved));
        Assert.AreEqual("Console_Resuming", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Suspended, VmPowerAction.Start, VmState.Suspended));
        Assert.AreEqual("Console_Resuming", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Hibernated, VmPowerAction.Start, VmState.Hibernated));
        Assert.AreEqual("Console_Connecting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.Start, VmState.PoweredOff));
        Assert.AreEqual("Console_Restarting", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.Restart, VmState.Running));
        Assert.AreEqual("Console_Saving", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.Save, VmState.Running));
        Assert.AreEqual("Console_Suspending", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.Suspend, VmState.Running));
        Assert.AreEqual("Console_ShuttingDown", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.Stop, VmState.Running));
        Assert.AreEqual("Console_ShuttingDown", ConsoleTransitionPolicy.ResolveConnectingTextKey(VmState.Running, VmPowerAction.TurnOff, VmState.Running));

        Assert.IsTrue(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Starting, null));
        Assert.IsTrue(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.ShuttingDown, null));
        Assert.IsTrue(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Saving, null));
        Assert.IsTrue(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Suspending, null));
        Assert.IsTrue(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.PoweredOff, VmPowerAction.Start));
        Assert.IsFalse(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.PoweredOff, VmPowerAction.Stop));
        Assert.IsFalse(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Saved, VmPowerAction.Save));
        Assert.IsFalse(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Suspended, VmPowerAction.Suspend));
        Assert.IsFalse(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.MergingDisks, null));
        Assert.IsFalse(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(VmState.Processing, null));

        Assert.AreEqual("Console_PoweredOff", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.PoweredOff));
        Assert.AreEqual("Console_Saved", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.Saved));
        Assert.AreEqual("Console_Saved", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.FastSaved));
        Assert.AreEqual("Console_Hibernated", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.Hibernated));
        Assert.AreEqual("Console_Paused", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.Suspended));
        Assert.AreEqual("Console_Stopped", ConsoleTransitionPolicy.ResolveStoppedTitleKey(VmState.MergingDisks));
    }

    [TestMethod]
    public void ExtensionsStartHiddenAndOnlyResetTheirOwnDefaultsOnClose()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        var vm = Guid.NewGuid();
        var initial = new AppearanceSettings();
        Assert.IsFalse(initial.ShowsConsole);
        var prefs = initial.WithExtension("console", true).WithExtension("storage", true)
            .WithVmDefaultConsoleSession(Guid.Empty, ConsoleSessionMode.External)
            .WithVmDefaultConsoleSession(vm, ConsoleSessionMode.External);
        var other = prefs.WithExtension("storage", false);
        Assert.AreEqual(ConsoleSessionMode.External, other.GetDefaultConsoleSession(vm));
        var saved = prefs.WithExtension("console", false);
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(saved, type), type)!;
        Assert.IsTrue(restored.ShowsExtension("storage"));
        Assert.IsFalse(restored.ShowsConsole);
        var enabled = restored.WithExtension("console", true);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, enabled.DefaultConsoleSession);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, enabled.GetDefaultConsoleSession(vm));
    }

    [TestMethod]
    public void VmConsolePreferencesRoundTripAndInheritGlobalDefaults()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        Guid vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        Guid vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        var basePrefs = new AppearanceSettings
        {
            AutoOpenConsole = true,
            DefaultConsoleSession = ConsoleSessionMode.RdpEnhanced,
            ExtensionEntries = new() { ["console"] = true }
        };
        Assert.IsTrue(basePrefs.GetAutoOpenConsole(vmA));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, basePrefs.GetDefaultConsoleSession(vmA));

        var updated = basePrefs
            .WithVmAutoOpenConsole(vmA, false)
            .WithVmDefaultConsoleSession(vmA, ConsoleSessionMode.External);
        Assert.AreSame(updated, updated.WithVmAutoOpenConsole(vmA, false));

        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(updated, type), type)!;
        Assert.IsFalse(roundTrip.GetAutoOpenConsole(vmA));
        Assert.AreEqual(ConsoleSessionMode.External, roundTrip.GetDefaultConsoleSession(vmA));
        Assert.IsTrue(roundTrip.GetAutoOpenConsole(vmB));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, roundTrip.GetDefaultConsoleSession(vmB));

        var clamped = roundTrip.WithExtension("console", false);
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, clamped.GetDefaultConsoleSession(vmA));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, clamped.GetDefaultConsoleSession(vmB));

        Assert.IsFalse(basePrefs.GetConsoleAudioMuted(vmA));
        Assert.IsFalse(basePrefs.GetConsoleMicrophoneEnabled(vmA));
        var withAudio = basePrefs
            .WithVmConsoleAudioMuted(vmA, true)
            .WithVmConsoleMicrophoneEnabled(vmA, true)
            .WithVmConsoleMicrophoneEnabled(vmB, false);
        Assert.AreSame(withAudio, withAudio.WithVmConsoleAudioMuted(vmA, true));
        Assert.AreSame(withAudio, withAudio.WithVmConsoleMicrophoneEnabled(vmA, true));
        var audioRoundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(withAudio, type), type)!;
        Assert.IsTrue(audioRoundTrip.GetConsoleAudioMuted(vmA));
        Assert.IsTrue(audioRoundTrip.GetConsoleMicrophoneEnabled(vmA));
        Assert.IsFalse(audioRoundTrip.GetConsoleAudioMuted(vmB));
        Assert.IsFalse(audioRoundTrip.GetConsoleMicrophoneEnabled(vmB));
    }

    [TestMethod]
    public void EnhancedQualityDefaultsToFrameRateAndRoundTripsPerVm()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        Guid vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        Guid vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        var initial = new AppearanceSettings();
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, initial.EnhancedQuality);
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, initial.GetEnhancedQuality(vmA));

        var updated = initial
            .WithVmEnhancedQuality(vmA, ConsoleEnhancedQuality.Quality)
            .WithVmEnhancedQuality(vmB, ConsoleEnhancedQuality.Balanced);
        Assert.AreSame(updated, updated.WithVmEnhancedQuality(vmA, ConsoleEnhancedQuality.Quality));
        Assert.AreSame(updated, updated.WithVmEnhancedQuality(vmB, ConsoleEnhancedQuality.Quality));

        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(updated, type), type)!;
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, roundTrip.GetEnhancedQuality(vmA));
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, roundTrip.GetEnhancedQuality(vmB));
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, roundTrip.GetEnhancedQuality(Guid.NewGuid()));

        // Legacy Balanced preferences normalize to Quality (Sharp) while resolving cleanly by GPU presence.
        var legacy = new AppearanceSettings
        {
            EnhancedQuality = ConsoleEnhancedQuality.Balanced,
            VmConsolePreferences = new(StringComparer.OrdinalIgnoreCase)
            {
                [AppearanceSettings.FormatVmPreferenceKey(vmA)] = new() { EnhancedQuality = ConsoleEnhancedQuality.Balanced }
            }
        };
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, legacy.GetEnhancedQuality(vmA));
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, legacy.GetEnhancedQuality(Guid.NewGuid()));

        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.FrameRate, hasDisplayGpu: false));
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.FrameRate, hasDisplayGpu: true));
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.Quality, hasDisplayGpu: false));
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.Quality, hasDisplayGpu: true));
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.Balanced, hasDisplayGpu: false));
        Assert.AreEqual(ConsoleEnhancedQuality.Quality, ConsoleDisplayPolicy.ResolveEnhancedQuality(ConsoleEnhancedQuality.Balanced, hasDisplayGpu: true));
        Assert.AreEqual(ConsoleEnhancedQuality.Balanced, ConsoleDisplayPolicy.ResolveEnhancedQuality((ConsoleEnhancedQuality)99, hasDisplayGpu: false));
        Assert.AreEqual(ConsoleEnhancedQuality.FrameRate, ConsoleDisplayPolicy.ResolveEnhancedQuality((ConsoleEnhancedQuality)99, hasDisplayGpu: true));

        var validOptions = new ConsoleConnectionOptions { VmId = vmA, EnhancedQuality = ConsoleEnhancedQuality.Quality };
        validOptions.Validate();
        var invalidOptions = new ConsoleConnectionOptions { VmId = vmA, EnhancedQuality = (ConsoleEnhancedQuality)99 };
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => invalidOptions.Validate());
    }

    [TestMethod]
    public async Task RenderWorkerRunsFramesOnDedicatedBackgroundThread()
    {
        int callerThread = Environment.CurrentManagedThreadId;
        int workerThread = 0;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var worker = new ConsoleRenderWorker();
        Assert.IsTrue(worker.Enqueue(() =>
        {
            workerThread = Environment.CurrentManagedThreadId;
            done.SetResult();
        }));
        await done.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreNotEqual(0, workerThread);
        Assert.AreNotEqual(callerThread, workerThread);
        int value = await worker.InvokeAsync(() => 42);
        Assert.AreEqual(42, value);
    }

    [TestMethod]
    public void CatalogInspectsReadOnlySnapshotsAndValidatesDiagnostics()
    {
        var catalog = new ConsoleExtensionCatalog();
        var vm = Guid.NewGuid();
        var offline = catalog.Inspect(vm);
        Assert.IsFalse(ConsoleBackendIds.IsExtensionReady(offline));
        Assert.AreEqual("EXT-001", offline.DiagnosticId);
        Assert.IsEmpty(offline.AvailableActions);
        CollectionAssert.AreEqual(new[] { "RdpBasic", "RdpEnhanced", "External" }, catalog.Backends.ToArray());
        var connector = new Connector();
        catalog.Register(connector);
        Assert.ThrowsExactly<ArgumentException>(() => catalog.Register(connector));
        var snapshot = catalog.Inspect(vm);
        Assert.IsTrue(ConsoleBackendIds.IsExtensionReady(snapshot));
        Assert.IsEmpty(snapshot.AvailableActions);
        Assert.IsNull(ConsoleBackendIds.SanitizeDiagnostic("private/text"));
        Assert.AreEqual("EXT-123", ConsoleBackendIds.SanitizeDiagnostic("EXT-123"));

        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: false, offline, out string? missingRegKey));
        Assert.AreEqual("Console_ExternalExtensionRequired", missingRegKey);
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, offline, out string? offlineKey));
        Assert.AreEqual("Console_ExternalUnavailable", offlineKey);
        var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
        var missing = new ConsoleExtensionSnapshot(
            2, new((int)ConsoleExtensionStateCode.Missing), ready, ready, ready,
            ConsoleTransportKind.Unknown, 0, ConsoleCapabilities.None, ConsoleCapabilities.None,
            new(false, false, 0), [], null, "EXT-001");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(true, missing, out string? missingKey));
        Assert.AreEqual("Console_ExternalExtensionRequired", missingKey);
        var incompatible = new ConsoleExtensionSnapshot(
            2, new((int)ConsoleExtensionStateCode.Incompatible), ready, ready, ready,
            ConsoleTransportKind.Unknown, 0, ConsoleCapabilities.None, ConsoleCapabilities.None,
            new(false, false, 0), [], null, "EXT-002");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, incompatible, out string? incompatibleKey));
        Assert.AreEqual("Extreme_ExtensionIncompatible", incompatibleKey);
        var denied = new ConsoleExtensionSnapshot(
            2, ready, new((int)ConsoleExtensionStateCode.AccessDenied), ready, ready,
            ConsoleTransportKind.GpuShared, 4, ConsoleCapabilities.Video, ConsoleCapabilities.Video,
            new(false, false, 1), [], null, "EXT-403");
        Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(registered: true, denied, out string? deniedKey));
        Assert.AreEqual("Console_ExternalViewDenied", deniedKey);
        foreach (var (guest, transport) in new[] { (offline.Guest, ready), (ready, offline.Transport), (offline.Guest, offline.Transport) })
        {
            var unavailable = new ConsoleExtensionSnapshot(
                2, ready, ready, guest, transport, ConsoleTransportKind.GpuShared, 4,
                ConsoleCapabilities.Video, ConsoleCapabilities.Video, new(true, false, 1), [], null, null);
            Assert.IsFalse(ConsoleBackendIds.CanSelectExtension(true, unavailable, out string? reason));
            Assert.AreEqual("Console_EnhancedGuestUnavailable", reason);
        }
        Assert.IsTrue(ConsoleBackendIds.CanSelectExtension(registered: true, snapshot, out string? readyKey));
        Assert.IsNull(readyKey);
    }

    [TestMethod]
    public void GpuFailureRequestsCpuOnThisDeliveryAndKeepsQueuedCpuFrame()
    {
        var queue = new Queue<Action>();
        var gpu = new Delivery();
        var other = new Delivery();
        int presented = 0, pathChanges = 0;
        using var presenter = new FramePresenter(work => { queue.Enqueue(work); return true; },
            (frame, damage) => { Assert.IsTrue(damage.Full); presented++; }, gpu, _ => false, () => pathChanges++);
        using var first = Frame(1, 0, ConsoleFrameUpdateKind.Full);
        presenter.Receive(first);
        gpu.Publish();
        Assert.IsEmpty(queue);
        presenter.Start();
        queue.Dequeue()();
        Assert.AreEqual((1, 1, 1, 0), (presented, pathChanges, gpu.CpuRequests, other.CpuRequests));
        Assert.IsTrue(gpu.Disposed);
        gpu.Publish();
        Assert.IsEmpty(queue);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GpuPresentFailurePermanentlyRequestsCpu(bool afterReopen)
    {
        using var session = new RecoverySession();
        if (afterReopen)
        {
            session.LoseDelivery();
            session.Retry();
        }
        session.AcceptGpu = false;
        session.SendGpuFrame();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.IsTrue(session.Current.Disposed);
        Assert.AreEqual(afterReopen ? 2 : 1, session.CpuNotifications);
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(afterReopen ? 2 : 1, session.Opens);
        Assert.HasCount(afterReopen ? 1 : 0, session.Timers);
    }

    [TestMethod]
    public void GpuTransientPresentFailureRecoversAutomatically()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        Assert.AreEqual(1, session.Current.CpuRequests);
        session.SendCpuFrame();
        session.Retry();
        session.PresentResult = ConsoleGpuPresentResult.Presented;
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        session.LoseDelivery();
        CollectionAssert.AreEqual(new[] { 500, 1000 }, session.Delays);
    }

    [TestMethod]
    public void GpuTransientPresentFailureIsPermanentWhenRecoveryDisabled()
    {
        using var session = new RecoverySession(allowRecovery: false) { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual((1, 1, 1), (session.Opens, session.Current.CpuRequests, session.CpuNotifications));
        Assert.IsEmpty(session.Timers);
    }

    [TestMethod]
    public void NotifyGpuTransientFailureReopensGpuDelivery()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.Presenter.NotifyGpuTransientFailure();
        session.Presenter.NotifyGpuTransientFailure();
        Assert.AreEqual(1, session.Current.CpuRequests);
        CollectionAssert.AreEqual(new[] { 500 }, session.Delays);
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(1, session.Opens);
        session.Retry();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual((2, 2, 0), (session.Opens, session.GpuFrames, session.CpuFrames));
    }

    [TestMethod]
    public void CpuFramesContinueUntilGpuPresentsAndRestartsItsRetryBudget()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.LoseDelivery();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        session.Retry();
        session.LoseDelivery();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.AreEqual(1, session.CpuNotifications);
        session.Retry();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.CpuFrames);
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.GpuFrames);
        Assert.AreEqual(2, session.CpuFrames);
        for (int i = 1; i < 10; i++) session.SendGpuFrame();

        session.LoseDelivery();
        Assert.AreEqual(2, session.CpuNotifications);
        session.Retry();
        session.LoseDelivery();
        session.Retry();
        session.LoseDelivery();
        CollectionAssert.AreEqual(new[] { 500, 1000, 500, 1000, 2000 }, session.Delays);
    }

    [TestMethod]
    public void StrictGpuSessionRecoversWithoutCpuNotification()
    {
        using var session = new RecoverySession();
        session.SendGpuFrame();
        session.Current.RejectCpu = true;
        session.LoseDelivery();
        Assert.AreEqual(1, session.Current.CpuRequests);
        Assert.IsTrue(session.Current.Disposed);
        Assert.AreEqual(0, session.CpuNotifications);
        session.Retry();
        session.SendGpuFrame();
        Assert.AreEqual(2, session.GpuFrames);
        Assert.AreEqual(0, session.CpuNotifications);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CancelingRecoveryIgnoresQueuedAndLateTimerCallbacks(bool dispose)
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        var timer = session.Timers.Single();
        timer.Fire();
        if (dispose) session.Dispose();
        else session.Presenter.RequestCpu();
        session.Presenter.NotifyGpuAvailable();
        Assert.IsTrue(timer.Disposed);
        timer.Fire();
        session.Drain();
        Assert.AreEqual(1, session.Opens);
        Assert.AreEqual(1, session.CpuNotifications);
    }

    [TestMethod]
    public void DeliveriesLostBeforeFirstFrameExhaustAllRetries()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        for (int i = 0; i < 4; i++)
        {
            session.Retry();
            session.LoseDelivery();
            Assert.AreEqual(1, session.Current.CpuRequests);
            Assert.IsTrue(session.Current.Disposed);
        }
        CollectionAssert.AreEqual(new[] { 500, 1000, 2000, 4000 }, session.Delays);
        Assert.AreEqual(5, session.Opens);
        Assert.AreEqual(1, session.CpuNotifications);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TransientOpenFailureRetriesThroughSteadyDelay(bool ioFailure)
    {
        using var session = new RecoverySession(steadyDelay: 5000);
        session.LoseDelivery();
        session.OpenFailure = ioFailure ? new IOException() : new InvalidOperationException();
        for (int i = 0; i < 5; i++) session.Retry();
        CollectionAssert.AreEqual(new[] { 500, 1000, 2000, 4000, 5000, 5000 }, session.Delays);
        session.SendCpuFrame();
        session.OpenFailure = null;
        session.Retry();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
        Assert.AreEqual(1, session.GpuFrames);
        Assert.HasCount(6, session.Timers);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void GpuNotificationUpgradesCpuStart(bool beforeStart)
    {
        using var session = new RecoverySession(start: !beforeStart, cpuStart: true);
        Assert.AreEqual(1, session.CpuNotifications);
        session.OpenFailure = null;
        session.Presenter.NotifyGpuAvailable();
        if (beforeStart)
        {
            session.Drain();
            Assert.AreEqual(1, session.Opens);
            session.Presenter.Start();
        }
        session.Drain();
        session.SendGpuFrame();
        session.SendCpuFrame();
        Assert.AreEqual(2, session.Opens);
        Assert.AreEqual(1, session.GpuFrames);
        Assert.AreEqual(0, session.CpuFrames);
        Assert.IsEmpty(session.Timers);
    }

    [TestMethod]
    public void GpuNotificationPreservesSteadyDelay()
    {
        using var session = new RecoverySession(steadyDelay: 60000);
        session.LoseDelivery();
        for (int i = 0; i < 4; i++)
        {
            session.Retry();
            session.LoseDelivery();
        }
        var timer = session.Timers[^1];
        Assert.AreEqual(60000, timer.DelayMs);
        session.Presenter.NotifyGpuAvailable();
        Assert.IsFalse(timer.Disposed);
        session.Drain();
        Assert.AreEqual(5, session.Opens);
        session.Retry();
        session.Drain();
        Assert.AreEqual(6, session.Opens);
        session.LoseDelivery();
        Assert.AreEqual(60000, session.Delays[^1]);
    }

    [TestMethod]
    public void TwoSecondsOfGpuSuccessRestoreFastRetry()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.TransientFailure };
        session.SendGpuFrame();
        session.Retry();
        session.PresentResult = ConsoleGpuPresentResult.Presented;
        session.SendGpuFrame();
        session.Now += 2000;
        session.SendGpuFrame();
        session.Presenter.NotifyGpuTransientFailure();
        CollectionAssert.AreEqual(new[] { 500, 500 }, session.Delays);
    }

    [TestMethod]
    public void CleanResizeCanWakeImmediately()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        session.Presenter.NotifyGpuAvailable();
        session.Drain();
        Assert.AreEqual(2, session.Opens);
        Assert.IsTrue(session.Timers.Single().Disposed);
    }

    [TestMethod]
    public void UnresolvedReadKeepsCpuUntilCompletion()
    {
        using var session = new RecoverySession { PresentResult = ConsoleGpuPresentResult.UnresolvedReadTimeout };
        session.SendGpuFrame();
        session.Presenter.NotifyGpuAvailable();
        session.SendCpuFrame();
        Assert.AreEqual((1, 1, 1), (session.Opens, session.CpuFrames, session.Current.CpuRequests));
        Assert.IsEmpty(session.Timers);
        session.Presenter.NotifyStalledReadCompleted();
        session.Drain();
        Assert.AreEqual(2, session.Opens);
    }

    [TestMethod]
    public void FailureOpeningNewDeliveryEndsRecovery()
    {
        using var session = new RecoverySession();
        session.LoseDelivery();
        session.OpenFailure = new ObjectDisposedException("delivery");
        session.Retry();
        Assert.AreEqual(2, session.Opens);
        Assert.HasCount(1, session.Timers);
        Assert.AreEqual(1, session.CpuNotifications);
        session.SendCpuFrame();
        Assert.AreEqual(1, session.CpuFrames);
    }

    [TestMethod]
    public async Task CancellationAndFallbackWaitForBothDisconnectAndDisposal()
    {
        var lifetime = new ConsoleSessionLifetime();
        var old = new DelayedConnection();
        var closing = lifetime.CloseAsync(old);
        await old.Disconnecting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        int opened = 0;
        Task<IConsoleConnection> Open(CancellationToken token)
        {
            opened++;
            return Task.FromResult<IConsoleConnection>(new DelayedConnection());
        }
        using var canceled = new CancellationTokenSource();
        var aborted = lifetime.OpenAsync(Open, canceled.Token);
        canceled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => aborted);
        var fallback = lifetime.OpenAsync(Open, default);
        Assert.AreEqual(0, opened);
        old.DisconnectedGate.SetResult();
        await old.Disposing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(fallback.IsCompleted);
        old.DisposedGate.SetResult();
        await closing;
        await fallback;
        Assert.AreEqual(1, opened);
    }

    [TestMethod]
    public void IntermediateResizeForcesAFullUploadEvenAfterResizingBack()
    {
        var merge = Begin();
        using var larger = new ConsoleFrame(16, 2, 64, new byte[128], 2, 1, ConsoleFrameUpdateKind.Delta,
            [new(15, 0, 1, 1)]);
        using var originalSize = Frame(3, 2, ConsoleFrameUpdateKind.Delta, [A]);
        merge.Add(larger);
        merge.Add(originalSize);
        Assert.IsTrue(merge.Take().Full);
    }

    [TestMethod]
    public void NativeMenuThemeFollowsAppThemeAndHighContrast()
    {
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceDark, true),
            NativeTheme.ResolvePreferredAppMode(2, highContrast: false, systemDark: false));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceLight, false),
            NativeTheme.ResolvePreferredAppMode(1, highContrast: false, systemDark: true));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceDark, true),
            NativeTheme.ResolvePreferredAppMode(0, highContrast: false, systemDark: true));
        Assert.AreEqual((NativeTheme.PreferredAppMode.ForceLight, false),
            NativeTheme.ResolvePreferredAppMode(0, highContrast: false, systemDark: false));
        Assert.AreEqual((NativeTheme.PreferredAppMode.Default, false),
            NativeTheme.ResolvePreferredAppMode(2, highContrast: true, systemDark: true));
        NativeTheme.SyncResolved(0, 0, highContrast: true, systemDark: false);
    }

    [TestMethod]
    public void EnhancedLegacyScaleFitsViewportWithoutScalingTheGuestTwice()
    {
        Assert.AreEqual((1440, 960, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 200, true));
        Assert.AreEqual((1024, 766, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2048, 1532, 200, true));
        Assert.AreEqual((1280, 720, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(1920, 1080, 150, true));
        Assert.AreEqual((2880, 1920, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 100, true));
        Assert.AreEqual((2880, 1920, 200u), ConsoleDisplayPolicy.GuestDisplayTarget(2880, 1920, 200, false));
        Assert.AreEqual((320, 200, 100u), ConsoleDisplayPolicy.GuestDisplayTarget(640, 400, 300, true));
        Assert.AreEqual((1440.0, 960.0),
            ConsoleDisplayPolicy.ComputeSurfaceDipSize(1440, 960, 1440, 960, 2, 0, true, preferExactPixelMatch: true));
    }

    [TestMethod]
    public void EnhancedAutoHiDpiAlignsPixelsAndScaleFromHostMonitor()
    {
        Assert.AreEqual((2048, 1152), ConsoleDisplayPolicy.ComputeDefaultAutoSize(2.0, (1280, 720)));
        Assert.AreEqual((1536, 864), ConsoleDisplayPolicy.ComputeDefaultAutoSize(1.5, (1280, 720)));
        Assert.AreEqual(200u, ConsoleDisplayPolicy.ResolveDesktopScale(2048, 0, 2.0));
        Assert.AreEqual(200u, ConsoleDisplayPolicy.ResolveDesktopScale(1920, 0, 2.0));
        Assert.AreEqual(125u, ConsoleDisplayPolicy.ResolveDesktopScale(1280, 0, 2.0));
        Assert.AreEqual(150u, ConsoleDisplayPolicy.ResolveDesktopScale(2560, 0, 1.5));
        Assert.AreEqual(175u, ConsoleDisplayPolicy.ResolveDesktopScale(1280, 175, 2.0));

        Assert.IsTrue(ConsoleDisplayPolicy.TryComputeViewportPixelSize(1024.0, 576.5, 2.0, out int vpW, out int vpH));
        Assert.AreEqual((2048, 1152), (vpW, vpH));

        // Exact 1:1 physical pixel size stays unstretched even when viewport has sub-pixel remainder.
        var (dipW, dipH) = ConsoleDisplayPolicy.ComputeSurfaceDipSize(2048, 1152, 1024.0, 576.5, 2.0, 0, true, true);
        Assert.AreEqual(1024.0, dipW, 1e-6);
        Assert.AreEqual(576.0, dipH, 1e-6);

        // Fixed preset fits Restored viewport 1:1 by physical pixels while Auto targets 1024 * hostScale.
        Assert.AreEqual((1920, 1080),
            ConsoleDisplayPolicy.ComputeRestoredViewportSize(1920, 1080, 2.0, true, 1488, 2848, 800, 1800));
        Assert.AreEqual((2048, 1152),
            ConsoleDisplayPolicy.ComputeRestoredViewportSize(1280, 720, 2.0, false, 1488, 2848, 800, 1800));
    }

    [TestMethod]
    public void CursorSizeNormalizesToHostMetricsWithoutDarkEdgeHalo()
    {
        double hostFactorDefault = ConsoleDisplayPolicy.ComputeHostCursorFactor(2.0, 64, 32);
        var from100Guest = ConsoleDisplayPolicy.ComputeCursorMetrics(32, 32, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((64, 64, 12, 8), (from100Guest.Width, from100Guest.Height, from100Guest.HotX, from100Guest.HotY));
        Assert.AreEqual(32.0, from100Guest.DipWidth, 1e-6);

        var from200Guest = ConsoleDisplayPolicy.ComputeCursorMetrics(64, 64, 12, 8, 2.0, hostFactorDefault, 2.0);
        Assert.AreEqual((64, 64, 12, 8), (from200Guest.Width, from200Guest.Height, from200Guest.HotX, from200Guest.HotY));

        var from200GuestOn100Host = ConsoleDisplayPolicy.ComputeCursorMetrics(64, 64, 12, 8, 1.0, 1.0, 2.0);
        Assert.AreEqual((32, 32, 6, 4), (from200GuestOn100Host.Width, from200GuestOn100Host.Height, from200GuestOn100Host.HotX, from200GuestOn100Host.HotY));

        var fromTightBasic = ConsoleDisplayPolicy.ComputeCursorMetrics(16, 20, 0, 0, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((32, 40), (fromTightBasic.Width, fromTightBasic.Height));

        // Windows shadowed cursors (+9,+7 and +6,+6) in Basic session (fallbackGuestScale=1.0) must not double-scale.
        var fromShadow150Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(57, 55, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((76, 73), (fromShadow150Basic.Width, fromShadow150Basic.Height));

        var fromShadow200Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(73, 71, 8, 6, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((73, 71), (fromShadow200Basic.Width, fromShadow200Basic.Height));

        var fromShadow100Enhanced = ConsoleDisplayPolicy.ComputeCursorMetrics(41, 39, 4, 2, 2.0, hostFactorDefault, 2.0);
        Assert.AreEqual((82, 78), (fromShadow100Enhanced.Width, fromShadow100Enhanced.Height));

        var fromSymmetricShadow200Basic = ConsoleDisplayPolicy.ComputeCursorMetrics(70, 70, 35, 35, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((70, 70), (fromSymmetricShadow200Basic.Width, fromSymmetricShadow200Basic.Height));

        var fromUnknownLargeBasic = ConsoleDisplayPolicy.ComputeCursorMetrics(60, 58, 6, 4, 2.0, hostFactorDefault, 1.0);
        Assert.AreEqual((80, 77), (fromUnknownLargeBasic.Width, fromUnknownLargeBasic.Height));

        double hostFactorAccessibility = ConsoleDisplayPolicy.ComputeHostCursorFactor(2.0, 64, 48);
        var accessible = ConsoleDisplayPolicy.ComputeCursorMetrics(32, 32, 0, 0, 2.0, hostFactorAccessibility, 1.0);
        Assert.AreEqual((96, 96), (accessible.Width, accessible.Height));

        // 2x2 white-and-transparent straight BGRA upscaled to 4x4 must preserve pure white RGB at blended edges.
        byte[] src =
        [
            255, 255, 255, 255,   0, 0, 0, 0,
            255, 255, 255, 255,   0, 0, 0, 0
        ];
        byte[] scaled = ConsoleDisplayPolicy.ScaleBgraCursor(2, 2, src, 4, 4);
        for (int i = 0; i < scaled.Length; i += 4)
        {
            if (scaled[i + 3] > 0)
            {
                Assert.AreEqual(255, scaled[i]);
                Assert.AreEqual(255, scaled[i + 1]);
                Assert.AreEqual(255, scaled[i + 2]);
            }
        }
    }

    [TestMethod]
    public void TouchGesturesMapTapLongPressDragAndCancelCleanly()
    {
        var tracker = new ConsoleTouchTracker();

        // 1. Quick tap with minor jitter emits a left click at initial coordinates.
        Assert.IsTrue(tracker.Begin(1, 100, 200, 320, 480));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(1, 104, 203, 324, 483));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.EmitLeftClick, 320, 480),
            tracker.End(1, 325, 484, canceled: false));
        Assert.IsFalse(tracker.IsActive);

        // 2. Long-press within drag threshold triggers right-click and ignores trailing finger lift.
        Assert.IsTrue(tracker.Begin(2, 150, 150, 400, 300));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(2, 155, 152, 406, 302));
        Assert.IsTrue(tracker.IsOtherTouchBlocked(99));
        Assert.IsFalse(tracker.Begin(99, 10, 10, 20, 20));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(99, 50, 50, 60, 60));
        Assert.IsTrue(tracker.TryTriggerHold(out ushort holdX, out ushort holdY));
        Assert.AreEqual((400, 300), (holdX, holdY));
        Assert.IsFalse(tracker.TryTriggerHold(out _, out _));
        Assert.AreEqual(ConsoleTouchMoveAction.Ignore, tracker.Move(2, 175, 175, 450, 350));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.CompleteRightHold, 400, 300),
            tracker.End(2, 450, 350, canceled: false));
        Assert.IsFalse(tracker.IsActive);

        // 3. Moving past drag threshold promotes to left drag and blocks hold timeout.
        Assert.IsTrue(tracker.Begin(3, 50, 50, 100, 100));
        Assert.AreEqual(ConsoleTouchMoveAction.StartLeftDrag, tracker.Move(3, 62, 50, 124, 100));
        Assert.IsFalse(tracker.TryTriggerHold(out _, out _));
        Assert.AreEqual(ConsoleTouchMoveAction.ContinueLeftDrag, tracker.Move(3, 80, 70, 160, 140));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.ReleaseLeftDrag, 160, 140),
            tracker.End(3, 160, 140, canceled: false));

        // 4. Canceling while dragging still releases the left button; canceling pending tap emits nothing.
        Assert.IsTrue(tracker.Begin(4, 20, 20, 40, 40));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.Cancel, 40, 40),
            tracker.End(4, null, null, canceled: true));
        Assert.IsTrue(tracker.Begin(5, 20, 20, 40, 40));
        Assert.AreEqual(ConsoleTouchMoveAction.StartLeftDrag, tracker.Move(5, 40, 20, 80, 40));
        Assert.AreEqual(new ConsoleTouchEndResult(ConsoleTouchEndKind.ReleaseLeftDrag, 80, 40),
            tracker.End(5, null, null, canceled: true));
    }

    [TestMethod]
    public void CompositorBoostRefCountsActiveConsolesAndHandlesFailures()
    {
        List<bool> calls = [];
        List<string> logs = [];
        int count = 0;
        bool boosted = false;
        int Invoke(bool enable) { calls.Add(enable); return 0; }

        Assert.IsTrue(ConsoleCompositorBoost.AcquireCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}")));
        Assert.IsTrue(ConsoleCompositorBoost.AcquireCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}")));
        Assert.AreEqual(2, count);
        Assert.IsTrue(boosted);
        CollectionAssert.AreEqual(new[] { true }, calls);

        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        Assert.AreEqual(1, count);
        Assert.IsTrue(boosted);
        CollectionAssert.AreEqual(new[] { true }, calls);

        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        ConsoleCompositorBoost.ReleaseCore(Invoke, ref count, ref boosted, (e, d) => logs.Add($"{e}:{d}"));
        Assert.AreEqual(0, count);
        Assert.IsFalse(boosted);
        CollectionAssert.AreEqual(new[] { true, false }, calls);

        // Failure on native boost must leave state unboosted and count zero so later acquires retry cleanly.
        int failCount = 0;
        bool failBoosted = false;
        Assert.IsFalse(ConsoleCompositorBoost.AcquireCore(_ => unchecked((int)0x80004005), ref failCount, ref failBoosted));
        Assert.AreEqual(0, failCount);
        Assert.IsFalse(failBoosted);

        // Unsupported OS (null delegate) cleanly no-ops.
        Assert.IsFalse(ConsoleCompositorBoost.AcquireCore(null, ref failCount, ref failBoosted));
        ConsoleCompositorBoost.ReleaseCore(null, ref failCount, ref failBoosted);
        Assert.AreEqual(0, failCount);
        Assert.IsFalse(failBoosted);

        // Host timer period boost (timeBeginPeriod/timeEndPeriod) ref-counts cleanly and handles failure.
        List<bool> timerCalls = [];
        int timerCount = 0;
        bool timerBoosted = false;
        bool InvokeTimer(bool enable) { timerCalls.Add(enable); return true; }

        Assert.IsTrue(ConsoleCompositorBoost.AcquireTimerCore(InvokeTimer, ref timerCount, ref timerBoosted));
        Assert.IsTrue(ConsoleCompositorBoost.AcquireTimerCore(InvokeTimer, ref timerCount, ref timerBoosted));
        Assert.AreEqual(2, timerCount);
        Assert.IsTrue(timerBoosted);
        CollectionAssert.AreEqual(new[] { true }, timerCalls);

        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        Assert.AreEqual(1, timerCount);
        Assert.IsTrue(timerBoosted);
        CollectionAssert.AreEqual(new[] { true }, timerCalls);

        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        ConsoleCompositorBoost.ReleaseTimerCore(InvokeTimer, ref timerCount, ref timerBoosted);
        Assert.AreEqual(0, timerCount);
        Assert.IsFalse(timerBoosted);
        CollectionAssert.AreEqual(new[] { true, false }, timerCalls);

        int timerFailCount = 0;
        bool timerFailBoosted = false;
        Assert.IsFalse(ConsoleCompositorBoost.AcquireTimerCore(_ => false, ref timerFailCount, ref timerFailBoosted));
        Assert.AreEqual(0, timerFailCount);
        Assert.IsFalse(timerFailBoosted);
    }

    private sealed class DelayedConnection : IConsoleConnection
    {
        internal readonly TaskCompletionSource Disconnecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource DisconnectedGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Disposing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource DisposedGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public string BackendId => "External";
        public ConsoleConnectionState State => ConsoleConnectionState.Disconnecting;
        public IConsoleVideoSource? Video => null;
        public IConsoleInput? Input => null;
        public IConsoleClipboard? Clipboard => null;
        public IConsoleAudioOutput? AudioOutput => null;
        public IConsoleAudioInput? AudioInput => null;
        public event Action? Connected { add { } remove { } }
        public event Action? LoginCompleted { add { } remove { } }
        public event Action<ConsoleDisconnectInfo>? Disconnected { add { } remove { } }
        public void Start() => throw new NotSupportedException();
        public Task DisconnectAsync() { Disconnecting.SetResult(); return DisconnectedGate.Task; }
        public ValueTask DisposeAsync() { Disposing.SetResult(); return new(DisposedGate.Task); }
        public void Dispose() => throw new NotSupportedException();
    }

    private sealed class RecoverySession : IConsoleGpuSource, IDisposable
    {
        private readonly Queue<Action> queue = new();
        internal readonly List<ManualTimer> Timers = [];
        internal int[] Delays => Timers.Select(timer => timer.DelayMs).ToArray();
        internal readonly FramePresenter Presenter;
        internal Delivery Current = null!;
        internal long Now;
        internal int Opens, CpuNotifications, CpuFrames, GpuFrames;
        internal Exception? OpenFailure;
        internal bool AcceptGpu = true;
        internal ConsoleGpuPresentResult PresentResult = ConsoleGpuPresentResult.Presented;

        internal RecoverySession(bool start = true, bool cpuStart = false, int? steadyDelay = null, bool allowRecovery = true)
        {
            if (cpuStart) OpenFailure = new InvalidOperationException();
            Presenter = new(work => { queue.Enqueue(work); return true; }, (_, _) => CpuFrames++, this,
                _ => { GpuFrames++; return AcceptGpu ? PresentResult : ConsoleGpuPresentResult.PermanentFailure; }, () => CpuNotifications++, allowGpuRecovery: allowRecovery,
                gpuRecoveryDelaysMs: [500, 1000, 2000, 4000], steadyGpuRecoveryDelayMs: steadyDelay,
                clockMs: () => Now, scheduleRetry: (delay, callback) =>
                {
                    var timer = new ManualTimer(delay, callback);
                    Timers.Add(timer);
                    return timer;
                });
            if (start) Presenter.Start();
            Drain();
        }

        public IConsoleGpuDelivery OpenDelivery()
        {
            Opens++;
            if (OpenFailure != null) throw OpenFailure;
            return Current = new Delivery { HasFrame = false };
        }

        internal void Drain()
        {
            while (queue.TryDequeue(out var work)) work();
        }

        internal void Retry()
        {
            var timer = Timers[^1];
            Assert.IsFalse(timer.Disposed);
            Now += timer.DelayMs;
            timer.Fire();
            Drain();
            Assert.IsTrue(timer.Disposed);
        }

        internal void LoseDelivery()
        {
            Current.Ended = true;
            Current.Publish();
            Drain();
        }

        internal void SendGpuFrame()
        {
            Current.HasFrame = true;
            Current.Publish();
            Drain();
        }

        internal void SendCpuFrame()
        {
            using var frame = Frame(CpuFrames + 1, 0, ConsoleFrameUpdateKind.Full);
            Presenter.Receive(frame);
            Drain();
        }

        public void Dispose() => Presenter.Dispose();
    }

    private sealed class ManualTimer(int delayMs, Action callback) : IDisposable
    {
        internal int DelayMs => delayMs;
        internal bool Disposed;
        internal void Fire() => callback();
        public void Dispose() => Disposed = true;
    }

    private sealed class Delivery : IConsoleGpuSource, IConsoleGpuDelivery
    {
        internal int CpuRequests;
        internal bool Disposed;
        internal bool HasFrame = true, Ended, RejectCpu;
        public IConsoleGpuDelivery OpenDelivery() => this;
        public event Action? Available;
        internal void Publish() => Available?.Invoke();
        public ulong RequestCpu()
        {
            CpuRequests++;
            if (RejectCpu) throw new IOException();
            return 2;
        }
        public ConsoleGpuFrame? TakeLatest()
        {
            if (Ended) throw new IOException("EXT-GPU");
            if (!HasFrame) return null;
            HasFrame = false;
            return new(33, 1, 0, 1, 4, 2, new(0, false), 0, 1);
        }
        public void Dispose() => Disposed = true;
    }

    [TestMethod]
    public void PointerMovePacerCoalescesHighPollingBurstAndFlushesFinalCoordinate()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsolePointerMovePacer(TimeSpan.FromMilliseconds(8), ticksPerMs * 1_000);
        var sent = new List<(ushort X, ushort Y, long Ms)>();

        // Simulate a 1000 Hz mouse moving continuously for 20 ms (21 samples).
        for (int ms = 0; ms <= 20; ms++)
        {
            ushort x = (ushort)(100 + ms * 3);
            ushort y = (ushort)(200 + ms);
            var action = pacer.Submit(x, y, ms * ticksPerMs, out ushort sx, out ushort sy);
            if (action == ConsolePointerMoveAction.SendNow)
                sent.Add((sx, sy, ms));
            else
                Assert.AreEqual(ConsolePointerMoveAction.Defer, action);
        }

        // Leading edge at 0 ms, then steady 8 ms cadence (8 ms, 16 ms); 17..20 ms coalesced.
        CollectionAssert.AreEqual(
            new[] { ((ushort)100, (ushort)200, 0L), ((ushort)124, (ushort)208, 8L), ((ushort)148, (ushort)216, 16L) },
            sent);
        Assert.IsTrue(pacer.HasPending);
        Assert.AreEqual(TimeSpan.FromMilliseconds(4), pacer.RemainingDelay(20 * ticksPerMs));

        // Trailing flush delivers the exact resting pixel (160, 220) once the interval finishes.
        Assert.IsTrue(pacer.TryFlush(24 * ticksPerMs, out ushort fx, out ushort fy));
        Assert.AreEqual(((ushort)160, (ushort)220), (fx, fy));
        Assert.IsFalse(pacer.HasPending);
        Assert.IsFalse(pacer.TryFlush(25 * ticksPerMs, out _, out _));
    }

    [TestMethod]
    public void PointerMovePacerSuppressesDuplicatesAndFlushesBeforeDiscreteEvent()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsolePointerMovePacer(TimeSpan.FromMilliseconds(8), ticksPerMs * 1_000);

        Assert.AreEqual(ConsolePointerMoveAction.SendNow, pacer.Submit(300, 400, 0, out ushort sx, out ushort sy));
        Assert.AreEqual(((ushort)300, (ushort)400), (sx, sy));

        // Duplicate coordinates are dropped even after the interval expires.
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 2 * ticksPerMs, out _, out _));
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 20 * ticksPerMs, out _, out _));

        // Moving away and back to the last sent coordinate within the window clears pending.
        Assert.AreEqual(ConsolePointerMoveAction.Defer, pacer.Submit(305, 400, 2 * ticksPerMs, out _, out _));
        Assert.IsTrue(pacer.HasPending);
        Assert.AreEqual(ConsolePointerMoveAction.Drop, pacer.Submit(300, 400, 3 * ticksPerMs, out _, out _));
        Assert.IsFalse(pacer.HasPending);

        // Pending drag move flushes to the exact button release coordinate before the button event.
        Assert.AreEqual(ConsolePointerMoveAction.Defer, pacer.Submit(320, 410, 4 * ticksPerMs, out _, out _));
        Assert.IsTrue(pacer.TryFlushForDiscreteEvent(325, 412, 5 * ticksPerMs, out ushort dx, out ushort dy));
        Assert.AreEqual(((ushort)325, (ushort)412), (dx, dy));
        Assert.IsFalse(pacer.HasPending);

        // Without a pending move, a discrete event does not emit a redundant pure-move packet.
        Assert.IsFalse(pacer.TryFlushForDiscreteEvent(325, 412, 6 * ticksPerMs, out _, out _));
        Assert.IsFalse(pacer.TryFlushForDiscreteEvent(330, 415, 7 * ticksPerMs, out _, out _));

        // Reset clears both pending and last-sent state so a new session delivers immediately.
        pacer.Reset();
        Assert.AreEqual(ConsolePointerMoveAction.SendNow, pacer.Submit(330, 415, 8 * ticksPerMs, out sx, out sy));
        Assert.AreEqual(((ushort)330, (ushort)415), (sx, sy));
    }

    [TestMethod]
    public void RelativePointerPacerAccumulatesHighPollingDeltasWithoutCountLoss()
    {
        const long ticksPerMs = 1_000;
        var pacer = new ConsoleRelativePointerPacer(TimeSpan.FromMilliseconds(4), ticksPerMs * 1_000);
        int totalDx = 0, totalDy = 0, packets = 0;

        // Simulate an 8000 Hz mouse (8 samples per ms) for 8 ms (64 raw input packets).
        for (int i = 0; i < 64; i++)
        {
            long ticks = i * (ticksPerMs / 8);
            var action = pacer.Submit(2, -1, ticks, out short sdx, out short sdy);
            if (action == ConsolePointerMoveAction.SendNow)
            {
                packets++;
                totalDx += sdx;
                totalDy += sdy;
            }
        }

        while (pacer.TryFlush(12 * ticksPerMs, out short fdx, out short fdy))
        {
            packets++;
            totalDx += fdx;
            totalDy += fdy;
        }

        Assert.AreEqual(64 * 2, totalDx, "Accumulated relative X counts must be preserved without loss.");
        Assert.AreEqual(64 * -1, totalDy, "Accumulated relative Y counts must be preserved without loss.");
        Assert.IsTrue(packets <= 4, $"Expected 64 high-rate samples to coalesce to <= 4 packets, got {packets}.");
        Assert.IsFalse(pacer.HasPending);
    }

    [TestMethod]
    public void WindowResizeTrackerAbsorbsFullscreenExitTransitionsAndDetectsUserDrag()
    {
        var tracker = new ConsoleWindowResizeTracker();

        // Fullscreen exit restores 2880x1920 -> 1600x1280; intermediate and duplicate trailing events must stay programmatic.
        tracker.Track(2880, 1920, 1600, 1280, expiresAt: 600);
        Assert.IsTrue(tracker.TryConsume(2100, 1500, now: 50), "In-flight intermediate size must not clear the pending target.");
        Assert.IsTrue(tracker.TryConsume(1600, 1280, now: 100), "Final restored target must still match after an intermediate event.");
        Assert.IsTrue(tracker.TryConsume(1604, 1280, now: 150), "Duplicate trailing frame-settle event within grace must match.");

        // A genuine user drag away from the settled target fails immediately even inside the grace window.
        Assert.IsFalse(tracker.TryConsume(1720, 1280, now: 200), "User drag away from settled target must immediately exit fixed mode.");

        // After grace expires on a settled resize, even a small user nudge must be detected as manual.
        tracker.Track(1600, 1280, 1936, 1176, expiresAt: 1000);
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 700));
        Assert.IsFalse(tracker.TryConsume(1940, 1176, now: 1001), "Expired settled entry must not swallow a later small drag.");

        // Chained transitions (SetPresenter restore -> FitWindowToAspect) must both resolve cleanly.
        tracker.Track(2880, 1920, 1600, 1280, expiresAt: 2000);
        tracker.Track(1600, 1280, 1936, 1176, expiresAt: 2000);
        Assert.IsTrue(tracker.TryConsume(1600, 1280, now: 1500));
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 1550));
        Assert.IsTrue(tracker.TryConsume(1936, 1176, now: 1600));
        Assert.IsFalse(tracker.TryConsume(1500, 1000, now: 1650));
    }

    [TestMethod]
    public void MemoryPairFormattingNeverRoundsSubFullUsageUpToCapacity()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            // 99% of 4096 MiB = 4055.04 MiB (3.96 GB): must display 3.9/4.0 GB rather than contradicting 99% with 4.0/4.0 GB.
            Assert.AreEqual("3.9/4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096 * 0.99, 4096, slashSpaced: false));
            Assert.AreEqual("3.9 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096 * 0.99, 4096, slashSpaced: true));
            Assert.AreEqual("4.0/4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(4096, 4096, slashSpaced: false));
            Assert.AreEqual("0.9/1.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(1024 * 0.99, 1024, slashSpaced: false));
            Assert.AreEqual("511/512 MB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatMemoryPairFromMiB(511.8, 512, slashSpaced: false));
            Assert.AreEqual("3.9 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatPairFromGiB(3.96, 4.0));
            Assert.AreEqual("4.0 / 4.0 GB", ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatPairFromGiB(4.0, 4.0));
            Assert.AreEqual(99, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(99.6));
            Assert.AreEqual(100, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(100.0));
            Assert.AreEqual(1, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(0.2));
            Assert.AreEqual(0, ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatClampedPercent(0.0));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [TestMethod]
    public void TransitionalBlankFrameClassifierHoldsInitialEnhancedBlackAndFlatDarkBackdrops()
    {
        const int w = 640, h = 360, stride = w * 4;
        byte[] pixels = new byte[stride * h];

        // Pure black (0,0,0) frame emitted by RDPIDD during Enhanced attach must be held.
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Near-black codec noise (1,1,1) must still be treated as transitional black.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 1;
            pixels[i + 1] = 1;
            pixels[i + 2] = 1;
            pixels[i + 3] = 255;
        }
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Uniform dark Windows LogonUI pre-wallpaper backdrop (#0C0C0C) must be held.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 12;
            pixels[i + 1] = 12;
            pixels[i + 2] = 12;
            pixels[i + 3] = 255;
        }
        Assert.IsTrue(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Pure black wallpaper with a dark Windows taskbar (#202020) along the bottom edge must reveal immediately.
        Array.Clear(pixels);
        int taskbarStart = h - 24;
        for (int y = taskbarStart; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = y * stride + x * 4;
                pixels[idx] = 32;
                pixels[idx + 1] = 32;
                pixels[idx + 2] = 32;
                pixels[idx + 3] = 255;
            }
        }
        Assert.IsFalse(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));

        // Bright solid color (e.g., Windows accent blue #0078D7) is real content and must reveal immediately.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 0xD7;
            pixels[i + 1] = 0x78;
            pixels[i + 2] = 0x00;
            pixels[i + 3] = 255;
        }
        Assert.IsFalse(ConsoleDisplayPolicy.IsTransitionalBlankFrame(w, h, stride, pixels));
    }

    [TestMethod]
    public void ConsoleShortcutLaunchArgumentsRoundTripAndPerVmAumid()
    {
        var vmA = Guid.Parse("3b92533f-bb6a-42a1-abb2-52ed18fd7974");
        var vmB = Guid.Parse("911f5d4d-b477-445b-bf5f-28e17cdecab4");

        string cmdLine = ConsoleAppShortcutService.BuildConsoleLaunchArguments(vmA, "Windows 11 测试机");
        Assert.IsTrue(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine(cmdLine, out var parsed));
        Assert.AreEqual(vmA, parsed.VmId);
        Assert.AreEqual("Windows 11 测试机", parsed.DisplayName);

        Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine("--launch-console --vm not-a-guid", out _));
        Assert.IsFalse(ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine("--launch-console --vm 00000000-0000-0000-0000-000000000000", out _));

        string aumidA = ConsoleAppShortcutService.BuildConsoleAppUserModelId(vmA);
        string aumidB = ConsoleAppShortcutService.BuildConsoleAppUserModelId(vmB);
        Assert.AreNotEqual(aumidA, aumidB);
        Assert.IsTrue(aumidA.Length <= 128);
        Assert.AreEqual("Windows 11", ConsoleAppShortcutService.BuildDefaultConsoleShortcutName("Windows 11"));
        Assert.AreEqual("VM", ConsoleAppShortcutService.BuildDefaultConsoleShortcutName("   "));
    }

    [TestMethod]
    public void ConsoleShortcutRasterizesOsSvgToIcoAndCreatesShellLink()
    {
        string? dir = AppContext.BaseDirectory;
        string? appRoot = null;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "src", "ExHyperV.App");
            if (Directory.Exists(Path.Combine(candidate, "Assets", "OperatingSystems")))
            {
                appRoot = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.IsNotNull(appRoot, $"Could not locate src/ExHyperV.App from {AppContext.BaseDirectory}");
        string osDir = Path.Combine(appRoot, "Assets", "OperatingSystems");
        string[] svgs = Directory.GetFiles(osDir, "*.svg");
        Assert.IsTrue(svgs.Length >= 20, $"Expected OS SVG catalog in {osDir}, found {svgs.Length}");

        foreach (string svg in svgs)
        {
            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeSvgToPng(svg, 256, out byte[] png), $"SVG rasterization failed for {svg}");
            using var ms = new MemoryStream(png);
            using var bmp = new System.Drawing.Bitmap(ms);
            Assert.AreEqual(256, bmp.Width);
            Assert.AreEqual(256, bmp.Height);
            int opaqueColored = 0;
            for (int y = 0; y < 256; y += 4)
            {
                for (int x = 0; x < 256; x += 4)
                {
                    var px = bmp.GetPixel(x, y);
                    if (px.A > 180 && (px.R > 10 || px.G > 10 || px.B > 10)) opaqueColored++;
                }
            }
            Assert.IsTrue(opaqueColored > 40, $"Expected visible colored pixels in rasterized SVG: {svg}");

            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeConsoleOsIconToPng(svg, 256, out byte[] badgedPng), $"Console badged SVG rasterization failed for {svg}");
            using var badgedMs = new MemoryStream(badgedPng);
            using var badgedBmp = new System.Drawing.Bitmap(badgedMs);
            Assert.AreEqual(256, badgedBmp.Width);
            Assert.AreEqual(256, badgedBmp.Height);
            var badgeCenter = badgedBmp.GetPixel(190, 185);
            Assert.IsTrue(badgeCenter.A > 220 && badgeCenter.R < 80 && badgeCenter.G < 90 && badgeCenter.B < 110,
                $"Expected dark circular monitor badge interior at (190,185) for {svg}, got {badgeCenter}");
            var monitorStroke = badgedBmp.GetPixel(190, 164);
            Assert.IsTrue(monitorStroke.A > 220 && monitorStroke.R > 210 && monitorStroke.G > 210 && monitorStroke.B > 210,
                $"Expected bright white mini-monitor bezel at (190,164) for {svg}, got {monitorStroke}");
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.ConsoleShortcutTests." + Guid.NewGuid().ToString("N"));
        try
        {
            var vmId = Guid.NewGuid();
            string iconDir = Path.Combine(tempRoot, "os-icons");
            Directory.CreateDirectory(iconDir);
            string legacyIcoPath = Path.Combine(iconDir, "Ubuntu.ico");
            // Seed a stale unbadged legacy ICO with a newer timestamp to ensure style-tag + content-hash caching bypasses old caches.
            Assert.IsTrue(ConsoleAppShortcutService.TryRasterizeSvgToPng(Path.Combine(osDir, "Ubuntu.svg"), 256, out byte[] legacyPng));
            Assert.IsTrue(ConsoleAppShortcutService.TryBuildIcoFromPng(legacyPng, out byte[] legacyIco));
            File.WriteAllBytes(legacyIcoPath, legacyIco);
            File.SetLastWriteTimeUtc(legacyIcoPath, DateTime.UtcNow.AddDays(1));

            string lnkPath = Path.Combine(tempRoot, "UbuntuDev.lnk");
            string created = ConsoleAppShortcutService.CreateConsoleShortcut(
                lnkPath, vmId, "UbuntuDev", "Ubuntu",
                iconRootDirectory: iconDir,
                assetsRootDirectory: appRoot,
                targetExePath: Environment.ProcessPath);
            Assert.AreEqual(lnkPath, created);
            Assert.IsTrue(File.Exists(lnkPath), "Console .lnk file must be written.");
            Assert.IsTrue(new FileInfo(lnkPath).Length > 100);

            string createdIco = ConsoleAppShortcutService.EnsureOsIconFile("Ubuntu", iconDir, appRoot);
            Assert.IsTrue(File.Exists(createdIco), "Rasterized OS .ico file must be cached.");
            Assert.AreNotEqual(legacyIcoPath, createdIco, "Versioned content-hashed .ico path must differ from legacy path to bust Explorer cache.");
            byte[] icoBytes = File.ReadAllBytes(createdIco);
            Assert.IsTrue(icoBytes.Length > 100);
            Assert.AreEqual(1, icoBytes[2]); // ICON type
            Assert.AreEqual(0, icoBytes[6]); // 256 encoded as 0 in ICO header
            Assert.AreEqual(0, icoBytes[7]);
            Assert.IsFalse(icoBytes.AsSpan().SequenceEqual(legacyIco), "Stale unbadged cached .ico must be regenerated with the mini-monitor badge.");
            Assert.IsTrue(File.ReadAllBytes(legacyIcoPath).AsSpan().SequenceEqual(icoBytes), "Existing legacy .ico must also be updated in-place for older shortcuts.");
            using var icoPngStream = new MemoryStream(icoBytes, 22, icoBytes.Length - 22);
            using var icoBmp = new System.Drawing.Bitmap(icoPngStream);
            var cachedMonitorStroke = icoBmp.GetPixel(190, 164);
            Assert.IsTrue(cachedMonitorStroke.A > 220 && cachedMonitorStroke.R > 210 && cachedMonitorStroke.G > 210 && cachedMonitorStroke.B > 210,
                $"Expected regenerated cached .ico to include mini-monitor badge stroke, got {cachedMonitorStroke}");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ShortcutLaunchTargetAndFallbackIconPreferPortableLauncherOverTransientExtractDir()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "ExHyperV.PortableShortcutTests." + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            string portableExe = Path.Combine(tempRoot, "ExHyperV.exe");
            string transientDir = Path.Combine(tempRoot, "ExHyperV-8241782b7a224549b484f1dc5a5927bd");
            string transientExe = Path.Combine(transientDir, "ExHyperV.exe");
            string assetsDir = Path.Combine(transientDir, "Assets");
            string bundledIco = Path.Combine(assetsDir, "AppIcon.ico");
            Directory.CreateDirectory(assetsDir);
            File.WriteAllBytes(portableExe, [0x4D, 0x5A]);
            File.WriteAllBytes(transientExe, [0x4D, 0x5A]);
            File.WriteAllBytes(bundledIco, [0x00, 0x00, 0x01, 0x00]);

            Assert.AreEqual(portableExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, portableExe, transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, null, transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, Path.Combine(tempRoot, "Missing.exe"), transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, "relative\\ExHyperV.exe", transientExe));
            Assert.AreEqual(transientExe,
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(null, Path.Combine(tempRoot, "NotExe.txt"), transientExe));
            Assert.AreEqual(@"C:\Custom\ExHyperV.exe",
                ConsoleAppShortcutService.ResolveLaunchExecutablePath(@"C:\Custom\ExHyperV.exe", portableExe, transientExe));

            // Portable mode must not point Explorer to the admin-only transient Assets\AppIcon.ico.
            Assert.AreEqual(portableExe,
                ConsoleAppShortcutService.ResolveFallbackAppIconFile(null, portableExe, transientExe));
            Assert.AreEqual(bundledIco,
                ConsoleAppShortcutService.ResolveFallbackAppIconFile(transientDir, null, transientExe));
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public void ConsoleAudioAvoidsUiThreadBlocking()
    {
        string? dir = AppContext.BaseDirectory;
        string? appRoot = null;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "src", "ExHyperV.App");
            if (Directory.Exists(candidate))
            {
                appRoot = candidate;
                break;
            }
            dir = Path.GetDirectoryName(dir);
        }
        Assert.IsNotNull(appRoot, $"Could not locate src/ExHyperV.App from {AppContext.BaseDirectory}");
        string consoleDir = Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Console");

        string playbackSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsolePlayback.cs"));
        Assert.IsTrue(playbackSrc.Contains("ExHyperV Console Audio Out", StringComparison.Ordinal),
            "ConsolePlayback must run WinMM waveOut calls on a dedicated background worker thread.");
        Assert.IsTrue(playbackSrc.Contains("private void RunLoop()", StringComparison.Ordinal),
            "ConsolePlayback must pump audio packets on its worker loop.");
        Assert.IsFalse(playbackSrc.Contains("postUi(() => Play(", StringComparison.Ordinal) ||
                       playbackSrc.Contains("TryEnqueue(() =>\r\n", StringComparison.Ordinal) ||
                       playbackSrc.Contains("TryEnqueue(() =>\n", StringComparison.Ordinal),
            "ConsolePlayback must not enqueue WinMM Play/Reset calls onto the WinUI dispatcher thread.");

        string captureSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleCapture.cs"));
        Assert.IsTrue(captureSrc.Contains("ScheduleReconcile()", StringComparison.Ordinal),
            "ConsoleCapture must reconcile WinMM waveIn state off the UI thread.");
    }

    [TestMethod]
    public void KeyboardHookNormalizesRightShiftAndPreservesTrueExtendedKeys()
    {
        // Windows WH_KEYBOARD_LL sets LLKHF_EXTENDED (0x01) on physical VK_RSHIFT (0xA1 / 0x36),
        // which PS/2 Set 1 and RDP Enhanced Session require as non-extended 0x36.
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA1, 0x36, 0x11, out ushort rShiftScan, out bool rShiftExt));
        Assert.AreEqual((ushort)0x36, rShiftScan);
        Assert.IsFalse(rShiftExt);

        // Synthetic VK_RSHIFT without hardware scancode resolves via MAPVK_VK_TO_VSC_EX -> 0x0036.
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA1, 0x0036, 0x11, out ushort synthRShiftScan, out bool synthRShiftExt));
        Assert.AreEqual((ushort)0x36, synthRShiftScan);
        Assert.IsFalse(synthRShiftExt);

        // XAML fallback path passes VirtualKey.Shift (0x10) with scancode 0x36.
        Assert.IsFalse(ConsoleKeyboardHook.NormalizeExtendedFlag(0x10, 0x36, true));
        Assert.IsFalse(ConsoleKeyboardHook.NormalizeExtendedFlag(0xA0, 0x2A, false));

        // Windows sets IsExtendedKey/LLKHF_EXTENDED on VK_NUMLOCK (0x90 / 0x45), whereas PS/2 Set 1 and
        // RDP require non-extended 0x45 (0xE045 is ignored by Windows Enhanced Session guests).
        Assert.IsFalse(ConsoleKeyboardHook.NormalizeExtendedFlag(0x90, 0x45, true));
        Assert.IsFalse(ConsoleKeyboardHook.NormalizeExtendedFlag(0x00, 0x45, true));
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x90, 0x45, 0x01, out ushort numLockScan, out bool numLockExt));
        Assert.AreEqual((ushort)0x45, numLockScan);
        Assert.IsFalse(numLockExt);
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x90, 0xE045, 0x00, out ushort synthNumLockScan, out bool synthNumLockExt));
        Assert.AreEqual((ushort)0x45, synthNumLockScan);
        Assert.IsFalse(synthNumLockExt);
        // Ctrl+Break (0xE046) must keep extended=true.
        Assert.IsTrue(ConsoleKeyboardHook.NormalizeExtendedFlag(0x03, 0x46, true));

        // Left Shift stays non-extended 0x2A.
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA0, 0x2A, 0x10, out ushort lShiftScan, out bool lShiftExt));
        Assert.AreEqual((ushort)0x2A, lShiftScan);
        Assert.IsFalse(lShiftExt);

        // True extended keys keep extended=true from either LLKHF_EXTENDED or 0xE0xx MAPVK_VK_TO_VSC_EX.
        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA3, 0x1D, 0x11, out ushort rCtrlScan, out bool rCtrlExt));
        Assert.AreEqual((ushort)0x1D, rCtrlScan);
        Assert.IsTrue(rCtrlExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA3, 0xE01D, 0x00, out ushort synthRCtrlScan, out bool synthRCtrlExt));
        Assert.AreEqual((ushort)0x1D, synthRCtrlScan);
        Assert.IsTrue(synthRCtrlExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0xA5, 0xE038, 0x00, out ushort rAltScan, out bool rAltExt));
        Assert.AreEqual((ushort)0x38, rAltScan);
        Assert.IsTrue(rAltExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x2C, 0x37, 0x11, out ushort prtScrScan, out bool prtScrExt));
        Assert.AreEqual((ushort)0x37, prtScrScan);
        Assert.IsTrue(prtScrExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x6A, 0x37, 0x10, out ushort numMulScan, out bool numMulExt));
        Assert.AreEqual((ushort)0x37, numMulScan);
        Assert.IsFalse(numMulExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x6F, 0xE035, 0x00, out ushort numDivScan, out bool numDivExt));
        Assert.AreEqual((ushort)0x35, numDivScan);
        Assert.IsTrue(numDivExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x25, 0x4B, 0x11, out ushort leftArrowScan, out bool leftArrowExt));
        Assert.AreEqual((ushort)0x4B, leftArrowScan);
        Assert.IsTrue(leftArrowExt);

        Assert.IsTrue(ConsoleKeyboardHook.TryResolveScanCode(0x25, 0x4B, 0x10, out ushort numpad4Scan, out bool numpad4Ext));
        Assert.AreEqual((ushort)0x4B, numpad4Scan);
        Assert.IsFalse(numpad4Ext);

        Assert.IsFalse(ConsoleKeyboardHook.TryResolveScanCode(0xFF, 0, 0, out _, out _));

        string consoleDir = LocateConsoleSourceDirectory();
        string hookSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleKeyboardHook.cs"));
        StringAssert.Contains(hookSrc, "MapVirtualKeyW(vk, MapVkToVscEx)");
        string inputSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleWindow.Input.cs"));
        StringAssert.Contains(inputSrc, "ConsoleKeyboardHook.NormalizeExtendedFlag(");
    }

    [TestMethod]
    public unsafe void MixedDpiNativeCursorCreationDisablesOsRescalingAndCompensatesFallback()
    {
        // Windows 11+: thread cursor scaling is set to NONE, so native HCURSOR keeps exact monitor factor.
        Assert.AreEqual(1.0, ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(1.0, 32, 64, threadScalingDisabled: true), 1e-6);
        Assert.AreEqual(1.0, ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(1.0, 32, 48, threadScalingDisabled: true), 1e-6);
        Assert.AreEqual(2.0, ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(2.0, 64, 32, threadScalingDisabled: true), 1e-6);

        // Windows 10 fallback (no SetThreadCursorCreationScaling): pre-compensate for CopyImage -> CreateDpiCursors
        // scaling by (monitorMetricsCursorPx / systemMetricsCursorPx).
        double win10Sec100Pri200 = ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(1.0, 32, 64, threadScalingDisabled: false);
        Assert.AreEqual(2.0, win10Sec100Pri200, 1e-6);
        Assert.AreEqual(32, (32 * (int)Math.Round(32 * win10Sec100Pri200)) / 64);

        double win10Sec100Pri150 = ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(1.0, 32, 48, threadScalingDisabled: false);
        Assert.AreEqual(1.5, win10Sec100Pri150, 1e-6);
        Assert.AreEqual(32, (32 * (int)Math.Round(32 * win10Sec100Pri150)) / 48);

        double win10Sec200Pri100 = ConsoleDisplayPolicy.ComputeNativeCursorCreationFactor(2.0, 64, 32, threadScalingDisabled: false);
        Assert.AreEqual(1.0, win10Sec200Pri100, 1e-6);
        Assert.AreEqual(64, (64 * (int)Math.Round(32 * win10Sec200Pri100)) / 32);

        // Live Windows 11 Win32 check: CopyImage(IMAGE_CURSOR, LR_COPYRETURNORG) under CURSOR_CREATION_SCALING_NONE
        // preserves exact 32x32 pixel size and hotspot without OS DPI rescaling.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
        {
            Assert.IsTrue(NativeLibrary.TryLoad("user32.dll", typeof(DesktopConsoleTests).Assembly, DllImportSearchPath.System32, out nint user32));
            Assert.IsTrue(NativeLibrary.TryGetExport(user32, "SetThreadCursorCreationScaling", out nint setScalingProc));
            var setScaling = (delegate* unmanaged[Stdcall]<uint, uint>)setScalingProc;

            uint saved = setScaling(96);
            nint colorBitmap = 0, maskBitmap = 0, created = 0, copied = 0;
            try
            {
                // Verify NONE(1) blocks CreateDpiCursors during both CreateIconIndirect and CopyImage.
                uint prevInGuard = setScaling(1);
                try
                {
                    Assert.AreEqual(96u, prevInGuard);
                    var header = new TestBitmapInfoHeader
                    {
                        Size = (uint)sizeof(TestBitmapInfoHeader),
                        Width = 32,
                        Height = -32,
                        Planes = 1,
                        BitCount = 32
                    };
                    colorBitmap = TestCreateDIBSection(0, ref header, 0, out nint bits, 0, 0);
                    Assert.AreNotEqual((nint)0, colorBitmap);
                    Assert.AreNotEqual((nint)0, bits);
                    byte[] mask = new byte[4 * 32];
                    maskBitmap = TestCreateBitmap(32, 32, 1, 1, mask);
                    Assert.AreNotEqual((nint)0, maskBitmap);

                    var info = new TestIconInfo { IconFlag = 0, HotX = 5, HotY = 7, Mask = maskBitmap, Color = colorBitmap };
                    created = TestCreateIconIndirect(ref info);
                    Assert.AreNotEqual((nint)0, created);

                    // Exact CopyImage call made by Microsoft.UI.Input.dll::CreateFromHCursor.
                    copied = TestCopyImage(created, 2, 0, 0, 0x4000);
                    Assert.AreNotEqual((nint)0, copied);
                }
                finally
                {
                    setScaling(prevInGuard);
                }

                Assert.IsTrue(TestGetIconInfo(copied, out var outInfo));
                try
                {
                    Assert.AreEqual(5, outInfo.HotX);
                    Assert.AreEqual(7, outInfo.HotY);
                    nint bmHandle = outInfo.Color != 0 ? outInfo.Color : outInfo.Mask;
                    Assert.IsTrue(TestGetObjectBitmap(bmHandle, sizeof(TestBitmap), out var bm) > 0);
                    int actualH = outInfo.Color != 0 ? bm.Height : bm.Height / 2;
                    Assert.AreEqual(32, bm.Width);
                    Assert.AreEqual(32, actualH);
                }
                finally
                {
                    if (outInfo.Color != 0) TestDeleteObject(outInfo.Color);
                    if (outInfo.Mask != 0) TestDeleteObject(outInfo.Mask);
                }
            }
            finally
            {
                if (copied != 0 && copied != created) TestDestroyIcon(copied);
                if (created != 0) TestDestroyIcon(created);
                if (maskBitmap != 0) TestDeleteObject(maskBitmap);
                if (colorBitmap != 0) TestDeleteObject(colorBitmap);
                if (saved != 0) setScaling(saved);
            }
        }

        string consoleDir = LocateConsoleSourceDirectory();
        string surfaceSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleSurface.cs"));
        StringAssert.Contains(surfaceSrc, "SetThreadCursorCreationScaling");
        StringAssert.Contains(surfaceSrc, "TrySetThreadCursorCreationScaling(CursorCreationScalingNone)");
        StringAssert.Contains(surfaceSrc, "GetNativeHostCursorFactor(");

        string connectionSrc = File.ReadAllText(Path.Combine(consoleDir, "ConsoleWindow.Connection.cs"));
        int xamlRootIdx = connectionSrc.IndexOf("Root.XamlRoot is { RasterizationScale: > 0 }", StringComparison.Ordinal);
        int layoutScaleIdx = connectionSrc.IndexOf("if (layoutScale > 0) return layoutScale;", StringComparison.Ordinal);
        Assert.IsTrue(xamlRootIdx >= 0 && layoutScaleIdx > xamlRootIdx,
            "HostScaleFactor must prefer live Root.XamlRoot.RasterizationScale over cached layoutScale.");
    }

    private static string LocateConsoleSourceDirectory()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            string candidate = Path.Combine(dir, "src", "ExHyperV.App", "UI", "Pages", "VirtualMachines", "Console");
            if (Directory.Exists(candidate)) return candidate;
            dir = Path.GetDirectoryName(dir);
        }
        Assert.Fail($"Could not locate Console source directory from {AppContext.BaseDirectory}");
        return string.Empty;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TestBitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TestIconInfo
    {
        public int IconFlag, HotX, HotY;
        public nint Mask, Color;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TestBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public nint Bits;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection")]
    private static partial nint TestCreateDIBSection(nint hdc, ref TestBitmapInfoHeader pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", EntryPoint = "CreateBitmap")]
    private static partial nint TestCreateBitmap(int nWidth, int nHeight, uint nPlanes, uint nBitCount, byte[] lpBits);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static partial int TestGetObjectBitmap(nint h, int c, out TestBitmap pv);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("gdi32.dll", EntryPoint = "DeleteObject")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TestDeleteObject(nint ho);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "CreateIconIndirect")]
    private static partial nint TestCreateIconIndirect(ref TestIconInfo piconinfo);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "CopyImage")]
    private static partial nint TestCopyImage(nint h, uint type, int cx, int cy, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "GetIconInfo")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TestGetIconInfo(nint hIcon, out TestIconInfo piconinfo);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "DestroyIcon")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TestDestroyIcon(nint hIcon);

    private sealed class Connector : IConsoleHostExtensionConnector
    {
        public string BackendId => "External";
        public event Action<Guid>? SnapshotChanged { add { } remove { } }
        public ConsoleExtensionSnapshot Inspect(Guid vmId)
        {
            var ready = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Ready);
            return new(2, ready, ready, ready, ready, ConsoleTransportKind.GpuShared, 4,
                ConsoleCapabilities.Video, ConsoleCapabilities.Video, new(true, false, 1),
                [], null, "EXT-123");
        }
        public IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId) => [];
        public IConsoleConnection Connect(ConsoleConnectionOptions options) => throw new NotSupportedException();
    }
}
