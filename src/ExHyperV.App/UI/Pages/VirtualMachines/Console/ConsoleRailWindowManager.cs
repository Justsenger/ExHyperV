using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using ExHyperV.App.Backend;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed partial class ConsoleRailWindowManager : IDisposable
{
    private const string WindowClassName = "ExHyperV.RailProxyWindow";
    private const string ResizePreviewClassName = "ExHyperV.RailResizePreview";
    private const uint WmAppDispatch = 0x8001;
    private const uint WmAppShutdown = 0x8002;
    private const uint WmSize = 0x0005;
    private const uint WmPaint = 0x000F;
    private const uint WmQuit = 0x0012;
    private const uint WmClose = 0x0010;
    private const uint WmShowWindow = 0x0018;
    private const uint WmCancelMode = 0x001F;
    private const uint WmNcDestroy = 0x0082;
    private const uint WmActivate = 0x0006;
    private const uint WmSetFocus = 0x0007;
    private const uint WmMouseActivate = 0x0021;
    private const uint WmImeStartComposition = 0x010D;
    private const uint WmImeComposition = 0x010F;
    private const uint WmImeSetContext = 0x0281;
    private const uint WmSysCommand = 0x0112;
    private const uint WmTimer = 0x0113;
    private const uint WmEraseBkgnd = 0x0014;
    private const uint WmSetIcon = 0x0080;
    private const uint WmKeyDown = 0x0100;
    private const uint WmKeyUp = 0x0101;
    private const uint WmSysKeyDown = 0x0104;
    private const uint WmSysKeyUp = 0x0105;
    private const uint WmMouseMove = 0x0200;
    private const uint WmLButtonDown = 0x0201;
    private const uint WmLButtonUp = 0x0202;
    private const uint WmRButtonDown = 0x0204;
    private const uint WmRButtonUp = 0x0205;
    private const uint WmMButtonDown = 0x0207;
    private const uint WmMButtonUp = 0x0208;
    private const uint WmMouseWheel = 0x020A;
    private const uint WmCaptureChanged = 0x0215;
    private const uint WmEnterSizeMove = 0x0231;
    private const uint WmExitSizeMove = 0x0232;
    private const uint WmSetCursor = 0x0020;
    private const int VkEscape = 0x1B;
    private const uint CsHRedraw = 0x0002, CsVRedraw = 0x0001;
    private const uint LwaAlpha = 0x0002;
    private const uint DwmwaWindowCornerPreference = 33, DwmwaBorderColor = 34;
    private const int DwmwcpRound = 2;
    private const nuint PointerFlushTimerId = 1, ResizeSettleTimerId = 2, PreviewHideTimerId = 3;
    private const uint PointerFlushIntervalMs = 4, ResizeSettleDelayMs = 160, PreviewHideTimeoutMs = 260;
    private const int MaNoActivate = 3;
    private const int RgnDiff = 4;
    private const int SizeMinimized = 1;
    private const int SizeMaximized = 2;

    private const uint WsPopup = 0x80000000;
    private const uint WsChild = 0x40000000;
    private const uint WsClipChildren = 0x02000000;
    private const uint WsExLayered = 0x00080000;
    private const uint WsExNoRedirectionBitmap = 0x00200000;
    private const uint WsExTransparent = 0x00000020;
    private const uint WsExAppWindow = 0x00040000;
    private const uint WsExToolWindow = 0x00000080;
    private const uint WsExNoActivate = 0x08000000;
    private const uint WsExTopMost = 0x00000008;

    private const uint SwHide = 0, SwShowMinimized = 2, SwShowMaximized = 3, SwShowNoActivate = 4, SwMinimize = 6, SwRestore = 9;

    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpShowWindow = 0x0040;

    private const uint UlwAlpha = 0x00000002;
    private const byte AcSrcOver = 0x00;
    private const byte AcSrcAlpha = 0x01;

    private const uint ScMinimize = 0xF020;
    private const uint ScMaximize = 0xF030;
    private const uint ScClose = 0xF060;
    private const uint ScRestore = 0xF120;

    private const uint FieldOwner = 0x00000002;
    private const uint FieldTitle = 0x00000004;
    private const uint FieldStyle = 0x00000008;
    private const uint FieldShow = 0x00000010;
    private const uint FieldVisibility = 0x00000200;
    private const uint FieldWndSize = 0x00000400;
    private const uint FieldWndOffset = 0x00000800;
    private const uint FieldVisOffset = 0x00001000;

    // Static pinned delegates so Win32 window classes never point to a GC'd instance delegate.
    private static readonly object ClassGate = new();
    private static bool classesRegistered;
    private static readonly WndProcDelegate StaticProxyWndProcDelegate = StaticProxyWndProc;
    private static readonly ConcurrentDictionary<nint, ConsoleRailWindowManager> HwndOwners = new();

    private readonly IConsoleAppSession session;
    private readonly Guid vmId;
    private nint launcher;
    private long activationDeadline;
    private readonly string vmTitle;
    private readonly int desktopWidth;
    private readonly int desktopHeight;
    private readonly Func<IReadOnlyList<ConsoleGuestApp>?>? catalogProvider;
    private readonly ConcurrentQueue<Action> actions = new();
    private readonly Dictionary<uint, PendingFrame> pendingFrames = [];
    private readonly ManualResetEventSlim ready = new(false);
    private readonly Thread uiThread;
    private readonly Dictionary<uint, ProxyWindow> windows = [];
    private readonly Dictionary<nint, uint> hwndToId = [];
    private readonly Dictionary<nint, uint> haloHwndToId = [];
    private readonly HashSet<uint> activeUserWindowIds = [];
    private readonly Queue<(RailAppIdentity Identity, long ExpiresAt)> pendingIdentities = new();
    private readonly ConsoleRailInitialWindowFilter initialWindowFilter = new();
    private readonly ConsolePointerMovePacer pointerMovePacer = new(TimeSpan.FromMilliseconds(PointerFlushIntervalMs));
    private readonly ConsoleRailLocalMoveSizeSession localMoveSize = new();
    private ConsoleRailImeSuppressor? imeSuppressor;

    private uint uiThreadId;
    private nint dispatchHwnd;
    private int dispatchScheduled;
    private byte[]? desktopBgra;
    private int desktopBgraW, desktopBgraH;
    private nint defaultArrowCursor;
    private nint sizeWeCursor, sizeNsCursor, sizeNwSeCursor, sizeNeSwCursor;
    private nint ownedCursor;
    private bool cursorHidden;
    private bool hasReceivedCursorShape;
    private bool leftButtonDown, releasingCapture, applyingGuestShowState, inLocalSizeMove;
    private bool haloDragActive;
    private uint haloDragWindowId;
    private int haloDragOffsetX, haloDragOffsetY;
    private nint haloDragCursor;
    private nint resizePreviewHwnd, resizeFillBrush, resizeBorderBrush;
    private bool resizePreviewVisible;
    private uint resizePreviewTargetWindowId;
    private bool pointerFlushTimerArmed, resizeSettleTimerArmed, previewHideTimerArmed;
    private uint pendingUnmaximizeMoveWindowId;
    private uint preDragWindowId;
    private ConsoleRailBounds preDragBounds;
    private nint leftButtonDownHwnd;
    private int lastForwardedX, lastForwardedY;
    private bool hasLastForwardedPointer;
    private ConsoleCursor? lastCursorShape;
    private volatile bool railHiDef;
    private volatile bool receivedPreRailDesktop;
    private volatile bool receivedInitialWindowSnapshot;
    private volatile int pendingMinimizeCount;
    private long lastInitialSurfaceTick;
    private long lastWindowCreateTick;
    private long lastSuppressedActivityTick;
    private long lastMinimizeSentTick;
    private int activeUserWindowCount;
    private bool hasVisibleWindow;
    private nint activeProxyHwnd;
    internal bool ReceivedPreRailDesktop => receivedPreRailDesktop;
    internal bool HasReceivedInitialWindowSnapshot => receivedInitialWindowSnapshot;
    internal bool HasPendingMinimizes => pendingMinimizeCount > 0;
    internal int ActiveUserWindowCount => Volatile.Read(ref activeUserWindowCount);
    internal bool HasActiveProxyWindow => Volatile.Read(ref activeProxyHwnd) != 0;
    internal long LastInitialSurfaceTick => Volatile.Read(ref lastInitialSurfaceTick);
    internal long LastWindowCreateTick => Volatile.Read(ref lastWindowCreateTick);
    internal long LastSuppressedActivityTick => Volatile.Read(ref lastSuppressedActivityTick);
    internal long LastMinimizeSentTick => Volatile.Read(ref lastMinimizeSentTick);
    internal event Action<uint>? UserWindowPresented;
    internal event Action<int>? ActiveUserWindowCountChanged;
    internal event Action<bool>? VisibleWindowStateChanged;
    internal event Action<bool>? ProxyActivationChanged;
    internal event Action<nint, uint, string[]>? FilesDropped;
    private volatile bool disposed;

    internal ConsoleRailWindowManager(IConsoleAppSession session, Guid vmId, string vmTitle, int desktopWidth, int desktopHeight,
        nint launcher = 0, Func<IReadOnlyList<ConsoleGuestApp>?>? catalogProvider = null)
    {
        this.session = session;
        this.vmId = vmId;
        this.launcher = launcher;
        this.vmTitle = vmTitle;
        this.desktopWidth = desktopWidth;
        this.desktopHeight = desktopHeight;
        this.catalogProvider = catalogProvider;

        uiThread = new Thread(RunMessageLoop)
        {
            IsBackground = true,
            Priority = ThreadPriority.AboveNormal,
            Name = "ExHyperV.RailWindows"
        };
        uiThread.SetApartmentState(ApartmentState.STA);
        uiThread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));

        session.Connected += OnConnected;
        session.LoginCompleted += OnLoginCompleted;
        session.RailReady += OnRailReady;
        session.WindowStateUpdated += OnWindowStateUpdated;
        session.WindowDeleted += OnWindowDeleted;
        session.WindowSurfaceUpdated += OnWindowSurfaceUpdated;
        session.WindowGpuSurfaceReady += OnWindowGpuSurfaceReady;
        session.WindowIconUpdated += OnWindowIconUpdated;
        session.LocalMoveSizeReceived += OnLocalMoveSizeReceived;
        session.DesktopFrameReceived += OnDesktopFrameReceived;
        session.ExecuteResultReceived += OnExecuteResult;
        session.CursorChanged += OnCursorChanged;
    }

    internal static (int Width, int Height, uint Scale) GetHostWorkDesktopMetrics()
    {
        int w = GetSystemMetrics(0); // SM_CXSCREEN
        int h = GetSystemMetrics(1); // SM_CYSCREEN
        if (w < 800 || h < 600) { w = 1920; h = 1080; }
        if (w > 3840) w = 3840;
        if (h > 2160) h = 2160;
        w &= ~1;
        uint dpi = 96;
        try
        {
            nint dc = GetDC(0);
            if (dc != 0)
            {
                int logPixelsX = GetDeviceCaps(dc, 88); // LOGPIXELSX
                ReleaseDC(0, dc);
                if (logPixelsX >= 96) dpi = (uint)logPixelsX;
            }
        }
        catch { }
        uint scale = Math.Clamp((uint)Math.Round(dpi * 100.0 / 96.0 / 25.0) * 25u, 100u, 300u);
        return (w, h, scale);
    }

    private void Post(Action action)
    {
        if (disposed) return;
        nint target = Volatile.Read(ref dispatchHwnd);
        if (target == 0) return;
        actions.Enqueue(action);
        if (Interlocked.Exchange(ref dispatchScheduled, 1) == 0)
            PostMessageW(target, WmAppDispatch, 0, 0);
    }

    private void FlushWindowPresentAsync(uint windowId, bool forceOpen)
    {
        if (disposed || windowId == 0) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            if (disposed) return;
            try
            {
                int res = session.FlushWindowPresent(windowId, forceOpen);
                if (!forceOpen) return;
                int status = res & 0xF;
                int gated = (res >> 4) & 0xFF;
                if (gated > 0 || status == 3)
                    Diagnostics.AppDiagnostics.Write("Rail", "WindowRestoreGate",
                        $"id=0x{windowId:X} status={status} gated={gated}");
            }
            catch { }
        });
    }

    private void OnConnected() => Diagnostics.AppDiagnostics.Write("Rail", "Connected", $"size={desktopWidth}x{desktopHeight}");

    private void OnLoginCompleted()
    {
        Diagnostics.AppDiagnostics.Write("Rail", "LoginCompleted", "");
    }

    private void OnRailReady(bool hiDef)
    {
        railHiDef = hiDef;
        Diagnostics.AppDiagnostics.Write("Rail", "Ready", $"hiDef={hiDef} gpu={session.GpuPresentationEnabled}");
        Post(() =>
        {
            if (!hiDef) return;
            foreach (var pw in windows.Values)
                if (!pw.HasOwnSurface && pw.Hwnd != 0) ShowWindow(pw.Hwnd, SwHide);
        });
    }

    internal void SetLauncherHwnd(nint hwnd) => Volatile.Write(ref launcher, hwnd);

    internal void RefreshFallbackIdentities() => Post(() =>
    {
        foreach (var pw in windows.Values)
            if (pw.UsedFallbackIdentity || !pw.HasHighResIdentityIcon) TryUpgradeWindowIdentity(pw);
    });

    internal Task<bool> FocusWindowForDropAsync(nint hwnd, uint windowId)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (disposed || uiThreadId == 0 || hwnd == 0)
        {
            tcs.TrySetResult(false);
            return tcs.Task;
        }
        Post(() =>
        {
            try
            {
                if (disposed || !hwndToId.TryGetValue(hwnd, out uint id) || id != windowId || !IsWindowVisible(hwnd))
                {
                    tcs.TrySetResult(false);
                    return;
                }
                if (IsIconic(hwnd)) ShowWindow(hwnd, SwRestore);
                SetForegroundWindow(hwnd);
                if (GetForegroundWindow() == hwnd)
                    Volatile.Write(ref activeProxyHwnd, hwnd);
                session.ActivateWindow(windowId, true);
                tcs.TrySetResult(true);
            }
            catch
            {
                tcs.TrySetResult(false);
            }
        });
        return tcs.Task;
    }

    internal void RegisterPendingLaunch(RailAppIdentity identity) => Post(() =>
    {
        long now = Environment.TickCount64;
        while (pendingIdentities.Count > 0 && pendingIdentities.Peek().ExpiresAt <= now)
            pendingIdentities.Dequeue();
        pendingIdentities.Enqueue((identity, now + 15_000));
        activationDeadline = now + 8_000;

        if (!string.IsNullOrWhiteSpace(identity.AppUserModelId))
        {
            foreach (var pw in windows.Values)
            {
                if (!pw.HostMinimizedLocally || pw.Hwnd == 0 || pw.AppIdentity is not { } existingId) continue;
                if (!string.Equals(existingId.AppUserModelId, identity.AppUserModelId, StringComparison.OrdinalIgnoreCase)) continue;
                pw.HostMinimizedLocally = false;
                if (IsIconic(pw.Hwnd)) ApplyHostShowWindow(pw.Hwnd, SwRestore);
                if (pw.UseGpuSurface) FlushWindowPresentAsync(pw.WindowId, forceOpen: false);
                SetForegroundWindow(pw.Hwnd);
                session.ActivateWindow(pw.WindowId, true);
                SyncResizeHalo(pw);
                SyncVisibleWindowState();
                UserWindowPresented?.Invoke(pw.WindowId);
                break;
            }
        }
    });

    internal void BeginUserAppPresentation() => Post(() =>
    {
        Diagnostics.AppDiagnostics.Write("Rail", "InitialSweepComplete",
            $"snapshot={receivedInitialWindowSnapshot} suppressed={initialWindowFilter.PendingSuppressedCount} pendingMin={initialWindowFilter.PendingMinimizeCount}");
        initialWindowFilter.EndSuppression();
        pendingMinimizeCount = initialWindowFilter.PendingMinimizeCount;
    });

    private void OnExecuteResult(uint execResult, uint rawResult)
    {
        Diagnostics.AppDiagnostics.Write("Rail", "ExecuteResult", $"execResult={execResult} raw=0x{rawResult:X8}");
        Post(() =>
        {
            if (initialWindowFilter.IsSuppressing) return;
            activationDeadline = execResult == 0 ? Environment.TickCount64 + 8000 : 0;
        });
    }

    private void OnWindowStateUpdated(RailWindowState state, bool isNew) =>
        Post(() => ApplyWindowState(state, isNew));

    private void OnWindowDeleted(uint windowId)
    {
        lock (pendingFrames)
        {
            pendingFrames.Remove(windowId);
            Post(() => DestroyProxyWindow(windowId));
        }
    }

    private void OnWindowSurfaceUpdated(uint windowId, int width, int height, byte[] bgra) =>
        QueueFrame(windowId, width, height, bgra);

    private void OnWindowGpuSurfaceReady(uint windowId, int width, int height) =>
        Post(() => ApplyWindowGpuSurface(windowId, width, height));

    private void OnWindowIconUpdated(uint windowId, int width, int height, byte[] bgra) =>
        Post(() => ApplyWindowIcon(windowId, width, height, bgra));

    private void OnLocalMoveSizeReceived(uint windowId, bool isStart, ushort moveSizeType, int posX, int posY) =>
        Post(() => HandleLocalMoveSize(windowId, isStart, moveSizeType));

    private void OnCursorChanged(ConsoleCursor? cursor) =>
        Post(() => ApplyCursorShape(cursor));

    private void OnDesktopFrameReceived(ConsoleFrame frame)
    {
        // A desktop received before RAIL is ready is never application content.
        // Keep only the fact that it arrived. Do not copy, queue or display it.
        if (!session.IsReady)
        {
            receivedPreRailDesktop = true;
            return;
        }
        if (railHiDef) return;
        // Classic RAIL still needs the desktop as a source for individual window regions.
        int stride = checked(frame.Width * 4);
        byte[] pixels;
        if (frame.Stride == stride) pixels = frame.CopyPixels();
        else
        {
            pixels = new byte[checked(stride * frame.Height)];
            for (int row = 0; row < frame.Height; row++)
                frame.Pixels.Slice(row * frame.Stride, stride).CopyTo(pixels.AsSpan(row * stride));
        }
        QueueFrame(0, frame.Width, frame.Height, pixels);
    }

    // Both sources supply complete snapshots. Keep one pending snapshot per window
    // (zero is the desktop) and never reuse its slot across a WindowDelete.
    private sealed class PendingFrame
    {
        internal (int Width, int Height, byte[] Pixels) Snapshot;
    }

    private void QueueFrame(uint windowId, int width, int height, byte[] pixels)
    {
        lock (pendingFrames)
        {
            if (disposed) return;
            if (pendingFrames.TryGetValue(windowId, out var pending))
            {
                pending.Snapshot = (width, height, pixels);
                return;
            }
            pending = new PendingFrame { Snapshot = (width, height, pixels) };
            pendingFrames.Add(windowId, pending);
            Post(() =>
            {
                lock (pendingFrames)
                {
                    if (pendingFrames.GetValueOrDefault(windowId) != pending) return;
                    pendingFrames.Remove(windowId);
                }
                var (w, h, bgra) = pending.Snapshot;
                if (windowId == 0) ApplyDesktopFrame(w, h, bgra);
                else ApplyWindowSurface(windowId, w, h, bgra);
            });
        }
    }

    private void RunMessageLoop()
    {
        uiThreadId = GetCurrentThreadId();
        imeSuppressor = ConsoleRailImeSuppressor.CreateForCurrentThread();
        defaultArrowCursor = LoadCursorW(0, 32512);
        sizeNwSeCursor = LoadCursorW(0, 32642);
        sizeNeSwCursor = LoadCursorW(0, 32643);
        sizeWeCursor = LoadCursorW(0, 32644);
        sizeNsCursor = LoadCursorW(0, 32645);
        EnsureWindowClassesRegistered();
        nint msgHwnd = CreateWindowExW(0, WindowClassName, "", 0, 0, 0, 0, 0, new nint(-3), 0, GetModuleHandleW(null), 0);
        if (msgHwnd != 0)
        {
            HwndOwners[msgHwnd] = this;
            Volatile.Write(ref dispatchHwnd, msgHwnd);
        }
        // Create the thread message queue before the first frame or an immediate close can arrive.
        PeekMessageW(out _, 0, 0, 0, 0);
        ready.Set();

        while (GetMessageW(out var msg, 0, 0, 0) > 0)
        {
            if (ConsoleRailImeSuppressor.ShouldTranslateMessage(msg.message))
                TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        if (msgHwnd != 0)
        {
            KillDispatchTimer(PointerFlushTimerId, ref pointerFlushTimerArmed);
            KillDispatchTimer(ResizeSettleTimerId, ref resizeSettleTimerArmed);
            KillDispatchTimer(PreviewHideTimerId, ref previewHideTimerArmed);
            Volatile.Write(ref dispatchHwnd, 0);
            HwndOwners.TryRemove(msgHwnd, out _);
            DestroyWindow(msgHwnd);
        }
        DestroyResizePreviewOverlay();
        localMoveSize.Reset();
        pointerMovePacer.Reset();
        pendingUnmaximizeMoveWindowId = 0;

        foreach (var pw in windows.Values.ToArray())
        {
            DetachGpuHwnd(pw);
            if (pw.HaloHwnd != 0)
            {
                haloHwndToId.Remove(pw.HaloHwnd);
                HwndOwners.TryRemove(pw.HaloHwnd, out _);
            }
            if (pw.Hwnd != 0)
            {
                ConsoleAppShortcutService.ClearWindowTaskbarIdentity(pw.Hwnd);
                HwndOwners.TryRemove(pw.Hwnd, out _);
            }
            pw.Dispose();
        }
        activeUserWindowIds.Clear();
        Volatile.Write(ref activeUserWindowCount, 0);
        Volatile.Write(ref activeProxyHwnd, 0);
        if (ownedCursor != 0)
        {
            DestroyCursor(ownedCursor);
            ownedCursor = 0;
        }
        windows.Clear();
        hwndToId.Clear();
        haloHwndToId.Clear();
        SyncVisibleWindowState();
        imeSuppressor?.Dispose();
        imeSuppressor = null;
    }

    private static void EnsureWindowClassesRegistered()
    {
        lock (ClassGate)
        {
            if (classesRegistered) return;
            nint hInst = GetModuleHandleW(null);
            nint arrow = LoadCursorW(0, 32512); // IDC_ARROW
            var proxyClass = new WndClassExW
            {
                Size = (uint)Marshal.SizeOf<WndClassExW>(),
                WndProc = Marshal.GetFunctionPointerForDelegate(StaticProxyWndProcDelegate),
                Instance = hInst,
                Cursor = arrow,
                ClassName = WindowClassName
            };
            RegisterClassExW(ref proxyClass);
            var previewClass = new WndClassExW
            {
                Size = (uint)Marshal.SizeOf<WndClassExW>(),
                Style = CsHRedraw | CsVRedraw,
                WndProc = Marshal.GetFunctionPointerForDelegate(StaticProxyWndProcDelegate),
                Instance = hInst,
                Cursor = arrow,
                ClassName = ResizePreviewClassName
            };
            RegisterClassExW(ref previewClass);
            classesRegistered = true;
        }
    }

    private bool ShouldShowProxyWindow(ProxyWindow pw)
    {
        if (pw.Width <= 0 || pw.Height <= 0) return false;
        if (pw.ShowState is SwHide or SwShowMinimized) return false;
        // RAIL transmits showState separately. Explorer sends WINDOW_SHOW with
        // style 0x000F0000, which deliberately lacks the local WS_VISIBLE bit.
        if (pw.HasStyleField && (pw.RemoteStyle & WsChild) != 0 &&
            !(pw.HasOwnSurface && ConsoleRailWindowPolicy.IsFloatingChild(pw.RemoteStyle, pw.RemoteExStyle)))
            return false;
        if (pw.HasOwnSurface) return pw.UseGpuSurface ? (pw.SurfaceWidth > 0 && pw.SurfaceHeight > 0) : pw.SurfacePixels != null;
        // HiDef desktop frames can still contain LogonUI or the black session background.
        if (railHiDef) return false;
        // Classic RAIL: only show if visibility rects are non-empty (0 rects means fully occluded/hidden).
        return pw.HasVisibilityField && pw.VisibilityRects is { Length: > 0 };
    }

    private void ApplyWindowState(RailWindowState st, bool isNew)
    {
        if (!windows.TryGetValue(st.WindowId, out var pw))
        {
            pw = new ProxyWindow(st.WindowId);
            windows[st.WindowId] = pw;
        }
        pw.HasWindowOrder = true;

        if ((st.FieldFlags & FieldOwner) != 0) pw.OwnerWindowId = st.OwnerWindowId;
        if ((st.FieldFlags & FieldStyle) != 0)
        {
            pw.HasStyleField = true;
            pw.RemoteStyle = st.Style;
            pw.RemoteExStyle = st.ExtendedStyle;
        }
        uint prevShow = pw.ShowState;
        if ((st.FieldFlags & FieldShow) != 0)
        {
            pw.ShowState = st.ShowState;
            pw.HostShowTransition.OnGuestShowState(st.ShowState);
            if (st.ShowState is SwHide or SwShowMinimized)
                pw.HostMinimizedLocally = false;
        }
        long now = Environment.TickCount64;
        int incomingX = (st.FieldFlags & FieldWndOffset) != 0 ? st.OffsetX : pw.X;
        int incomingY = (st.FieldFlags & FieldWndOffset) != 0 ? st.OffsetY : pw.Y;
        int incomingW = (st.FieldFlags & FieldWndSize) != 0 ? (int)st.Width : pw.Width;
        int incomingH = (st.FieldFlags & FieldWndSize) != 0 ? (int)st.Height : pw.Height;
        bool settledCommit = false;
        if ((st.FieldFlags & (FieldWndOffset | FieldWndSize)) != 0 && pw.GeometryGuard.IsActive(now))
        {
            var guestBounds = ConsoleRailBounds.FromSize(incomingX, incomingY, incomingW, incomingH);
            settledCommit = pw.GeometryGuard.OnGuestBounds(
                guestBounds, now,
                out var calibratedInset, out var learnedMinW, out var learnedMinH);
            if (calibratedInset is { } inset)
            {
                pw.FrameInset = inset;
                pw.HasCalibratedFrameInset = true;
            }
            if (learnedMinW is > 0) pw.LearnedMinW = Math.Max(pw.LearnedMinW, learnedMinW.Value);
            if (learnedMinH is > 0) pw.LearnedMinH = Math.Max(pw.LearnedMinH, learnedMinH.Value);
        }

        bool holdPos = localMoveSize.IsMoving(pw.WindowId) || (!settledCommit && pw.GeometryGuard.IsHoldingPosition(now));
        bool holdSize = !settledCommit && pw.GeometryGuard.IsHoldingSize(now);
        if ((st.FieldFlags & FieldWndOffset) != 0 && !holdPos) { pw.X = st.OffsetX; pw.Y = st.OffsetY; }
        if ((st.FieldFlags & FieldWndSize) != 0 && !holdSize) { pw.Width = (int)st.Width; pw.Height = (int)st.Height; }
        if ((st.FieldFlags & FieldVisOffset) != 0) { pw.HasVisOffset = true; pw.VisOffsetX = st.VisibleOffsetX; pw.VisOffsetY = st.VisibleOffsetY; }
        if ((st.FieldFlags & FieldTitle) != 0 && st.Title != null) pw.Title = st.Title;
        if ((st.FieldFlags & FieldVisibility) != 0)
        {
            pw.HasVisibilityField = true;
            pw.VisibilityRects = st.VisibilityRects;
        }

        if (isNew || (st.FieldFlags & FieldTitle) != 0)
        {
            Diagnostics.AppDiagnostics.Write("Rail", isNew ? "WindowCreate" : "WindowTitle",
                $"id=0x{pw.WindowId:X} show={pw.ShowState} style=0x{pw.RemoteStyle:X} ex=0x{pw.RemoteExStyle:X} pos={pw.X},{pw.Y} size={pw.Width}x{pw.Height} vis={pw.VisibilityRects?.Length ?? -1} own={pw.HasOwnSurface}");
        }
        else if ((st.FieldFlags & FieldShow) != 0 && prevShow != pw.ShowState &&
            pw.OwnerWindowId == 0 && (pw.RemoteExStyle & WsExToolWindow) == 0)
        {
            Diagnostics.AppDiagnostics.Write("Rail", "WindowShow",
                $"id=0x{pw.WindowId:X} show={prevShow}->{pw.ShowState} pos={pw.X},{pw.Y} vis={pw.VisOffsetX},{pw.VisOffsetY} size={pw.Width}x{pw.Height} surf={pw.SurfaceWidth}x{pw.SurfaceHeight} comm={pw.CommittedX},{pw.CommittedY}");
        }
        if (isNew && initialWindowFilter.IsSuppressing)
        {
            receivedInitialWindowSnapshot = true;
            Volatile.Write(ref lastWindowCreateTick, Environment.TickCount64);
        }

        if ((st.FieldFlags & FieldTitle) != 0 && pw.Hwnd != 0 && pw.Title != null)
        {
            SetWindowTextW(pw.Hwnd, pw.Title);
            if (pw.UsedFallbackIdentity) TryUpgradeWindowIdentity(pw);
        }
        PresentProxyWindow(pw);

        if (pendingUnmaximizeMoveWindowId == pw.WindowId &&
            pw.ShowState != SwShowMaximized &&
            pw.ShowState is not (SwHide or SwShowMinimized))
        {
            pendingUnmaximizeMoveWindowId = 0;
            preDragWindowId = 0;
            nint cap = GetCapture();
            if (leftButtonDown && !localMoveSize.IsActive && pw.Hwnd != 0 &&
                (cap == pw.Hwnd || (cap == 0 && leftButtonDownHwnd == pw.Hwnd)))
                TryBeginHostLocalMove(pw, cancelGuestLoop: true);
        }
        if (settledCommit && !localMoveSize.IsResize && resizePreviewVisible && resizePreviewTargetWindowId == pw.WindowId &&
            (!pw.UseGpuSurface || (Math.Abs(pw.SurfaceWidth - pw.Width) <= 28 && Math.Abs(pw.SurfaceHeight - pw.Height) <= 28)))
        {
            HideResizePreviewOverlay();
        }
    }

    private void PresentProxyWindow(ProxyWindow pw)
    {
        bool isSnapStrip = ConsoleRailWindowPolicy.IsGuestSnapStrip(pw.RemoteStyle, pw.RemoteExStyle,
            pw.X, pw.Y, pw.Width, pw.Height, desktopWidth, desktopHeight);
        bool isFullscreenOverlay = !isSnapStrip && ConsoleRailWindowPolicy.IsGuestFullscreenToolOverlay(
            pw.OwnerWindowId, pw.RemoteStyle, pw.RemoteExStyle, pw.Title,
            pw.X, pw.Y, pw.Width, pw.Height, desktopWidth, desktopHeight);
        if (isSnapStrip || isFullscreenOverlay)
        {
            HideResizeHalo(pw);
            if (pw.Hwnd != 0 && IsWindowVisible(pw.Hwnd)) ShowWindow(pw.Hwnd, SwHide);
            if (!pw.SnapStripSuppressed)
                Diagnostics.AppDiagnostics.Write("Rail",
                    isSnapStrip ? "SnapStripSuppressed" : "FullscreenOverlaySuppressed",
                    $"id=0x{pw.WindowId:X} size={pw.Width}x{pw.Height} ex=0x{pw.RemoteExStyle:X}");
            pw.SnapStripSuppressed = true;
            return;
        }
        pw.SnapStripSuppressed = false;
        var (suppressInitial, sendMinimize) = initialWindowFilter.Evaluate(
            pw.WindowId, pw.ShowState, pw.OwnerWindowId, pw.RemoteStyle, pw.RemoteExStyle, pw.Width, pw.Height);
        pendingMinimizeCount = initialWindowFilter.PendingMinimizeCount;
        if (sendMinimize)
        {
            Volatile.Write(ref lastMinimizeSentTick, Environment.TickCount64);
            Diagnostics.AppDiagnostics.Write("Rail", "PreExistingMinimized",
                $"id=0x{pw.WindowId:X} show={pw.ShowState} size={pw.Width}x{pw.Height}");
            session.SendSystemCommand(pw.WindowId, ScMinimize);
        }
        if (suppressInitial)
        {
            Volatile.Write(ref lastSuppressedActivityTick, Environment.TickCount64);
            HideResizeHalo(pw);
            if (pw.Hwnd != 0 && IsWindowVisible(pw.Hwnd)) ShowWindow(pw.Hwnd, SwHide);
            return;
        }
        long now = Environment.TickCount64;
        if (pw.ShowState == SwShowMinimized)
        {
            if (pw.HostShowTransition.IsRestoring(now)) return;
            HideResizeHalo(pw);
            if (pw.Hwnd != 0 && !IsIconic(pw.Hwnd)) ApplyHostShowWindow(pw.Hwnd, SwMinimize);
            SyncVisibleWindowState();
            return;
        }

        if (!ShouldShowProxyWindow(pw))
        {
            HideResizeHalo(pw);
            if (pw.Hwnd != 0) ShowWindow(pw.Hwnd, SwHide);
            SyncVisibleWindowState();
            return;
        }

        if (pw.Hwnd != 0 && pw.IsGpuHwnd != pw.UseGpuSurface)
        {
            DetachGpuHwnd(pw);
            DestroyResizeHalo(pw);
            ConsoleAppShortcutService.ClearWindowTaskbarIdentity(pw.Hwnd);
            hwndToId.Remove(pw.Hwnd);
            HwndOwners.TryRemove(pw.Hwnd, out _);
            pw.DisposeHwnd();
        }
        if (pw.Hwnd == 0) CreateProxyHwnd(pw);
        if (pw.Hwnd == 0) return;

        if (pw.UseGpuSurface)
        {
            if (!pw.GpuAttached)
            {
                pw.GpuAttached = session.AttachWindowHwnd(pw.WindowId, pw.Hwnd);
                if (!pw.GpuAttached) return;
            }
        }
        else
        {
            // UpdateLayeredWindow commits pixels, position and size together. Applying the
            // window order's size again can stretch an older surface during a resize.
            if (!(pw.HasOwnSurface ? PresentOwnSurface(pw) : PresentFromDesktop(pw))) return;
        }
        if (IsIconic(pw.Hwnd) && (pw.HostMinimizedLocally || pw.HostShowTransition.IsMinimizing(now)))
        {
            HideResizeHalo(pw);
            SyncVisibleWindowState();
            return;
        }
        bool wasRestored = IsIconic(pw.Hwnd);
        bool restoreForTaskbar = wasRestored && pw.PendingRestoreActivate;
        if (wasRestored)
        {
            pw.PendingRestoreActivate = false;
            ApplyHostShowWindow(pw.Hwnd, restoreForTaskbar ? SwRestore : SwShowNoActivate);
            if (pw.UseGpuSurface)
            {
                FlushWindowPresentAsync(pw.WindowId, forceOpen: false);
                ScheduleRestoreGateFlush(pw.WindowId);
            }
        }
        bool topmost = (pw.RemoteExStyle & WsExTopMost) != 0;
        bool firstShow = !IsWindowVisible(pw.Hwnd);
        bool hostMoving = localMoveSize.IsMoving(pw.WindowId);
        bool hostResizing = localMoveSize.IsResizing(pw.WindowId);
        bool holdPos = hostMoving || pw.GeometryGuard.IsHoldingPosition(now);
        var (targetW, targetH) = ConsoleRailWindowPolicy.ResolveGpuProxyWindowSize(
            pw.ShowState, pw.Width, pw.Height, pw.SurfaceWidth, pw.SurfaceHeight, desktopWidth, desktopHeight);
        bool moved = pw.UseGpuSurface && !holdPos && pw.X > -30000 && pw.Y > -30000 && (pw.X != pw.CommittedX || pw.Y != pw.CommittedY);
        bool resized = pw.UseGpuSurface && !hostMoving && (targetW != pw.CommittedW || targetH != pw.CommittedH);
        bool needsPos = firstShow || pw.Topmost != topmost || moved || resized || (wasRestored && !restoreForTaskbar);
        if (needsPos)
        {
            uint flags = SwpNoActivate;
            if (!moved) flags |= SwpNoMove;
            if (!resized) flags |= SwpNoSize;
            if (firstShow) flags |= SwpShowWindow;
            var foreground = GetForegroundWindow();
            nint currentLauncher = Volatile.Read(ref launcher);
            bool activate = restoreForTaskbar || ((firstShow || wasRestored) && Environment.TickCount64 < activationDeadline &&
                pw.OwnerWindowId == 0 && (pw.RemoteExStyle & (WsExToolWindow | WsExNoActivate | WsExTopMost)) == 0 &&
                (currentLauncher == 0 || foreground == currentLauncher || hwndToId.ContainsKey(foreground)));
            if (activate) flags &= ~SwpNoActivate;
            else if (topmost == pw.Topmost) flags |= SwpNoZOrder;
            if (!SetWindowPos(pw.Hwnd, activate ? 0 : topmost ? -1 : -2, pw.X, pw.Y, targetW, targetH, flags)) return;
            if (pw.UseGpuSurface)
            {
                if (moved) { pw.CommittedX = pw.X; pw.CommittedY = pw.Y; }
                if (resized) { pw.CommittedW = targetW; pw.CommittedH = targetH; }
            }
            if (activate) SetForegroundWindow(pw.Hwnd);
            pw.Topmost = topmost;
        }
        else if (restoreForTaskbar && GetForegroundWindow() != pw.Hwnd)
        {
            SetForegroundWindow(pw.Hwnd);
        }
        if (hostMoving || hostResizing)
            HideResizeHalo(pw);
        else
            SyncResizeHalo(pw);
        if (!hostResizing && resizePreviewVisible && resizePreviewTargetWindowId == pw.WindowId && resized)
            HideResizePreviewOverlay();
        SyncVisibleWindowState();
        if ((firstShow || wasRestored) && !initialWindowFilter.IsSuppressing &&
            pw.OwnerWindowId == 0 && (pw.RemoteExStyle & (WsExToolWindow | WsExNoActivate)) == 0)
        {
            if (activeUserWindowIds.Add(pw.WindowId))
            {
                int count = activeUserWindowIds.Count;
                Volatile.Write(ref activeUserWindowCount, count);
                ActiveUserWindowCountChanged?.Invoke(count);
            }
            UserWindowPresented?.Invoke(pw.WindowId);
        }
    }

    private RailAppIdentity ResolveTaskbarIdentity(ProxyWindow pw)
    {
        if (pw.AppIdentity is { } existing) return existing;
        long now = Environment.TickCount64;
        while (pendingIdentities.Count > 0 && pendingIdentities.Peek().ExpiresAt <= now)
            pendingIdentities.Dequeue();

        // Prefer an explicit catalog match on window title so a child-spawned app
        // (such as Voice Recorder opening Settings) gets its own icon and AppUserModelId
        // instead of falling back to ExHyperV's icon or stealing a stale launch entry.
        var matchedApp = ConsoleRailWindowPolicy.TryMatchCatalogApp(pw.Title, catalogProvider?.Invoke());
        if (matchedApp != null)
        {
            var identity = ConsoleAppShortcutService.BuildIdentity(vmId, matchedApp);
            ConsumeMatchingPendingIdentity(identity.AppUserModelId);
            pw.AppIdentity = identity;
            pw.UsedFallbackIdentity = false;
            return identity;
        }

        if (pendingIdentities.Count > 0)
        {
            var identity = pendingIdentities.Dequeue().Identity;
            pw.AppIdentity = identity;
            pw.UsedFallbackIdentity = false;
            return identity;
        }

        var fallback = new RailAppIdentity(
            ConsoleAppShortcutService.BuildFallbackAppUserModelId(vmId, pw.WindowId),
            null,
            pw.Title,
            null);
        pw.AppIdentity = fallback;
        pw.UsedFallbackIdentity = true;
        return fallback;
    }

    private void ConsumeMatchingPendingIdentity(string appUserModelId)
    {
        if (pendingIdentities.Count == 0) return;
        int count = pendingIdentities.Count;
        bool removed = false;
        for (int i = 0; i < count; i++)
        {
            var item = pendingIdentities.Dequeue();
            if (!removed && string.Equals(item.Identity.AppUserModelId, appUserModelId, StringComparison.OrdinalIgnoreCase))
            {
                removed = true;
                continue;
            }
            pendingIdentities.Enqueue(item);
        }
    }

    private void TryUpgradeWindowIdentity(ProxyWindow pw)
    {
        if (pw.Hwnd == 0) return;
        bool isPopup = pw.OwnerWindowId != 0
            || (pw.RemoteExStyle & WsExToolWindow) != 0
            || (pw.RemoteExStyle & WsExNoActivate) != 0;
        if (isPopup) return;
        var catalog = catalogProvider?.Invoke();
        if (catalog is not { Count: > 0 }) return;

        ConsoleGuestApp? matchedApp = null;
        if (pw.UsedFallbackIdentity)
        {
            matchedApp = ConsoleRailWindowPolicy.TryMatchCatalogApp(pw.Title, catalog);
        }
        else if (!pw.HasHighResIdentityIcon && pw.AppIdentity is { } current)
        {
            foreach (var app in catalog)
            {
                if (app.Icon is { Length: >= 33 } &&
                    string.Equals(ConsoleAppShortcutService.BuildAppUserModelId(vmId, app.Id), current.AppUserModelId, StringComparison.OrdinalIgnoreCase))
                {
                    matchedApp = app;
                    break;
                }
            }
        }
        if (matchedApp == null) return;

        var upgraded = ConsoleAppShortcutService.BuildIdentity(vmId, matchedApp);
        pw.AppIdentity = upgraded;
        pw.UsedFallbackIdentity = false;
        ConsoleAppShortcutService.ApplyWindowTaskbarIdentity(pw.Hwnd, upgraded);
        ApplyIdentityWindowIcons(pw, upgraded.IconPath);
        if (IsWindowVisible(pw.Hwnd))
            ConsoleAppShortcutService.RefreshWindowTaskbarButtonAsync(pw.Hwnd, GetForegroundWindow() == pw.Hwnd);
    }

    private bool ApplyIdentityWindowIcons(ProxyWindow pw, string? iconPath)
    {
        var (big, small) = ConsoleAppShortcutService.LoadWindowIcons(iconPath);
        if (big == 0 && small == 0) return false;
        nint smallHandle = small != 0 ? small : big;
        nint bigHandle = big != 0 ? big : small;
        if (pw.Hwnd != 0)
        {
            SendMessageW(pw.Hwnd, WmSetIcon, 0, smallHandle);
            SendMessageW(pw.Hwnd, WmSetIcon, 1, bigHandle);
        }
        pw.SetIcons(big, small);
        pw.HasHighResIdentityIcon = true;
        return true;
    }

    private void CreateProxyHwnd(ProxyWindow pw)
    {
        bool useGpu = pw.UseGpuSurface;
        bool isPopup = pw.OwnerWindowId != 0
            || (pw.RemoteExStyle & WsExToolWindow) != 0
            || (pw.RemoteExStyle & WsExNoActivate) != 0;
        // An owned dialog can still receive keyboard input. Only the guest's
        // explicit NOACTIVATE flag makes a menu or tooltip non-activating.
        uint exStyle = (useGpu ? WsExNoRedirectionBitmap : WsExLayered)
            | (isPopup ? WsExToolWindow : WsExAppWindow)
            | (pw.RemoteExStyle & (WsExNoActivate | WsExTopMost | (useGpu ? WsExTransparent : 0u)));
        if (ConsoleRailWindowPolicy.IsFloatingChild(pw.RemoteStyle, pw.RemoteExStyle))
            exStyle |= WsExNoActivate;
        nint ownerHwnd = pw.OwnerWindowId != 0 && windows.TryGetValue(pw.OwnerWindowId, out var owner) ? owner.Hwnd : 0;
        int initW = Math.Max(1, pw.HasOwnSurface && pw.SurfaceWidth > 0 ? pw.SurfaceWidth : pw.Width);
        int initH = Math.Max(1, pw.HasOwnSurface && pw.SurfaceHeight > 0 ? pw.SurfaceHeight : pw.Height);
        nint hwnd = CreateWindowExW(
            exStyle,
            WindowClassName,
            pw.Title ?? vmTitle,
            ConsoleRailWindowPolicy.ComputeProxyWindowStyle(isPopup, pw.HasStyleField, pw.RemoteStyle),
            pw.X, pw.Y,
            initW, initH,
            ownerHwnd,
            0,
            GetModuleHandleW(null),
            0);
        if (hwnd == 0) return;
        imeSuppressor?.AttachWindow(hwnd);
        pw.Hwnd = hwnd;
        pw.IsGpuHwnd = useGpu;
        pw.CommittedX = pw.X;
        pw.CommittedY = pw.Y;
        pw.CommittedW = initW;
        pw.CommittedH = initH;
        pw.Topmost = (exStyle & WsExTopMost) != 0;
        hwndToId[hwnd] = pw.WindowId;
        HwndOwners[hwnd] = this;
        if (!isPopup)
        {
            var identity = ResolveTaskbarIdentity(pw);
            ConsoleAppShortcutService.ApplyWindowTaskbarIdentity(hwnd, identity);
            ApplyIdentityWindowIcons(pw, identity.IconPath);
        }
        if ((exStyle & (WsExNoActivate | WsExTransparent)) == 0 && (pw.RemoteExStyle & WsExToolWindow) == 0)
        {
            uint dropWindowId = pw.WindowId;
            pw.DropHost = new ConsoleFileDropHost(hwnd, paths => FilesDropped?.Invoke(hwnd, dropWindowId, paths));
        }
        if (useGpu)
        {
            pw.GpuAttached = session.AttachWindowHwnd(pw.WindowId, hwnd);
            if (!pw.GpuAttached)
                Diagnostics.AppDiagnostics.Write("Rail", "GpuAttachFailed", $"id=0x{pw.WindowId:X}");
        }
        if (!pw.HasHighResIdentityIcon && (pw.PendingBigIcon != 0 || pw.PendingSmallIcon != 0))
        {
            nint small = pw.PendingSmallIcon != 0 ? pw.PendingSmallIcon : pw.PendingBigIcon;
            nint big = pw.PendingBigIcon != 0 ? pw.PendingBigIcon : pw.PendingSmallIcon;
            SendMessageW(hwnd, WmSetIcon, 0, small);
            SendMessageW(hwnd, WmSetIcon, 1, big);
        }
    }

    private void DetachGpuHwnd(ProxyWindow pw)
    {
        if (!pw.GpuAttached) return;
        pw.GpuAttached = false;
        session.AttachWindowHwnd(pw.WindowId, 0);
    }

    private void DestroyProxyWindow(uint windowId)
    {
        if (pendingUnmaximizeMoveWindowId == windowId)
            pendingUnmaximizeMoveWindowId = 0;
        if (preDragWindowId == windowId)
            preDragWindowId = 0;
        if (localMoveSize.IsControlling(windowId))
            AbortLocalMoveSizeForDestroyedWindow();
        else if (resizePreviewVisible && resizePreviewTargetWindowId == windowId)
            HideResizePreviewOverlay();
        initialWindowFilter.OnWindowDeleted(windowId);
        pendingMinimizeCount = initialWindowFilter.PendingMinimizeCount;
        if (activeUserWindowIds.Remove(windowId))
        {
            int count = activeUserWindowIds.Count;
            Volatile.Write(ref activeUserWindowCount, count);
            ActiveUserWindowCountChanged?.Invoke(count);
        }
        if (!windows.Remove(windowId, out var pw)) return;
        DetachGpuHwnd(pw);
        DestroyResizeHalo(pw);
        if (pw.Hwnd != 0)
        {
            if (Volatile.Read(ref activeProxyHwnd) == pw.Hwnd)
                Volatile.Write(ref activeProxyHwnd, 0);
            ConsoleAppShortcutService.ClearWindowTaskbarIdentity(pw.Hwnd);
            hwndToId.Remove(pw.Hwnd);
            HwndOwners.TryRemove(pw.Hwnd, out _);
        }
        pw.Dispose();
        SyncVisibleWindowState();
    }

    private void SyncVisibleWindowState()
    {
        bool any = false;
        foreach (var pw in windows.Values)
            if (pw.Hwnd != 0 && IsWindowVisible(pw.Hwnd) && !IsIconic(pw.Hwnd)) { any = true; break; }
        if (any == hasVisibleWindow) return;
        hasVisibleWindow = any;
        VisibleWindowStateChanged?.Invoke(any);
    }

    private void ApplyWindowGpuSurface(uint windowId, int width, int height)
    {
        if (!windows.TryGetValue(windowId, out var pw))
        {
            pw = new ProxyWindow(windowId) { Width = width, Height = height, ShowState = 0 };
            windows[windowId] = pw;
        }
        if (initialWindowFilter.IsSuppressing && !pw.HasWindowOrder)
        {
            initialWindowFilter.ObservePreExistingSurface(windowId);
            Volatile.Write(ref lastInitialSurfaceTick, Environment.TickCount64);
        }
        bool firstSurface = !pw.HasOwnSurface;
        pw.HasOwnSurface = true;
        pw.UseGpuSurface = true;
        pw.SurfacePixels = null;
        pw.SurfaceWidth = width;
        pw.SurfaceHeight = height;
        if (firstSurface)
            Diagnostics.AppDiagnostics.Write("Rail", "WindowSurface",
                $"id=0x{windowId:X} size={width}x{height} show={pw.ShowState} style=0x{pw.RemoteStyle:X} gpu=True");

        if (pw.HasWindowOrder) PresentProxyWindow(pw);
    }

    private void ApplyWindowSurface(uint windowId, int width, int height, byte[] bgra)
    {
        if (!windows.TryGetValue(windowId, out var pw))
        {
            pw = new ProxyWindow(windowId) { Width = width, Height = height, ShowState = 0 };
            windows[windowId] = pw;
        }
        if (initialWindowFilter.IsSuppressing && !pw.HasWindowOrder)
        {
            initialWindowFilter.ObservePreExistingSurface(windowId);
            Volatile.Write(ref lastInitialSurfaceTick, Environment.TickCount64);
        }
        bool firstSurface = !pw.HasOwnSurface;
        pw.HasOwnSurface = true;
        pw.SurfaceWidth = width;
        pw.SurfaceHeight = height;
        pw.SurfacePixels = bgra;
        if (firstSurface)
            Diagnostics.AppDiagnostics.Write("Rail", "WindowSurface", $"id=0x{windowId:X} size={width}x{height} show={pw.ShowState} style=0x{pw.RemoteStyle:X}");

        if (pw.HasWindowOrder) PresentProxyWindow(pw);
    }

    private void ApplyWindowIcon(uint windowId, int width, int height, byte[] bgra)
    {
        if (!windows.TryGetValue(windowId, out var pw)) return;
        if (pw.HasHighResIdentityIcon || ConsoleRailWindowPolicy.IsBlankBgra(bgra)) return;
        nint icon = CreateIconFromBgra(width, height, bgra);
        if (icon == 0) return;
        bool isBig = width >= 24 || height >= 24;
        nint prevBig = pw.PendingBigIcon;
        nint prevSmall = pw.PendingSmallIcon;
        nint nextBig = isBig ? icon : prevBig;
        nint nextSmall = isBig ? prevSmall : icon;
        if (pw.Hwnd != 0)
        {
            if (isBig)
            {
                SendMessageW(pw.Hwnd, WmSetIcon, 1, icon);
                if (nextSmall == 0) SendMessageW(pw.Hwnd, WmSetIcon, 0, icon);
            }
            else
            {
                SendMessageW(pw.Hwnd, WmSetIcon, 0, icon);
                if (nextBig == 0) SendMessageW(pw.Hwnd, WmSetIcon, 1, icon);
            }
        }
        pw.ReplaceIconSlot(isBig, icon);
    }

    private void HandleLocalMoveSize(uint windowId, bool isStart, ushort moveSizeType)
    {
        if (!windows.TryGetValue(windowId, out var pw) || pw.Hwnd == 0) return;
        if (!isStart)
        {
            if (inLocalSizeMove)
                PostMessageW(pw.Hwnd, WmCancelMode, 0, 0);
            return;
        }

        var mode = ConsoleRailMoveSizeGeometry.FromProtocolType(moveSizeType);
        if (mode == ConsoleRailMoveSizeMode.None || localMoveSize.IsActive || !leftButtonDown || IsIconic(pw.Hwnd))
            return;

        nint cap = GetCapture();
        bool ownedByWindow = cap == pw.Hwnd
            || (pw.HaloHwnd != 0 && cap == pw.HaloHwnd)
            || (cap == 0 && leftButtonDownHwnd == pw.Hwnd);
        if (!ownedByWindow)
            return;

        if (mode == ConsoleRailMoveSizeMode.Move)
        {
            if (pw.ShowState == SwShowMaximized)
            {
                pendingUnmaximizeMoveWindowId = windowId;
                return;
            }
            TryBeginHostLocalMove(pw, cancelGuestLoop: true);
        }
        else if (ConsoleRailMoveSizeGeometry.IsResize(mode) && pw.ShowState != SwShowMaximized)
        {
            if (TryGetCurrentCursorScreenPos(out int cx, out int cy))
                TryBeginHostLocalResize(pw, mode, cx, cy, cancelGuestLoop: true);
        }
    }

    private static (int Width, int Height) GetGuestBoundsSize(ProxyWindow pw)
    {
        int w = pw.Width > 0 ? pw.Width : (pw.HasOwnSurface && pw.SurfaceWidth > 0 ? pw.SurfaceWidth : 0);
        int h = pw.Height > 0 ? pw.Height : (pw.HasOwnSurface && pw.SurfaceHeight > 0 ? pw.SurfaceHeight : 0);
        return (w, h);
    }

    private void SyncResizeHalo(ProxyWindow pw)
    {
        var (guestW, guestH) = GetGuestBoundsSize(pw);
        if (pw.Hwnd == 0 || !IsWindowVisible(pw.Hwnd) || IsIconic(pw.Hwnd) ||
            !ConsoleRailWindowPolicy.ShouldUseResizeHalo(
                pw.OwnerWindowId, pw.RemoteStyle, pw.RemoteExStyle, pw.ShowState,
                pw.X, pw.Y, guestW, guestH, desktopWidth, desktopHeight))
        {
            HideResizeHalo(pw);
            return;
        }

        if (haloDragActive && haloDragWindowId == pw.WindowId && pw.HaloHwnd != 0 && GetCapture() == pw.HaloHwnd)
            return;

        uint dpi = GetDpiForWindow(pw.Hwnd);
        if (dpi == 0) dpi = 96;
        var (padSide, padTop) = ConsoleRailWindowPolicy.ComputeResizeHaloMargins(dpi);
        int hx = pw.X - padSide;
        int hy = pw.Y - padTop;
        int hw = guestW + padSide * 2;
        int hh = guestH + padTop + padSide;
        int holeL = padSide;
        int holeT = padTop;
        int holeR = padSide + guestW;
        int holeB = padTop + guestH;

        if (pw.HaloHwnd == 0)
        {
            uint exStyle = WsExNoRedirectionBitmap | WsExToolWindow | WsExNoActivate
                | (pw.Topmost ? WsExTopMost : 0u);
            nint halo = CreateWindowExW(
                exStyle,
                WindowClassName,
                "",
                WsPopup,
                hx, hy, hw, hh,
                pw.Hwnd,
                0,
                GetModuleHandleW(null),
                0);
            if (halo == 0) return;
            imeSuppressor?.AttachWindow(halo);
            pw.HaloHwnd = halo;
            haloHwndToId[halo] = pw.WindowId;
            HwndOwners[halo] = this;
            if (!ApplyHaloRegion(halo, hw, hh, holeL, holeT, holeR, holeB))
            {
                DestroyResizeHalo(pw);
                return;
            }
            SetWindowPos(halo, 0, hx, hy, hw, hh, SwpNoZOrder | SwpNoActivate | SwpShowWindow);
            pw.HaloX = hx; pw.HaloY = hy; pw.HaloW = hw; pw.HaloH = hh;
            pw.HaloHoleL = holeL; pw.HaloHoleT = holeT; pw.HaloHoleR = holeR; pw.HaloHoleB = holeB;
            pw.HaloVisible = true;
            return;
        }

        bool moved = hx != pw.HaloX || hy != pw.HaloY;
        bool resized = hw != pw.HaloW || hh != pw.HaloH;
        bool holeChanged = holeL != pw.HaloHoleL || holeT != pw.HaloHoleT || holeR != pw.HaloHoleR || holeB != pw.HaloHoleB;
        bool needsShow = !pw.HaloVisible || !IsWindowVisible(pw.HaloHwnd);
        if (!moved && !resized && !holeChanged && !needsShow) return;

        if (resized || holeChanged)
        {
            if (!ApplyHaloRegion(pw.HaloHwnd, hw, hh, holeL, holeT, holeR, holeB))
            {
                HideResizeHalo(pw);
                return;
            }
        }

        uint flags = SwpNoZOrder | SwpNoActivate;
        if (!moved) flags |= SwpNoMove;
        if (!resized) flags |= SwpNoSize;
        if (needsShow) flags |= SwpShowWindow;
        SetWindowPos(pw.HaloHwnd, 0, hx, hy, hw, hh, flags);
        pw.HaloX = hx; pw.HaloY = hy; pw.HaloW = hw; pw.HaloH = hh;
        pw.HaloHoleL = holeL; pw.HaloHoleT = holeT; pw.HaloHoleR = holeR; pw.HaloHoleB = holeB;
        pw.HaloVisible = true;
    }

    private void HideResizeHalo(ProxyWindow pw)
    {
        if (pw.HaloHwnd == 0) return;
        if (haloDragActive && haloDragWindowId == pw.WindowId)
        {
            haloDragActive = false;
            haloDragOffsetX = 0;
            haloDragOffsetY = 0;
        }
        if (pw.HaloVisible || IsWindowVisible(pw.HaloHwnd))
            ShowWindow(pw.HaloHwnd, SwHide);
        pw.HaloVisible = false;
    }

    private void DestroyResizeHalo(ProxyWindow pw)
    {
        if (pw.HaloHwnd == 0) return;
        if (haloDragActive && haloDragWindowId == pw.WindowId)
        {
            haloDragActive = false;
            haloDragOffsetX = 0;
            haloDragOffsetY = 0;
        }
        nint halo = pw.HaloHwnd;
        pw.HaloHwnd = 0;
        pw.HaloVisible = false;
        pw.HaloW = pw.HaloH = 0;
        haloHwndToId.Remove(halo);
        HwndOwners.TryRemove(halo, out _);
        DestroyWindow(halo);
    }

    private void ApplyDesktopFrame(int width, int height, byte[] bgra)
    {
        if (railHiDef || !session.IsReady) return;
        desktopBgraW = width;
        desktopBgraH = height;
        desktopBgra = bgra;

        foreach (var pw in windows.Values)
            if (!pw.HasOwnSurface) PresentProxyWindow(pw);
    }

    private static bool PresentOwnSurface(ProxyWindow pw)
    {
        if (pw.Hwnd == 0 || pw.SurfacePixels == null || pw.SurfaceWidth <= 0 || pw.SurfaceHeight <= 0) return false;
        pw.EnsureDib(pw.SurfaceWidth, pw.SurfaceHeight);
        if (pw.DibBits == 0 || pw.MemDc == 0) return false;
        Marshal.Copy(pw.SurfacePixels, 0, pw.DibBits, pw.SurfacePixels.Length);
        return CommitLayeredWindow(pw.Hwnd, pw.MemDc, pw.X, pw.Y, pw.SurfaceWidth, pw.SurfaceHeight);
    }

    private bool PresentFromDesktop(ProxyWindow pw)
    {
        if (desktopBgra == null || pw.Hwnd == 0 || pw.Width <= 0 || pw.Height <= 0 ||
            pw.Width > 8192 || pw.Height > 8192 || (long)pw.Width * pw.Height * 4 > ConsolePayload.MaxFrameBytes) return false;
        if (!pw.HasVisibilityField || pw.VisibilityRects is not { Length: > 0 } rects) return false;
        int w = pw.Width;
        int h = pw.Height;
        pw.EnsureDib(w, h);
        if (pw.DibBits == 0 || pw.MemDc == 0) return false;

        int byteCount = w * h * 4;
        byte[] buf = new byte[byteCount];
        // Per MS-RDPERP 2.2.1.3.1.2.1, visibilityRects are relative to (visibleOffsetX, visibleOffsetY).
        int visOriginX = pw.HasVisOffset ? pw.VisOffsetX : pw.X;
        int visOriginY = pw.HasVisOffset ? pw.VisOffsetY : pw.Y;
        bool anyCopied = false;
        foreach (var r in rects)
        {
            int rw = r.Right - r.Left;
            int rh = r.Bottom - r.Top;
            if (rw <= 0 || rh <= 0) continue;
            int deskX = visOriginX + r.Left;
            int deskY = visOriginY + r.Top;
            int dstX = deskX - pw.X;
            int dstY = deskY - pw.Y;
            if (CopyDesktopSubRect(buf, w, h, deskX, deskY, dstX, dstY, rw, rh))
                anyCopied = true;
        }
        if (!anyCopied) return false;

        Marshal.Copy(buf, 0, pw.DibBits, byteCount);
        return CommitLayeredWindow(pw.Hwnd, pw.MemDc, pw.X, pw.Y, w, h);
    }

    private bool CopyDesktopSubRect(byte[] dst, int dstW, int dstH, int srcX, int srcY, int dstX, int dstY, int copyW, int copyH)
    {
        if (desktopBgra == null) return false;
        int srcStride = desktopBgraW * 4;
        int dstStride = dstW * 4;
        bool copied = false;
        for (int row = 0; row < copyH; row++)
        {
            int sy = srcY + row;
            int dy = dstY + row;
            if (sy < 0 || sy >= desktopBgraH || dy < 0 || dy >= dstH) continue;
            int clipLeft = Math.Max(0, Math.Max(-srcX, -dstX));
            int clipRight = Math.Min(copyW, Math.Min(desktopBgraW - srcX, dstW - dstX));
            int validW = clipRight - clipLeft;
            if (validW <= 0) continue;
            int srcOff = sy * srcStride + (srcX + clipLeft) * 4;
            int dstOff = dy * dstStride + (dstX + clipLeft) * 4;
            Buffer.BlockCopy(desktopBgra, srcOff, dst, dstOff, validW * 4);
            for (int i = 3; i < validW * 4; i += 4) dst[dstOff + i] = 0xFF;
            copied = true;
        }
        return copied;
    }

    private static nint StaticProxyWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        try
        {
            if (HwndOwners.TryGetValue(hwnd, out var owner))
                return owner.ProxyWndProc(hwnd, msg, wParam, lParam);
        }
        catch { }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private bool IsManagedHwnd(nint hwnd) => hwndToId.ContainsKey(hwnd) || haloHwndToId.ContainsKey(hwnd);

    private void ApplyHostShowWindow(nint hwnd, uint cmd)
    {
        applyingGuestShowState = true;
        try { ShowWindow(hwnd, cmd); }
        finally { applyingGuestShowState = false; }
    }

    private void ScheduleRestoreGateFlush(uint windowId)
    {
        _ = Task.Delay(480).ContinueWith(_ => FlushWindowPresentAsync(windowId, forceOpen: true), TaskScheduler.Default);
    }

    private void OnProxySizeChanged(ProxyWindow pw, int sizeType)
    {
        bool wasMin = pw.WasHostMinimized;
        pw.WasHostMinimized = sizeType == SizeMinimized;
        if (sizeType is SizeMinimized or SizeMaximized) HideResizeHalo(pw);
        if (applyingGuestShowState) return;
        long now = Environment.TickCount64;
        if (sizeType == SizeMinimized && !wasMin)
        {
            // Keep host-initiated taskbar/Win+D minimize local so guest UWP apps
            // (ApplicationFrameWindow) do not detach CoreWindow, flash blue, or drift.
            if (pw.ShowState != SwShowMinimized)
            {
                pw.HostMinimizedLocally = true;
                RaiseNextVisibleGuestWindow(pw.WindowId);
            }
        }
        else if (sizeType != SizeMinimized && wasMin)
        {
            if (pw.HostMinimizedLocally)
            {
                pw.HostMinimizedLocally = false;
                if (pw.UseGpuSurface) FlushWindowPresentAsync(pw.WindowId, forceOpen: false);
                if (sizeType == 0) SyncResizeHalo(pw);
            }
            else if (pw.ShowState == SwShowMinimized && !pw.HostShowTransition.IsRestoring(now))
            {
                pw.HostShowTransition.BeginRestore(now);
                session.SendSystemCommand(pw.WindowId, ScRestore);
            }
            else if (sizeType == 0)
            {
                SyncResizeHalo(pw);
            }
        }
    }

    private void RaiseNextVisibleGuestWindow(uint minimizedWindowId)
    {
        nint fg = GetForegroundWindow();
        foreach (var other in windows.Values)
        {
            if (other.WindowId == minimizedWindowId || other.Hwnd == 0 || other.OwnerWindowId != 0) continue;
            if ((other.RemoteExStyle & (WsExToolWindow | WsExNoActivate)) != 0) continue;
            if (!IsWindowVisible(other.Hwnd) || IsIconic(other.Hwnd) || other.HostMinimizedLocally) continue;
            if (fg == other.Hwnd) return;
            session.ActivateWindow(other.WindowId, true);
            session.ActivateWindow(other.WindowId, false);
            return;
        }
    }

    private void DrainActions()
    {
        for (int i = 0; i < 16 && actions.TryDequeue(out var act); i++)
        {
            if (disposed) break;
            try { act(); }
            catch (Exception ex) { Diagnostics.AppDiagnostics.Failure("Rail", "WindowUpdateFailed", ex); }
        }
        if (!disposed && !actions.IsEmpty && Interlocked.Exchange(ref dispatchScheduled, 1) == 0)
        {
            nint target = Volatile.Read(ref dispatchHwnd);
            if (target != 0) PostMessageW(target, WmAppDispatch, 0, 0);
        }
    }

    private nint ProxyWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        if (hwnd == Volatile.Read(ref dispatchHwnd))
        {
            if (msg == WmAppDispatch)
            {
                Volatile.Write(ref dispatchScheduled, 0);
                DrainActions();
                return 0;
            }
            if (msg == WmTimer)
            {
                HandleDispatchTimer((nuint)wParam.ToInt64());
                return 0;
            }
            if (msg == WmAppShutdown)
            {
                if (localMoveSize.IsActive)
                    CompleteLocalMoveSize(commit: false, releaseCapture: true);
                HideResizePreviewOverlay();
                foreach (var pw in windows.Values)
                    if (pw.Hwnd != 0) PostMessageW(pw.Hwnd, WmCancelMode, 0, 0);
                PostQuitMessage(0);
                return 0;
            }
            return DefWindowProcW(hwnd, msg, wParam, lParam);
        }
        if (hwnd == resizePreviewHwnd && resizePreviewHwnd != 0)
            return ResizePreviewWndProc(hwnd, msg, wParam, lParam);
        if (haloHwndToId.TryGetValue(hwnd, out uint haloWindowId))
            return HaloWndProc(hwnd, haloWindowId, msg, wParam, lParam);
        if (!hwndToId.TryGetValue(hwnd, out uint windowId))
            return DefWindowProcW(hwnd, msg, wParam, lParam);

        switch (msg)
        {
            case WmNcDestroy:
                // DestroyWindow on an owner also tears down its owned HWNDs. The
                // guest may not send their WindowDelete orders until later.
                if (pendingUnmaximizeMoveWindowId == windowId)
                    pendingUnmaximizeMoveWindowId = 0;
                if (preDragWindowId == windowId)
                    preDragWindowId = 0;
                if (localMoveSize.IsControlling(windowId))
                    AbortLocalMoveSizeForDestroyedWindow();
                else if (resizePreviewVisible && resizePreviewTargetWindowId == windowId)
                    HideResizePreviewOverlay();
                imeSuppressor?.DetachWindow(hwnd);
                if (Volatile.Read(ref activeProxyHwnd) == hwnd)
                    Volatile.Write(ref activeProxyHwnd, 0);
                ConsoleAppShortcutService.ClearWindowTaskbarIdentity(hwnd);
                HwndOwners.TryRemove(hwnd, out _);
                hwndToId.Remove(hwnd);
                if (windows.TryGetValue(windowId, out var destroyed))
                {
                    if (destroyed.GpuAttached)
                    {
                        destroyed.GpuAttached = false;
                        ThreadPool.QueueUserWorkItem(_ => { try { session.AttachWindowHwnd(windowId, 0); } catch { } });
                    }
                    if (destroyed.HaloHwnd != 0)
                    {
                        haloHwndToId.Remove(destroyed.HaloHwnd);
                        HwndOwners.TryRemove(destroyed.HaloHwnd, out _);
                        destroyed.HaloHwnd = 0;
                        destroyed.HaloVisible = false;
                    }
                    destroyed.DropHost?.Dispose();
                    destroyed.DropHost = null;
                    destroyed.Hwnd = 0;
                    destroyed.IsGpuHwnd = false;
                }
                break;
            case WmShowWindow:
                if (wParam == 0 && windows.TryGetValue(windowId, out var hiding))
                    HideResizeHalo(hiding);
                SyncVisibleWindowState();
                break;
            case WmSize:
                if (windows.TryGetValue(windowId, out var sized))
                    OnProxySizeChanged(sized, (int)wParam);
                SyncVisibleWindowState();
                break;
            case WmActivate:
            {
                bool active = (wParam.ToInt64() & 0xFFFF) != 0;
                if (active)
                {
                    Volatile.Write(ref activeProxyHwnd, hwnd);
                    imeSuppressor?.EnsureFocus();
                    session.ActivateWindow(windowId, true);
                    SyncHostKeyboardLocks();
                    ProxyActivationChanged?.Invoke(true);
                }
                else
                {
                    if (Volatile.Read(ref activeProxyHwnd) == hwnd)
                        Volatile.Write(ref activeProxyHwnd, 0);
                    pendingUnmaximizeMoveWindowId = 0;
                    if (localMoveSize.IsControlling(windowId))
                        CompleteLocalMoveSize(commit: true, releaseCapture: GetCapture() == hwnd);
                    leftButtonDown = false;
                    leftButtonDownHwnd = 0;
                    ResetPointerPacer();
                    session.ReleaseAllInputs();
                    session.ActivateWindow(windowId, false);
                    ProxyActivationChanged?.Invoke(false);
                }
                break;
            }
            case WmSetFocus:
                imeSuppressor?.EnsureFocus();
                break;
            case WmImeSetContext:
                return DefWindowProcW(hwnd, msg, wParam, 0);
            case WmImeStartComposition:
            case WmImeComposition:
                return 0;
            case WmCancelMode:
                pendingUnmaximizeMoveWindowId = 0;
                if (localMoveSize.IsControlling(windowId))
                {
                    CompleteLocalMoveSize(commit: false, releaseCapture: GetCapture() == hwnd);
                    return 0;
                }
                break;
            case WmCaptureChanged:
                pendingUnmaximizeMoveWindowId = 0;
                if (!releasingCapture && localMoveSize.IsControlling(windowId))
                {
                    CompleteLocalMoveSize(commit: true, releaseCapture: false);
                    break;
                }
                if (!releasingCapture && leftButtonDown)
                {
                    leftButtonDown = false;
                    leftButtonDownHwnd = 0;
                    if ((lParam == 0 || !IsManagedHwnd(lParam)) && GetCursorPos(out var pt))
                        ForwardScreenPointerDiscrete(pt.X, pt.Y, ConsolePointerButton.Left, false, 0);
                }
                break;
            case WmClose:
                session.SendSystemCommand(windowId, ScClose);
                return 0;
            case WmSysCommand:
            {
                uint cmd = (uint)(wParam.ToInt64() & 0xFFF0);
                if (cmd == ScMinimize && windows.TryGetValue(windowId, out var minPw))
                {
                    // Minimize locally on the host taskbar instead of sending SC_MINIMIZE to the guest.
                    // Guest UWP apps (Calculator, Settings) detach CoreWindow on SC_MINIMIZE, causing
                    // splash-blue flashes and restored-position drift on rapid taskbar toggling.
                    minPw.HostMinimizedLocally = true;
                    minPw.PendingRestoreActivate = false;
                    minPw.HostShowTransition.Clear();
                    break;
                }
                if (cmd == ScRestore && windows.TryGetValue(windowId, out var resPw))
                {
                    if (resPw.HostMinimizedLocally)
                    {
                        resPw.HostMinimizedLocally = false;
                        break;
                    }
                    if (resPw.ShowState == SwShowMinimized)
                    {
                        // Guest actually minimized this window (e.g. via its own '-' button).
                        // Wait for guest ShowState confirmation before showing the host HWND
                        // so it does not flash stale/splash frames prematurely.
                        long now = Environment.TickCount64;
                        resPw.PendingRestoreActivate = true;
                        if (!resPw.HostShowTransition.IsRestoring(now))
                        {
                            resPw.HostShowTransition.BeginRestore(now);
                            session.SendSystemCommand(windowId, ScRestore);
                        }
                        return 0;
                    }
                    session.SendSystemCommand(windowId, ScRestore);
                    break;
                }
                if (cmd is ScMaximize or ScClose)
                {
                    session.SendSystemCommand(windowId, cmd);
                    return 0;
                }
                break;
            }
            case WmEnterSizeMove:
                inLocalSizeMove = true;
                if (windows.TryGetValue(windowId, out var moving))
                    HideResizeHalo(moving);
                return 0;
            case WmExitSizeMove:
                inLocalSizeMove = false;
                if (GetWindowRect(hwnd, out var rect))
                {
                    var bounds = new ConsoleRailBounds(rect.Left, rect.Top, rect.Right, rect.Bottom);
                    if (windows.TryGetValue(windowId, out var pw))
                    {
                        pw.X = rect.Left;
                        pw.Y = rect.Top;
                        pw.CommittedX = rect.Left;
                        pw.CommittedY = rect.Top;
                        SyncResizeHalo(pw);
                        SendCompensatedMoveWindow(pw, bounds, expectSizeChange: false);
                    }
                    else
                    {
                        session.MoveWindow(windowId,
                            (short)Math.Clamp(rect.Left, short.MinValue, short.MaxValue),
                            (short)Math.Clamp(rect.Top, short.MinValue, short.MaxValue),
                            (short)Math.Clamp(rect.Right, short.MinValue, short.MaxValue),
                            (short)Math.Clamp(rect.Bottom, short.MinValue, short.MaxValue));
                    }
                }
                return 0;
            case WmMouseMove:
                if (localMoveSize.IsControlling(windowId))
                {
                    if (TryResolveMessageCursorScreenPos(hwnd, lParam, out int mx, out int my))
                        UpdateHostLocalMoveSize(mx, my);
                    return 0;
                }
                ForwardProxyPointerPaced(hwnd, lParam);
                return 0;
            case WmLButtonDown:
                pendingUnmaximizeMoveWindowId = 0;
                if (windows.TryGetValue(windowId, out var downPw) && downPw.Hwnd != 0)
                {
                    preDragWindowId = windowId;
                    preDragBounds = GetCurrentWindowBounds(downPw);
                }
                leftButtonDown = true;
                leftButtonDownHwnd = hwnd;
                SetCapture(hwnd);
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Left, true, 0);
                return 0;
            case WmLButtonUp:
                pendingUnmaximizeMoveWindowId = 0;
                if (localMoveSize.IsControlling(windowId))
                {
                    if (TryResolveMessageCursorScreenPos(hwnd, lParam, out int ux, out int uy))
                        UpdateHostLocalMoveSize(ux, uy);
                    CompleteLocalMoveSize(commit: true, releaseCapture: true);
                    return 0;
                }
                leftButtonDown = false;
                leftButtonDownHwnd = 0;
                releasingCapture = true;
                try { ReleaseCapture(); }
                finally { releasingCapture = false; }
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Left, false, 0);
                return 0;
            case WmRButtonDown:
                if (localMoveSize.IsControlling(windowId)) return 0;
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Right, true, 0);
                return 0;
            case WmRButtonUp:
                if (localMoveSize.IsControlling(windowId)) return 0;
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Right, false, 0);
                return 0;
            case WmMButtonDown:
                if (localMoveSize.IsControlling(windowId)) return 0;
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Middle, true, 0);
                return 0;
            case WmMButtonUp:
                if (localMoveSize.IsControlling(windowId)) return 0;
                ForwardProxyPointerDiscrete(hwnd, lParam, ConsolePointerButton.Middle, false, 0);
                return 0;
            case WmMouseWheel:
            {
                if (localMoveSize.IsControlling(windowId)) return 0;
                short delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
                short clamped = (short)Math.Clamp((int)delta, -255, 255);
                if (GetCursorPos(out var pt))
                    ForwardScreenPointerDiscrete(pt.X, pt.Y, ConsolePointerButton.None, false, clamped);
                return 0;
            }
            case WmKeyDown:
            case WmSysKeyDown:
                if (localMoveSize.IsActive && wParam == VkEscape)
                {
                    CompleteLocalMoveSize(commit: false, releaseCapture: true);
                    return 0;
                }
                ForwardKey(wParam, lParam, down: true);
                return 0;
            case WmKeyUp:
            case WmSysKeyUp:
                if (localMoveSize.IsActive && wParam == VkEscape)
                    return 0;
                ForwardKey(wParam, lParam, down: false);
                return 0;
            case WmEraseBkgnd:
                return 1;
            case WmSetCursor:
                if (localMoveSize.IsControlling(windowId) && localMoveSize.IsResize)
                {
                    SetCursor(ResolveCursorForMode(localMoveSize.Mode));
                    return 1;
                }
                SetCursor(ActiveCursorHandle);
                return 1;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private nint HaloWndProc(nint hwnd, uint windowId, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmNcDestroy:
                imeSuppressor?.DetachWindow(hwnd);
                if (haloDragActive && haloDragWindowId == windowId)
                {
                    haloDragActive = false;
                    haloDragOffsetX = 0;
                    haloDragOffsetY = 0;
                }
                HwndOwners.TryRemove(hwnd, out _);
                haloHwndToId.Remove(hwnd);
                if (windows.TryGetValue(windowId, out var destroyed) && destroyed.HaloHwnd == hwnd)
                {
                    destroyed.HaloHwnd = 0;
                    destroyed.HaloVisible = false;
                    destroyed.HaloW = destroyed.HaloH = 0;
                }
                break;
            case WmMouseActivate:
                return MaNoActivate;
            case WmEraseBkgnd:
                return 1;
            case WmSetCursor:
                SetCursor(ResolveHaloCursor(windowId));
                return 1;
            case WmMouseMove:
            {
                if (!windows.TryGetValue(windowId, out var pw)) return 0;
                var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
                if (!ClientToScreen(hwnd, ref pt)) return 0;
                if (haloDragActive && haloDragWindowId == windowId && GetCapture() == hwnd)
                {
                    ForwardScreenPointerPaced(pt.X + haloDragOffsetX, pt.Y + haloDragOffsetY);
                }
                else
                {
                    var (guestW, guestH) = GetGuestBoundsSize(pw);
                    var (gx, gy) = ConsoleRailWindowPolicy.MapHaloPointToGuest(pt.X, pt.Y, pw.X, pw.Y, guestW, guestH);
                    ForwardScreenPointerPaced(gx, gy);
                }
                return 0;
            }
            case WmLButtonDown:
            {
                if (!windows.TryGetValue(windowId, out var pw)) return 0;
                var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
                if (!ClientToScreen(hwnd, ref pt)) return 0;
                var (guestW, guestH) = GetGuestBoundsSize(pw);
                var edge = ConsoleRailMoveSizeGeometry.HitTestHaloEdge(
                    pt.X, pt.Y, pw.X, pw.Y, guestW, guestH, Math.Max(8, pw.HaloHoleL));

                if (pw.Hwnd != 0 && GetForegroundWindow() != pw.Hwnd)
                    SetForegroundWindow(pw.Hwnd);

                if (edge != ConsoleRailMoveSizeMode.None && pw.Hwnd != 0 && pw.ShowState != SwShowMaximized)
                {
                    session.ActivateWindow(windowId, true);
                    TryBeginHostLocalResize(pw, edge, pt.X, pt.Y, cancelGuestLoop: false);
                    return 0;
                }

                var (gx, gy) = ConsoleRailWindowPolicy.MapHaloPointToGuest(pt.X, pt.Y, pw.X, pw.Y, guestW, guestH);
                haloDragActive = true;
                haloDragWindowId = windowId;
                haloDragOffsetX = gx - pt.X;
                haloDragOffsetY = gy - pt.Y;
                haloDragCursor = ResolveHaloCursor(windowId);
                leftButtonDown = true;
                SetCapture(hwnd);
                ForwardScreenPointerDiscrete(gx, gy, ConsolePointerButton.None, false, 0);
                ForwardScreenPointerDiscrete(gx, gy, ConsolePointerButton.Left, true, 0);
                return 0;
            }
            case WmLButtonUp:
            {
                var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
                bool hasPt = ClientToScreen(hwnd, ref pt);
                int ox = haloDragOffsetX, oy = haloDragOffsetY;
                bool wasHaloDrag = haloDragActive && haloDragWindowId == windowId;
                haloDragActive = false;
                haloDragOffsetX = 0;
                haloDragOffsetY = 0;
                leftButtonDown = false;
                leftButtonDownHwnd = 0;
                releasingCapture = true;
                try { ReleaseCapture(); }
                finally { releasingCapture = false; }
                if (hasPt)
                {
                    if (wasHaloDrag)
                        ForwardScreenPointerDiscrete(pt.X + ox, pt.Y + oy, ConsolePointerButton.Left, false, 0);
                    else if (windows.TryGetValue(windowId, out var pwPt))
                    {
                        var (guestW, guestH) = GetGuestBoundsSize(pwPt);
                        var (gx, gy) = ConsoleRailWindowPolicy.MapHaloPointToGuest(pt.X, pt.Y, pwPt.X, pwPt.Y, guestW, guestH);
                        ForwardScreenPointerDiscrete(gx, gy, ConsolePointerButton.Left, false, 0);
                    }
                }
                if (windows.TryGetValue(windowId, out var pw))
                    SyncResizeHalo(pw);
                return 0;
            }
            case WmRButtonDown:
            case WmRButtonUp:
            {
                if (!windows.TryGetValue(windowId, out var pw)) return 0;
                var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
                if (ClientToScreen(hwnd, ref pt))
                {
                    var (guestW, guestH) = GetGuestBoundsSize(pw);
                    var (gx, gy) = ConsoleRailWindowPolicy.MapHaloPointToGuest(pt.X, pt.Y, pw.X, pw.Y, guestW, guestH);
                    ForwardScreenPointerDiscrete(gx, gy, ConsolePointerButton.Right, msg == WmRButtonDown, 0);
                }
                return 0;
            }
            case WmSetFocus:
                imeSuppressor?.EnsureFocus();
                break;
            case WmImeSetContext:
                return DefWindowProcW(hwnd, msg, wParam, 0);
            case WmImeStartComposition:
            case WmImeComposition:
                return 0;
            case WmCaptureChanged:
                if (!releasingCapture && (haloDragActive || leftButtonDown))
                {
                    int ox = haloDragOffsetX, oy = haloDragOffsetY;
                    bool wasHaloDrag = haloDragActive && haloDragWindowId == windowId;
                    haloDragActive = false;
                    haloDragOffsetX = 0;
                    haloDragOffsetY = 0;
                    leftButtonDown = false;
                    leftButtonDownHwnd = 0;
                    if ((lParam == 0 || !IsManagedHwnd(lParam)) && GetCursorPos(out var pt))
                        ForwardScreenPointerDiscrete(pt.X + (wasHaloDrag ? ox : 0), pt.Y + (wasHaloDrag ? oy : 0), ConsolePointerButton.Left, false, 0);
                    if (windows.TryGetValue(windowId, out var pw))
                        SyncResizeHalo(pw);
                }
                break;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private nint ActiveCursorHandle => ownedCursor != 0 ? ownedCursor : (cursorHidden ? 0 : defaultArrowCursor);

    private nint ResolveHaloCursor(uint windowId)
    {
        if (haloDragActive && haloDragWindowId == windowId && haloDragCursor != 0)
            return haloDragCursor;
        if (!windows.TryGetValue(windowId, out var pw) || !GetCursorPos(out var pt))
            return ActiveCursorHandle;
        var (guestW, guestH) = GetGuestBoundsSize(pw);
        if (guestW <= 0 || guestH <= 0) return ActiveCursorHandle;
        var edge = ConsoleRailMoveSizeGeometry.HitTestHaloEdge(
            pt.X, pt.Y, pw.X, pw.Y, guestW, guestH, Math.Max(8, pw.HaloHoleL));
        return ResolveCursorForMode(edge);
    }

    private nint ResolveCursorForMode(ConsoleRailMoveSizeMode mode) => mode switch
    {
        ConsoleRailMoveSizeMode.TopLeft or ConsoleRailMoveSizeMode.BottomRight => sizeNwSeCursor != 0 ? sizeNwSeCursor : ActiveCursorHandle,
        ConsoleRailMoveSizeMode.TopRight or ConsoleRailMoveSizeMode.BottomLeft => sizeNeSwCursor != 0 ? sizeNeSwCursor : ActiveCursorHandle,
        ConsoleRailMoveSizeMode.Left or ConsoleRailMoveSizeMode.Right => sizeWeCursor != 0 ? sizeWeCursor : ActiveCursorHandle,
        ConsoleRailMoveSizeMode.Top or ConsoleRailMoveSizeMode.Bottom => sizeNsCursor != 0 ? sizeNsCursor : ActiveCursorHandle,
        _ => ActiveCursorHandle
    };

    private uint GetWindowDpiSafe(nint hwnd)
    {
        if (hwnd == 0) return 96;
        uint dpi = GetDpiForWindow(hwnd);
        return dpi >= 96 ? dpi : 96;
    }

    private static ConsoleRailBounds GetCurrentWindowBounds(ProxyWindow pw)
    {
        if (pw.Hwnd != 0 && GetWindowRect(pw.Hwnd, out var wr) && wr.Right > wr.Left && wr.Bottom > wr.Top)
            return new ConsoleRailBounds(wr.Left, wr.Top, wr.Right, wr.Bottom);
        var (guestW, guestH) = GetGuestBoundsSize(pw);
        return ConsoleRailBounds.FromSize(pw.X, pw.Y, Math.Max(1, guestW), Math.Max(1, guestH));
    }

    private void SendCompensatedMoveWindow(ProxyWindow pw, ConsoleRailBounds targetVisible, bool expectSizeChange)
    {
        var inset = pw.HasCalibratedFrameInset
            ? pw.FrameInset
            : ConsoleRailFrameInset.EstimateForWindow(pw.RemoteStyle, pw.RemoteExStyle, GetWindowDpiSafe(pw.Hwnd));
        var (wireL, wireT, wireR, wireB) = inset.InflateForMoveWindow(targetVisible);
        var wireBounds = new ConsoleRailBounds(wireL, wireT, wireR, wireB);
        pw.GeometryGuard.Begin(targetVisible, wireBounds, expectSizeChange, Environment.TickCount64);
        session.MoveWindow(pw.WindowId, wireL, wireT, wireR, wireB);
    }

    private bool TryGetCurrentCursorScreenPos(out int x, out int y)
    {
        if (GetCursorPos(out var pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        if (hasLastForwardedPointer)
        {
            x = lastForwardedX;
            y = lastForwardedY;
            return true;
        }
        x = y = 0;
        return false;
    }

    private bool TryResolveMessageCursorScreenPos(nint hwnd, nint lParam, out int x, out int y)
    {
        if (GetCursorPos(out var curPt))
        {
            x = curPt.X;
            y = curPt.Y;
            return true;
        }
        var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
        if (ClientToScreen(hwnd, ref pt))
        {
            x = pt.X;
            y = pt.Y;
            return true;
        }
        x = y = 0;
        return false;
    }

    private void TryBeginHostLocalMove(ProxyWindow pw, bool cancelGuestLoop)
    {
        if (pw.Hwnd == 0 || !TryGetCurrentCursorScreenPos(out int cx, out int cy)) return;
        var origin = GetCurrentWindowBounds(pw);
        if (!origin.IsValid) return;

        ConsoleRailBounds? cancelBounds = (preDragWindowId == pw.WindowId && preDragBounds.IsValid)
            ? preDragBounds
            : null;
        localMoveSize.BeginMove(
            pw.WindowId, origin, cx, cy, desktopWidth, desktopHeight,
            guestNudgedBeforeTakeover: cancelGuestLoop, cancelBounds: cancelBounds);
        HideResizeHalo(pw);
        HideResizePreviewOverlay();
        ResetPointerPacer();
        if (cancelGuestLoop)
        {
            int relX = hasLastForwardedPointer ? lastForwardedX : cx;
            int relY = hasLastForwardedPointer ? lastForwardedY : cy;
            ForwardScreenPointerDiscrete(relX, relY, ConsolePointerButton.Left, false, 0);
        }
        Diagnostics.AppDiagnostics.Write("Rail", "LocalMoveStart",
            $"id=0x{pw.WindowId:X} origin={origin.Left},{origin.Top} size={origin.Width}x{origin.Height}");
    }

    private void TryBeginHostLocalResize(ProxyWindow pw, ConsoleRailMoveSizeMode edge, int cursorX, int cursorY, bool cancelGuestLoop)
    {
        if (pw.Hwnd == 0 || !ConsoleRailMoveSizeGeometry.IsResize(edge)) return;
        var origin = GetCurrentWindowBounds(pw);
        if (!origin.IsValid) return;

        ConsoleRailBounds? cancelBounds = (cancelGuestLoop && preDragWindowId == pw.WindowId && preDragBounds.IsValid)
            ? preDragBounds
            : null;
        localMoveSize.BeginResize(
            pw.WindowId, edge, origin, cursorX, cursorY,
            pw.LearnedMinW, pw.LearnedMinH, desktopWidth, desktopHeight,
            guestNudgedBeforeTakeover: cancelGuestLoop, cancelBounds: cancelBounds);

        HideResizeHalo(pw);
        ResetPointerPacer();
        leftButtonDown = true;
        leftButtonDownHwnd = pw.Hwnd;
        if (GetCapture() != pw.Hwnd)
        {
            releasingCapture = true;
            try { SetCapture(pw.Hwnd); }
            finally { releasingCapture = false; }
        }
        if (cancelGuestLoop)
        {
            int relX = hasLastForwardedPointer ? lastForwardedX : cursorX;
            int relY = hasLastForwardedPointer ? lastForwardedY : cursorY;
            ForwardScreenPointerDiscrete(relX, relY, ConsolePointerButton.Left, false, 0);
        }
        UpdateResizePreviewOverlay(pw.Hwnd, pw.WindowId, origin);
        SetCursor(ResolveCursorForMode(edge));
        Diagnostics.AppDiagnostics.Write("Rail", "LocalResizeStart",
            $"id=0x{pw.WindowId:X} edge={edge} origin={origin.Left},{origin.Top} size={origin.Width}x{origin.Height}");
    }

    private void UpdateHostLocalMoveSize(int cursorX, int cursorY)
    {
        if (!localMoveSize.IsActive) return;
        if (!windows.TryGetValue(localMoveSize.WindowId, out var pw) || pw.Hwnd == 0)
        {
            AbortLocalMoveSizeForDestroyedWindow();
            return;
        }
        if (!localMoveSize.UpdateCursor(cursorX, cursorY, out var next))
            return;

        if (localMoveSize.IsMove)
        {
            if (SetWindowPos(pw.Hwnd, 0, next.Left, next.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
            {
                pw.X = next.Left;
                pw.Y = next.Top;
                pw.CommittedX = next.Left;
                pw.CommittedY = next.Top;
            }
        }
        else if (localMoveSize.IsResize)
        {
            UpdateResizePreviewOverlay(pw.Hwnd, pw.WindowId, next);
            ArmDispatchTimer(ResizeSettleTimerId, ResizeSettleDelayMs, ref resizeSettleTimerArmed);
        }
    }

    private void CompleteLocalMoveSize(bool commit, bool releaseCapture)
    {
        KillDispatchTimer(ResizeSettleTimerId, ref resizeSettleTimerArmed);
        if (!localMoveSize.IsActive) return;

        bool ok = commit
            ? localMoveSize.TryCompleteCommit(out uint windowId, out var mode, out var target, out bool needsMoveWindow)
            : localMoveSize.TryCancel(out windowId, out mode, out target, out needsMoveWindow);
        if (!ok) return;

        leftButtonDown = false;
        leftButtonDownHwnd = 0;
        preDragWindowId = 0;
        if (releaseCapture)
        {
            releasingCapture = true;
            try { ReleaseCapture(); }
            finally { releasingCapture = false; }
        }

        bool isResize = ConsoleRailMoveSizeGeometry.IsResize(mode);
        if (windows.TryGetValue(windowId, out var pw) && pw.Hwnd != 0)
        {
            if (!isResize)
            {
                if (SetWindowPos(pw.Hwnd, 0, target.Left, target.Top, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate))
                {
                    pw.X = target.Left;
                    pw.Y = target.Top;
                    pw.CommittedX = target.Left;
                    pw.CommittedY = target.Top;
                }
                HideResizePreviewOverlay();
                if (needsMoveWindow)
                    SendCompensatedMoveWindow(pw, target, expectSizeChange: false);
                SyncResizeHalo(pw);
            }
            else
            {
                if (needsMoveWindow)
                {
                    SendCompensatedMoveWindow(pw, target, expectSizeChange: true);
                    if (commit)
                        ArmDispatchTimer(PreviewHideTimerId, PreviewHideTimeoutMs, ref previewHideTimerArmed);
                    else
                        HideResizePreviewOverlay();
                }
                else
                {
                    HideResizePreviewOverlay();
                }
                SyncResizeHalo(pw);
            }
            Diagnostics.AppDiagnostics.Write("Rail", commit ? "LocalMoveSizeCommit" : "LocalMoveSizeCancel",
                $"id=0x{windowId:X} mode={mode} target={target.Left},{target.Top} size={target.Width}x{target.Height} sent={needsMoveWindow}");
        }
        else
        {
            HideResizePreviewOverlay();
        }
    }

    private void AbortLocalMoveSizeForDestroyedWindow()
    {
        KillDispatchTimer(ResizeSettleTimerId, ref resizeSettleTimerArmed);
        localMoveSize.Reset();
        leftButtonDown = false;
        leftButtonDownHwnd = 0;
        preDragWindowId = 0;
        HideResizePreviewOverlay();
    }

    private void HandleDispatchTimer(nuint timerId)
    {
        if (timerId == PointerFlushTimerId)
        {
            KillDispatchTimer(PointerFlushTimerId, ref pointerFlushTimerArmed);
            if (!localMoveSize.IsActive && pointerMovePacer.TryFlush(Stopwatch.GetTimestamp(), out ushort fx, out ushort fy))
            {
                lastForwardedX = fx;
                lastForwardedY = fy;
                hasLastForwardedPointer = true;
                session.SendPointer(fx, fy, ConsolePointerButton.None, false, 0);
            }
            return;
        }
        if (timerId == ResizeSettleTimerId)
        {
            KillDispatchTimer(ResizeSettleTimerId, ref resizeSettleTimerArmed);
            if (localMoveSize.IsResize &&
                windows.TryGetValue(localMoveSize.WindowId, out var pw) &&
                pw.Hwnd != 0 &&
                localMoveSize.TryTakePauseSettleTarget(out var target))
            {
                Diagnostics.AppDiagnostics.Write("Rail", "LocalResizePauseSettle",
                    $"id=0x{pw.WindowId:X} target={target.Left},{target.Top} size={target.Width}x{target.Height} surf={pw.SurfaceWidth}x{pw.SurfaceHeight}");
                SendCompensatedMoveWindow(pw, target, expectSizeChange: true);
            }
            return;
        }
        if (timerId == PreviewHideTimerId)
        {
            KillDispatchTimer(PreviewHideTimerId, ref previewHideTimerArmed);
            if (!localMoveSize.IsResize)
                HideResizePreviewOverlay();
        }
    }

    private void ArmDispatchTimer(nuint timerId, uint delayMs, ref bool armedFlag)
    {
        nint target = Volatile.Read(ref dispatchHwnd);
        if (target == 0) return;
        SetTimer(target, timerId, Math.Max(1u, delayMs), 0);
        armedFlag = true;
    }

    private void KillDispatchTimer(nuint timerId, ref bool armedFlag)
    {
        if (!armedFlag) return;
        armedFlag = false;
        nint target = Volatile.Read(ref dispatchHwnd);
        if (target != 0) KillTimer(target, timerId);
    }

    private void EnsureResizePreviewOverlay()
    {
        if (resizePreviewHwnd != 0) return;
        nint hwnd = CreateWindowExW(
            WsExLayered | WsExTransparent | WsExToolWindow | WsExNoActivate | WsExTopMost,
            ResizePreviewClassName,
            "",
            WsPopup,
            0, 0, 1, 1,
            0, 0,
            GetModuleHandleW(null),
            0);
        if (hwnd == 0) return;
        imeSuppressor?.AttachWindow(hwnd);
        SetLayeredWindowAttributes(hwnd, 0, 72, LwaAlpha);
        int corner = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
        int borderColor = unchecked((int)0x00FFAA40); // Windows accent blue (#40AAFF)
        _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        resizeFillBrush = CreateSolidBrush(0x00D27024);   // #2470D2 soft glass tint
        resizeBorderBrush = CreateSolidBrush(0x00FFD880); // #80D8FF crisp outline
        resizePreviewHwnd = hwnd;
        HwndOwners[hwnd] = this;
    }

    private void UpdateResizePreviewOverlay(nint targetHwnd, uint windowId, ConsoleRailBounds bounds)
    {
        EnsureResizePreviewOverlay();
        if (resizePreviewHwnd == 0 || !bounds.IsValid) return;
        KillDispatchTimer(PreviewHideTimerId, ref previewHideTimerArmed);
        resizePreviewTargetWindowId = windowId;
        uint flags = SwpNoActivate | (resizePreviewVisible ? 0u : SwpShowWindow);
        SetWindowPos(resizePreviewHwnd, -1, bounds.Left, bounds.Top, bounds.Width, bounds.Height, flags);
        InvalidateRect(resizePreviewHwnd, 0, false);
        resizePreviewVisible = true;
        _ = targetHwnd;
    }

    private void HideResizePreviewOverlay()
    {
        KillDispatchTimer(PreviewHideTimerId, ref previewHideTimerArmed);
        resizePreviewTargetWindowId = 0;
        if (resizePreviewHwnd != 0 && (resizePreviewVisible || IsWindowVisible(resizePreviewHwnd)))
            ShowWindow(resizePreviewHwnd, SwHide);
        resizePreviewVisible = false;
    }

    private void DestroyResizePreviewOverlay()
    {
        HideResizePreviewOverlay();
        if (resizePreviewHwnd != 0)
        {
            nint h = resizePreviewHwnd;
            resizePreviewHwnd = 0;
            HwndOwners.TryRemove(h, out _);
            DestroyWindow(h);
        }
        if (resizeFillBrush != 0) { DeleteObject(resizeFillBrush); resizeFillBrush = 0; }
        if (resizeBorderBrush != 0) { DeleteObject(resizeBorderBrush); resizeBorderBrush = 0; }
    }

    private nint ResizePreviewWndProc(nint hwnd, uint msg, nint wParam, nint lParam)
    {
        switch (msg)
        {
            case WmMouseActivate:
                return MaNoActivate;
            case WmEraseBkgnd:
                return 1;
            case WmPaint:
            {
                nint hdc = BeginPaint(hwnd, out var ps);
                if (hdc != 0)
                {
                    if (GetClientRect(hwnd, out var rc))
                    {
                        if (resizeFillBrush != 0) FillRect(hdc, ref rc, resizeFillBrush);
                        if (resizeBorderBrush != 0)
                        {
                            const int b = 2;
                            var top = new Rect { Left = rc.Left, Top = rc.Top, Right = rc.Right, Bottom = Math.Min(rc.Bottom, rc.Top + b) };
                            var bottom = new Rect { Left = rc.Left, Top = Math.Max(rc.Top, rc.Bottom - b), Right = rc.Right, Bottom = rc.Bottom };
                            var left = new Rect { Left = rc.Left, Top = rc.Top, Right = Math.Min(rc.Right, rc.Left + b), Bottom = rc.Bottom };
                            var right = new Rect { Left = Math.Max(rc.Left, rc.Right - b), Top = rc.Top, Right = rc.Right, Bottom = rc.Bottom };
                            FillRect(hdc, ref top, resizeBorderBrush);
                            FillRect(hdc, ref bottom, resizeBorderBrush);
                            FillRect(hdc, ref left, resizeBorderBrush);
                            FillRect(hdc, ref right, resizeBorderBrush);
                        }
                    }
                    EndPaint(hwnd, ref ps);
                }
                return 0;
            }
            case WmNcDestroy:
                imeSuppressor?.DetachWindow(hwnd);
                HwndOwners.TryRemove(hwnd, out _);
                if (resizePreviewHwnd == hwnd)
                {
                    resizePreviewHwnd = 0;
                    resizePreviewVisible = false;
                }
                break;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ResetPointerPacer()
    {
        KillDispatchTimer(PointerFlushTimerId, ref pointerFlushTimerArmed);
        pointerMovePacer.Reset();
    }

    private void ApplyCursorShape(ConsoleCursor? cursor)
    {
        if (SameCursor(lastCursorShape, cursor)) return;
        nint previous = ownedCursor;
        if (cursor == null)
        {
            lastCursorShape = null;
            ownedCursor = 0;
            cursorHidden = hasReceivedCursorShape;
        }
        else
        {
            nint next = CreateCursorFromBgra(cursor);
            if (next == 0) return;
            lastCursorShape = cursor;
            ownedCursor = next;
            hasReceivedCursorShape = true;
            cursorHidden = false;
        }

        nint captured = GetCapture();
        if (captured != 0 && haloHwndToId.TryGetValue(captured, out uint capHaloId))
        {
            SetCursor(ResolveHaloCursor(capHaloId));
        }
        else if (captured != 0 && hwndToId.ContainsKey(captured))
        {
            SetCursor(ActiveCursorHandle);
        }
        else if (GetCursorPos(out var pt))
        {
            nint under = WindowFromPoint(pt);
            if (haloHwndToId.TryGetValue(under, out uint hoverHaloId))
                SetCursor(ResolveHaloCursor(hoverHaloId));
            else if (hwndToId.ContainsKey(under))
                SetCursor(ActiveCursorHandle);
        }
        if (previous != 0) DestroyCursor(previous);
    }

    private static bool SameCursor(ConsoleCursor? a, ConsoleCursor? b) =>
        ReferenceEquals(a, b) || (a != null && b != null &&
            a.Width == b.Width && a.Height == b.Height &&
            a.HotX == b.HotX && a.HotY == b.HotY &&
            a.Pixels.AsSpan().SequenceEqual(b.Pixels));

    private void ForwardProxyPointerPaced(nint hwnd, nint lParam)
    {
        var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
        if (ClientToScreen(hwnd, ref pt))
            ForwardScreenPointerPaced(pt.X, pt.Y);
    }

    private void ForwardProxyPointerDiscrete(nint hwnd, nint lParam, ConsolePointerButton button, bool down, short wheel)
    {
        var pt = new Point { X = (short)(lParam.ToInt64() & 0xFFFF), Y = (short)((lParam.ToInt64() >> 16) & 0xFFFF) };
        if (ClientToScreen(hwnd, ref pt))
            ForwardScreenPointerDiscrete(pt.X, pt.Y, button, down, wheel);
    }

    private void ForwardScreenPointerPaced(int screenX, int screenY)
    {
        ushort gx = (ushort)Math.Clamp(screenX, 0, Math.Max(0, desktopWidth - 1));
        ushort gy = (ushort)Math.Clamp(screenY, 0, Math.Max(0, desktopHeight - 1));
        var action = pointerMovePacer.Submit(gx, gy, Stopwatch.GetTimestamp(), out ushort sx, out ushort sy);
        if (action == ConsolePointerMoveAction.SendNow)
        {
            KillDispatchTimer(PointerFlushTimerId, ref pointerFlushTimerArmed);
            lastForwardedX = sx;
            lastForwardedY = sy;
            hasLastForwardedPointer = true;
            session.SendPointer(sx, sy, ConsolePointerButton.None, false, 0);
        }
        else if (action == ConsolePointerMoveAction.Defer && !pointerFlushTimerArmed)
        {
            ArmDispatchTimer(PointerFlushTimerId, PointerFlushIntervalMs, ref pointerFlushTimerArmed);
        }
    }

    private void ForwardScreenPointerDiscrete(int screenX, int screenY, ConsolePointerButton button, bool down, short wheel)
    {
        ushort gx = (ushort)Math.Clamp(screenX, 0, Math.Max(0, desktopWidth - 1));
        ushort gy = (ushort)Math.Clamp(screenY, 0, Math.Max(0, desktopHeight - 1));
        KillDispatchTimer(PointerFlushTimerId, ref pointerFlushTimerArmed);
        if (pointerMovePacer.TryFlushForDiscreteEvent(gx, gy, Stopwatch.GetTimestamp(), out ushort fx, out ushort fy))
            session.SendPointer(fx, fy, ConsolePointerButton.None, false, 0);
        lastForwardedX = gx;
        lastForwardedY = gy;
        hasLastForwardedPointer = true;
        session.SendPointer(gx, gy, button, down, wheel);
    }

    private void ForwardKey(nint wParam, nint lParam, bool down)
    {
        if (wParam == 0x13) // VK_PAUSE
        {
            if (down) session.SendPause();
            return;
        }
        long lp = lParam.ToInt64();
        ushort scan = (ushort)((lp >> 16) & 0xFF);
        bool ext = (lp & (1L << 24)) != 0;
        if (scan is > 0 and <= 255)
            session.SendKey(scan, ext, down);
    }

    private void SyncHostKeyboardLocks()
    {
        ConsoleKeyboardToggleState flags = ConsoleKeyboardToggleState.None;
        if ((GetKeyState(0x91) & 1) != 0) flags |= ConsoleKeyboardToggleState.ScrollLock;
        if ((GetKeyState(0x90) & 1) != 0) flags |= ConsoleKeyboardToggleState.NumLock;
        if ((GetKeyState(0x14) & 1) != 0) flags |= ConsoleKeyboardToggleState.CapsLock;
        session.SynchronizeKeyboard(flags);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        session.Connected -= OnConnected;
        session.LoginCompleted -= OnLoginCompleted;
        session.RailReady -= OnRailReady;
        session.WindowStateUpdated -= OnWindowStateUpdated;
        session.WindowDeleted -= OnWindowDeleted;
        session.WindowSurfaceUpdated -= OnWindowSurfaceUpdated;
        session.WindowGpuSurfaceReady -= OnWindowGpuSurfaceReady;
        session.WindowIconUpdated -= OnWindowIconUpdated;
        session.LocalMoveSizeReceived -= OnLocalMoveSizeReceived;
        session.DesktopFrameReceived -= OnDesktopFrameReceived;
        session.ExecuteResultReceived -= OnExecuteResult;
        session.CursorChanged -= OnCursorChanged;
        lock (pendingFrames) pendingFrames.Clear();
        actions.Clear();
        nint target = Volatile.Read(ref dispatchHwnd);
        if (target != 0) PostMessageW(target, WmAppShutdown, 0, 0);
        else if (uiThreadId != 0) PostThreadMessageW(uiThreadId, WmQuit, 0, 0);
        if (uiThread.IsAlive && Thread.CurrentThread != uiThread)
            uiThread.Join(TimeSpan.FromSeconds(2));
        ready.Dispose();
    }
}
