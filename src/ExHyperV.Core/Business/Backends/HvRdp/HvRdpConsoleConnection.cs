using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics;
using ExHyperV.Tools;
using Microsoft.Win32.SafeHandles;

namespace ExHyperV.Services;

using NativeTakeDelegate = Func<(long Adapter, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)?>;
using NativeBinderDelegate = Func<Action, (Func<(long Adapter, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)?> TakeLatest, Func<ulong> RequestCpu, Action Dispose)>;

/// <summary>
/// 由调用方管理生命周期的单个 HvRDP 控制台连接。
/// </summary>
/// <remarks>
/// 事件在后台线程触发；调用方须自行调度界面更新，不得阻塞回调线程。
/// 此对象不读取或写入宿主剪贴板。连接停止后如需重连，应创建新对象。
/// </remarks>
internal sealed partial class HvRdpConsoleConnection : IConsoleConnection, IConsoleVideoSource, IConsoleInput, IConsoleClipboard, IConsoleFileClipboard, IServiceProvider, IConsoleDesktopScaleSource
{
    private readonly object gate = new();
    private readonly ConsoleConnectionOptions options;
    private readonly bool enhanced;
    public bool RequiresLocalDesktopScale => Volatile.Read(ref localDesktopScale);
    private bool localDesktopScale;
    public event Action? DesktopScaleModeChanged;
    private readonly IConsoleRdpBackend backend;
    private readonly TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IConsoleRdpSession? transport;
    private ConsoleConnectionState state;
    private bool started, stopping, clipboardAvailable, audioOutputAvailable, audioInputAvailable;
    private bool connectTimedOut;
    private int desktopWidth, desktopHeight;
    private uint clipboardRevision;
    private ConsoleAudioFormat? lastAudioOutputFormat, audioInputFormat;
    private long audioOutputSequence, audioStartStamp;
    private TimeSpan lastAudioOutputTimestamp;
    private readonly ConsoleInputBuffer inputs;
    private readonly AudioOutputEndpoint? audioOutput;
    private readonly AudioInputEndpoint? audioInput;
    private Timer? inputRetry;
    private readonly HashSet<GpuBridgeSession> gpuSessions = [];
    private bool gpuOpen;
    private bool gpuCpuForced;
    private ulong gpuEpochBump;
    private bool relativePointerSupported;

    /// <summary>创建尚未启动的控制台连接并同步校验选项；会话在 Start 后创建。</summary>
    /// <param name="options">本地虚拟机连接选项；不能为空且须满足尺寸、缩放和超时限制。</param>
    /// <param name="enhanced">由所选连接标识确定的 HvRDP 模式。</param>
    /// <exception cref="ArgumentNullException">options 为 null。</exception>
    /// <exception cref="ArgumentException">虚拟机 GUID 为空，或尺寸、缩放、超时不在允许范围内。</exception>
    public HvRdpConsoleConnection(ConsoleConnectionOptions options, bool enhanced) : this(options, enhanced, new HvRdpSessionBackend(enhanced)) { }
    internal HvRdpConsoleConnection(ConsoleConnectionOptions options, bool enhanced, IConsoleRdpBackend backend)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(backend);
        options.Validate();
        ValidateDesktop(options);
        this.options = options;
        this.enhanced = enhanced;
        this.backend = backend;
        if (enhanced)
        {
            if (options.RedirectAudioOutput) audioOutput = new(this);
            if (options.RedirectAudioInput) audioInput = new(this);
        }
        inputs = new((kind, data) => transport is not null && transport.Send(kind, data));
    }

    private static void ValidateDesktop(ConsoleConnectionOptions options)
    {
        if (!ConsolePayload.IsDesktopSize(options.Width, options.Height))
            throw new ArgumentOutOfRangeException(nameof(options.Width));
        if (options.DesktopScale is < 100 or > 500)
            throw new ArgumentOutOfRangeException(nameof(options.DesktopScale));
    }

    /// <summary>线程安全读取的连接状态。</summary>
    public ConsoleConnectionState State { get { lock (gate) return state; } }
    /// <summary>当前 RDPGFX 已观测到的编解码器掩码（0x80=HEVC420, 0x40=AVC444, 0x20=AVC420）。</summary>
    internal uint GfxCodecMask { get { lock (gate) return transport?.GfxCodecMask ?? 0u; } }
    /// <summary>此连接的选择标识；基本与增强模式分别报告自己的标识。</summary>
    public string BackendId => enhanced ? ConsoleService.RdpEnhancedBackendId : ConsoleService.RdpBasicBackendId;
    /// <summary>画面能力；与原 FrameReceived 共用同一条帧租约路径，不复制像素。</summary>
    public IConsoleVideoSource Video => this;
    /// <summary>键鼠输入能力。</summary>
    public IConsoleInput Input => this;
    /// <summary>增强会话启用剪贴板重定向时提供剪贴板能力，否则为 null。就绪状态由 IsAvailable 报告。</summary>
    public IConsoleClipboard? Clipboard => enhanced && options.RedirectClipboard ? this : null;
    /// <summary>增强会话提供声音输出能力，基本会话为 null。</summary>
    public IConsoleAudioOutput? AudioOutput => audioOutput;
    /// <summary>增强会话提供麦克风输入能力，基本会话为 null。</summary>
    public IConsoleAudioInput? AudioInput => audioInput;
    bool IConsoleVideoSource.SupportsResize => enhanced;
    bool IConsoleClipboard.IsAvailable
    {
        get { lock (gate) return clipboardAvailable && !stopping && state == ConsoleConnectionState.Connected; }
    }
    /// <summary>底层连接建立后在后台线程通知；来宾登录状态由来宾管理。</summary>
    public event Action? Connected;
    /// <summary>底层报告登录完成时在后台线程通知；不要求 Core 读取来宾密码。</summary>
    public event Action? LoginCompleted;
    /// <summary>底层清理结束后在后台线程通知，可在此通知中等待 DisposeAsync；事件异常会被隔离。</summary>
    public event Action<ConsoleDisconnectInfo>? Disconnected;
    /// <summary>收到一帧借用像素，仅在回调期间有效；异步处理前须调用 Retain，并在处理完成后释放保留的租约。</summary>
    public event Action<ConsoleFrame>? FrameReceived;
    /// <summary>启用宿主光标模式时，收到远端指针形状变化或隐藏时通知。</summary>
    public event Action<ConsoleCursor?>? CursorChanged;
    /// <summary>增强会话收到支持格式的数据时在后台线程通知；调用方负责宿主剪贴板交互，回调不可阻塞。</summary>
    public event Action<ConsoleClipboardData>? ClipboardReceived;
    /// <summary>增强会话剪贴板通道可用性变化时在后台线程通知；false 时 SetClipboard 不可发送。</summary>
    public event Action<bool>? ClipboardAvailabilityChanged;
    /// <summary>已入队的尺寸调整请求在本地显示通道发送失败。</summary>
    public event Action<uint>? ResizeRejected;

    /// <summary>启动后台连接并立即返回；同一对象只能启动一次，已经断开或请求停止后不能再次启动。</summary>
    /// <remarks>订阅事件应先于此调用。会话初始化、连接和超时错误通过 Disconnected 报告；重复启动会同步抛出 InvalidOperationException。</remarks>
    /// <exception cref="InvalidOperationException">此对象已启动过或已请求停止。</exception>
    public void Start()
    {
        lock (gate)
        {
            if (started || stopping) throw new InvalidOperationException("This console connection has already been started or stopped.");
            started = true;
            state = ConsoleConnectionState.Connecting;
            _ = Task.Run(RunAsync);
        }
    }

    private async Task RunAsync()
    {
        using var diagnosticScope = DiagnosticScope.Begin(options.VmId);
        uint error = 0;
        string? message = null;
        IConsoleRdpSession? owned = null;
        try
        {
            CoreDiagnostics.Report("ConsoleConnecting", TraceEventType.Information, vmId: options.VmId, metrics: new(enhanced ? 1 : 0));
            DiagnosticScope.Step("NativeCreate", enhanced ? 1 : 0, vmId: options.VmId);
            owned = backend.Create(options, OnSessionEvent, OnSessionFrame);
            bool openGpuNow;
            lock (gate)
            {
                transport = owned;
                if (!stopping && filesReceived != null) owned.Send(15, [1, 0, 0, 0]);
                openGpuNow = !stopping && gpuSessions.Count > 0 && !gpuCpuForced;
                if (openGpuNow) gpuOpen = true;
                if (stopping) owned.Stop();
            }
            if (openGpuNow) owned.OpenGpu(OnSessionGpuAvailable);
            if (options.HostCursor)
            {
                Span<byte> mode = [1, 0, 0, 0];
                owned.Send(8, mode);
            }
            using var deadline = new Timer(_ =>
            {
                lock (gate)
                {
                    if (stopping || state != ConsoleConnectionState.Connecting) return;
                    connectTimedOut = true;
                    stopping = true;
                    state = ConsoleConnectionState.Disconnecting;
                    transport?.Stop();
                }
            }, null, options.ConnectTimeout, Timeout.InfiniteTimeSpan);
            error = await owned.RunAsync().ConfigureAwait(false);
            message = owned.DisconnectMessage;
        }
        catch (Exception ex) { error = 0xffffffff; message = ex.Message; }
        finally
        {
            bool closeGpu;
            lock (gate)
            {
                transport = null;
                stopping = true;
                closeGpu = gpuOpen;
                gpuOpen = false;
                foreach (var session in gpuSessions) session.MarkDetached();
                gpuSessions.Clear();
                ClearFileState();
                inputRetry?.Dispose();
                inputRetry = null;
                inputs.Clear();
            }
            if (closeGpu)
            {
                try { owned?.CloseGpu(); } catch (Exception ex) { CoreDiagnostics.Report("NativeGpuCloseFailed", error: ex); }
            }
            try { if (owned is not null) await owned.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { error = 0xffffffff; message ??= ex.Message; }
            bool notifyClipboard, notifyAudioOutput, notifyAudioInput;
            lock (gate)
            {
                if (connectTimedOut) { error = 0xfffffffe; message = "The Hyper-V console connection timed out."; }
                state = ConsoleConnectionState.Disconnected;
                notifyClipboard = clipboardAvailable;
                notifyAudioOutput = audioOutputAvailable;
                notifyAudioInput = audioInputAvailable;
                clipboardAvailable = false;
                audioOutputAvailable = false;
                audioInputAvailable = false;
                audioInputFormat = null;
                relativePointerSupported = false;
            }
            // A Disconnected subscriber can safely await/perform disposal: session cleanup is finished.
            CoreDiagnostics.Report("ConsoleDisconnected", error == 0 ? TraceEventType.Information : TraceEventType.Error,
                errorCode: unchecked((int)error), vmId: options.VmId);
            if (notifyClipboard) Raise(ClipboardAvailabilityChanged, false);
            if (notifyAudioOutput) audioOutput?.RaiseAvailabilityChanged(false);
            if (notifyAudioInput) audioInput?.RaiseAvailabilityChanged(false);
            completion.TrySetResult();
            Raise(Disconnected, new ConsoleDisconnectInfo(error, message));
        }
    }

    private void OnSessionEvent(uint kind, byte[] data, uint a, uint b)
    {
        lock (gate) { if (stopping || !started) return; }
        switch (kind)
        {
            case 1:
                lock (gate)
                {
                    if (stopping || state == ConsoleConnectionState.Connected) return;
                    state = ConsoleConnectionState.Connected;
                    relativePointerSupported = enhanced && (a & 1u) != 0;
                    audioStartStamp = Stopwatch.GetTimestamp();
                }
                CoreDiagnostics.Report("ConsoleConnected", TraceEventType.Information, vmId: options.VmId);
                DiagnosticScope.Step("Handshake", enhanced ? 1 : 0, vmId: options.VmId);
                Raise(Connected);
                break;
            case 2:
                DiagnosticScope.Step("LoginCompleted", vmId: options.VmId);
                if (State == ConsoleConnectionState.Connected) Raise(LoginCompleted);
                break;
            case 4:
                if (enhanced && options.RedirectClipboard && ConsolePayload.TryReadClipboard(data, out var clipboard))
                {
                    Action<ConsoleClipboardData>? handlers;
                    lock (gate)
                    {
                        if (stopping || a != clipboardRevision) return;
                        handlers = ClipboardReceived;
                    }
                    Raise(handlers, clipboard);
                }
                break;
            case 5:
                bool available = enhanced && options.RedirectClipboard && a != 0;
                lock (gate) { if (stopping || clipboardAvailable == available) return; clipboardAvailable = available; if (!available) ClearFileState(); }
                Raise(ClipboardAvailabilityChanged, available);
                break;
            case 6:
                if (a == 3 && enhanced) Raise(ResizeRejected, b);
                else if (a == 7 && enhanced) CoreDiagnostics.Report("AudioInputWriteFailed", TraceEventType.Warning, details: $"error={b}", vmId: options.VmId);
                break;
            case 8:
                if (!enhanced) return;
                bool outAvailable = a != 0;
                lock (gate) { if (stopping || audioOutput is null || audioOutputAvailable == outAvailable) return; audioOutputAvailable = outAvailable; }
                audioOutput.RaiseAvailabilityChanged(outAvailable);
                break;
            case 9:
                if (!enhanced || data.Length == 0 || data.Length > ConsolePayload.MaxAudioPacketBytes
                    || !ConsolePayload.TryDecodeAudioFormat(a, b, out var decodedFormat)
                    || !ConsolePayload.TryGetAudioFrameAlignment(decodedFormat!, out int alignment)
                    || data.Length % alignment != 0) return;
                ConsoleAudioPacket packet;
                lock (gate)
                {
                    if (stopping || state != ConsoleConnectionState.Connected || audioOutput is null) return;
                    var format = lastAudioOutputFormat == decodedFormat ? lastAudioOutputFormat! : (lastAudioOutputFormat = decodedFormat!);
                    if (audioStartStamp == 0) audioStartStamp = Stopwatch.GetTimestamp();
                    var elapsed = Stopwatch.GetElapsedTime(audioStartStamp);
                    if (elapsed < lastAudioOutputTimestamp) elapsed = lastAudioOutputTimestamp;
                    else lastAudioOutputTimestamp = elapsed;
                    packet = new ConsoleAudioPacket(format, data, audioOutputSequence++, elapsed);
                }
                audioOutput.RaiseAudioReceived(packet);
                break;
            case 10:
                if (!enhanced) return;
                bool inAvailable = a != 0;
                ConsoleAudioFormat? inFormat = null;
                if (inAvailable && !ConsolePayload.TryDecodeAudioFormat(a, b, out inFormat)) return;
                lock (gate)
                {
                    if (stopping || audioInput is null) return;
                    if (!inAvailable && !audioInputAvailable && audioInputFormat is null) return;
                    audioInputAvailable = inAvailable;
                    audioInputFormat = inAvailable ? inFormat : null;
                }
                audioInput.RaiseAvailabilityChanged(inAvailable);
                break;
            case 11:
                int cw = (int)(a & 0xFFFF), ch = (int)(a >> 16);
                int hx = (int)(b & 0xFFFF), hy = (int)(b >> 16);
                // A fully transparent shape means the guest hid its cursor. GLFW 3.4, for example, uses one
                // instead of SetCursor(NULL) in Remote Desktop sessions, so report it as hidden.
                if (cw > 0 && ch > 0 && cw <= 384 && ch <= 384 && data.Length == cw * ch * 4 && hx < cw && hy < ch &&
                    !IsFullyTransparentCursor(data))
                    Raise(CursorChanged, new ConsoleCursor(cw, ch, hx, hy, data));
                else
                    Raise(CursorChanged, null);
                break;
            case >= 12 and <= 16:
                if (enhanced && options.RedirectClipboard) OnFileEvent(kind, data, a, b);
                break;
            case 17:
                const uint gfx81 = 0x00080105;
                bool local = enhanced && a == gfx81;
                if (local != RequiresLocalDesktopScale)
                {
                    Volatile.Write(ref localDesktopScale, local);
                    Raise(DesktopScaleModeChanged);
                }
                break;
        }
    }

    internal static bool IsFullyTransparentCursor(ReadOnlySpan<byte> bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
            if (bgra[i] != 0) return false;
        return true;
    }

    public ConsoleFrame? CaptureFrame()
    {
        // Drain this call before Run's finally clears/disposes transport. Do not keep
        // a permanent managed lease: that would prevent in-place cursor updates.
        lock (gate)
            return !stopping && state == ConsoleConnectionState.Connected ? transport?.CaptureFrame() : null;
    }

    private void OnSessionFrame(ConsoleFrame frame)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || frame.Width > 8192 || frame.Height > 8192
            || frame.Stride != (long)frame.Width * 4 || frame.ByteLength != (long)frame.Stride * frame.Height
            || frame.ByteLength > ConsolePayload.MaxFrameBytes || frame.Sequence <= 0 || frame.BaseSequence >= frame.Sequence
            || !frame.Damage.IsWithin(frame.Width, frame.Height)) return;
        lock (gate)
        {
            if (stopping || !started) return;
            desktopWidth = frame.Width; desktopHeight = frame.Height;
            inputs.Width = desktopWidth; inputs.Height = desktopHeight;
        }
        var handlers = FrameReceived;
        if (handlers is null) return;
        foreach (Action<ConsoleFrame> handler in handlers.GetInvocationList())
        {
            // Each observer borrows its own wrapper: disposal or exceptions in one
            // observer cannot invalidate another observer's independently retained lease.
            using var borrowed = frame.Retain();
            try { handler(borrowed); }
            catch (Exception diagnosticError) { CoreDiagnostics.Report("FrameObserverFailed", error: diagnosticError); }
        }
    }

    /// <summary>提交一个键盘扫描码的按下或释放事件。</summary>
    /// <param name="scanCode">PC 键盘扫描码，范围 1 至 255。</param>
    /// <param name="extended">是否使用扩展扫描码标记。</param>
    /// <param name="down">true 为按下，false 为释放。</param>
    /// <returns>已加入发送队列时为 true；无效输入、未连接或队列拒绝时为 false。</returns>
    public bool SendKey(ushort scanCode, bool extended, bool down)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool accepted = inputs.Key(scanCode, extended, down);
            ScheduleInputRetry();
            return accepted;
        }
    }

    /// <summary>发送一个 Unicode UTF-16 字符按键的按下或释放事件，独立于来宾键盘布局。</summary>
    /// <param name="unicodeCode">非零 UTF-16 编码单元（1 至 65535）。</param>
    /// <param name="down">true 为按下，false 为释放。</param>
    /// <returns>已加入发送队列时为 true。基本会话、无效编码、未连接或底层不支持时为 false。</returns>
    public bool SendUnicodeKey(ushort unicodeCode, bool down)
    {
        if (!enhanced || unicodeCode == 0) return false;
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool accepted = inputs.UnicodeKey(unicodeCode, down);
            ScheduleInputRetry();
            return accepted;
        }
    }

    /// <summary>发送 Pause 键专用的 E1 输入序列；该序列不同于 Num Lock 的普通扫描码。</summary>
    /// <returns>是否已将 Pause 的特殊 E1 输入序列加入发送队列。</returns>
    public bool SendPause() => Send(6, ReadOnlySpan<byte>.Empty);

    /// <summary>获得输入焦点时同步键盘锁定状态；状态由调用方提供，Core 不读取宿主键盘。</summary>
    /// <param name="flags">由调用方取得的锁定键组合，只允许枚举定义的低四位。</param>
    /// <returns>是否已加入发送队列；无效标志、未连接或队列拒绝时为 false。</returns>
    public bool SynchronizeKeyboard(ConsoleKeyboardToggleState flags)
    {
        if (((uint)flags & ~15u) != 0) return false;
        Span<byte> data = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)flags);
        return Send(5, data);
    }

    /// <summary>提交桌面坐标中的移动、单个按键或滚轮事件。</summary>
    /// <param name="x">虚拟机桌面横坐标，单位为物理像素，须小于最近收到的桌面宽度。</param>
    /// <param name="y">虚拟机桌面纵坐标，单位为物理像素，须小于最近收到的桌面高度。</param>
    /// <param name="button">单个按键，移动或滚轮使用 None，不能按位组合。</param>
    /// <param name="down">按键是否按下，button 为 None 时必须为 false。</param>
    /// <param name="wheel">滚轮增量，范围 -255 至 255，非零时 button 必须为 None。</param>
    /// <param name="horizontalWheel">水平滚动增量，正值向右，负值向左。</param>
    /// <returns>是否已入队，首帧前没有桌面尺寸，越界、参数不合法或连接不可发送时均为 false。</returns>
    public bool SendPointer(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0, short horizontalWheel = 0)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool accepted = inputs.Pointer(x, y, button, down, wheel, horizontalWheel);
            ScheduleInputRetry();
            return accepted;
        }
    }

    public bool SupportsRelativePointer
    {
        get { lock (gate) return CanSendInput && relativePointerSupported; }
    }

    public bool SendRelativePointer(short dx, short dy, ConsolePointerButton button = ConsolePointerButton.None, bool down = false, short wheel = 0, short horizontalWheel = 0)
    {
        lock (gate)
        {
            if (!CanSendInput || !relativePointerSupported) return false;
            bool accepted = inputs.RelativePointer(dx, dy, button, down, wheel, horizontalWheel);
            ScheduleInputRetry();
            return accepted;
        }
    }

    /// <summary>请求调整增强会话的桌面尺寸和缩放；返回成功仅表示入队，实际尺寸以收到的帧为准。</summary>
    /// <param name="width">目标宽度，200 至 8192 像素；发送时向下取偶数，总像素大小还须满足连接缓冲限制。</param>
    /// <param name="height">目标高度，200 至 8192 像素。</param>
    /// <param name="desktopScale">缩放百分比，100 至 500，默认 100。</param>
    /// <returns>是否已入显示通道队列；基本会话或无效尺寸返回 false。来宾最终尺寸以收到的帧为准。</returns>
    public bool Resize(int width, int height, uint desktopScale = 100)
    {
        if (!enhanced || !ConsolePayload.IsDesktopSize(width, height) || desktopScale is < 100 or > 500) return false;
        width &= ~1; // MS-RDPEDISP requires an even desktop width.
        Span<byte> data = stackalloc byte[12];
        BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)width);
        BinaryPrimitives.WriteUInt32LittleEndian(data[4..], (uint)height);
        BinaryPrimitives.WriteUInt32LittleEndian(data[8..], desktopScale);
        return Send(3, data);
    }

    /// <summary>发送调用方显式提供的剪贴板内容，需要增强会话及可用的来宾剪贴板通道。</summary>
    /// <param name="clipboard">待发送的格式集合，发送前校验并复制。</param>
    /// <returns>已加入发送队列时为 true；格式无效、通道不可用或连接停止时为 false。</returns>
    public bool SetClipboard(ConsoleClipboardData clipboard)
    {
        if (!ConsolePayload.TryWriteClipboard(clipboard, out var data)) return false;
        lock (gate)
        {
            if (!clipboardAvailable || stopping || state != ConsoleConnectionState.Connected || transport is null || !transport.SetClipboard(data)) return false;
            unchecked { clipboardRevision++; }
            ClearFileState();
            return true;
        }
    }

    public bool SendKeys(IReadOnlyList<ConsoleKeyEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool accepted = inputs.Keys(events);
            ScheduleInputRetry();
            return accepted;
        }
    }

    public bool SendClick(ushort x, ushort y, ConsolePointerButton button = ConsolePointerButton.Left, short horizontalWheel = 0)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            bool accepted = horizontalWheel == 0 ? inputs.Click(x, y, button)
                : inputs.Pointer(x, y, button, false, 0, horizontalWheel);
            ScheduleInputRetry();
            return accepted;
        }
    }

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

    public bool SetEnhancedQuality(ConsoleEnhancedQuality quality)
    {
        lock (gate) return enhanced && CanSendInput && Enum.IsDefined(quality) && transport!.SetEnhancedQuality(quality);
    }

    private bool CanSendInput => !stopping && state == ConsoleConnectionState.Connected && transport is not null;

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
            catch (Exception ex) { CoreDiagnostics.Report("InputRetryFailed", error: ex, vmId: options.VmId); _ = DisconnectAsync(); } // Never let a retry timer exception escape a ThreadPool callback.
        }
    }

    private bool Send(uint kind, ReadOnlySpan<byte> data)
    {
        lock (gate)
        {
            if (!CanSendInput) return false;
            if (kind is 5 or 6)
            {
                inputs.Flush();
                ScheduleInputRetry();
                if (inputs.HasPending) return false;
            }
            return transport!.Send(kind, data);
        }
    }

    /// <summary>请求停止连接，并等待会话清理结束；可重复调用。</summary>
    /// <returns>等待底层清理完成的任务；Disconnected 订阅者独立执行。</returns>
    /// <remarks>未启动时调用会关闭该对象的启动资格。不要在普通帧或输入事件回调中同步阻塞等待断开，否则可能阻塞底层退出。</remarks>
    public Task DisconnectAsync()
    {
        lock (gate)
        {
            if (!stopping)
            {
                if (CanSendInput) inputs.ReleaseAll();
                stopping = true;
                ClearFileState();
                if (!started) completion.TrySetResult();
                else { state = ConsoleConnectionState.Disconnecting; transport?.Stop(); }
            }
            return completion.Task;
        }
    }

    /// <summary>异步请求停止并等待会话资源清理。</summary>
    /// <returns>底层清理完成时结束的异步操作；不使其他仍有效的帧租约失效。</returns>
    public ValueTask DisposeAsync() => new(DisconnectAsync());
    /// <summary>请求清理并立即返回，不阻塞事件线程；需要等待会话资源释放时使用 DisposeAsync。</summary>
    public void Dispose() => _ = DisconnectAsync();

    private bool IsAudioOutputAvailable { get { lock (gate) return audioOutputAvailable && !stopping && state == ConsoleConnectionState.Connected; } }
    private bool IsAudioInputAvailable { get { lock (gate) return audioInputAvailable && !stopping && state == ConsoleConnectionState.Connected; } }
    private ConsoleAudioFormat? CurrentAudioInputFormat { get { lock (gate) return audioInputAvailable && !stopping && state == ConsoleConnectionState.Connected ? audioInputFormat : null; } }

    private bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples)
    {
        ArgumentNullException.ThrowIfNull(format);
        if (!enhanced || samples.IsEmpty || samples.Length > ConsolePayload.MaxAudioPacketBytes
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
                return transport!.Send(7, packet);
            }
        }
        finally
        {
            if (rented is not null) ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private sealed class AudioOutputEndpoint(HvRdpConsoleConnection owner) : IConsoleAudioOutput
    {
        public bool IsAvailable => owner.IsAudioOutputAvailable;
        public event Action<bool>? AvailabilityChanged;
        public event Action<ConsoleAudioPacket>? AudioReceived;
        internal void RaiseAvailabilityChanged(bool available) => Raise(AvailabilityChanged, available);
        internal void RaiseAudioReceived(ConsoleAudioPacket packet) => Raise(AudioReceived, packet);
    }

    private sealed class AudioInputEndpoint(HvRdpConsoleConnection owner) : IConsoleAudioInput
    {
        public bool IsAvailable => owner.IsAudioInputAvailable;
        public ConsoleAudioFormat? Format => owner.CurrentAudioInputFormat;
        public event Action<bool>? AvailabilityChanged;
        public bool SendAudio(ConsoleAudioFormat format, ReadOnlySpan<byte> samples) => owner.SendAudio(format, samples);
        internal void RaiseAvailabilityChanged(bool available) => Raise(AvailabilityChanged, available);
    }

    object? IServiceProvider.GetService(Type serviceType)
    {
        if (!enhanced || serviceType != typeof(NativeBinderDelegate)) return null;
        NativeBinderDelegate binder = OpenGpuBridge;
        return binder;
    }

    private (NativeTakeDelegate TakeLatest, Func<ulong> RequestCpu, Action Dispose) OpenGpuBridge(Action onAvailable)
    {
        ArgumentNullException.ThrowIfNull(onAvailable);
        var session = new GpuBridgeSession(this, onAvailable);
        IConsoleRdpSession? currentSession = null;
        bool openNow = false, reopenNow = false;
        lock (gate)
        {
            if (stopping)
            {
                session.MarkDetached();
            }
            else
            {
                gpuSessions.Add(session);
                bool wasForced = gpuCpuForced;
                gpuCpuForced = false;
                if (transport is not null)
                {
                    currentSession = transport;
                    if (!gpuOpen)
                    {
                        gpuOpen = true;
                        openNow = true;
                    }
                    else if (wasForced)
                    {
                        reopenNow = true;
                    }
                }
            }
        }
        if (reopenNow && currentSession is not null)
        {
            currentSession.CloseGpu();
            currentSession.OpenGpu(OnSessionGpuAvailable);
        }
        else if (openNow && currentSession is not null)
        {
            currentSession.OpenGpu(OnSessionGpuAvailable);
        }
        return (session.TakeLatest, session.RequestCpu, session.Dispose);
    }

    private void OnSessionGpuAvailable()
    {
        Action? single = null;
        List<Action>? multiple = null;
        lock (gate)
        {
            if (stopping || gpuCpuForced || gpuSessions.Count == 0) return;
            foreach (var s in gpuSessions)
            {
                if (!s.CanReceiveGpu) continue;
                if (single is null && multiple is null) single = s.Callback;
                else
                {
                    multiple ??= [single!];
                    single = null;
                    multiple.Add(s.Callback);
                }
            }
        }
        if (single is not null) Raise(single);
        else if (multiple is not null)
        {
            foreach (var cb in multiple) Raise(cb);
        }
    }

    private sealed class GpuBridgeSession(HvRdpConsoleConnection owner, Action callback) : IDisposable
    {
        private bool disposed, detached, switchedToCpu;
        private ulong cpuEpoch;
        internal bool CanReceiveGpu => !disposed && !detached && !switchedToCpu;
        internal Action Callback => callback;

        internal void MarkDetached() => detached = true;

        internal void Detach()
        {
            IConsoleRdpSession? closeSession = null;
            lock (owner.gate)
            {
                if (detached || disposed) return;
                detached = true;
                if (owner.gpuSessions.Remove(this) && owner.gpuSessions.Count == 0 && owner.gpuOpen)
                {
                    owner.gpuOpen = false;
                    if (!owner.stopping) closeSession = owner.transport;
                }
            }
            closeSession?.CloseGpu();
        }

        internal (long Adapter, ulong Epoch, long Sequence, ulong SlotDims, SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)? TakeLatest()
        {
            IConsoleRdpSession? n;
            lock (owner.gate)
            {
                if (disposed || detached || switchedToCpu || !owner.gpuSessions.Contains(this) || owner.stopping || owner.gpuCpuForced)
                    return null;
                n = owner.transport;
            }
            var frame = n?.TakeGpuLatest();
            if (frame is { SlotDims: var dims })
            {
                int width = (int)((dims >> 16) & 0xFFFFu);
                int height = (int)((dims >> 32) & 0xFFFFu);
                if (width is > 0 and <= 8192 && height is > 0 and <= 8192)
                {
                    lock (owner.gate)
                    {
                        if (!disposed && !detached && !switchedToCpu && owner.gpuSessions.Contains(this) && !owner.stopping && !owner.gpuCpuForced)
                        {
                            owner.desktopWidth = width;
                            owner.desktopHeight = height;
                            owner.inputs.Width = width;
                            owner.inputs.Height = height;
                        }
                    }
                }
            }
            return frame;
        }

        internal ulong RequestCpu()
        {
            IConsoleRdpSession? n;
            lock (owner.gate)
            {
                ObjectDisposedException.ThrowIf(disposed, this);
                if (switchedToCpu) return cpuEpoch;
                if (detached || owner.stopping) return owner.gpuEpochBump;
                switchedToCpu = true;
                owner.gpuCpuForced = true;
                n = owner.transport;
            }
            ulong sessionEpoch = n?.RequestGpuCpu() ?? 0;
            lock (owner.gate)
            {
                cpuEpoch = owner.gpuEpochBump = Math.Max(owner.gpuEpochBump + 1, sessionEpoch);
                return cpuEpoch;
            }
        }

        public void Dispose()
        {
            IConsoleRdpSession? closeSession = null;
            lock (owner.gate)
            {
                if (disposed) return;
                disposed = true;
                if (owner.gpuSessions.Remove(this) && owner.gpuSessions.Count == 0 && owner.gpuOpen)
                {
                    owner.gpuOpen = false;
                    if (!owner.stopping) closeSession = owner.transport;
                }
            }
            closeSession?.CloseGpu();
        }
    }

    // An observer exception must never unwind through an HvRDP callback.
    private static void Raise(Action? handlers)
    { if (handlers is not null) foreach (Action handler in handlers.GetInvocationList()) { try { handler(); } catch (Exception diagnosticError) { CoreDiagnostics.Report("ConsoleObserverFailed", error: diagnosticError); } } }
    private static void Raise<T>(Action<T>? handlers, T value)
    { if (handlers is not null) foreach (Action<T> handler in handlers.GetInvocationList()) { try { handler(value); } catch (Exception diagnosticError) { CoreDiagnostics.Report("ConsoleObserverFailed", error: diagnosticError); } } }
}
