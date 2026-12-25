using System.Diagnostics;
using ExHyperV.Tools;
using System.Text;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed partial class ManagedConsoleSession : IAsyncDisposable
{
    private sealed record FrameRecord(
        long Sequence,
        long TickMs,
        int Width,
        int Height,
        ConsoleFrameRegion Damage,
        ConsoleFrameRegion[] DirtyRects);

    private sealed record CachedOcrEntry(
        long Sequence,
        ConsoleCropRect? Crop,
        string? Language,
        bool IncludeWords,
        ConsoleOcrResult Result);

    private sealed class ConnectionHolder(IConsoleConnection connection)
    {
        public IConsoleConnection Connection { get; } = connection;
        public int ActiveUsers;
        public volatile bool Retired;
        public TaskCompletionSource? DrainTcs;
    }

    private sealed class ConnectionLease(ManagedConsoleSession owner, ConnectionHolder holder) : IDisposable
    {
        private int released;
        public IConsoleConnection Connection => holder.Connection;
        public bool IsRetired => holder.Retired;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
                owner.ReleaseConnectionLease(holder);
        }
    }

    private sealed class GateToken
    {
        public volatile bool Held;
    }

    private sealed class DetachedConsoleConnection(string backendId) : IConsoleConnection
    {
        public string BackendId { get; } = backendId;
        public ConsoleConnectionState State => ConsoleConnectionState.Disconnected;
        public IConsoleVideoSource? Video => null;
        public IConsoleInput? Input => null;
        public IConsoleClipboard? Clipboard => null;
        public IConsoleAudioOutput? AudioOutput => null;
        public IConsoleAudioInput? AudioInput => null;
        public event Action? Connected { add { } remove { } }
        public event Action? LoginCompleted { add { } remove { } }
        public event Action<ConsoleDisconnectInfo>? Disconnected { add { } remove { } }
        public void Start() => throw new InvalidOperationException(L.Get("Vis_ReconnectFirst"));
        public Task DisconnectAsync() => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Dispose() { }
    }

    private const int MaxFrameHistory = 256;
    private const int MaxTraceEntries = 64;
    private const int MaxOcrCachePerFrame = 6;
    private readonly object gate = new();
    private readonly SemaphoreSlim operationGate = new(1, 1);
    private readonly AsyncLocal<GateToken?> rollbackGateToken = new();
    private readonly List<TaskCompletionSource> waiters = [];
    private readonly Queue<FrameRecord> frameHistory = new();
    private readonly Queue<ConsoleTraceEntry> traceHistory = new();
    private readonly List<CachedOcrEntry> cachedOcrEntries = [];
    private ConnectionHolder? connectionHolder;
    private string lastBackendId;
    private ConsoleConnectionOptions lastOptions;
    private bool connected;
    private bool loginCompleted;
    private bool clipboardAvailable;
    private bool audioOutputAvailable;
    private bool audioInputAvailable;
    private bool disconnected;
    private bool disposed;
    private int guestWidth;
    private int guestHeight;
    private long lastFrameSequence;
    private long lastFrameTickMs;
    private long evictedUpToSequence;
    private bool lastFrameIsBlank = true;
    private ConsoleDisconnectInfo? lastDisconnect;
    private string? lastClipboardText;
    private string? lastClipboardHtml;
    private byte[]? lastClipboardDib;
    private long clipboardUpdateCount;
    private DateTimeOffset? lastClipboardUpdatedAt;
    private ConsoleScreenMark[] lastMarks = [];
    private long lastMarksFrameSequence;
    private int lastMarksGuestWidth;
    private int lastMarksGuestHeight;
    private ConsoleLastImageMapping? lastImageMapping;
    private ConsoleClickMarker? lastClick;
    private ConsoleCursorInfo lastCursor = ConsoleCursorAnalyzer.Hidden(0);
    private long cursorChangeCount;
    private int clickTextMissStreak;
    private int unchangedInteractiveStreak;
    private string? boundCheckpointId;

    public Guid SessionId { get; internal set; }
    public Guid VmId { get; }
    public string BackendId { get { lock (gate) return connectionHolder?.Connection.BackendId ?? lastBackendId; } }
    public ConsoleConnectionOptions LastOptions { get { lock (gate) return lastOptions; } }
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.UtcNow;
    public IConsoleConnection Connection { get { lock (gate) return connectionHolder?.Connection ?? new DetachedConsoleConnection(lastBackendId); } }
    public string? BoundCheckpointId { get { lock (gate) return boundCheckpointId; } }
    public long LastFrameSequence { get { lock (gate) return lastFrameSequence; } }
    public bool LastFrameIsBlank { get { lock (gate) return lastFrameIsBlank; } }
    public bool IsDisconnected { get { lock (gate) return disconnected; } }
    public ConsoleLastImageMapping? LastImageMapping { get { lock (gate) return lastImageMapping; } }
    public ConsoleClickMarker? LastClick { get { lock (gate) return lastClick; } }
    public ConsoleCursorInfo CursorInfo { get { lock (gate) return lastCursor; } }
    public long CursorChangeCount { get { lock (gate) return cursorChangeCount; } }

    internal ManagedConsoleSession(Guid vmId, ConsoleConnectionOptions options, IConsoleConnection connection)
    {
        VmId = vmId;
        lastOptions = options;
        lastBackendId = connection.BackendId;
        connectionHolder = new ConnectionHolder(connection);
        AttachConnectionLocked(connection);
    }

    public async Task<IDisposable> AcquireOperationLockAsync(CancellationToken cancellationToken)
    {
        await operationGate.WaitAsync(cancellationToken);
        return new OperationReleaser(operationGate);
    }

    internal Task<IDisposable> AcquireOperationGateAsync(CancellationToken cancellationToken)
    {
        var token = new GateToken();
        rollbackGateToken.Value = token;
        return AcquireOperationGateCoreAsync(token, cancellationToken);
    }

    private async Task<IDisposable> AcquireOperationGateCoreAsync(GateToken token, CancellationToken cancellationToken)
    {
        await operationGate.WaitAsync(cancellationToken);
        token.Held = true;
        return new OperationGateReleaser(operationGate, token);
    }

    private sealed class OperationReleaser(SemaphoreSlim gate) : IDisposable
    {
        private int released;
        public void Dispose() { if (Interlocked.Exchange(ref released, 1) == 0) gate.Release(); }
    }

    private sealed class OperationGateReleaser(SemaphoreSlim gate, GateToken token) : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                token.Held = false;
                gate.Release();
            }
        }
    }

    private ConnectionLease? TryLeaseConnection()
    {
        lock (gate)
        {
            if (disposed || connectionHolder is null || connectionHolder.Retired)
                return null;
            connectionHolder.ActiveUsers++;
            return new ConnectionLease(this, connectionHolder);
        }
    }

    private void ReleaseConnectionLease(ConnectionHolder holder)
    {
        TaskCompletionSource? drainToSignal = null;
        lock (gate)
        {
            holder.ActiveUsers--;
            if (holder.ActiveUsers == 0 && holder.Retired)
                drainToSignal = holder.DrainTcs;
        }
        drainToSignal?.TrySetResult();
    }

    private ConsoleFrame? CaptureFrameSafe()
    {
        using var connLease = TryLeaseConnection();
        if (connLease is null) return null;
        try
        {
            return connLease.Connection.Video?.CaptureFrame();
        }
        catch (ObjectDisposedException)
        {
            return null;
        }
    }

    private async Task RetireAndDisposeConnectionAsync(ConnectionHolder? holder)
    {
        if (holder is null) return;
        Task? drainTask = null;
        lock (gate)
        {
            holder.Retired = true;
            if (ReferenceEquals(connectionHolder, holder))
                connectionHolder = null;
            if (holder.ActiveUsers > 0)
            {
                holder.DrainTcs ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                drainTask = holder.DrainTcs.Task;
            }
            SignalWaitersLocked();
        }

        try { holder.Connection.Input?.ReleaseAllInputs(); } catch { }
        DetachConnection(holder.Connection);

        if (drainTask is not null)
        {
            try { await drainTask.WaitAsync(TimeSpan.FromSeconds(5)); } catch { }
        }

        try { await holder.Connection.DisconnectAsync(); }
        catch { }
        finally
        {
            try { await holder.Connection.DisposeAsync(); } catch { }
        }
    }

    public void BindCheckpoint(string? checkpointId, string? name = null)
    {
        _ = name;
        lock (gate)
        {
            boundCheckpointId = string.IsNullOrWhiteSpace(checkpointId) ? null : checkpointId.Trim();
        }
    }

    private void AttachConnectionLocked(IConsoleConnection target)
    {
        clipboardAvailable = target.Clipboard?.IsAvailable == true;
        audioOutputAvailable = target.AudioOutput?.IsAvailable == true;
        audioInputAvailable = target.AudioInput?.IsAvailable == true;

        target.Connected += OnConnected;
        target.LoginCompleted += OnLoginCompleted;
        target.Disconnected += OnDisconnected;
        if (target.Video is { } video)
        {
            video.FrameReceived += OnFrameReceived;
            video.CursorChanged += OnCursorChanged;
        }
        if (target.Clipboard is { } clipboard)
        {
            clipboard.ClipboardAvailabilityChanged += OnClipboardChanged;
            clipboard.ClipboardReceived += OnClipboardReceived;
        }
        if (target.AudioOutput is { } audioOut)
            audioOut.AvailabilityChanged += OnAudioOutputChanged;
        if (target.AudioInput is { } audioIn)
            audioIn.AvailabilityChanged += OnAudioInputChanged;
    }

    private void DetachConnection(IConsoleConnection target)
    {
        target.Connected -= OnConnected;
        target.LoginCompleted -= OnLoginCompleted;
        target.Disconnected -= OnDisconnected;
        if (target.Video is { } video)
        {
            video.FrameReceived -= OnFrameReceived;
            video.CursorChanged -= OnCursorChanged;
        }
        if (target.Clipboard is { } clipboard)
        {
            clipboard.ClipboardAvailabilityChanged -= OnClipboardChanged;
            clipboard.ClipboardReceived -= OnClipboardReceived;
        }
        if (target.AudioOutput is { } audioOut)
            audioOut.AvailabilityChanged -= OnAudioOutputChanged;
        if (target.AudioInput is { } audioIn)
            audioIn.AvailabilityChanged -= OnAudioInputChanged;
    }

    internal async Task ReconnectAsync(
        ConsoleConnectionOptions newOptions,
        Func<IConsoleConnection> createConnection,
        int waitForFirstFrameMs,
        bool wakeOnBlank,
        CancellationToken cancellationToken)
    {
        using var opLock = rollbackGateToken.Value is { Held: true }
            ? null
            : await AcquireOperationLockAsync(cancellationToken);

        ConnectionHolder? oldHolder;
        lock (gate)
        {
            if (disposed) throw new ObjectDisposedException(nameof(ManagedConsoleSession));
            oldHolder = connectionHolder;
        }

        await RetireAndDisposeConnectionAsync(oldHolder);

        IConsoleConnection newConnection;
        try
        {
            newConnection = createConnection();
        }
        catch
        {
            lock (gate)
            {
                connected = false;
                loginCompleted = false;
                disconnected = true;
                clipboardAvailable = false;
                audioOutputAvailable = false;
                audioInputAvailable = false;
                SignalWaitersLocked();
            }
            throw;
        }

        var newHolder = new ConnectionHolder(newConnection);
        bool wasDisposed;
        lock (gate)
        {
            wasDisposed = disposed;
            if (wasDisposed)
            {
                connected = false;
                loginCompleted = false;
                disconnected = true;
                SignalWaitersLocked();
            }
            else
            {
                connectionHolder = newHolder;
                lastBackendId = newConnection.BackendId;
                lastOptions = newOptions;
                connected = false;
                loginCompleted = false;
                disconnected = false;
                lastDisconnect = null;
                guestWidth = 0;
                guestHeight = 0;
                lastFrameSequence = 0;
                lastFrameTickMs = 0;
                evictedUpToSequence = 0;
                lastFrameIsBlank = true;
                lastMarks = [];
                lastMarksFrameSequence = 0;
                lastMarksGuestWidth = 0;
                lastMarksGuestHeight = 0;
                cachedOcrEntries.Clear();
                lastImageMapping = null;
                lastClick = null;
                clickTextMissStreak = 0;
                unchangedInteractiveStreak = 0;
                lastCursor = ConsoleCursorAnalyzer.Hidden(0);
                cursorChangeCount = 0;
                frameHistory.Clear();
                AttachConnectionLocked(newConnection);
                SignalWaitersLocked();
            }
        }

        if (wasDisposed)
        {
            try { await newConnection.DisposeAsync(); } catch { }
            throw new ObjectDisposedException(nameof(ManagedConsoleSession));
        }

        try
        {
            newConnection.Start();
            if (waitForFirstFrameMs > 0)
                await WaitForFirstFrameAsync(waitForFirstFrameMs, wakeOnBlank, cancellationToken);
        }
        catch
        {
            await RetireAndDisposeConnectionAsync(newHolder);
            lock (gate)
            {
                connected = false;
                loginCompleted = false;
                disconnected = true;
                clipboardAvailable = false;
                audioOutputAvailable = false;
                audioInputAvailable = false;
                SignalWaitersLocked();
            }
            throw;
        }
    }

    public ConsoleSessionSnapshot Snapshot()
    {
        lock (gate)
        {
            var conn = connectionHolder?.Connection;
            return new ConsoleSessionSnapshot(
                SessionId,
                VmId,
                conn?.BackendId ?? lastBackendId,
                conn?.State.ToString() ?? nameof(ConsoleConnectionState.Disconnected),
                connected && !disconnected,
                loginCompleted,
                conn?.Video?.SupportsResize == true,
                conn?.Clipboard?.IsAvailable == true || clipboardAvailable,
                conn?.AudioOutput?.IsAvailable == true || audioOutputAvailable,
                conn?.AudioInput?.IsAvailable == true || audioInputAvailable,
                guestWidth,
                guestHeight,
                lastFrameSequence,
                lastFrameIsBlank,
                lastCursor,
                boundCheckpointId,
                CreatedAt,
                lastDisconnect?.ErrorCode,
                lastDisconnect?.Error);
        }
    }

    public ConsoleClipboardSnapshot ClipboardSnapshot()
    {
        lock (gate)
        {
            bool available = connectionHolder?.Connection.Clipboard?.IsAvailable == true || clipboardAvailable;
            return new ConsoleClipboardSnapshot(
                available,
                lastClipboardText is not null, lastClipboardText,
                lastClipboardHtml is not null, lastClipboardHtml,
                lastClipboardDib is { Length: > 0 }, lastClipboardDib?.Length ?? 0,
                clipboardUpdateCount,
                lastClipboardUpdatedAt);
        }
    }

    public void RecordLastClick(int guestX, int guestY)
    {
        lock (gate) lastClick = new ConsoleClickMarker(guestX, guestY);
    }

    public int RecordClickTextOutcome(bool matched)
    {
        lock (gate)
        {
            if (matched)
            {
                clickTextMissStreak = 0;
                return 0;
            }
            return ++clickTextMissStreak;
        }
    }

    public void RecordScreenInspection()
    {
        lock (gate)
        {
            clickTextMissStreak = 0;
            unchangedInteractiveStreak = 0;
        }
    }

    public (string? Warning, bool CircuitBroken) RecordActionWithBreaker(string action, int? guestX, int? guestY, bool changed, string? note = null)
    {
        lock (gate)
        {
            clickTextMissStreak = 0;
            var entry = new ConsoleTraceEntry(DateTimeOffset.UtcNow, action, guestX, guestY, changed, lastFrameSequence, note);
            while (traceHistory.Count >= MaxTraceEntries) traceHistory.Dequeue();
            traceHistory.Enqueue(entry);

            if (changed)
            {
                unchangedInteractiveStreak = 0;
                return (null, false);
            }

            bool isPassive = string.Equals(action, "mouse:move", StringComparison.OrdinalIgnoreCase);
            if (!isPassive)
                unchangedInteractiveStreak++;

            if (!isPassive && unchangedInteractiveStreak >= 5)
                return (L.Format("Con_StuckCircuitBreak", unchangedInteractiveStreak), true);

            if (traceHistory.Count < 3) return (null, false);
            var recent = traceHistory.TakeLast(3).ToArray();
            if (recent.Any(e => e.Changed)) return (null, false);

            bool sameAction = recent.All(e => string.Equals(e.Action, action, StringComparison.OrdinalIgnoreCase));
            if (sameAction)
            {
                if (guestX.HasValue && guestY.HasValue && recent.All(e => e.GuestX.HasValue && e.GuestY.HasValue))
                {
                    bool nearby = recent.All(e => Math.Abs(e.GuestX!.Value - guestX.Value) <= 32 && Math.Abs(e.GuestY!.Value - guestY.Value) <= 32);
                    if (nearby)
                        return (L.Get("Con_StuckNearby"), false);
                }
                return (L.Get("Con_StuckRepeated"), false);
            }

            if (traceHistory.Count >= 4 && traceHistory.TakeLast(4).All(e => !e.Changed))
                return (L.Format("Con_StuckMixed", 4), false);
            return (null, false);
        }
    }

    public ConsoleTraceEntry[] GetTrace(int limit = 20)
    {
        lock (gate)
        {
            return traceHistory.TakeLast(Math.Clamp(limit, 1, MaxTraceEntries)).ToArray();
        }
    }

    public (int Width, int Height) GuestSize
    {
        get
        {
            lock (gate)
            {
                if (guestWidth > 0 && guestHeight > 0) return (guestWidth, guestHeight);
            }
            using var frame = CaptureFrameSafe();
            if (frame is not null)
            {
                RecordFrame(frame);
                return (frame.Width, frame.Height);
            }
            return (0, 0);
        }
    }

    public void SetMarks(ConsoleScreenMark[] marks, long frameSequence, int width, int height)
    {
        lock (gate)
        {
            lastMarks = marks;
            lastMarksFrameSequence = frameSequence;
            lastMarksGuestWidth = width;
            lastMarksGuestHeight = height;
        }
    }

    public ConsoleScreenMark GetMark(int markId, bool allowStale = false)
    {
        lock (gate)
        {
            if (lastMarks.Length == 0)
                throw new ArgumentException(L.Get("Con_NoMarksGenerated"));
            var match = lastMarks.FirstOrDefault(m => m.MarkId == markId);
            if (match is null)
                throw new ArgumentException(L.Format("Con_MarkNotFound", markId, lastMarks.Length));
            if (!allowStale)
            {
                if (lastMarksGuestWidth > 0 && guestWidth > 0 && (lastMarksGuestWidth != guestWidth || lastMarksGuestHeight != guestHeight))
                    throw new InvalidOperationException(L.Get("Con_MarkResChanged"));
                var changedSince = GetChangedRegionSinceLocked(lastMarksFrameSequence);
                if (changedSince is { IsEmpty: false } r)
                {
                    bool coversWhole = r.Width >= Math.Max(1, guestWidth) * 0.85 && r.Height >= Math.Max(1, guestHeight) * 0.85;
                    bool overlapsTarget = r.X < match.X + match.Width && r.X + r.Width > match.X
                        && r.Y < match.Y + match.Height && r.Y + r.Height > match.Y;
                    if (coversWhole || overlapsTarget)
                        throw new InvalidOperationException(L.Format("Con_MarkRegionChanged", markId, lastMarksFrameSequence, lastFrameSequence));
                }
            }
            return match;
        }
    }

    public (ConsoleScreenMark[] Marks, long FrameSequence) GetMarksSnapshot()
    {
        lock (gate) return (lastMarks, lastMarksFrameSequence);
    }

    public ConsoleFrameRegion? GetChangedRegionSince(long baselineSequence)
    {
        lock (gate) return GetChangedRegionSinceLocked(baselineSequence);
    }

    private ConsoleFrameRegion? GetChangedRegionSinceLocked(long baselineSequence)
    {
        if (evictedUpToSequence > baselineSequence && guestWidth > 0 && guestHeight > 0)
            return new ConsoleFrameRegion(0, 0, guestWidth, guestHeight);

        ConsoleFrameRegion merged = default;
        bool found = false;
        foreach (var item in frameHistory)
        {
            if (item.Sequence <= baselineSequence || item.Damage.IsEmpty) continue;
            merged = found ? merged.Union(item.Damage) : item.Damage;
            found = true;
        }
        return found ? merged : null;
    }

    public async Task<bool> WaitForFirstFrameAsync(int timeoutMs, bool wakeOnBlank, CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + Math.Max(0, timeoutMs);
        bool gotAny = await WaitUntilAsync(() => (connected && lastFrameSequence > 0) || disconnected, timeoutMs, cancellationToken);
        if (!gotAny || IsDisconnected) return gotAny;

        if (LastFrameIsBlank)
        {
            long remaining = deadline - Environment.TickCount64;
            int extraWait = (int)Math.Clamp(remaining, 0, 450);
            if (extraWait > 0)
                await WaitUntilAsync(() => !lastFrameIsBlank || disconnected, extraWait, cancellationToken);
        }

        if (wakeOnBlank && LastFrameIsBlank && !IsDisconnected)
        {
            using var connLease = TryLeaseConnection();
            if (connLease?.Connection.Input is { } input)
            {
                try
                {
                    input.SendPointer(1, 1, ConsolePointerButton.None, false, 0);
                    input.SendPointer(2, 2, ConsolePointerButton.None, false, 0);
                }
                catch (Exception ex) { CoreDiagnostics.Report("McpConsoleWakeFailed", TraceEventType.Verbose, error: ex); }
            }
        }

        if (LastFrameIsBlank && !IsDisconnected)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining > 0)
                await WaitUntilAsync(() => !lastFrameIsBlank || disconnected, (int)remaining, cancellationToken);
        }
        return true;
    }

    public Task<bool> WaitForNonBlankAsync(int timeoutMs, CancellationToken cancellationToken)
        => WaitUntilAsync(() => (lastFrameSequence > 0 && !lastFrameIsBlank) || disconnected, timeoutMs, cancellationToken);

    public Task<bool> WaitForFrameAfterAsync(long sinceSequence, int timeoutMs, CancellationToken cancellationToken, int minChangedArea = 0)
        => WaitUntilAsync(() => HasSignificantChangeSinceLocked(sinceSequence, minChangedArea) || disconnected, timeoutMs, cancellationToken);

    public Task<bool> WaitForClipboardUpdateAsync(long sinceCount, int timeoutMs, CancellationToken cancellationToken)
        => WaitUntilAsync(() => clipboardUpdateCount > sinceCount || disconnected, timeoutMs, cancellationToken);

    public Task<bool> WaitForLoginOrClipboardAsync(int timeoutMs, CancellationToken cancellationToken)
        => WaitUntilAsync(() => loginCompleted || clipboardAvailable || disconnected, timeoutMs, cancellationToken);

    public Task<bool> WaitForSizeAsync(int width, int height, int timeoutMs, CancellationToken cancellationToken)
    {
        int evenWidth = width & ~1;
        return WaitUntilAsync(
            () => ((guestWidth == width || guestWidth == evenWidth) && guestHeight == height) || disconnected,
            timeoutMs,
            cancellationToken);
    }

    public async Task<bool> WaitForIdleAsync(
        long baselineSequence,
        int maxWaitMs,
        int settleMs,
        CancellationToken cancellationToken,
        bool requireChange = true,
        int minWaitMs = 0,
        int minChangedArea = 0,
        int firstChangeTimeoutMs = 0)
    {
        if (IsDisconnected) return false;
        if (maxWaitMs <= 0)
        {
            lock (gate) return !disconnected && (!requireChange || HasSignificantChangeSinceLocked(baselineSequence, minChangedArea));
        }

        settleMs = Math.Clamp(settleMs, 40, maxWaitMs);
        long nowStart = Environment.TickCount64;
        long deadline = nowStart + maxWaitMs;
        long earliestFinish = nowStart + Math.Clamp(minWaitMs, 0, maxWaitMs);

        if (requireChange)
        {
            int initialChangeWindow = firstChangeTimeoutMs > 0
                ? Math.Clamp(Math.Max(firstChangeTimeoutMs, minWaitMs), 50, maxWaitMs)
                : maxWaitMs;
            bool sawChange = await WaitUntilAsync(
                () => HasSignificantChangeSinceLocked(baselineSequence, minChangedArea) || disconnected,
                initialChangeWindow,
                cancellationToken);
            if (!sawChange || IsDisconnected) return false;
        }

        if (minWaitMs > 0)
        {
            long minRemain = earliestFinish - Environment.TickCount64;
            if (minRemain > 0)
                await WaitUntilAsync(() => disconnected, (int)minRemain, cancellationToken);
            if (IsDisconnected) return false;
        }

        while (true)
        {
            long observedSeq;
            long observedTick;
            lock (gate)
            {
                if (disconnected) return false;
                (observedSeq, observedTick) = GetLatestSignificantFrameLocked(minChangedArea);
            }

            long now = Environment.TickCount64;
            long quietFor = observedTick > 0 ? now - observedTick : settleMs;
            if (quietFor >= settleMs) return true;

            long remainingDeadline = deadline - now;
            if (remainingDeadline <= 0) return false;

            int waitSlice = (int)Math.Min(settleMs - quietFor, remainingDeadline);
            bool moreFrames = await WaitUntilAsync(
                () => HasSignificantChangeSinceLocked(observedSeq, minChangedArea) || disconnected,
                waitSlice,
                cancellationToken);
            if (IsDisconnected) return false;
            if (!moreFrames)
            {
                long finalQuiet = observedTick > 0 ? Environment.TickCount64 - observedTick : settleMs;
                return finalQuiet >= settleMs;
            }
        }
    }

    private bool HasSignificantChangeSinceLocked(long sinceSequence, int minChangedArea)
    {
        if (lastFrameSequence <= sinceSequence) return false;
        if (minChangedArea <= 0) return true;
        if (evictedUpToSequence > sinceSequence) return true;
        foreach (var item in frameHistory)
        {
            if (item.Sequence <= sinceSequence) continue;
            if (IsFrameSignificant(item, minChangedArea)) return true;
        }
        return false;
    }

    private (long Sequence, long TickMs) GetLatestSignificantFrameLocked(int minChangedArea)
    {
        if (minChangedArea <= 0 || frameHistory.Count == 0)
            return (lastFrameSequence, lastFrameTickMs);

        long latestSeq = 0;
        long latestTick = 0;
        foreach (var item in frameHistory)
        {
            if (IsFrameSignificant(item, minChangedArea))
            {
                latestSeq = item.Sequence;
                latestTick = item.TickMs;
            }
        }
        return (latestSeq, latestTick);
    }

    private static bool IsFrameSignificant(FrameRecord item, int minChangedArea)
    {
        if (minChangedArea <= 0) return true;
        if (item.DirtyRects.Length > 0)
        {
            foreach (var rect in item.DirtyRects)
            {
                if ((long)rect.Width * rect.Height >= minChangedArea) return true;
            }
            return false;
        }
        return item.Damage.IsEmpty || (long)item.Damage.Width * item.Damage.Height >= minChangedArea;
    }

    private bool RecordFrame(ConsoleFrame frame) => RecordFrameCore(frame, forceBlankScan: true);

    private bool RecordFrameCore(ConsoleFrame frame, bool forceBlankScan)
    {
        long now = Environment.TickCount64;
        bool shouldScanBlank;
        if (forceBlankScan)
        {
            shouldScanBlank = true;
        }
        else
        {
            lock (gate)
                shouldScanBlank = lastFrameIsBlank || frame.HasFullDamage || guestWidth != frame.Width || guestHeight != frame.Height;
        }

        bool blank = shouldScanBlank && ConsoleImageEncoder.IsBlankFrame(frame);
        ConsoleFrameRegion damage = frame.HasFullDamage
            ? new ConsoleFrameRegion(0, 0, frame.Width, frame.Height)
            : frame.Damage;
        ConsoleFrameRegion[] dirtyRects = frame.HasFullDamage
            ? [new ConsoleFrameRegion(0, 0, frame.Width, frame.Height)]
            : (frame.DirtyRegions is { Count: > 0 } rects ? rects.ToArray() : (damage.IsEmpty ? [] : [damage]));

        lock (gate)
        {
            if (frame.Sequence > lastFrameSequence)
            {
                bool sizeChanged = (guestWidth > 0 && guestWidth != frame.Width) || (guestHeight > 0 && guestHeight != frame.Height);
                if (sizeChanged)
                {
                    frameHistory.Clear();
                    evictedUpToSequence = Math.Max(evictedUpToSequence, frame.Sequence - 1);
                    cachedOcrEntries.Clear();
                    lastImageMapping = null;
                }
                lastFrameSequence = frame.Sequence;
                lastFrameTickMs = now;
                guestWidth = frame.Width;
                guestHeight = frame.Height;
                lastFrameIsBlank = blank;
                while (frameHistory.Count >= MaxFrameHistory)
                {
                    var dropped = frameHistory.Dequeue();
                    if (dropped.Sequence > evictedUpToSequence) evictedUpToSequence = dropped.Sequence;
                }
                frameHistory.Enqueue(new FrameRecord(frame.Sequence, now, frame.Width, frame.Height, damage, dirtyRects));
                SignalWaitersLocked();
            }
            else if (forceBlankScan && guestWidth == 0 && frame.Width > 0)
            {
                guestWidth = frame.Width;
                guestHeight = frame.Height;
                lastFrameIsBlank = blank;
            }
        }
        return blank;
    }

    private async Task<bool> WaitUntilAsync(Func<bool> predicate, int timeoutMs, CancellationToken cancellationToken)
    {
        if (timeoutMs <= 0)
        {
            lock (gate) return predicate();
        }

        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            TaskCompletionSource waiter;
            lock (gate)
            {
                if (predicate()) return true;
                waiter = new(TaskCreationOptions.RunContinuationsAsynchronously);
                waiters.Add(waiter);
            }

            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0)
            {
                RemoveWaiter(waiter);
                lock (gate) return predicate();
            }

            try
            {
                await waiter.Task.WaitAsync(TimeSpan.FromMilliseconds(remaining), cancellationToken);
            }
            catch (TimeoutException)
            {
                RemoveWaiter(waiter);
                lock (gate) return predicate();
            }
            catch
            {
                RemoveWaiter(waiter);
                throw;
            }
        }
    }

    private void RemoveWaiter(TaskCompletionSource waiter)
    {
        lock (gate) waiters.Remove(waiter);
    }

    private void SignalWaitersLocked()
    {
        if (waiters.Count == 0) return;
        foreach (var waiter in waiters) waiter.TrySetResult();
        waiters.Clear();
    }

    private void OnConnected()
    {
        lock (gate)
        {
            connected = true;
            SignalWaitersLocked();
        }
    }

    private void OnLoginCompleted()
    {
        lock (gate)
        {
            loginCompleted = true;
            SignalWaitersLocked();
        }
    }

    private void OnDisconnected(ConsoleDisconnectInfo info)
    {
        lock (gate)
        {
            disconnected = true;
            lastDisconnect = info;
            clipboardAvailable = false;
            audioOutputAvailable = false;
            audioInputAvailable = false;
            SignalWaitersLocked();
        }
    }

    private void OnFrameReceived(ConsoleFrame frame) => RecordFrameCore(frame, forceBlankScan: false);

    private void OnCursorChanged(ConsoleCursor? cursor)
    {
        long nextCount = Interlocked.Increment(ref cursorChangeCount);
        var info = ConsoleCursorAnalyzer.Analyze(cursor, nextCount);
        lock (gate)
        {
            lastCursor = info;
            SignalWaitersLocked();
        }
    }

    private void OnClipboardChanged(bool available)
    {
        lock (gate)
        {
            clipboardAvailable = available;
            SignalWaitersLocked();
        }
    }

    private void OnClipboardReceived(ConsoleClipboardData data)
    {
        string? newText = null;
        string? newHtml = null;
        byte[]? newDib = null;

        foreach (var fmt in data.Formats)
        {
            if (fmt.Id == 13)
            {
                string t = Encoding.Unicode.GetString(fmt.Data.Span);
                newText = t.EndsWith('\0') ? t[..^1] : t;
            }
            else if (fmt.Id == 8 && fmt.Data.Length >= 40)
            {
                newDib = fmt.Data.ToArray();
            }
            else if (string.Equals(fmt.Name, "HTML Format", StringComparison.OrdinalIgnoreCase))
            {
                string h = Encoding.UTF8.GetString(fmt.Data.Span);
                newHtml = h.EndsWith('\0') ? h[..^1] : h;
            }
        }

        if (newText is null && newHtml is null && newDib is null) return;
        lock (gate)
        {
            lastClipboardText = newText;
            lastClipboardHtml = newHtml;
            lastClipboardDib = newDib;
            clipboardUpdateCount++;
            lastClipboardUpdatedAt = DateTimeOffset.UtcNow;
            SignalWaitersLocked();
        }
    }

    private void OnAudioOutputChanged(bool available)
    {
        lock (gate)
        {
            audioOutputAvailable = available;
            SignalWaitersLocked();
        }
    }

    private void OnAudioInputChanged(bool available)
    {
        lock (gate)
        {
            audioInputAvailable = available;
            SignalWaitersLocked();
        }
    }

    public async ValueTask DisposeAsync()
    {
        ConnectionHolder? target;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            disconnected = true;
            target = connectionHolder;
            connectionHolder = null;
            SignalWaitersLocked();
        }

        try
        {
            await RetireAndDisposeConnectionAsync(target);
        }
        finally
        {
            operationGate.Dispose();
        }
    }
}
