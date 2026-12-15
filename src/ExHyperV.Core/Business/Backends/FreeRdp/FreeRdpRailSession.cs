using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using ExHyperV.Tools;

namespace ExHyperV.Services;

internal readonly record struct RailRect16(short Left, short Top, short Right, short Bottom);

internal sealed record RailWindowState(
    uint WindowId,
    uint FieldFlags,
    uint OwnerWindowId,
    uint Style,
    uint ExtendedStyle,
    uint ShowState,
    int OffsetX,
    int OffsetY,
    uint Width,
    uint Height,
    int VisibleOffsetX,
    int VisibleOffsetY,
    string? Title,
    RailRect16[] VisibilityRects);

internal interface IConsoleAppSession : IAsyncDisposable, IDisposable
{
    bool IsReady { get; }
    bool GpuPresentationEnabled { get; }
    uint GfxCodecMask { get; }
    IConsoleClipboard? Clipboard { get; }
    IConsoleAudioOutput? AudioOutput { get; }
    IConsoleAudioInput? AudioInput { get; }
    event Action? Connected;
    event Action? LoginCompleted;
    event Action<bool>? RailReady;
    event Action<ConsoleDisconnectInfo>? Disconnected;
    event Action<RailWindowState, bool>? WindowStateUpdated;
    event Action<uint>? WindowDeleted;
    event Action<uint, int, int, byte[]>? WindowSurfaceUpdated;
    event Action<uint, int, int>? WindowGpuSurfaceReady;
    event Action<uint, int, int, byte[]>? WindowIconUpdated;
    event Action<uint, uint>? ExecuteResultReceived;
    event Action<uint, bool, ushort, int, int>? LocalMoveSizeReceived;
    event Action<ConsoleFrame>? DesktopFrameReceived;
    event Action<ConsoleCursor?>? CursorChanged;
    bool EnableGpuPresentation(bool enable);
    bool AttachWindowHwnd(uint windowId, nint hwnd);
    int FlushWindowPresent(uint windowId, bool forceOpen) => 0;
    void Start();
    bool Execute(string program, string? arguments);
    bool ActivateWindow(uint windowId, bool enabled);
    bool MoveWindow(uint windowId, short left, short top, short right, short bottom);
    bool SendSystemCommand(uint windowId, uint command);
    bool SendKey(ushort scanCode, bool extended, bool down);
    bool SendPause();
    bool SendPointer(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0);
    bool SynchronizeKeyboard(ConsoleKeyboardToggleState flags);
    bool ReleaseAllInputs();
    Task DisconnectAsync();
}

internal sealed partial class FreeRdpRailSession : IConsoleAppSession, IConsoleClipboard, IConsoleFileClipboard, IConsoleRemoteFileSource
{
    private readonly object gate = new();
    private readonly ConsoleConnectionOptions options;
    private readonly string? domain;
    private readonly string? username;
    private string? password;
    private readonly string? initialProgram;
    private readonly string? initialArguments;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConsoleInputBuffer inputs;
    private IConsoleNativeConnection? native;
    private Timer? inputRetry;
    private bool started, stopping, connected, railReady, connectTimedOut;
    private bool gpuPresentationRequested, gpuPresentationEnabled;
    private uint clipboardRevision;
    private bool clipboardAvailable, audioOutputAvailable, audioInputAvailable;
    private ConsoleAudioFormat? lastAudioOutputFormat, audioInputFormat;
    private long audioOutputSequence, audioStartStamp;
    private TimeSpan lastAudioOutputTimestamp;
    private readonly AudioOutputEndpoint? audioOutput;
    private readonly AudioInputEndpoint? audioInput;

    internal FreeRdpRailSession(
        ConsoleConnectionOptions options,
        string? domain,
        string? username,
        string? password,
        string? program,
        string? arguments)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        if (!ConsolePayload.IsDesktopSize(options.Width, options.Height))
            throw new ArgumentOutOfRangeException(nameof(options.Width));
        if (options.DesktopScale is < 100 or > 500)
            throw new ArgumentOutOfRangeException(nameof(options.DesktopScale));

        this.options = options;
        this.domain = domain;
        this.username = username;
        this.password = password;
        initialProgram = string.IsNullOrWhiteSpace(program) ? null : program;
        initialArguments = initialProgram == null ? null : arguments;
        if (options.RedirectAudioOutput) audioOutput = new(this);
        if (options.RedirectAudioInput) audioInput = new(this);
        inputs = new((kind, data) => native is not null && native.Send(kind, data))
        {
            Width = options.Width,
            Height = options.Height
        };
    }

    internal int DesktopWidth => options.Width;
    internal int DesktopHeight => options.Height;
    public bool IsReady { get { lock (gate) return CanSendInput && railReady; } }
    public bool GpuPresentationEnabled { get { lock (gate) return gpuPresentationEnabled; } }
    public uint GfxCodecMask { get { lock (gate) return native?.GfxCodecMask ?? 0u; } }
    public IConsoleClipboard? Clipboard => options.RedirectClipboard ? this : null;
    public IConsoleAudioOutput? AudioOutput => audioOutput;
    public IConsoleAudioInput? AudioInput => audioInput;
    bool IConsoleClipboard.IsAvailable { get { lock (gate) return clipboardAvailable && !stopping && connected; } }

    public event Action? Connected;
    public event Action? LoginCompleted;
    public event Action<bool>? RailReady;
    public event Action<ConsoleDisconnectInfo>? Disconnected;
    public event Action<RailWindowState, bool>? WindowStateUpdated;
    public event Action<uint>? WindowDeleted;
    public event Action<uint, int, int, byte[]>? WindowSurfaceUpdated;
    public event Action<uint, int, int>? WindowGpuSurfaceReady;
    public event Action<uint, int, int, byte[]>? WindowIconUpdated;
    public event Action<uint, uint>? ExecuteResultReceived;
    public event Action<uint, bool, ushort, int, int>? LocalMoveSizeReceived;
    public event Action<ConsoleFrame>? DesktopFrameReceived;
    public event Action<ConsoleCursor?>? CursorChanged;
    public event Action<ConsoleClipboardData>? ClipboardReceived;
    public event Action<bool>? ClipboardAvailabilityChanged;

    public bool EnableGpuPresentation(bool enable)
    {
        IConsoleNativeConnection? target;
        lock (gate)
        {
            if (stopping) return false;
            gpuPresentationRequested = enable;
            target = native;
            if (target is null) return enable;
        }
        bool ok = target.EnableRailGpu(enable);
        lock (gate)
        {
            if (native == target) gpuPresentationEnabled = enable && ok && !stopping;
            return ok;
        }
    }

    public bool AttachWindowHwnd(uint windowId, nint hwnd)
    {
        if (windowId == 0) return false;
        IConsoleNativeConnection? target;
        lock (gate)
        {
            if (hwnd != 0 && stopping) return false;
            target = native;
        }
        return target is not null && target.AttachRailWindowHwnd(windowId, hwnd);
    }

    public int FlushWindowPresent(uint windowId, bool forceOpen)
    {
        if (windowId == 0) return 0;
        IConsoleNativeConnection? target;
        lock (gate)
        {
            if (stopping) return 0;
            target = native;
        }
        return target is not null ? target.FlushRailWindow(windowId, forceOpen) : 0;
    }

    public void Start()
    {
        lock (gate)
        {
            if (started || stopping) throw new InvalidOperationException("This RAIL session has already been started or stopped.");
            started = true;
            _ = Task.Factory.StartNew(Run, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }

    private void Run()
    {
        uint error = 0;
        string? message = null;
        IConsoleNativeConnection? owned = null;
        try
        {
            owned = FreeRdpNative.CreateRail(options, domain, username, Interlocked.Exchange(ref password, null),
                initialProgram, initialArguments, OnNativeEvent, OnNativeFrame);
            bool wantGpu;
            lock (gate)
            {
                native = owned;
                if (!stopping && filesReceived != null) owned.Send(15, [1, 0, 0, 0]);
                wantGpu = gpuPresentationRequested && !stopping;
                if (stopping) owned.Stop();
            }
            if (wantGpu)
            {
                bool enabled = owned.EnableRailGpu(true);
                lock (gate)
                {
                    if (native == owned) gpuPresentationEnabled = enabled && !stopping;
                }
            }
            if (options.HostCursor)
            {
                Span<byte> mode = [1, 0, 0, 0];
                owned.Send(8, mode);
            }
            using var deadline = new Timer(_ =>
            {
                lock (gate)
                {
                    if (stopping || connected) return;
                    connectTimedOut = true;
                    stopping = true;
                    native?.Stop();
                }
            }, null, options.ConnectTimeout, Timeout.InfiniteTimeSpan);
            error = owned.Run();
        }
        catch (Exception ex) { error = 0xffffffff; message = ex.Message; }
        finally
        {
            lock (gate)
            {
                native = null;
                stopping = true;
                connected = false;
                railReady = false;
                gpuPresentationEnabled = false;
                ClearFileState();
                inputRetry?.Dispose();
                inputRetry = null;
                inputs.Clear();
            }
            try { owned?.Dispose(); }
            catch (Exception ex) { error = 0xffffffff; message ??= ex.Message; }
            bool notifyClip, notifyAudio, notifyAudioInput;
            lock (gate)
            {
                if (connectTimedOut) { error = 0xfffffffe; message = "The Hyper-V RAIL app session timed out."; }
                notifyClip = clipboardAvailable;
                notifyAudio = audioOutputAvailable;
                notifyAudioInput = audioInputAvailable;
                clipboardAvailable = false;
                audioOutputAvailable = false;
                audioInputAvailable = false;
                audioInputFormat = null;
            }
            if (notifyClip) Raise(ClipboardAvailabilityChanged, false);
            if (notifyAudio) audioOutput?.RaiseAvailabilityChanged(false);
            if (notifyAudioInput) audioInput?.RaiseAvailabilityChanged(false);
            completion.TrySetResult();
            Raise(Disconnected, new ConsoleDisconnectInfo(error, message));
        }
    }

    private void OnNativeFrame(ConsoleFrame frame)
    {
        var handlers = DesktopFrameReceived;
        if (handlers is null) return;
        foreach (Action<ConsoleFrame> handler in handlers.GetInvocationList())
        {
            using var borrowed = frame.Retain();
            try { handler(borrowed); }
            catch (Exception ex) { CoreDiagnostics.Report("RailFrameObserverFailed", error: ex); }
        }
    }

    private void OnNativeEvent(uint kind, byte[] data, uint a, uint b)
    {
        lock (gate) { if (stopping || !started) return; }
        switch (kind)
        {
            case 1:
                lock (gate)
                {
                    if (stopping || connected) return;
                    connected = true;
                    audioStartStamp = Stopwatch.GetTimestamp();
                }
                Raise(Connected);
                break;
            case 2:
                Raise(LoginCompleted);
                break;
            case 4:
                if (options.RedirectClipboard && ConsolePayload.TryReadClipboard(data, out var clip))
                {
                    bool deliver;
                    lock (gate) deliver = !stopping && a == clipboardRevision;
                    if (deliver) Raise(ClipboardReceived, clip);
                }
                break;
            case 5:
                bool avail = options.RedirectClipboard && a != 0;
                lock (gate) { if (stopping || clipboardAvailable == avail) return; clipboardAvailable = avail; if (!avail) ClearFileState(); }
                Raise(ClipboardAvailabilityChanged, avail);
                break;
            case 6:
                if (a == 7) CoreDiagnostics.Report("AudioInputWriteFailed", TraceEventType.Warning, details: $"error={b}", vmId: options.VmId);
                break;
            case 8:
                bool outAvail = a != 0;
                lock (gate) { if (stopping || audioOutput is null || audioOutputAvailable == outAvail) return; audioOutputAvailable = outAvail; }
                audioOutput.RaiseAvailabilityChanged(outAvail);
                break;
            case 9:
                if (data.Length == 0 || data.Length > ConsolePayload.MaxAudioPacketBytes
                    || !ConsolePayload.TryDecodeAudioFormat(a, b, out var decodedFormat)
                    || !ConsolePayload.TryGetAudioFrameAlignment(decodedFormat!, out int alignment)
                    || data.Length % alignment != 0) return;
                ConsoleAudioPacket packet;
                lock (gate)
                {
                    if (stopping || !connected || audioOutput is null) return;
                    var fmt = lastAudioOutputFormat == decodedFormat ? lastAudioOutputFormat! : (lastAudioOutputFormat = decodedFormat!);
                    if (audioStartStamp == 0) audioStartStamp = Stopwatch.GetTimestamp();
                    var elapsed = Stopwatch.GetElapsedTime(audioStartStamp);
                    if (elapsed < lastAudioOutputTimestamp) elapsed = lastAudioOutputTimestamp;
                    else lastAudioOutputTimestamp = elapsed;
                    packet = new ConsoleAudioPacket(fmt, data, audioOutputSequence++, elapsed);
                }
                audioOutput.RaiseAudioReceived(packet);
                break;
            case 10:
            {
                bool inAvail = a != 0;
                ConsoleAudioFormat? inFmt = null;
                if (inAvail && !ConsolePayload.TryDecodeAudioFormat(a, b, out inFmt)) return;
                lock (gate)
                {
                    if (stopping || audioInput is null) return;
                    if (!inAvail && !audioInputAvailable && audioInputFormat is null) return;
                    audioInputAvailable = inAvail;
                    audioInputFormat = inAvail ? inFmt : null;
                }
                audioInput.RaiseAvailabilityChanged(inAvail);
                break;
            }
            case 11:
                int cw = (int)(a & 0xFFFF), ch = (int)(a >> 16);
                int hx = (int)(b & 0xFFFF), hy = (int)(b >> 16);
                if (cw > 0 && ch > 0 && cw <= 384 && ch <= 384 && data.Length == cw * ch * 4 && hx < cw && hy < ch &&
                    !FreeRdpConsoleConnection.IsFullyTransparentCursor(data))
                    Raise(CursorChanged, new ConsoleCursor(cw, ch, hx, hy, data));
                else
                    Raise(CursorChanged, null);
                break;
            case >= 12 and <= 16:
                if (options.RedirectClipboard) OnFileEvent(kind, data, a, b);
                break;
            case 20:
                if (TryParseWindowState(data, out var state))
                    Raise(WindowStateUpdated, state, b != 0);
                break;
            case 21:
                Raise(WindowDeleted, a);
                break;
            case 22:
            {
                int w = (int)(b & 0xFFFFu), h = (int)(b >> 16);
                if (a != 0 && ConsolePayload.IsFrame(data, (uint)w, (uint)h))
                    Raise(WindowSurfaceUpdated, a, w, h, data);
                break;
            }
            case 23:
            {
                int w = (int)(b & 0xFFFFu), h = (int)(b >> 16);
                if (a != 0 && w is > 0 and <= 256 && h is > 0 and <= 256 && data.Length == w * h * 4)
                    Raise(WindowIconUpdated, a, w, h, data);
                break;
            }
            case 24:
                Raise(ExecuteResultReceived, a, b);
                break;
            case 25:
                if (data.Length == 8)
                {
                    int px = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(0, 4));
                    int py = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
                    Raise(LocalMoveSizeReceived, a, (b & 1u) != 0, (ushort)(b >> 16), px, py);
                }
                break;
            case 26:
                lock (gate) { railReady = true; }
                Raise(RailReady, a != 0);
                break;
            case 27:
            {
                int w = (int)(b & 0xFFFFu), h = (int)(b >> 16);
                if (a != 0 && w is > 0 and <= 8192 && h is > 0 and <= 8192)
                    Raise(WindowGpuSurfaceReady, a, w, h);
                break;
            }
        }
    }

    private static bool TryParseWindowState(byte[] data, out RailWindowState state)
    {
        state = null!;
        if (data.Length < 56) return false;
        ReadOnlySpan<byte> s = data;
        uint windowId = BinaryPrimitives.ReadUInt32LittleEndian(s[0..4]);
        uint fieldFlags = BinaryPrimitives.ReadUInt32LittleEndian(s[4..8]);
        uint ownerWindowId = BinaryPrimitives.ReadUInt32LittleEndian(s[8..12]);
        uint style = BinaryPrimitives.ReadUInt32LittleEndian(s[12..16]);
        uint extStyle = BinaryPrimitives.ReadUInt32LittleEndian(s[16..20]);
        uint showState = BinaryPrimitives.ReadUInt32LittleEndian(s[20..24]);
        int offsetX = BinaryPrimitives.ReadInt32LittleEndian(s[24..28]);
        int offsetY = BinaryPrimitives.ReadInt32LittleEndian(s[28..32]);
        uint width = BinaryPrimitives.ReadUInt32LittleEndian(s[32..36]);
        uint height = BinaryPrimitives.ReadUInt32LittleEndian(s[36..40]);
        int visOffsetX = BinaryPrimitives.ReadInt32LittleEndian(s[40..44]);
        int visOffsetY = BinaryPrimitives.ReadInt32LittleEndian(s[44..48]);
        uint titleLen = BinaryPrimitives.ReadUInt32LittleEndian(s[48..52]);
        uint visRectCount = BinaryPrimitives.ReadUInt32LittleEndian(s[52..56]);
        if ((long)56 + titleLen + (long)visRectCount * 8 != data.Length) return false;
        string? title = (fieldFlags & 0x00000004u) != 0
            ? Encoding.UTF8.GetString(s.Slice(56, (int)titleLen))
            : null;
        var rects = visRectCount == 0 ? [] : new RailRect16[visRectCount];
        int offset = 56 + (int)titleLen;
        for (int i = 0; i < rects.Length; i++, offset += 8)
        {
            rects[i] = new RailRect16(
                BinaryPrimitives.ReadInt16LittleEndian(s[offset..(offset + 2)]),
                BinaryPrimitives.ReadInt16LittleEndian(s[(offset + 2)..(offset + 4)]),
                BinaryPrimitives.ReadInt16LittleEndian(s[(offset + 4)..(offset + 6)]),
                BinaryPrimitives.ReadInt16LittleEndian(s[(offset + 6)..(offset + 8)]));
        }
        state = new RailWindowState(windowId, fieldFlags, ownerWindowId, style, extStyle, showState,
            offsetX, offsetY, width, height, visOffsetX, visOffsetY, title, rects);
        return true;
    }

    public bool Execute(string program, string? arguments)
    {
        if (string.IsNullOrWhiteSpace(program)) return false;
        byte[] progBytes = Encoding.UTF8.GetBytes(program);
        byte[] argBytes = string.IsNullOrEmpty(arguments) ? [] : Encoding.UTF8.GetBytes(arguments);
        if (progBytes.Length > 2048 || argBytes.Length > 4096) return false;
        byte[] buf = new byte[8 + progBytes.Length + argBytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(0, 4), (uint)progBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(buf.AsSpan(4, 4), (uint)argBytes.Length);
        progBytes.CopyTo(buf, 8);
        argBytes.CopyTo(buf, 8 + progBytes.Length);
        return SendRaw(20, buf);
    }

    public bool ActivateWindow(uint windowId, bool enabled)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], windowId);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[4..8], enabled ? 1u : 0u);
        return SendRaw(21, buf);
    }

    public bool MoveWindow(uint windowId, short left, short top, short right, short bottom)
    {
        Span<byte> buf = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], windowId);
        BinaryPrimitives.WriteInt16LittleEndian(buf[4..6], left);
        BinaryPrimitives.WriteInt16LittleEndian(buf[6..8], top);
        BinaryPrimitives.WriteInt16LittleEndian(buf[8..10], right);
        BinaryPrimitives.WriteInt16LittleEndian(buf[10..12], bottom);
        return SendRaw(22, buf);
    }

    public bool SendSystemCommand(uint windowId, uint command)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(buf[0..4], windowId);
        BinaryPrimitives.WriteUInt32LittleEndian(buf[4..8], command);
        return SendRaw(23, buf);
    }

    public bool SendKey(ushort scanCode, bool extended, bool down)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool ok = inputs.Key(scanCode, extended, down);
            ScheduleInputRetry();
            return ok;
        }
    }

    internal bool SendUnicodeKey(ushort unicodeCode, bool down)
    {
        if (unicodeCode == 0) return false;
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool ok = inputs.UnicodeKey(unicodeCode, down);
            ScheduleInputRetry();
            return ok;
        }
    }

    public bool SendPointer(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool ok = inputs.Pointer(x, y, button, down, wheel);
            ScheduleInputRetry();
            return ok;
        }
    }

    public bool SendPause() => SendRaw(6, ReadOnlySpan<byte>.Empty);

    public bool ReleaseAllInputs()
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            inputs.ReleaseAll();
            ScheduleInputRetry();
            return true;
        }
    }

    public bool SynchronizeKeyboard(ConsoleKeyboardToggleState flags)
    {
        if (((uint)flags & ~15u) != 0) return false;
        Span<byte> data = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)flags);
        return SendRaw(5, data);
    }

    public bool SetClipboard(ConsoleClipboardData clipboard)
    {
        if (!ConsolePayload.TryWriteClipboard(clipboard, out var data)) return false;
        lock (gate)
        {
            if (!clipboardAvailable || stopping || !connected || native is null || !native.Send(4, data)) return false;
            unchecked { clipboardRevision++; }
            ClearFileState();
            return true;
        }
    }

    private bool CanSendInput => !stopping && connected && native is not null;

    private bool SendRaw(uint kind, ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            if (kind is >= 20 and <= 23 && !railReady) return false;
            return native!.Send(kind, data);
        }
    }

    private void ScheduleInputRetry()
    {
        if (inputs.HasPending)
        {
            inputRetry ??= new Timer(_ => RetryInputs(), null, Timeout.Infinite, Timeout.Infinite);
            inputRetry.Change(10, Timeout.Infinite);
        }
        else inputRetry?.Change(Timeout.Infinite, Timeout.Infinite);
    }

    private void RetryInputs()
    {
        lock (gate)
        {
            if (!CanSendInput) return;
            try { inputs.Flush(); ScheduleInputRetry(); }
            catch { _ = DisconnectAsync(); }
        }
    }

    public Task DisconnectAsync()
    {
        lock (gate)
        {
            if (!stopping)
            {
                stopping = true;
                ClearFileState();
                if (!started)
                {
                    password = null;
                    completion.TrySetResult();
                }
                else native?.Stop();
            }
            return completion.Task;
        }
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());
    public void Dispose() => _ = DisconnectAsync();

    private bool IsAudioOutputAvailable { get { lock (gate) return audioOutputAvailable && !stopping && connected; } }
    private bool IsAudioInputAvailable { get { lock (gate) return audioInputAvailable && !stopping && connected; } }
    private ConsoleAudioFormat? CurrentAudioInputFormat { get { lock (gate) return audioInputAvailable && !stopping && connected ? audioInputFormat : null; } }

    private bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (samples.IsEmpty || samples.Length > ConsolePayload.MaxAudioPacketBytes
            || !ConsolePayload.TryGetAudioFrameAlignment(format, out int alignment)
            || samples.Length % alignment != 0) return false;

        int packetLength = 12 + samples.Length;
        byte[]? rented = packetLength > 4096 ? ArrayPool<byte>.Shared.Rent(packetLength) : null;
        try
        {
            Span<byte> packet = rented is not null ? rented.AsSpan(0, packetLength) : stackalloc byte[packetLength];
            ConsolePayload.WriteAudioInputHeader(packet, format, samples.Length);
            samples.CopyTo(packet[12..]);
            lock (gate)
            {
                if (!CanSendInput || !audioInputAvailable || format != audioInputFormat) return false;
                return native!.Send(7, packet);
            }
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private sealed class AudioOutputEndpoint(FreeRdpRailSession owner) : IConsoleAudioOutput
    {
        public bool IsAvailable => owner.IsAudioOutputAvailable;
        public event Action<bool>? AvailabilityChanged;
        public event Action<ConsoleAudioPacket>? AudioReceived;
        internal void RaiseAvailabilityChanged(bool available) => Raise(AvailabilityChanged, available);
        internal void RaiseAudioReceived(ConsoleAudioPacket packet) => Raise(AudioReceived, packet);
    }

    private sealed class AudioInputEndpoint(FreeRdpRailSession owner) : IConsoleAudioInput
    {
        public bool IsAvailable => owner.IsAudioInputAvailable;
        public ConsoleAudioFormat? Format => owner.CurrentAudioInputFormat;
        public event Action<bool>? AvailabilityChanged;
        public bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples) => owner.SendAudio(format, samples);
        internal void RaiseAvailabilityChanged(bool available) => Raise(AvailabilityChanged, available);
    }

    private static void Raise(Action? handlers)
    { if (handlers is not null) foreach (Action h in handlers.GetInvocationList()) { try { h(); } catch { } } }
    private static void Raise<T>(Action<T>? handlers, T v)
    { if (handlers is not null) foreach (Action<T> h in handlers.GetInvocationList()) { try { h(v); } catch { } } }
    private static void Raise<T1, T2>(Action<T1, T2>? handlers, T1 a, T2 b)
    { if (handlers is not null) foreach (Action<T1, T2> h in handlers.GetInvocationList()) { try { h(a, b); } catch { } } }
    private static void Raise<T1, T2, T3>(Action<T1, T2, T3>? handlers, T1 a, T2 b, T3 c)
    { if (handlers is not null) foreach (Action<T1, T2, T3> h in handlers.GetInvocationList()) { try { h(a, b, c); } catch { } } }
    private static void Raise<T1, T2, T3, T4>(Action<T1, T2, T3, T4>? handlers, T1 a, T2 b, T3 c, T4 d)
    { if (handlers is not null) foreach (Action<T1, T2, T3, T4> h in handlers.GetInvocationList()) { try { h(a, b, c, d); } catch { } } }
    private static void Raise<T1, T2, T3, T4, T5>(Action<T1, T2, T3, T4, T5>? handlers, T1 a, T2 b, T3 c, T4 d, T5 e)
    { if (handlers is not null) foreach (Action<T1, T2, T3, T4, T5> h in handlers.GetInvocationList()) { try { h(a, b, c, d, e); } catch { } } }
}
