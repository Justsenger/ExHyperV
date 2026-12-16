using System.Diagnostics;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed partial class ConsoleRailWindowManager
{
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

}
