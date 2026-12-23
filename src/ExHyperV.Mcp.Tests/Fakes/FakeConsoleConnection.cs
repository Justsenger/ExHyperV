using System.Text;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Fakes;

internal sealed class FakeConsoleConnection :
    IConsoleConnection,
    IConsoleVideoSource,
    IConsoleInput,
    IConsoleClipboard,
    IConsoleAudioOutput,
    IConsoleAudioInput
{
    private readonly bool clipboardAvailable;
    private readonly bool audioAvailable;
    private readonly bool audioInputAvailable;
    private ConsoleFrame? latestFrame;
    private int activeLeases;

    public FakeConsoleConnection(
        string backendId,
        bool supportsResize,
        bool clipboardAvailable,
        bool audioAvailable = false,
        bool audioInputAvailable = false)
    {
        BackendId = backendId;
        SupportsResize = supportsResize;
        this.clipboardAvailable = clipboardAvailable;
        this.audioAvailable = audioAvailable;
        this.audioInputAvailable = audioInputAvailable;
    }

    public string BackendId { get; }
    public ConsoleConnectionState State { get; private set; } = ConsoleConnectionState.Disconnected;
    public IConsoleVideoSource? Video => this;
    public IConsoleInput? Input => this;
    public IConsoleClipboard? Clipboard => clipboardAvailable ? this : null;
    public IConsoleAudioOutput? AudioOutput => audioAvailable ? this : null;
    public IConsoleAudioInput? AudioInput => audioInputAvailable ? this : null;
    public bool SupportsResize { get; }
    bool IConsoleClipboard.IsAvailable => clipboardAvailable && State == ConsoleConnectionState.Connected;
    bool IConsoleAudioOutput.IsAvailable => audioAvailable && State == ConsoleConnectionState.Connected;
    bool IConsoleAudioInput.IsAvailable => audioInputAvailable && State == ConsoleConnectionState.Connected;
    ConsoleAudioFormat? IConsoleAudioInput.Format => audioInputAvailable
        ? new ConsoleAudioFormat(16000, 1, ConsoleAudioSampleFormat.Signed16LittleEndian)
        : null;
    event Action<bool>? IConsoleAudioInput.AvailabilityChanged { add { } remove { } }

    public Action<FakeConsoleConnection>? OnStart { get; init; }
    public Action<FakeConsoleConnection, int, int, uint>? OnResize { get; init; }
    public Action<FakeConsoleConnection, ushort, ushort, ConsolePointerButton, bool, short>? OnPointer { get; init; }
    public bool EmitLoginOnConnect { get; init; } = true;

    public int ActiveFrameLeases => Volatile.Read(ref activeLeases);
    public int ReleasedAllCount { get; private set; }
    public int PauseCount { get; private set; }
    public int DisconnectCount { get; private set; }
    public int DisposeCount { get; private set; }
    public ConsoleKeyboardToggleState? LastToggleState { get; private set; }
    public int SentAudioPackets { get; private set; }
    public int SentAudioBytes { get; private set; }
    public (int Width, int Height, uint Scale)? LastResizeRequest { get; private set; }
    public List<(ushort X, ushort Y, ConsolePointerButton Button)> Clicks { get; } = [];
    public List<(ushort X, ushort Y, ConsolePointerButton Button, bool Down, short Wheel)> PointerEvents { get; } = [];
    public List<IReadOnlyList<ConsoleKeyEvent>> KeyBatches { get; } = [];
    public List<(ushort Code, bool Down)> UnicodeEvents { get; } = [];
    public ConsoleClipboardData? LastClipboard { get; private set; }
    public int RejectNextSendKeys { get; set; }

    public event Action? Connected;
    public event Action? LoginCompleted;
    public event Action<ConsoleDisconnectInfo>? Disconnected;
    public event Action<ConsoleFrame>? FrameReceived;
    public event Action<ConsoleCursor?>? CursorChanged;
    public event Action<uint>? ResizeRejected { add { } remove { } }
    public event Action<bool>? ClipboardAvailabilityChanged;
    public event Action<ConsoleClipboardData>? ClipboardReceived;
    public event Action<bool>? AvailabilityChanged;
    public event Action<ConsoleAudioPacket>? AudioReceived;

    public void Start()
    {
        State = ConsoleConnectionState.Connecting;
        OnStart?.Invoke(this);
    }

    public void EmitConnected()
    {
        State = ConsoleConnectionState.Connected;
        Connected?.Invoke();
        if (EmitLoginOnConnect) LoginCompleted?.Invoke();
        if (clipboardAvailable) ClipboardAvailabilityChanged?.Invoke(true);
        if (audioAvailable) AvailabilityChanged?.Invoke(true);
    }

    public void EmitCursor(ConsoleCursor? cursor) => CursorChanged?.Invoke(cursor);

    public void EmitDisconnected(uint code, string? error)
    {
        State = ConsoleConnectionState.Disconnected;
        Disconnected?.Invoke(new ConsoleDisconnectInfo(code, error));
    }

    public void EmitClipboardText(string text)
    {
        byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
        ClipboardReceived?.Invoke(new ConsoleClipboardData([new ConsoleClipboardFormat(13, null, bytes)]));
    }

    public void EmitClipboardRich(string text, string html, byte[] dib)
    {
        ClipboardReceived?.Invoke(new ConsoleClipboardData(
        [
            new ConsoleClipboardFormat(13, null, Encoding.Unicode.GetBytes(text + "\0")),
            new ConsoleClipboardFormat(0, "HTML Format", Encoding.UTF8.GetBytes(html + "\0")),
            new ConsoleClipboardFormat(8, null, dib)
        ]));
    }

    public void EmitClipboardDibOnly(byte[] dib)
    {
        ClipboardReceived?.Invoke(new ConsoleClipboardData([new ConsoleClipboardFormat(8, null, dib)]));
    }

    public void EmitRawFrame(int width, int height, long sequence, byte[] bgraPixels)
    {
        PublishFrame(new ConsoleFrame(width, height, width * 4, bgraPixels, sequence));
    }

    public void EmitAudio(ConsoleAudioPacket packet) => AudioReceived?.Invoke(packet);

    public bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples)
    {
        if (!audioInputAvailable || State != ConsoleConnectionState.Connected) return false;
        SentAudioPackets++;
        SentAudioBytes += samples.Length;
        return true;
    }

    public void EmitBlankFrame(int width, int height, long sequence)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        PublishFrame(new ConsoleFrame(width, height, width * 4, pixels, sequence));
    }

    public void EmitPatternFrame(int width, int height, long sequence)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            pixels[offset] = 200;
            pixels[offset + 1] = (byte)((y * 8) & 0xFF);
            pixels[offset + 2] = (byte)((x * 4) & 0xFF);
            pixels[offset + 3] = 255;
        }
        PublishFrame(new ConsoleFrame(width, height, width * 4, pixels, sequence));
    }

    public void EmitDeltaFrame(int width, int height, long sequence, ConsoleFrameRegion dirty)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int offset = (y * width + x) * 4;
            pixels[offset] = 60;
            pixels[offset + 1] = (byte)((y * 3) & 0xFF);
            pixels[offset + 2] = (byte)((x * 2) & 0xFF);
            pixels[offset + 3] = 255;
        }
        PublishFrame(new ConsoleFrame(width, height, width * 4, pixels, sequence, sequence - 1, ConsoleFrameUpdateKind.Delta, [dirty]));
    }

    private void PublishFrame(ConsoleFrame frame)
    {
        var previous = latestFrame;
        latestFrame = frame;
        previous?.Dispose();
        FrameReceived?.Invoke(latestFrame);
    }

    public ConsoleFrame? CaptureFrame()
    {
        if (latestFrame is null) return null;
        Interlocked.Increment(ref activeLeases);
        var tracker = new LeaseTracker(() => Interlocked.Decrement(ref activeLeases));
        return new ConsoleFrame(latestFrame.Width, latestFrame.Height, latestFrame.Stride, latestFrame.CopyPixels(), latestFrame.Sequence, latestFrame.Sequence - 1, ConsoleFrameUpdateKind.Full, owner: tracker);
    }

    public bool Resize(int width, int height, uint desktopScale = 100)
    {
        if (!SupportsResize) return false;
        LastResizeRequest = (width, height, desktopScale);
        OnResize?.Invoke(this, width, height, desktopScale);
        return true;
    }

    public bool SendKey(ushort scanCode, bool extended, bool down)
    {
        if (State != ConsoleConnectionState.Connected) return false;
        KeyBatches.Add([new ConsoleKeyEvent(scanCode, extended, down)]);
        return true;
    }

    public bool SendUnicodeKey(ushort unicodeCode, bool down)
    {
        if (State != ConsoleConnectionState.Connected || BackendId != ConsoleService.RdpEnhancedBackendId || unicodeCode == 0) return false;
        UnicodeEvents.Add((unicodeCode, down));
        return true;
    }

    public bool SendKeys(IReadOnlyList<ConsoleKeyEvent> events)
    {
        if (State != ConsoleConnectionState.Connected) return false;
        if (events.Count is < 1 or > 128) return false;
        if (RejectNextSendKeys > 0) { RejectNextSendKeys--; return false; }
        KeyBatches.Add(events.ToArray());
        return true;
    }

    public bool ReleaseAllInputs() { ReleasedAllCount++; return true; }
    public bool SendPause() { PauseCount++; return true; }
    public bool SynchronizeKeyboard(ConsoleKeyboardToggleState flags) { LastToggleState = flags; return true; }

    public List<short> HorizontalWheelEvents { get; } = [];
    public bool SendPointer(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0, short horizontalWheel = 0)
    {
        if (State != ConsoleConnectionState.Connected) return false;
        if (horizontalWheel != 0) HorizontalWheelEvents.Add(horizontalWheel);
        PointerEvents.Add((x, y, button, down, wheel));
        OnPointer?.Invoke(this, x, y, button, down, wheel);
        return true;
    }

    public bool SendClick(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.Left, short horizontalWheel = 0)
    {
        if (State != ConsoleConnectionState.Connected) return false;
        Clicks.Add((x, y, button));
        return true;
    }

    public bool SetClipboard(ConsoleClipboardData clipboard)
    {
        if (!((IConsoleClipboard)this).IsAvailable) return false;
        LastClipboard = clipboard;
        return true;
    }

    public Task DisconnectAsync()
    {
        DisconnectCount++;
        State = ConsoleConnectionState.Disconnected;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        DisposeCount++;
        latestFrame?.Dispose();
        latestFrame = null;
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        DisposeCount++;
        latestFrame?.Dispose();
        latestFrame = null;
    }

    private sealed class LeaseTracker(Action onDispose) : IDisposable
    {
        private int disposed;
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) == 0) onDispose(); }
    }
}
