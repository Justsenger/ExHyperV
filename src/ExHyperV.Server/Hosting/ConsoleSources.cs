using ExHyperV.Server.Localization;
using ExHyperV.Services;

namespace ExHyperV.Server.Hosting;

internal sealed class ConsoleSources(ConsoleDirectory directory)
{
    private sealed record Desktop(Guid Vm, string Backend, string Guest, string Domain);
    private sealed record Key(Desktop Desktop, bool HostCursor, int Width, int Height, uint Scale,
        bool Clipboard, bool AudioOutput, bool AudioInput);
    private sealed class VmGate
    {
        public readonly SemaphoreSlim Lock = new(1, 1);
        public int Refs;
    }
    private readonly object gate = new();
    private readonly Dictionary<Guid, VmGate> vmGates = [];
    private readonly Dictionary<Key, ConsoleSource> sources = [];
    private readonly Dictionary<Desktop, ConsoleController> controllers = [];

    internal int TrackedControllerCount { get { lock (gate) return controllers.Count; } }

    internal async Task Serve(SocketPeer peer, ConsoleRequest request, SocketAuthorization grant, ExtensionAccess? access)
    {
        var o = request.Options;
        string unique = Guid.NewGuid().ToString("N");
        string guest = request.Backend == "RdpBasic" ? "basic" : unique;
        string domain = grant.Subject == "loopback" ? "loopback" : "authenticated";
        if (access != null)
        {
            guest = string.IsNullOrWhiteSpace(access.GuestSession) ? unique : access.GuestSession;
            domain = string.IsNullOrWhiteSpace(access.IsolationDomain) ? unique : access.IsolationDomain;
        }
        bool shareable = guest != unique && domain != unique;
        var desktop = new Desktop(o.VmId, request.Backend, guest, domain);
        var key = new Key(desktop, o.HostCursor, o.Width, o.Height, o.DesktopScale, o.RedirectClipboard, o.RedirectAudioOutput, o.RedirectAudioInput);
        ConsoleSocket? viewer = null;
        ConsoleSource? source = null;
        try
        {
            VmGate vmGate;
            lock (gate)
            {
                if (!vmGates.TryGetValue(o.VmId, out vmGate!)) vmGates.Add(o.VmId, vmGate = new());
                vmGate.Refs++;
            }
            try
            {
                await vmGate.Lock.WaitAsync(peer.Token);
                try
                {
                    peer.Token.ThrowIfCancellationRequested();
                    lock (gate)
                    {
                        if (sources.TryGetValue(key, out source) && source.IsDead)
                        {
                            sources.Remove(key);
                            source = null;
                        }
                        if (source != null) source.Users++;
                    }
                    if (source == null)
                    {
                        var connection = directory.Create(request, access);
                        try
                        {
                            lock (gate)
                            {
                                if (!controllers.TryGetValue(desktop, out var controller)) controllers.Add(desktop, controller = new());
                                source = new(connection, controller) { Users = 1 };
                                sources[key] = source;
                            }
                        }
                        catch
                        {
                            await connection.DisposeAsync();
                            throw;
                        }
                    }
                    var candidate = new ConsoleSocket(peer, source, request, grant);
                    candidate.Attach();
                    viewer = candidate;
                    source.Start();
                }
                finally { vmGate.Lock.Release(); }
            }
            finally
            {
                lock (gate)
                {
                    if (--vmGate.Refs == 0) vmGates.Remove(o.VmId);
                }
            }
            await viewer.Run();
        }
        finally
        {
            if (source != null)
            {
                bool cleanupSource = false;
                try { if (viewer != null) await viewer.Detach(); }
                finally
                {
                    lock (gate)
                    {
                        if (--source.Users == 0)
                        {
                            if (sources.TryGetValue(key, out var active) && ReferenceEquals(active, source))
                                sources.Remove(key);
                            if ((!shareable || !source.Controller.ResetPending)
                                && !sources.Values.Any(s => ReferenceEquals(s.Controller, source.Controller)))
                            {
                                controllers.Remove(desktop);
                            }
                            cleanupSource = true;
                        }
                    }
                    if (cleanupSource)
                    {
                        source.Close();
                        try { await source.Connection.DisconnectAsync(); }
                        finally { await source.Connection.DisposeAsync(); }
                    }
                }
            }
        }
    }
}

internal sealed class ConsoleController
{
    private readonly object gate = new();
    private ConsoleSocket? holder;
    private static long nextGeneration;
    private long generation, lastInput;
    private IConsoleConnection? resetFailed;
    private bool takePending;
    private readonly HashSet<ConsoleSocket> viewers = [];

    internal bool ResetPending { get { lock (gate) return resetFailed != null; } }
    internal bool IsHolder(ConsoleSocket viewer) { lock (gate) return holder == viewer; }

    internal void Join(ConsoleSocket viewer)
    {
        lock (gate)
        {
            if (resetFailed != null && viewers.Count == 0 && viewer.Has(ConsoleRights.Control)
                && viewer.Connection.Input?.ReleaseAllInputs() == true)
                resetFailed = null;
            viewers.Add(viewer);
            if (holder == null && resetFailed == null && viewer.Has(ConsoleRights.Control)) Assign(viewer);
            else viewer.ControlState(false, generation);
        }
    }
    // A replacement connection may join before its input channel accepts the reset.
    // Grant control only after that same authorized connection releases every held input.
    internal void Connected(ConsoleSocket viewer)
    {
        lock (gate)
        {
            if (resetFailed == null || holder != null || !viewers.Contains(viewer) || !viewer.Has(ConsoleRights.Control)) return;
            if (viewer.Connection.Input?.ReleaseAllInputs() != true) return;
            resetFailed = null;
            Assign(viewer);
        }
    }
    internal void Leave(ConsoleSocket viewer)
    {
        lock (gate)
        {
            viewers.Remove(viewer);
            if (holder == viewer) Assign(null);
        }
    }
    private void Assign(ConsoleSocket? next)
    {
        var old = holder;
        holder = null;
        generation = Interlocked.Increment(ref nextGeneration);
        lastInput = 0;
        if (old != null)
        {
            resetFailed = old.Connection;
            if (old.ReleaseHeld()) resetFailed = null;
        }
        if (resetFailed == null) holder = next;
        foreach (var viewer in viewers) viewer.ControlState(holder == viewer, generation);
    }
    internal void UpstreamRelinquished(ConsoleSocket origin)
    {
        lock (gate)
        {
            if (!ReferenceEquals(holder?.Connection, origin.Connection) && !ReferenceEquals(resetFailed, origin.Connection))
            {
                if (viewers.Contains(origin)) origin.ControlState(false, generation);
                return;
            }
            holder?.ClearTrackedInputs();
            holder = null;
            resetFailed = null;
            generation = Interlocked.Increment(ref nextGeneration);
            lastInput = 0;
            foreach (var viewer in viewers) viewer.ControlState(false, generation);
        }
    }
    private void DemandTake(ConsoleSocket viewer, long expected)
    {
        if (!viewers.Contains(viewer) || !viewer.Has(ConsoleRights.Control) || !viewer.BackendCanTakeInput
            || resetFailed != null || expected != generation)
            throw new UnauthorizedAccessException(L.Get("Console_CannotTakeControl"));
    }

    internal async Task Take(ConsoleSocket viewer, long expected, CancellationToken token)
    {
        lock (gate)
        {
            DemandTake(viewer, expected);
            if (takePending) throw new UnauthorizedAccessException(L.Get("Console_CannotTakeControl"));
            takePending = true;
        }
        try
        {
            if (viewer.Connection is ExHyperV.ConsoleIpc.ConsoleIpcSession external && !viewer.BackendAcceptsInput
                && !await external.TakeControlAsync(token, AdmitTake))
                throw new UnauthorizedAccessException(L.Get("Console_CannotTakeControl"));
            await AdmitTake(() =>
            {
                if (!viewer.BackendAcceptsInput)
                    throw new UnauthorizedAccessException(L.Get("Console_CannotTakeControl"));
                if (holder != viewer) Assign(viewer);
                return ValueTask.CompletedTask;
            });
        }
        finally { lock (gate) takePending = false; }

        ValueTask AdmitTake(Func<ValueTask> action) => viewer.AdmitCommand(() =>
        {
            lock (gate)
            {
                DemandTake(viewer, expected);
                token.ThrowIfCancellationRequested();
                return action();
            }
        });
    }
    internal void Report(ConsoleSocket viewer)
    {
        lock (gate) if (viewers.Contains(viewer)) viewer.ControlState(holder == viewer, generation);
    }
    internal void Input(ConsoleSocket viewer, ConsoleRights right, long expected, long sequence, Action submit)
    {
        lock (gate)
        {
            if (holder != viewer || !viewer.Has(right) || !viewer.BackendAcceptsInput || viewer.V2 && (expected != generation || sequence <= lastInput))
                throw new UnauthorizedAccessException(L.Get("Console_NoControlOrStaleInput"));
            if (viewer.V2) lastInput = sequence;
            submit();
        }
    }
}

internal sealed class ConsoleSource
{
    private readonly IConsoleConnection connection;
    private readonly ConsoleController controller;
    internal IConsoleConnection Connection => connection;
    internal ConsoleController Controller => controller;
    internal int Users;
    private bool started;
    private ConsoleDisconnectInfo? disconnectInfo;
    private readonly object gate = new();
    private readonly object mediaGate = new();
    private readonly CancellationTokenSource mediaStop = new();
    internal bool MediaStopped => mediaStop.IsCancellationRequested;
    // All remaining codec parameters are fixed by ConsoleH264Encoder for the current frame size.
    private readonly Dictionary<(string Encoding, bool Regions), ConsoleMediaGroup> groups = [];

    internal ConsoleSource(IConsoleConnection connection, ConsoleController controller)
    {
        this.connection = connection;
        this.controller = controller;
        connection.Disconnected += OnDisconnected;
        if (connection is ExHyperV.ConsoleIpc.ConsoleIpcSession external) external.ViewEnded += StopMedia;
    }

    private void OnDisconnected(ConsoleDisconnectInfo info)
    {
        StopMedia();
        lock (gate) disconnectInfo = info;
    }

    internal bool IsDead
    {
        get
        {
            lock (gate)
                return started && (MediaStopped || connection.State is ConsoleConnectionState.Disconnected or ConsoleConnectionState.Disconnecting);
        }
    }

    internal ConsoleDisconnectInfo? DisconnectInfo
    {
        get { lock (gate) return disconnectInfo; }
    }

    internal ValueTask DeliverMedia(Func<CancellationToken, ValueTask> write)
    {
        // Seal all viewers at the source's transport handoff while the socket can still send its terminal state.
        lock (mediaGate)
            return MediaStopped ? ValueTask.CompletedTask : write(mediaStop.Token);
    }

    private void StopMedia()
    {
        lock (mediaGate) mediaStop.Cancel();
    }

    internal void Close()
    {
        StopMedia();
        connection.Disconnected -= OnDisconnected;
        if (connection is ExHyperV.ConsoleIpc.ConsoleIpcSession external) external.ViewEnded -= StopMedia;
    }

    private Action<ConsoleCursor?>? cursorListeners;
    private ConsoleCursor? lastCursor;
    private bool cursorKnown;

    internal void ObserveCursor(Action<ConsoleCursor?> listener, bool add)
    {
        lock (gate)
        {
            if (connection.Video == null) return;
            if (add)
            {
                if (cursorListeners == null) connection.Video.CursorChanged += CursorChanged;
                cursorListeners += listener;
                if (cursorKnown) listener(lastCursor);
            }
            else
            {
                cursorListeners -= listener;
                if (cursorListeners == null) connection.Video.CursorChanged -= CursorChanged;
            }
        }
    }

    private void CursorChanged(ConsoleCursor? cursor)
    {
        lock (gate) { cursorKnown = true; lastCursor = cursor; cursorListeners?.Invoke(cursor); }
    }

    internal void Start()
    {
        lock (gate)
        {
            if (started) return;
            connection.Start();
            started = true;
            foreach (var group in groups.Values) group.Start();
        }
    }

    internal ConsoleMediaGroup Subscribe(ConsoleSocket viewer, string encoding)
    {
        ConsoleMediaGroup group;
        bool refresh;
        lock (gate)
        {
            var key = (encoding, viewer.V2 && encoding != "h264");
            if (!groups.TryGetValue(key, out group!))
                groups.Add(key, group = new(connection.Video, encoding, key.Item2));
            viewer.SetGroup(group);
            refresh = group.Join(viewer);
            if (started) group.Start();
        }
        if (refresh) group.Refresh();
        return group;
    }

    internal async Task Unsubscribe(ConsoleSocket viewer, ConsoleMediaGroup group)
    {
        Task? stopped = null;
        lock (gate)
        {
            if (group.Leave(viewer))
            {
                groups.Remove((group.Encoding, group.Regions));
                stopped = group.Stop();
            }
        }
        if (stopped != null) await stopped;
    }
}
