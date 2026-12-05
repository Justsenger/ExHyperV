using System.Text.Json;
using ExHyperV.App;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.ConsoleIpc;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class DesktopConsoleTests
{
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
        Assert.IsTrue(state.TryFallback(ConsoleBackendFailure.BackendUnavailable, true));
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, state.Target);
        Assert.AreEqual(ConsoleSessionMode.External, state.Preference);
    }

    [TestMethod]
    public void ExtensionEntryPreferenceDefaultsOnAndHidesCleanly()
    {
        var type = DesktopJson.Default.AppearanceSettings;
        var legacy = JsonSerializer.Deserialize("""{"DefaultConsoleSession":"External"}""", type)!;
        Assert.IsTrue(legacy.ShowExtensionEntries);
        Assert.AreEqual(ConsoleSessionMode.External, legacy.DefaultConsoleSession);
        var hidden = legacy with { ShowExtensionEntries = false };
        var roundTrip = JsonSerializer.Deserialize(JsonSerializer.Serialize(hidden, type), type)!;
        Assert.IsFalse(roundTrip.ShowExtensionEntries);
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
            ShowExtensionEntries = true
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

        var clamped = (roundTrip with { ShowExtensionEntries = false }).WithoutExternalConsoleDefaults();
        Assert.AreEqual(ConsoleSessionMode.RdpBasic, clamped.GetDefaultConsoleSession(vmA));
        Assert.AreEqual(ConsoleSessionMode.RdpEnhanced, clamped.GetDefaultConsoleSession(vmB));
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
        Assert.IsFalse(ConsoleExtensionCatalog.Ready(offline));
        Assert.AreEqual("EXT-001", offline.DiagnosticId);
        Assert.IsEmpty(offline.AvailableActions);
        CollectionAssert.AreEqual(new[] { "RdpBasic", "RdpEnhanced", "External" }, catalog.Backends.ToArray());
        var connector = new Connector();
        catalog.Register(connector);
        Assert.ThrowsExactly<ArgumentException>(() => catalog.Register(connector));
        var snapshot = catalog.Inspect(vm);
        Assert.IsTrue(ConsoleExtensionCatalog.Ready(snapshot));
        Assert.IsEmpty(snapshot.AvailableActions);
        Assert.IsNull(ConsoleExtensionCatalog.Diagnostic("private/text"));
        Assert.AreEqual("EXT-123", ConsoleExtensionCatalog.Diagnostic("EXT-123"));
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

    private sealed class Delivery : IConsoleGpuSource, IConsoleGpuDelivery
    {
        internal int CpuRequests;
        internal bool Disposed;
        public IConsoleGpuDelivery OpenDelivery() => this;
        public event Action? Available;
        internal void Publish() => Available?.Invoke();
        public ulong RequestCpu() { CpuRequests++; return 2; }
        public ConsoleGpuFrame TakeLatest() => new(33, 1, 0, 1, 4, 2, new(0, false), 0, 1);
        public void Dispose() => Disposed = true;
    }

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
