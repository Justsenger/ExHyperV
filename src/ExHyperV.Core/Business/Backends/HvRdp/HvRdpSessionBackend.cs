using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ExHyperV.Tools;
using HvRDP;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

internal sealed class HvRdpSessionBackend(bool enhanced) : IConsoleRdpBackend
{
    public IConsoleRdpSession Create(ConsoleConnectionOptions options, Action<uint, byte[], uint, uint> callback,
        Action<ConsoleFrame> frameCallback) => new HvRdpTransport(new HvRdpSession(new()
        {
            VmId = options.VmId,
            EnhancedMode = enhanced,
            Width = options.Width,
            Height = options.Height,
            DesktopScale = options.DesktopScale,
            Quality = (HvRdpQualityMode)options.EnhancedQuality,
            ConnectTimeout = options.ConnectTimeout,
            NativeCursorMode = options.HostCursor,
            RedirectClipboard = options.RedirectClipboard,
            RedirectAudioOutput = options.RedirectAudioOutput,
            RedirectAudioInput = options.RedirectAudioInput,
            PreferredAdapterLuid = options.PreferredAdapterLuid,
            DiagnosticSink = new HvRdpDiagnosticObserver(options.VmId)
        }), callback, frameCallback);
}

internal sealed class HvRdpDiagnosticObserver(Guid vmId) : IHvRdpDiagnosticSink
{
    private static TraceEventType MapSeverity(HvRdpDiagnosticSeverity severity) => severity switch
    {
        HvRdpDiagnosticSeverity.Verbose => TraceEventType.Verbose,
        HvRdpDiagnosticSeverity.Information => TraceEventType.Information,
        HvRdpDiagnosticSeverity.Warning => TraceEventType.Warning,
        _ => TraceEventType.Error,
    };

    public void OnDiagnostic(in HvRdpDiagnosticEvent diagnostic)
    {
        if (!CoreDiagnostics.Observed) return;
        var level = MapSeverity(diagnostic.Severity);
        int? code = diagnostic.HResult != 0 ? diagnostic.HResult : null;
        var metrics = new DiagnosticMetrics(diagnostic.State, diagnostic.Value);
        switch (diagnostic.Kind)
        {
            case HvRdpDiagnosticKind.TransportConnected:
                CoreDiagnostics.Report("HvRdpTransportConnected", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.SecurityNegotiated:
                CoreDiagnostics.Report("HvRdpSecurityNegotiated", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.SessionActivated:
                CoreDiagnostics.Report("HvRdpSessionActivated", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.GraphicsDeviceInitialized:
                CoreDiagnostics.Report("HvRdpGraphicsDeviceInitialized", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.GfxCapabilitiesConfirmed:
                CoreDiagnostics.Report("HvRdpGfxCapsConfirmed", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.GfxCodecObserved:
                CoreDiagnostics.Report("HvRdpGfxCodecObserved", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.VideoDecoderFailed:
                CoreDiagnostics.Report("HvRdpVideoDecoderFailed", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.GraphicsDeviceLost:
                CoreDiagnostics.Report("HvRdpGraphicsDeviceLost", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.SessionReconnecting:
                CoreDiagnostics.Report("HvRdpSessionReconnecting", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.DisplayResizeRejected:
                CoreDiagnostics.Report("HvRdpDisplayResizeRejected", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.ClipboardTimeoutRecovered:
                CoreDiagnostics.Report("HvRdpClipboardTimeoutRecovered", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
            case HvRdpDiagnosticKind.SessionDisconnected:
                CoreDiagnostics.Report("HvRdpSessionDisconnected", level, vmId: vmId, errorCode: code, metrics: metrics);
                break;
        }
    }
}

// Winlogon may reject a layout with ERROR_NOT_READY. The display and clipboard
// channels can both reopen before the new desktop resets its initial surface.
internal sealed class LoginDisplayRetry(Func<int, int, uint, bool> resize, bool waitForClipboard)
{
    private readonly object gate = new();
    private (int Width, int Height, uint Scale)? latest;
    private bool needReplay;
    private bool clipboardReady = !waitForClipboard;
    private volatile bool awaitingFrame;
    private bool frameSeen;

    internal bool Request(int width, int height, uint scale)
    {
        lock (gate)
        {
            if (!resize(width, height, scale)) return false;
            // A layout issued after the desktop became ready belongs to the
            // next transition. Do not spend the previous frame on it.
            frameSeen = false;
            latest = (width, height, scale);
            needReplay = false;
            return true;
        }
    }

    internal void Rejected(uint error)
    {
        lock (gate)
        {
            needReplay = error == 21 && latest.HasValue;
            // The dispatcher can deliver the frame before draining DISP events.
            TryReplay();
        }
    }

    internal void LoggedIn()
    {
        lock (gate)
        {
            frameSeen = false;
            awaitingFrame = true;
        }
    }

    internal void FrameReceived() => FrameReceived(0, 0);

    internal void FrameReceived(int width, int height)
    {
        if (!awaitingFrame) return;
        lock (gate)
        {
            if (!awaitingFrame) return;
            awaitingFrame = false;
            frameSeen = true;
            // A silently ignored layout has no ERROR_NOT_READY notification. Only inspect the first desktop frame.
            if (width > 0 && height > 0 && latest is { } target &&
                (width != (target.Width & ~1) || height != target.Height))
                needReplay = true;
            TryReplay();
        }
    }

    internal void ClipboardChanged(bool ready)
    {
        lock (gate)
        {
            clipboardReady = ready;
            TryReplay();
        }
    }

    private void TryReplay()
    {
        if (!needReplay || !frameSeen || !clipboardReady || latest is not { } size) return;
        // Consume before enqueueing so a repeated rejection cannot rearm this request.
        latest = null;
        needReplay = false;
        resize(size.Width, size.Height, size.Scale);
    }
}

internal sealed partial class HvRdpTransport : IConsoleRdpSession
{
    private readonly HvRdpSession session;
    private readonly Action<uint, byte[], uint, uint> notify;
    private readonly TaskCompletionSource<HvRdpDisconnectInfo> ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly LoginDisplayRetry display;
    private readonly object gpuGate = new();
    private IDisposable? subscription;
    private IHvRdpGpuFrameReader? reader;
    private bool disposed;
    private volatile bool connected;

    internal HvRdpTransport(HvRdpSession session, Action<uint, byte[], uint, uint> notify, Action<ConsoleFrame> deliver)
    {
        this.session = session;
        this.notify = notify;
        display = new(session.Input.RequestResize, session.Clipboard is not null);
        session.Connected += info =>
        {
            connected = true;
            notify(1, [], info.SupportsRelativePointer ? 1u : 0u, 0);
        };
        session.LoginCompleted += () =>
        {
            display.LoggedIn();
            notify(2, [], 0, 0);
        };
        session.Disconnected += info => ended.TrySetResult(info);
        session.ResizeRejected += error =>
        {
            display.Rejected(error);
            notify(6, [], 3, error);
        };
        session.GfxCapsConfirmed += version => notify(17, [], version, 0);
        session.FrameReceived += frame =>
        {
            display.FrameReceived(frame.Width, frame.Height);
            using var lease = Wrap(frame);
            deliver(lease);
        };
        session.CursorChanged += cursor =>
        {
            if (cursor.IsHidden || HvRdpCursorUpdate.IsFullyTransparent(cursor.Pixels.Span))
                notify(11, [], 0, 0);
            else
                notify(11, cursor.Pixels.ToArray(), Pack(cursor.Width, cursor.Height), Pack(cursor.HotX, cursor.HotY));
        };
        if (session.AudioOutput is { } output)
        {
            output.AvailabilityChanged += available => notify(8, [], available ? 1u : 0u, 0);
            output.AudioReceived += packet => notify(9, packet.PcmBytes, packet.Format.SampleRate, PackAudio(packet.Format));
        }
        if (session.AudioInput is { } input)
            input.AvailabilityChanged += available =>
            {
                var format = available ? input.ActiveFormat.GetValueOrDefault() : default;
                notify(10, [], format.SampleRate, PackAudio(format));
            };
        if (session.Clipboard is { } clipboard) BindClipboard(clipboard);
    }

    private static uint Pack(int low, int high) => (uint)low | ((uint)high << 16);
    private static uint PackAudio(HvRdpAudioFormat format) => format.Channels | ((uint)format.SampleFormat << 8);
    public bool SetEnhancedQuality(ConsoleEnhancedQuality quality) => session.SetQualityMode((HvRdpQualityMode)quality);
    public uint GfxCodecMask => session.ObservedGfxCodecMask;
    public string? DisconnectMessage { get; private set; }

    public uint Run()
    {
        if (!ended.Task.IsCompleted) session.Start();
        var info = ended.Task.GetAwaiter().GetResult();
        DisconnectMessage = info.Message;
        return MapError(info, connected);
    }

    public async Task<uint> RunAsync()
    {
        if (!ended.Task.IsCompleted) session.Start();
        var info = await ended.Task.ConfigureAwait(false);
        DisconnectMessage = info.Message;
        return MapError(info, connected);
    }

    // Stop can run under the connection lock or inside an engine callback. Only the
    // owning worker drains the session after detaching observers and GPU readers.
    public void Stop() => ended.TrySetResult(new(HvRdpErrorCode.Cancelled, 0, null, true));

    internal static uint MapError(HvRdpDisconnectInfo info, bool connected)
    {
        if (info.CancelledByCaller) return 0;
        if (info.ErrorCode == HvRdpErrorCode.Timeout) return 0xfffffffe;
        if (info.NativeSubCode is > 0 and <= 0xffff) return 0x10000 | info.NativeSubCode;
        if (info.NativeSubCode != 0) return info.NativeSubCode;
        return info.ErrorCode switch
        {
            HvRdpErrorCode.None when connected => 0,
            HvRdpErrorCode.None or HvRdpErrorCode.TlsHandshakeFailed or HvRdpErrorCode.ProtocolViolation
                or HvRdpErrorCode.FbrSharedMemoryFailed or HvRdpErrorCode.VmmsVerificationFailed when !connected => 0x2000d,
            HvRdpErrorCode.CredSspAuthenticationFailed or HvRdpErrorCode.SecurityLayerFailed => 0x2000c,
            HvRdpErrorCode.InternalError => uint.MaxValue,
            _ => 0x20000 | (uint)info.ErrorCode
        };
    }

    public async ValueTask DisposeAsync()
    {
        lock (gpuGate)
        {
            if (disposed) return;
            disposed = true;
        }
        try { CloseGpu(); }
        finally { await session.DisposeAsync().ConfigureAwait(false); }
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public bool Send(uint kind, ReadOnlySpan<byte> payload)
    {
        var input = session.Input;
        switch (kind)
        {
            case 1 when payload.Length == 4:
                return input.SendScanCode(BinaryPrimitives.ReadUInt16LittleEndian(payload), payload[2] != 0, payload[3] != 0);
            case 2 or 10 when payload.Length == 8:
                ushort x = BinaryPrimitives.ReadUInt16LittleEndian(payload);
                ushort y = BinaryPrimitives.ReadUInt16LittleEndian(payload[2..]);
                var button = (HvRdpPointerButton)((payload[4] & 7) | ((payload[5] & 3) << 3));
                bool down = (payload[4] & 8) != 0;
                short wheel = BinaryPrimitives.ReadInt16LittleEndian(payload[6..]);
                short horizontal = (payload[5] & 128) != 0 ? wheel : (short)0;
                if (horizontal != 0) wheel = 0;
                return kind == 2 ? input.SendPointer(x, y, button, down, wheel, horizontal)
                    : input.SendRelativePointer(unchecked((short)x), unchecked((short)y), button, down, wheel, horizontal);
            case 3 when payload.Length == 12:
                return display.Request(BinaryPrimitives.ReadInt32LittleEndian(payload),
                    BinaryPrimitives.ReadInt32LittleEndian(payload[4..]), BinaryPrimitives.ReadUInt32LittleEndian(payload[8..]));
            case 5 when payload.Length == 4:
                return input.SynchronizeKeyboard((HvRdpKeyboardToggleState)BinaryPrimitives.ReadUInt32LittleEndian(payload));
            case 6: return input.SendPause();
            case 7 when payload.Length > 12 && session.AudioInput is { } mic:
                var format = new HvRdpAudioFormat(BinaryPrimitives.ReadUInt32LittleEndian(payload),
                    BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]), (HvRdpAudioSampleFormat)payload[6]);
                return mic.SendAudio(format, payload[12..]);
            case 8 when payload.Length == 4:
                input.NativeCursorMode = payload[0] != 0;
                return true;
            case 9 when payload.Length == 4:
                return input.SendUnicodeKey(BinaryPrimitives.ReadUInt16LittleEndian(payload), payload[2] != 0);
            case 14 when payload.Length == 4:
                return BinaryPrimitives.ReadUInt32LittleEndian(payload) == revision && session.Clipboard?.PasteCurrentFiles() == true;
            case 15 when payload.Length == 4 && session.Clipboard is { } clip:
                clip.EnableRemoteFileLists = payload[0] != 0;
                return true;
            default: return false;
        }
    }

    public ConsoleFrame? CaptureFrame()
    {
        using var frame = session.CaptureFrame();
        return frame is null ? null : Wrap(frame);
    }

    private sealed class FrameLease : SafeHandle
    {
        private readonly HvRdpFrame retained;

        internal FrameLease(HvRdpFrame source) : base(0, true)
        {
            retained = source.Retain();
            SetHandle(retained.PixelPointer);
        }

        public override bool IsInvalid => handle == 0;
        protected override bool ReleaseHandle()
        {
            retained.Dispose();
            return true;
        }
    }

    internal static ConsoleFrame Wrap(HvRdpFrame frame)
    {
        static ConsoleFrameRegion Region(HvRdpRect r) => new(r.Left, r.Top, r.Width, r.Height);
        var dirty = new ConsoleFrameRegion[frame.DirtyRegions.Length];
        for (int i = 0; i < dirty.Length; i++) dirty[i] = Region(frame.DirtyRegions[i]);
        var moves = new ConsoleFrameMove[frame.MoveRegions.Length];
        for (int i = 0; i < moves.Length; i++)
        {
            var move = frame.MoveRegions[i];
            moves[i] = new(move.SourceX, move.SourceY, Region(move.Destination));
        }
        var lease = new FrameLease(frame);
        try
        {
            return new(frame.Width, frame.Height, frame.Stride, frame.PixelPointer, frame.ByteLength, lease,
                frame.Sequence, frame.BaseSequence, (ConsoleFrameUpdateKind)frame.UpdateKind,
                Array.AsReadOnly(dirty), Array.AsReadOnly(moves), frame.IsRefinement);
        }
        catch { lease.Dispose(); throw; }
    }

    public bool SupportsGpu => true;

    public bool OpenGpu(Action available)
    {
        lock (gpuGate)
        {
            if (disposed) return false;
            subscription ??= session.SubscribeGpuFrames(() =>
            {
                display.FrameReceived();
                available();
            }, out reader);
            return true;
        }
    }

    public void CloseGpu()
    {
        lock (gpuGate)
        {
            reader = null;
            subscription?.Dispose();
            subscription = null;
        }
    }

    public (long AdapterLuid, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Texture, ulong ReadKey, ulong ReturnKey)? TakeGpuLatest()
    {
        lock (gpuGate)
        {
            if (reader?.TakeLatest() is not { } frame) return null;
            // TextureHandle is the sole disposable resource, now owned by the renderer.
            return (frame.AdapterLuid, frame.Epoch, frame.Sequence, frame.PackedSlotDims,
                frame.TextureHandle, frame.ReadKey, frame.ReturnKey);
        }
    }

    public ulong RequestGpuCpu()
    {
        lock (gpuGate) return reader?.RequestCpu() ?? 0;
    }
}
