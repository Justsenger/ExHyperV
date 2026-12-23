using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Services;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Windows.UI.Core;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private async void OnSas(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (Input == null && CanRequestTakeover)
        {
            if (!await TryAcquireInputControlAsync())
            {
                Notify(L10n.Get("Console_InputRejected"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
                return;
            }
        }
        if (Input?.SendKeys((ConsoleKeyEvent[])[new(0x1D, false, true), new(0x38, false, true), new(0x53, true, true),
            new(0x53, true, false), new(0x38, false, false), new(0x1D, false, false)]) != true)
            Notify(L10n.Get("Console_InputRejected"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        else FocusGuestSurface();
    }, Notify);

    private void OnSurfaceFocus(object sender, RoutedEventArgs e)
    {
        keyboardCaptured = Input != null && confirmation == null;
        if (keyboardCaptured) SyncLocks();
        SyncKeyboardHook();
    }

    private void OnSurfaceBlur(object sender, RoutedEventArgs e) => ReleaseInput();

    private bool FocusGuestSurface()
    {
        if (closing || !active || view != View.Connected || (Input == null && !CanRequestTakeover) || confirmation != null || !Surface.IsTabStop)
            return false;
        bool focused = Surface.FocusState != FocusState.Unfocused || Surface.Focus(FocusState.Programmatic);
        if (focused && Input != null)
        {
            keyboardCaptured = true;
            SyncLocks();
        }
        SyncKeyboardHook();
        return focused;
    }

    private void SyncKeyboardHook()
    {
        if (closing || view != View.Connected || !active || !keyboardCaptured || Input == null || confirmation != null ||
            Surface.FocusState == FocusState.Unfocused)
        {
            keyboardHook?.SetEnabled(false);
            return;
        }
        keyboardHook ??= new(
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            (scanCode, extended, down) => { FlushPendingPointerMoves(); return Input?.SendKey(scanCode, extended, down) ?? false; },
            () => { FlushPendingPointerMoves(); return Input?.SendPause() ?? false; },
            () => DispatcherQueue.TryEnqueue(ReleaseInputAndFocusToolbar));
        keyboardHook.SetEnabled(true);
    }

    private void ReleaseInputAndFocusToolbar()
    {
        if (closing) return;
        relativeAutoSuppressed = true;
        ReleaseInput();
        if (fullscreen) { Capsule.Visibility = Visibility.Visible; Pin.Focus(FocusState.Programmatic); }
        else Switcher.Focus(FocusState.Programmatic);
    }

    private void SyncLocks()
    {
        var flags = ConsoleKeyboardToggleState.None;
        void Add(VirtualKey key, ConsoleKeyboardToggleState flag)
        {
            if ((InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Locked) != 0) flags |= flag;
        }
        Add(VirtualKey.CapitalLock, ConsoleKeyboardToggleState.CapsLock);
        Add(VirtualKey.NumberKeyLock, ConsoleKeyboardToggleState.NumLock);
        Add(VirtualKey.Scroll, ConsoleKeyboardToggleState.ScrollLock);
        Add(VirtualKey.Kana, ConsoleKeyboardToggleState.KanaLock);
        Input?.SynchronizeKeyboard(flags);
    }

    private void StopInput()
    {
        bool currentOwner = Granted(ConsoleCapabilities.Input);
        if (sessionState.StopInputs() && currentOwner) connection?.Input?.ReleaseAllInputs();
        ForgetInput();
    }

    private void ReleaseInput()
    {
        if ((keyboardCaptured || capturedPointer != null) && sessionState.CanInput && Granted(ConsoleCapabilities.Input))
            connection?.Input?.ReleaseAllInputs();
        ForgetInput();
    }

    private void ForgetInput()
    {
        ResetPointerPacers();
        touchHoldTimer.Stop();
        touchTracker.Reset();
        pendingTakeoverInputs.Clear();
        SetRelativeMouseActive(false);
        keyboardCaptured = false;
        capturedPointer = null;
        pressedButtons = ConsolePointerButton.None;
        keyboardHook?.SetEnabled(false);
        Surface.ReleasePointerCaptures();
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Escape || keyboardCaptured || !fullscreen) return;
        SetFullscreen(false);
        e.Handled = true;
    }

    private void OnGuestKeyDown(object sender, KeyRoutedEventArgs e) => GuestKey(e, true);
    private void OnGuestKeyUp(object sender, KeyRoutedEventArgs e) => GuestKey(e, false);

    private void GuestKey(KeyRoutedEventArgs e, bool down)
    {
        if ((uint)e.OriginalKey is >= 0xA6 and <= 0xB7) return;
        var status = e.KeyStatus;
        ushort scanCode = (ushort)status.ScanCode;
        bool extended = ConsoleKeyboardHook.NormalizeExtendedFlag((uint)e.OriginalKey, scanCode, status.IsExtendedKey);
        bool isPause = e.OriginalKey == VirtualKey.Pause;
        if (!keyboardCaptured || Input is not { } input)
        {
            if (CanRequestTakeover)
            {
                if (down)
                {
                    if (pendingTakeoverInputs.Count < 16)
                        pendingTakeoverInputs.Add(new PendingTakeoverKey(scanCode, extended, isPause));
                    _ = TryAcquireInputControlAsync();
                    e.Handled = true;
                }
                else if (activeTakeoverTask != null)
                {
                    for (int i = pendingTakeoverInputs.Count - 1; i >= 0; i--)
                    {
                        if (pendingTakeoverInputs[i] is PendingTakeoverKey k &&
                            k.ScanCode == scanCode && k.Extended == extended && k.StillDown)
                        {
                            k.StillDown = false;
                            break;
                        }
                    }
                    e.Handled = true;
                }
            }
            return;
        }
        FlushPendingPointerMoves(input);
        bool accepted = isPause ? !down || input.SendPause()
            : input.SendKey(scanCode, extended, down);
        if (!accepted && !down) Input?.ReleaseAllInputs();
        e.Handled = true;
    }

    private bool PointOnScreen(PointerRoutedEventArgs e, out ushort x, out ushort y, bool allowStandby = false)
        => TryGetGuestPoint(e, out _, out x, out y, allowOutside: false, allowStandby: allowStandby);

    private bool TryGetGuestPoint(PointerRoutedEventArgs e, out Windows.Foundation.Point dip, out ushort x, out ushort y, bool allowOutside, bool allowStandby = false)
    {
        dip = default;
        x = y = 0;
        if (liveSize is not { } size || (Input == null && (!allowStandby || !CanRequestTakeover)) || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        dip = e.GetCurrentPoint(Surface).Position;
        return TryMapGuestPoint(size.Width, size.Height, dip, e.Pointer.PointerId, out x, out y, allowOutside);
    }

    private bool TryMapGuestPoint(int width, int height, Windows.Foundation.Point dip, uint pointerId, out ushort x, out ushort y, bool allowOutside)
    {
        x = y = 0;
        if (!allowOutside && capturedPointer != pointerId &&
            (dip.X < 0 || dip.Y < 0 || dip.X >= Surface.ActualWidth || dip.Y >= Surface.ActualHeight)) return false;
        x = (ushort)Math.Clamp(dip.X * width / Surface.ActualWidth, 0, width - 1);
        y = (ushort)Math.Clamp(dip.Y * height / Surface.ActualHeight, 0, height - 1);
        return true;
    }

    private (ushort X, ushort Y) ClampToLiveScreen(ushort x, ushort y)
    {
        if (liveSize is not { } size || size.Width <= 0 || size.Height <= 0) return (x, y);
        return ((ushort)Math.Min(x, size.Width - 1), (ushort)Math.Min(y, size.Height - 1));
    }

    private void HandlePointerLeftSurface()
    {
        if (closing) return;
        if (!pointerOverSurface) return;
        FlushPendingAbsolutePointerMove();
        pointerOverSurface = false;
        hiddenCursorMouseMoves = 0;
        lastMouseClickTick = 0;
        if (capturedPointer == null && !relativeMouseActive) UpdateCursor();
    }

    private void HandleTopBarPointerPressed()
    {
        if (closing) return;
        keyboardHook?.SetEnabled(false);
        ReleaseInput();
        pointerOverSurface = false;
        hiddenCursorMouseMoves = 0;
        lastMouseClickTick = 0;
        UpdateCursor();
    }

    private void OnPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch) HandlePointerLeftSurface();
    }

    private void OnPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (relativeMouseActive) return;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch &&
            (touchTracker.IsOtherTouchBlocked(e.Pointer.PointerId) || touchTracker.ShouldConsumePointer(e.Pointer.PointerId)))
            return;
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Touch)
        {
            pointerOverSurface = true;
            UpdateCursor();
        }
        if (PointOnScreen(e, out var x, out var y) && Input is { } input)
            SendImmediateAbsolutePointerMove(input, x, y);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchMoved(e);
            return;
        }
        if (!pointerOverSurface && PointOnScreen(e, out _, out _) && IsCursorPhysicallyInsideSurface())
        {
            pointerOverSurface = true;
            UpdateCursor();
        }
        // WinUI reports additional button transitions during a chord as movements.
        var point = e.GetCurrentPoint(Surface);
        var kind = point.Properties.PointerUpdateKind;
        if (PointerButton(kind) != ConsolePointerButton.None)
        {
            PointerButtonChanged(e, kind is PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.RightButtonPressed
            or PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton2Pressed);
            return;
        }
        if (relativeMouseActive)
        {
            e.Handled = true;
            return;
        }
        var input = Input;
        if (input == null || liveSize is not { } size || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0)
            return;
        if (!TryMapGuestPoint(size.Width, size.Height, point.Position, e.Pointer.PointerId, out var x, out var y, allowOutside: false))
            return;
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && receivedShape && cursorShape == null &&
            keyboardCaptured && !relativeAutoSuppressed && input.SupportsRelativePointer)
        {
            if (++hiddenCursorMouseMoves >= 2)
            {
                SyncAutoRelativeMouse(fromCursorChange: false);
                if (relativeMouseActive) { e.Handled = true; return; }
            }
        }
        SendPacedAbsolutePointerMove(input, x, y);
    }

    private static ConsolePointerButton PointerButton(PointerUpdateKind kind) => kind switch
    {
        PointerUpdateKind.LeftButtonPressed or PointerUpdateKind.LeftButtonReleased => ConsolePointerButton.Left,
        PointerUpdateKind.RightButtonPressed or PointerUpdateKind.RightButtonReleased => ConsolePointerButton.Right,
        PointerUpdateKind.XButton1Pressed or PointerUpdateKind.XButton1Released => ConsolePointerButton.XButton1,
        PointerUpdateKind.XButton2Pressed or PointerUpdateKind.XButton2Released => ConsolePointerButton.XButton2,
        PointerUpdateKind.MiddleButtonPressed or PointerUpdateKind.MiddleButtonReleased => ConsolePointerButton.Middle,
        _ => ConsolePointerButton.None
    };

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchPressed(e);
            return;
        }
        if (touchTracker.IsActive)
        {
            touchHoldTimer.Stop();
            touchTracker.Reset();
        }
        PointerButtonChanged(e, true);
    }

    private void OnPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            HandleTouchEnded(e, canceled: false);
            return;
        }
        PointerButtonChanged(e, false);
    }

    private void HandleTouchPressed(PointerRoutedEventArgs e)
    {
        if (touchTracker.IsActive) { e.Handled = true; return; }
        if (!TryGetGuestPoint(e, out var dip, out ushort x, out ushort y, allowOutside: false, allowStandby: true)) return;
        if (Input is not { } input)
        {
            if (!CanRequestTakeover) return;
            if (!touchTracker.Begin(e.Pointer.PointerId, dip.X, dip.Y, x, y)) { e.Handled = true; return; }
            Surface.Focus(FocusState.Programmatic);
            if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
            touchHoldTimer.Stop();
            touchHoldTimer.Start();
            _ = TryAcquireInputControlAsync();
            e.Handled = true;
            return;
        }
        if (!touchTracker.Begin(e.Pointer.PointerId, dip.X, dip.Y, x, y)) { e.Handled = true; return; }

        Surface.Focus(FocusState.Programmatic);
        if (!keyboardCaptured) { keyboardCaptured = true; SyncLocks(); }
        SyncKeyboardHook();
        if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
        SendImmediateAbsolutePointerMove(input, x, y);
        touchHoldTimer.Stop();
        touchHoldTimer.Start();
        e.Handled = true;
    }

    private void HandleTouchMoved(PointerRoutedEventArgs e)
    {
        uint id = e.Pointer.PointerId;
        if (!touchTracker.ShouldConsumePointer(id))
        {
            if (touchTracker.IsActive) e.Handled = true;
            return;
        }
        if (Input is not { } input || !TryGetGuestPoint(e, out var dip, out ushort x, out ushort y, allowOutside: true))
        {
            touchHoldTimer.Stop();
            touchTracker.Reset();
            return;
        }

        switch (touchTracker.Move(id, dip.X, dip.Y, x, y))
        {
            case ConsoleTouchMoveAction.StartLeftDrag:
                touchHoldTimer.Stop();
                var (sx, sy) = ClampToLiveScreen(touchTracker.StartX, touchTracker.StartY);
                SendImmediateAbsolutePointerMove(input, sx, sy);
                pressedButtons |= ConsolePointerButton.Left;
                if (input.SendPointer(sx, sy, ConsolePointerButton.Left, true))
                {
                    SendPacedAbsolutePointerMove(input, x, y);
                }
                else
                {
                    pressedButtons &= ~ConsolePointerButton.Left;
                    input.ReleaseAllInputs();
                }
                break;
            case ConsoleTouchMoveAction.ContinueLeftDrag:
                SendPacedAbsolutePointerMove(input, x, y);
                break;
        }
        e.Handled = true;
    }

    private void HandleTouchEnded(PointerRoutedEventArgs e, bool canceled)
    {
        uint id = e.Pointer.PointerId;
        if (!touchTracker.ShouldConsumePointer(id))
        {
            if (touchTracker.IsActive) e.Handled = true;
            return;
        }

        touchHoldTimer.Stop();
        ushort? gx = null, gy = null;
        if (!canceled && TryGetGuestPoint(e, out _, out ushort mx, out ushort my, allowOutside: true))
        {
            gx = mx;
            gy = my;
        }

        var result = touchTracker.End(id, gx, gy, canceled);
        if (Input is { } input)
        {
            switch (result.Kind)
            {
                case ConsoleTouchEndKind.EmitLeftClick:
                    var (cx, cy) = ClampToLiveScreen(result.X, result.Y);
                    EmitTouchClick(input, cx, cy, ConsolePointerButton.Left);
                    break;
                case ConsoleTouchEndKind.ReleaseLeftDrag:
                    var (rx, ry) = ClampToLiveScreen(result.X, result.Y);
                    FlushAbsolutePointerBeforeDiscreteEvent(input, rx, ry);
                    pressedButtons &= ~ConsolePointerButton.Left;
                    if (!input.SendPointer(rx, ry, ConsolePointerButton.Left, false))
                    {
                        pressedButtons = ConsolePointerButton.None;
                        input.ReleaseAllInputs();
                    }
                    break;
            }
        }

        if (capturedPointer == id)
        {
            capturedPointer = null;
            Surface.ReleasePointerCapture(e.Pointer);
        }
        e.Handled = true;
    }

    private void OnTouchHoldTick(object? sender, object e)
    {
        touchHoldTimer.Stop();
        if (closing || Input is not { } input)
        {
            touchTracker.Reset();
            return;
        }
        if (touchTracker.TryTriggerHold(out ushort x, out ushort y))
        {
            var (rx, ry) = ClampToLiveScreen(x, y);
            EmitTouchClick(input, rx, ry, ConsolePointerButton.Right);
        }
    }

    private void EmitTouchClick(IConsoleInput input, ushort x, ushort y, ConsolePointerButton button)
    {
        SendImmediateAbsolutePointerMove(input, x, y);
        if (!input.SendPointer(x, y, button, true))
            return;
        if (!input.SendPointer(x, y, button, false))
        {
            pressedButtons = ConsolePointerButton.None;
            input.ReleaseAllInputs();
        }
    }

    private void PointerButtonChanged(PointerRoutedEventArgs e, bool down)
    {
        if (!PointOnScreen(e, out var x, out var y, allowStandby: true)) return;
        var properties = e.GetCurrentPoint(Surface).Properties;
        var button = PointerButton(properties.PointerUpdateKind);
        if (button == ConsolePointerButton.None) return;
        if (Input is not { } input)
        {
            if (!CanRequestTakeover) return;
            if (((pressedButtons & button) != 0) == down) { e.Handled = true; return; }
            if (down)
            {
                pressedButtons |= button;
                if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
                {
                    relativeAutoSuppressed = false;
                    lastMouseClickTick = Environment.TickCount64;
                }
                Surface.Focus(FocusState.Programmatic);
                if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
                if (pendingTakeoverInputs.Count < 16)
                    pendingTakeoverInputs.Add(new PendingTakeoverButton(x, y, button));
                _ = TryAcquireInputControlAsync();
            }
            else
            {
                pressedButtons &= ~button;
                if (activeTakeoverTask != null)
                {
                    for (int i = pendingTakeoverInputs.Count - 1; i >= 0; i--)
                    {
                        if (pendingTakeoverInputs[i] is PendingTakeoverButton b && b.Button == button && b.StillDown)
                        {
                            b.StillDown = false;
                            b.UpX = x;
                            b.UpY = y;
                            break;
                        }
                    }
                }
                if (!properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed
            && !properties.IsXButton1Pressed && !properties.IsXButton2Pressed && capturedPointer != null)
                {
                    capturedPointer = null;
                    Surface.ReleasePointerCapture(e.Pointer);
                    RefreshPointerAfterCapture();
                }
            }
            e.Handled = true;
            return;
        }
        // Deduplicate WinUI's repeated PointerUpdateKind transitions across PointerPressed and PointerMoved.
        if (((pressedButtons & button) != 0) == down) { e.Handled = true; return; }
        if (down) pressedButtons |= button;
        else pressedButtons &= ~button;
        if (down)
        {
            if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
            {
                relativeAutoSuppressed = false;
                lastMouseClickTick = Environment.TickCount64;
            }
            if (!relativeMouseActive)
            {
                Surface.Focus(FocusState.Programmatic);
                if (!keyboardCaptured) { keyboardCaptured = true; SyncLocks(); }
                SyncKeyboardHook();
                if (Surface.CapturePointer(e.Pointer)) capturedPointer = e.Pointer.PointerId;
            }
        }
        bool sent;
        if (relativeMouseActive && input.SupportsRelativePointer)
        {
            FlushPendingRelativePointerMove(input);
            sent = input.SendRelativePointer(0, 0, button, down);
        }
        else
        {
            FlushAbsolutePointerBeforeDiscreteEvent(input, x, y);
            sent = input.SendPointer(x, y, button, down);
        }
        if (!sent && !down)
        {
            pressedButtons = ConsolePointerButton.None;
            Input?.ReleaseAllInputs();
        }
        if (!down && !properties.IsLeftButtonPressed && !properties.IsRightButtonPressed && !properties.IsMiddleButtonPressed
            && !properties.IsXButton1Pressed && !properties.IsXButton2Pressed)
        {
            if (capturedPointer != null)
            {
                capturedPointer = null;
                Surface.ReleasePointerCapture(e.Pointer);
                RefreshPointerAfterCapture();
            }
        }
        e.Handled = true;
    }

    private void OnPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            HandleTouchEnded(e, canceled: true);
        OnCaptureLost(sender, e);
    }

    private void OnCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
            HandleTouchEnded(e, canceled: true);
        if (capturedPointer == e.Pointer.PointerId)
        {
            capturedPointer = null;
            pressedButtons = ConsolePointerButton.None;
            Input?.ReleaseAllInputs();
        }
        RefreshPointerAfterCapture();
    }

    private void RefreshPointerAfterCapture()
    {
        pointerOverSurface = active && IsCursorPhysicallyInsideSurface();
        if (!pointerOverSurface) UpdateCursor();
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        var properties = e.GetCurrentPoint(Surface).Properties;
        bool horizontal = properties.IsHorizontalMouseWheel;
        if (!PointOnScreen(e, out var x, out var y, allowStandby: true)) return;
        int delta = properties.MouseWheelDelta;
        if (delta == 0) return;
        if (Input == null)
        {
            if (!CanRequestTakeover) return;
            if (pendingTakeoverInputs.Count < 16)
                pendingTakeoverInputs.Add(new PendingTakeoverWheel(x, y, delta, horizontal));
            _ = TryAcquireInputControlAsync();
            e.Handled = true;
            return;
        }
        if (relativeMouseActive && Input is { SupportsRelativePointer: true } relBeforeWheel)
            FlushPendingRelativePointerMove(relBeforeWheel);
        else if (Input is { } absBeforeWheel)
            FlushAbsolutePointerBeforeDiscreteEvent(absBeforeWheel, x, y);
        while (delta != 0)
        {
            short step = (short)Math.Clamp(delta, -120, 120);
            bool sent = relativeMouseActive && Input is { SupportsRelativePointer: true } rel
                ? rel.SendRelativePointer(0, 0, wheel: horizontal ? (short)0 : step, horizontalWheel: horizontal ? step : (short)0)
                : Input?.SendPointer(x, y, wheel: horizontal ? (short)0 : step, horizontalWheel: horizontal ? step : (short)0) == true;
            if (!sent) break;
            delta -= step;
        }
        e.Handled = true;
    }

    private bool IsCursorPhysicallyInsideSurface()
    {
        if (Root.XamlRoot == null || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ConsoleRelativeMouseHost.TryGetCursorScreenPos(out int sx, out int sy) ||
            !ConsoleRelativeMouseHost.TryScreenToClient(hwnd, sx, sy, out int cx, out int cy)) return false;
        double scale = HostScaleFactor();
        var point = new Windows.Foundation.Point(cx / scale, cy / scale);
        bool Contains(FrameworkElement element)
        {
            var origin = element.TransformToVisual(Root).TransformPoint(default);
            return point.X >= origin.X && point.X < origin.X + element.ActualWidth &&
                point.Y >= origin.Y && point.Y < origin.Y + element.ActualHeight;
        }
        return Contains(Surface) && Contains(Viewport) && !(Capsule.Visibility == Visibility.Visible && Contains(Capsule)) &&
            !Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Any(popup => popup.IsOpen);
    }

    private bool TryComputeSurfaceCenterClipRect(out int left, out int top, out int right, out int bottom)
    {
        left = top = right = bottom = 0;
        if (Root.XamlRoot is null || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return false;
        var centerDip = Surface.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(Surface.ActualWidth / 2.0, Surface.ActualHeight / 2.0));
        double scale = HostScaleFactor();
        int clientX = (int)Math.Round(centerDip.X * scale);
        int clientY = (int)Math.Round(centerDip.Y * scale);
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ConsoleRelativeMouseHost.TryClientToScreen(hwnd, clientX, clientY, out int sx, out int sy)) return false;
        left = sx;
        top = sy;
        right = sx + 1;
        bottom = sy + 1;
        return true;
    }

    private void EnsureCursorHost()
    {
        relativeMouseHost ??= new(WinRT.Interop.WindowNative.GetWindowHandle(this), OnRawMouseDelta,
            () => SetRelativeMouseActive(false), HandleTopBarPointerPressed,
            () => pointerOverSurface && IsCursorPhysicallyInsideSurface(), () => Surface.BlankCursorHandle, HandlePointerLeftSurface);
    }

    private void SetRelativeMouseActive(bool enable)
    {
        relativeExitTimer.Stop();
        if (enable)
        {
            if (relativeMouseActive || closing || !active || !pointerOverSurface || !IsCursorPhysicallyInsideSurface() || !keyboardCaptured || Input is not { SupportsRelativePointer: true }) return;
            if (!TryComputeSurfaceCenterClipRect(out int l, out int t, out int r, out int b)) return;
            EnsureCursorHost();
            if (relativeMouseHost?.SetActive(true, l, t, r, b) == true)
            {
                FlushPendingAbsolutePointerMove();
                relativeMoveFlushTimer?.Stop();
                relativePointerPacer.Reset();
                relativeMouseActive = true;
                hiddenCursorMouseMoves = 0;
                Surface.SetBlankCursor(true);
#if DEBUG
                AppDiagnostics.Write("RelativeMouse", "Enabled", $"clip=({l},{t},{r},{b})");
#endif
            }
            return;
        }

        bool wasActive = relativeMouseActive;
        if (wasActive) FlushPendingRelativePointerMove();
        relativeMoveFlushTimer?.Stop();
        relativePointerPacer.Reset();
        relativeMouseActive = false;
        hiddenCursorMouseMoves = 0;
        relativeMouseHost?.SetActive(false);
#if DEBUG
        if (wasActive) AppDiagnostics.Write("RelativeMouse", "Disabled", $"cursor={(cursorShape != null)} active={active} kbd={keyboardCaptured}");
#endif
        if (wasActive && !closing) UpdateCursor();
    }

    private void SuppressAutoRelativeMouse(int durationMs)
    {
        long until = Environment.TickCount64 + durationMs;
        if (until > suppressAutoRelativeUntilTick) suppressAutoRelativeUntilTick = until;
        hiddenCursorMouseMoves = 0;
        if (relativeMouseActive) SetRelativeMouseActive(false);
    }

    private void SyncAutoRelativeMouse(bool fromCursorChange)
    {
        if (cursorShape != null)
        {
            hiddenCursorMouseMoves = 0;
            relativeAutoSuppressed = false;
            if (relativeMouseActive)
            {
                if (!relativeExitTimer.IsEnabled) relativeExitTimer.Start();
            }
            return;
        }

        relativeExitTimer.Stop();

        if (!receivedShape || !active || !pointerOverSurface || !IsCursorPhysicallyInsideSurface() || !keyboardCaptured || relativeAutoSuppressed ||
            (IsEnhanced && !guestLoggedIn) || Environment.TickCount64 < suppressAutoRelativeUntilTick ||
            Input is not { SupportsRelativePointer: true })
        {
            hiddenCursorMouseMoves = 0;
            if (relativeMouseActive) SetRelativeMouseActive(false);
            return;
        }

        if (!relativeMouseActive)
        {
            bool recentClick = fromCursorChange && lastMouseClickTick != 0 && (Environment.TickCount64 - lastMouseClickTick) < 1500;
            if (recentClick || hiddenCursorMouseMoves >= 2)
                SetRelativeMouseActive(true);
        }
    }

    private void OnRelativeExitTick(object? sender, object e)
    {
        relativeExitTimer.Stop();
        if (closing || !relativeMouseActive) return;
        if (cursorShape != null) SetRelativeMouseActive(false);
    }

    private void OnRawMouseDelta(int dx, int dy)
    {
        if (!relativeMouseActive || closing || Input is not { SupportsRelativePointer: true } input) return;
        SendPacedRelativePointerMove(input, dx, dy);
    }

    private void SendImmediateAbsolutePointerMove(IConsoleInput input, ushort x, ushort y)
    {
        pointerMoveFlushTimer?.Stop();
        input.SendPointer(x, y);
        pointerMovePacer.NoteSent(x, y, System.Diagnostics.Stopwatch.GetTimestamp());
    }

    private void SendPacedAbsolutePointerMove(IConsoleInput input, ushort x, ushort y)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (pointerMovePacer.Submit(x, y, now, out ushort sendX, out ushort sendY))
        {
            case ConsolePointerMoveAction.SendNow:
                pointerMoveFlushTimer?.Stop();
                input.SendPointer(sendX, sendY);
                break;
            case ConsolePointerMoveAction.Defer:
                ArmPointerMoveFlushTimer(pointerMovePacer.RemainingDelay(now));
                break;
            case ConsolePointerMoveAction.Drop:
                if (!pointerMovePacer.HasPending) pointerMoveFlushTimer?.Stop();
                break;
        }
    }

    private void FlushAbsolutePointerBeforeDiscreteEvent(IConsoleInput input, ushort x, ushort y)
    {
        pointerMoveFlushTimer?.Stop();
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (pointerMovePacer.TryFlushForDiscreteEvent(x, y, now, out ushort sendX, out ushort sendY))
        {
            var (cx, cy) = ClampToLiveScreen(sendX, sendY);
            input.SendPointer(cx, cy);
        }
    }

    private void FlushPendingAbsolutePointerMove(IConsoleInput? input = null)
    {
        pointerMoveFlushTimer?.Stop();
        input ??= Input;
        if (input == null || closing)
        {
            pointerMovePacer.Reset();
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (pointerMovePacer.TryFlush(now, out ushort sendX, out ushort sendY))
        {
            var (cx, cy) = ClampToLiveScreen(sendX, sendY);
            input.SendPointer(cx, cy);
        }
    }

    private void SendPacedRelativePointerMove(IConsoleInput input, int dx, int dy)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        switch (relativePointerPacer.Submit(dx, dy, now, out short sendDx, out short sendDy))
        {
            case ConsolePointerMoveAction.SendNow:
                if (!relativePointerPacer.HasPending) relativeMoveFlushTimer?.Stop();
                else ArmRelativeMoveFlushTimer(relativePointerPacer.RemainingDelay(now));
                input.SendRelativePointer(sendDx, sendDy);
                break;
            case ConsolePointerMoveAction.Defer:
                ArmRelativeMoveFlushTimer(relativePointerPacer.RemainingDelay(now));
                break;
            case ConsolePointerMoveAction.Drop:
                if (!relativePointerPacer.HasPending) relativeMoveFlushTimer?.Stop();
                break;
        }
    }

    private void FlushPendingRelativePointerMove(IConsoleInput? input = null)
    {
        relativeMoveFlushTimer?.Stop();
        input ??= Input;
        if (input is not { SupportsRelativePointer: true } || closing)
        {
            relativePointerPacer.Reset();
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        while (relativePointerPacer.TryFlush(now, out short sendDx, out short sendDy))
        {
            if (!input.SendRelativePointer(sendDx, sendDy)) break;
        }
    }

    private void FlushPendingPointerMoves(IConsoleInput? input = null)
    {
        if (relativeMouseActive) FlushPendingRelativePointerMove(input);
        else FlushPendingAbsolutePointerMove(input);
    }

    private void ResetPointerPacers()
    {
        pointerMoveFlushTimer?.Stop();
        pointerMovePacer.Reset();
        relativeMoveFlushTimer?.Stop();
        relativePointerPacer.Reset();
    }

    private void ArmPointerMoveFlushTimer(TimeSpan delay)
    {
        if (closing) return;
        if (pointerMoveFlushTimer == null)
        {
            pointerMoveFlushTimer = DispatcherQueue.CreateTimer();
            pointerMoveFlushTimer.IsRepeating = false;
            pointerMoveFlushTimer.Tick += OnPointerMoveFlushTick;
        }
        if (!pointerMoveFlushTimer.IsRunning)
        {
            pointerMoveFlushTimer.Interval = delay;
            pointerMoveFlushTimer.Start();
        }
    }

    private void ArmRelativeMoveFlushTimer(TimeSpan delay)
    {
        if (closing) return;
        if (relativeMoveFlushTimer == null)
        {
            relativeMoveFlushTimer = DispatcherQueue.CreateTimer();
            relativeMoveFlushTimer.IsRepeating = false;
            relativeMoveFlushTimer.Tick += OnRelativeMoveFlushTick;
        }
        if (!relativeMoveFlushTimer.IsRunning)
        {
            relativeMoveFlushTimer.Interval = delay;
            relativeMoveFlushTimer.Start();
        }
    }

    private void OnPointerMoveFlushTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (closing || relativeMouseActive)
        {
            pointerMovePacer.Reset();
            return;
        }
        FlushPendingAbsolutePointerMove();
    }

    private void OnRelativeMoveFlushTick(Microsoft.UI.Dispatching.DispatcherQueueTimer sender, object args)
    {
        if (closing || !relativeMouseActive)
        {
            relativePointerPacer.Reset();
            return;
        }
        FlushPendingRelativePointerMove();
    }
}
