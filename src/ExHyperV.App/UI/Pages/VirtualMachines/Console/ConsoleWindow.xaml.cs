using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.App.UI.Shell;
using ExHyperV.Services;
using Microsoft.UI.Input;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow : Window
{
    // All registry and selection changes occur on the shell dispatcher.
    private static readonly Dictionary<Guid, ConsoleWindow> WindowsByVm = [];
    internal static event Action? AllWindowsClosed;
    private static bool exiting;
    private VmListItem vm;
    private readonly nint windowHwnd;
    private string? appliedTaskbarIdentityKey;
    private bool autoStartWhenStopped;
    private long connectRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
    private readonly ThemeSettings theme;
    private readonly OverlappedPresenter windowed;
    private readonly DispatcherTimer capsuleTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private Task switchWork = Task.CompletedTask;
    private ConsoleFileDropHost? fileDropHost;
    private bool droppingFiles;
    private Task dropWork = Task.CompletedTask;
    private Task? closeWork;
    private readonly CancellationTokenSource closingCts = new();
    private readonly CancellationToken closingToken;
    private volatile bool closing;
    private bool closed;
    private bool active, fullscreen, updatingFullscreen, updatingWindowSize, pinned = true, manualWindowSize, verifyFit, viewportReady, compositorBoostHeld;
    private double layoutScale;
    private RectInt32[] interactiveRects = [];
    private readonly ConsoleWindowResizeTracker autoResizes = new();
    private SizeInt32 lastWindowSize;
    private AppWindowPresenterKind lastPresenterKind = AppWindowPresenterKind.Overlapped;
    private OverlappedPresenterState lastPresenterState = OverlappedPresenterState.Restored;
    private readonly DispatcherTimer autoResizeTimer = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer fpsTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private int autoResizeAttempts;
    private static AppAppearance Appearance => ((App)Application.Current).Appearance;

    private ConsoleWindow(VmListItem target)
    {
        closingToken = closingCts.Token;
        vm = target;
        InitializeComponent();
        ExHyperV.App.UI.Shared.Feedback.WindowNoticePresenter.Install(this, Root);
        windowHwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(DragSpace);
        ApplyTaskbarIdentity();
        windowed = (OverlappedPresenter)AppWindow.Presenter;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        theme = ThemeSettings.CreateForWindowId(AppWindow.Id);
        theme.Changed += OnSystemTheme;
        Root.ActualThemeChanged += OnActualTheme;
        Appearance.Changed += OnAppearance;
        L10n.LanguageChanged += OnLanguage;
        Root.RequestedTheme = Appearance.Settings.Theme;
        SyncNativeTheme();
        UpdateTitleBarTheme();
        TitleStrip.PointerEntered += (_, _) => HandlePointerLeftSurface();
        Capsule.PointerEntered += (_, _) => HandlePointerLeftSurface();
        var topBarPressed = new PointerEventHandler((_, _) => HandleTopBarPointerPressed());
        TitleStrip.AddHandler(UIElement.PointerPressedEvent, topBarPressed, true);
        Capsule.AddHandler(UIElement.PointerPressedEvent, topBarPressed, true);
        Root.Loaded += OnLoaded;
        TitleStrip.LayoutUpdated += OnTitleLayout;
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
        Activated += OnActivated;
        Root.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnRootPointerMoved), true);
        Surface.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(OnWheel), true);
        GpuScreen.CompositionScaleChanged += OnGpuScreenScaleChanged;
        InitializeCapsule();
        autoResizeTimer.Tick += (_, _) => OnAutoResizeTick();
        resizeSettleTimer.Tick += (_, _) => FadeOutResizeFreeze();
        resizeMaxHoldTimer.Tick += (_, _) => FadeOutResizeFreeze();
        resizeSafetyTimer.Tick += (_, _) => FadeOutResizeFreeze();
        switchSpinnerTimer.Tick += (_, _) => OnSwitchSpinnerTick();
        blankFrameRevealTimer.Tick += (_, _) => OnBlankFrameRevealTick();
        fpsTimer.Tick += (_, _) => UpdateFpsReadout();
        touchHoldTimer.Tick += OnTouchHoldTick;
        relativeExitTimer.Tick += OnRelativeExitTick;
        manualHandshake.Tick += ManualHandshakeExpired;
        firstFrameTimer.Tick += FirstFrameExpired;
        Localize();
        Render();
    }

    internal static void Open(VmListItem target, bool autoStartIfStopped = false)
    {
        if (OpenOrGetCloseWork(target, autoStartIfStopped) is not { } pendingClose) return;
        _ = UiEvent.RunAsync(async () =>
        {
            Task? waitFor = pendingClose;
            while (waitFor != null)
            {
                await waitFor;
                waitFor = OpenOrGetCloseWork(target, autoStartIfStopped);
            }
        });
    }

    internal static bool TryActivateOpenWindow(Guid vmId, bool autoStartIfStopped = false)
    {
        if (exiting || !WindowsByVm.TryGetValue(vmId, out var existing)) return false;
        if (existing.closed || existing.closing || existing.closeWork is { IsCompleted: true } || existing.vm.Id != vmId)
            return false;
        RestoreAndActivateWindow(existing, autoStartIfStopped);
        return true;
    }

    internal static void SyncVmIdentity(Guid vmId, string? name = null, string? osIconName = null)
    {
        if (!WindowsByVm.TryGetValue(vmId, out var window)) return;
        window.DispatcherQueue.TryEnqueue(() =>
        {
            if (window.closing || window.closed || window.vm.Id != vmId) return;
            bool changed = false;
            if (!string.IsNullOrWhiteSpace(name) && !string.Equals(window.vm.Name, name, StringComparison.Ordinal))
            {
                window.vm.Name = name;
                changed = true;
            }
            if (!string.IsNullOrWhiteSpace(osIconName))
            {
                string normalized = OsIconSource.GetResourceName(osIconName);
                if (!string.Equals(window.vm.OsIconName, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    window.vm.OsIconName = normalized;
                    changed = true;
                }
            }
            if (changed)
            {
                window.ApplyTaskbarIdentity();
                window.Render();
            }
        });
    }

    private void ApplyTaskbarIdentity()
    {
        string iconName = OsIconSource.GetResourceName(vm.OsIconName);
        string identityKey = $"{vm.Id:N}|{vm.Name}|{iconName}";
        if (string.Equals(appliedTaskbarIdentityKey, identityKey, StringComparison.Ordinal)) return;
        appliedTaskbarIdentityKey = identityKey;
        var identity = ConsoleAppShortcutService.BuildConsoleIdentity(vm.Id, vm.Name, iconName);
        ConsoleAppShortcutService.ApplyWindowTaskbarIdentity(windowHwnd, identity);
        if (!string.IsNullOrWhiteSpace(identity.IconPath) && File.Exists(identity.IconPath))
            AppWindow.SetIcon(identity.IconPath);
        else
            AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
    }

    private static void RestoreAndActivateWindow(ConsoleWindow existing, bool autoStartIfStopped)
    {
        if (existing.AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } p)
            p.Restore();
        existing.Activate();
        SingleInstanceCoordinator.BringWindowToFront(existing.windowHwnd);
        if (autoStartIfStopped)
            existing.RequestAutoStartFromShortcut();
    }

    private void RequestAutoStartFromShortcut()
    {
        if (closing || closed || view == View.Disabled) return;
        if (powerState is Models.VmState.PoweredOff or Models.VmState.Saved or Models.VmState.Suspended or Models.VmState.FastSaved or Models.VmState.Hibernated)
        {
            autoStartWhenStopped = false;
            if (!busyPower) RunPower(Models.VmPowerAction.Start);
        }
        else if (powerState == null)
        {
            autoStartWhenStopped = true;
            RefreshSoon();
        }
    }

    private static Task? OpenOrGetCloseWork(VmListItem target, bool autoStartIfStopped)
    {
        while (!exiting)
        {
            if (!WindowsByVm.TryGetValue(target.Id, out var existing))
            {
                long requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                if (target.IsRunning && PreferredMode(target.Id) == ConsoleSessionMode.External)
                    _ = AppBackend.Current.Console.InspectExtension(target.Id);
                var window = new ConsoleWindow(target)
                {
                    connectRequestedAt = requestedAt,
                    autoStartWhenStopped = autoStartIfStopped
                };
                WindowsByVm.Add(target.Id, window);
                window.Activate();
                if (autoStartIfStopped)
                    SingleInstanceCoordinator.BringWindowToFront(window.windowHwnd);
                window.BeginMonitoring();
                return null;
            }
            if (existing.closed || existing.closeWork is { IsCompleted: true } || existing.vm.Id != target.Id)
            {
                WindowsByVm.Remove(target.Id);
                continue;
            }
            if (existing.closing)
            {
                // A reentrant activation can arrive before RequestClose publishes its task.
                return existing.closeWork;
            }

            RestoreAndActivateWindow(existing, autoStartIfStopped);
            return null;
        }
        return null;
    }

    private void RequestSwitch(VmListItem target)
    {
        if (switchWork.IsCompleted)
            switchWork = SwitchAsync(target);
    }

    private async Task SwitchAsync(VmListItem target)
    {
        if (closing || exiting) return;
        var previous = vm;
        if (WindowsByVm.ContainsKey(target.Id)) { Open(target); return; }
        long requestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ++powerGeneration;
        busyPower = false;
        busyEnableConsole = false;
        consoleEnablePending = false;
        activePowerAction = null;
        activePowerFromState = null;
        confirmation?.Hide();
        Switcher.IsEnabled = false;
        SetView(View.Connecting);
        await StopMonitoringAsync();
        if (closing || exiting) return;
        await externalMuteSave;
        if (closing || exiting) return;

        // Another window can claim the target while this window drains its previous session.
        bool switched = WindowsByVm.TryAdd(target.Id, this);
        if (switched)
        {
            autoStartWhenStopped = false;
            vm = target;
            RemoveVmMapping(previous.Id);
            ApplyTaskbarIdentity();
            connectRequestedAt = requestedAt;
        }
        Switcher.IsEnabled = true;
        BeginMonitoring();
        if (!switched) Open(target);
    }

    private void RemoveVmMapping(Guid id)
    {
        if (WindowsByVm.TryGetValue(id, out var owner) && ReferenceEquals(owner, this))
            WindowsByVm.Remove(id);
    }

    internal static bool HasOpenWindows => WindowsByVm.Count > 0;

    internal static Task CloseAllAsync()
    {
        exiting = true;
        return Task.WhenAll(WindowsByVm.Values.Distinct().ToArray().Select(w => w.RequestClose()));
    }

    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        _ = RequestClose();
    }

    private Task RequestClose() => closeWork ??= CloseConsoleAsync();

    private async Task CloseConsoleAsync()
    {
        closing = true;
        closingCts.Cancel();
        SyncCompositorBoost();
        Volatile.Write(ref fpsTracking, 0);
        fpsTimer.Stop();
        ++powerGeneration;
        busyPower = false;
        busyEnableConsole = false;
        consoleEnablePending = false;
        activePowerAction = null;
        activePowerFromState = null;
        confirmation?.Hide();
        Root.IsHitTestVisible = false;
        if (fullscreen) AppWindow.SetPresenter(windowed);
        AppWindow.Hide();
        pollLifetime?.Cancel();
        await UiEvent.WaitBoundedAsync(switchWork, UiEvent.ShutdownDrainTimeout, "Console.Switch");
        await StopMonitoringAsync();
        await UiEvent.WaitBoundedAsync(externalMuteSave, UiEvent.ShutdownDrainTimeout, "Console.MuteSave");
        AppWindow.Closing -= OnClosing;
        await UiEvent.WaitBoundedAsync(dropWork, UiEvent.ShutdownDrainTimeout, "Console.Drop");
        ConsoleAppShortcutService.ClearWindowTaskbarIdentity(windowHwnd);
        Close();
    }

    private void OnClosed(object sender, WindowEventArgs args)
    {
        closing = true;
        closed = true;
        RemoveVmMapping(vm.Id);
        fileDropHost?.Dispose();
        Appearance.Changed -= OnAppearance;
        L10n.LanguageChanged -= OnLanguage;
        theme.Changed -= OnSystemTheme;
        AppWindow.Changed -= OnAppWindowChanged;
        TitleStrip.LayoutUpdated -= OnTitleLayout;
        Root.ActualThemeChanged -= OnActualTheme;
        if (Root.XamlRoot is { } root) root.Changed -= OnRootChanged;
        GpuScreen.CompositionScaleChanged -= OnGpuScreenScaleChanged;
        ReleaseCompositorBoost();
        DisposeDisplay();
        closingCts.Dispose();
        capsuleTimer.Stop();
        Notice.Hide();
        autoResizeTimer.Stop();
        blankFrameRevealTimer.Stop();
        ClearResizeFreeze();
        ClearSwitchFreeze();
        fpsTimer.Stop();
        if (WindowsByVm.Count == 0)
        {
            GC.Collect(2, GCCollectionMode.Optimized, false);
            if (!exiting)
            {
                try { AllWindowsClosed?.Invoke(); }
                catch (Exception ex) { AppDiagnostics.Failure("Console", "AllWindowsClosedCallbackFault", ex, TraceEventType.Warning); }
            }
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs args)
    {
        Root.Loaded -= OnLoaded;
        EnsureCursorHost();
        fileDropHost = new(WinRT.Interop.WindowNative.GetWindowHandle(this), paths =>
        {
            if (!closing && dropWork.IsCompleted)
                dropWork = UiEvent.RunAsync(() => DropFilesAsync(paths), _ => Notify(L10n.Get("Console_ClipboardFailed")));
        });
        Root.XamlRoot.Changed += OnRootChanged;
        AppWindow.Changed += OnAppWindowChanged;
        lastWindowSize = AppWindow.Size;
        UpdateLayoutMetrics();
        verifyFit = true;
        if (Viewport.ActualWidth > 0 && Viewport.ActualHeight > 0)
        {
            viewportReady = true;
            verifyFit = false;
            FitWindowToAspect();
        }
        OnActualTheme(Root, EventArgs.Empty);
    }

    private void OnRootChanged(XamlRoot root, XamlRootChangedEventArgs args) => UpdateLayoutMetrics();

    private async Task DropFilesAsync(string[] paths)
    {
        var session = connection;
        if (session?.BackendId == ConsoleBackendIds.RdpBasic)
        {
            Notify(L10n.Get("Console_DropEnhancedOnly"), InfoBarSeverity.Informational);
            return;
        }
        if (session is not IConsoleFileClipboard fileClip || clipboard is not { } bridge ||
            relativeMouseActive || !sessionState.Allows(ConsoleCapabilities.Clipboard) || !sessionState.Allows(ConsoleCapabilities.Input) ||
            confirmation != null) return;
        if (!Granted(ConsoleCapabilities.Input) && ConsoleBackend.GetDesktopControls(session) is not { CanTakeControl: true })
            return;
        droppingFiles = true;
        try
        {
            if (!active)
            {
                TaskCompletionSource activated = new(TaskCreationOptions.RunContinuationsAsynchronously);
                void Ready(object sender, WindowActivatedEventArgs e)
                {
                    if (e.WindowActivationState != WindowActivationState.Deactivated) activated.TrySetResult();
                }
                Activated += Ready;
                try
                {
                    Activate();
                    if (!active) await activated.Task.WaitAsync(TimeSpan.FromSeconds(2));
                }
                catch (TimeoutException) { return; }
                finally { Activated -= Ready; }
            }
            if (!Granted(ConsoleCapabilities.Input))
            {
                if (!await TryAcquireInputControlAsync()) return;
            }
            if (!fileClip.IsFileClipboardReady)
            {
                long waitUntil = Environment.TickCount64 + 1500;
                while (!fileClip.IsFileClipboardReady && Environment.TickCount64 < waitUntil)
                {
                    if (closing || !active || session != connection || bridge != clipboard) return;
                    await Task.Delay(25);
                }
            }
            if (!fileClip.IsFileClipboardReady || !Granted(ConsoleCapabilities.Clipboard) || !Granted(ConsoleCapabilities.Input))
                return;
            if (bridge != clipboard || relativeMouseActive || !FocusGuestSurface()) return;
            bool pasted = await bridge.DropAsync(paths, () => !closing && active && session == connection && bridge == clipboard &&
                !relativeMouseActive && Granted(ConsoleCapabilities.Clipboard) && FocusGuestSurface());
            if (closing || !active || session != connection || bridge != clipboard) return;
            if (!pasted) Notify(L10n.Get("Console_ClipboardFailed"));
        }
        finally { droppingFiles = false; }
    }
    private void OnTitleLayout(object? sender, object args) => UpdateLayoutMetrics();

    private void TrackAutoResize(SizeInt32 from, SizeInt32 to)
    {
        long grace = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(0.6 * System.Diagnostics.Stopwatch.Frequency);
        autoResizes.Track(from.Width, from.Height, to.Width, to.Height, grace);
    }

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        var kind = sender.Presenter.Kind;
        var state = windowed.State;
        var currentSize = sender.Size;
        var previousSize = lastWindowSize;
        if (fullscreen && !updatingFullscreen && !closing && kind != AppWindowPresenterKind.FullScreen)
        {
            SetFullscreen(false);
            return;
        }
        lastWindowSize = currentSize;
        bool stateChanged = kind != lastPresenterKind || state != lastPresenterState;
        lastPresenterKind = kind;
        lastPresenterState = state;
        SyncCompositorBoost();
        if (updatingFullscreen) return;
        if (args.DidSizeChange && !closing && viewportReady)
            StretchSwapChainForClientSize(sender.ClientSize.Width, sender.ClientSize.Height);
        if (updatingWindowSize) return;
        if (stateChanged && state == OverlappedPresenterState.Restored && !closing && !fullscreen && viewportReady)
        {
            autoResizes.Clear();
            if (previousSize.Width > 0 && previousSize.Height > 0)
                TrackAutoResize(previousSize, currentSize);
            immediateResizePending = !SupportsDynamicExternalDisplay;
            if (!manualWindowSize)
            {
                FitWindowToAspect();
                if (UsesGuestDesktopScale) RestoreGuestSizeIfNeeded();
            }
            else SchedulePresenterResize();
            return;
        }
        if (!args.DidSizeChange || closing || fullscreen || !viewportReady || state != OverlappedPresenterState.Restored || stateChanged)
        {
            if (stateChanged && !closing) immediateResizePending = !SupportsDynamicExternalDisplay;
            if (args.DidSizeChange && viewportReady)
            {
                autoResizes.Clear();
                if (!closing && stateChanged && SupportsDynamicExternalDisplay) ScheduleAutoGuestResize(delayMs: 200);
                else if (!closing && !fullscreen) ScheduleAutoGuestResize(immediate: stateChanged);
            }
            return;
        }
        if (previousSize.Width > 0 && currentSize == previousSize) return;
        if (autoResizes.TryConsume(currentSize.Width, currentSize.Height, System.Diagnostics.Stopwatch.GetTimestamp()))
            return;
        fixedSize = null;
        manualWindowSize = true;
        RememberDisplay();
        ScheduleAutoGuestResize();
    }

    private void FitWindowToAspect(int? frameWidth = null, int? frameHeight = null)
    {
        if (closing || fullscreen || (!UsesGuestDesktopScale && zoom != 0) || windowed.State != OverlappedPresenterState.Restored)
            return;
        if (!viewportReady || Root.XamlRoot is not { } root)
        {
            verifyFit = true;
            return;
        }

        bool enhancedDynamic = TargetEnhanced && DisplayModes == null && fixedSize == null && frameWidth is not > 0;
        (int w, int h) = frameWidth is > 0 && frameHeight is > 0
            ? (frameWidth.Value, frameHeight.Value)
            : fixedSize is { } preset && TargetEnhanced && DisplayModes == null
                ? preset
                : enhancedDynamic
                    ? requestedSize
                    : liveSize is { } live
                        ? live
                        : TargetEnhanced || sessionState.Target == ConsoleSessionMode.External ? requestedSize : (1024, 768);
        if (UsesLocalDesktopScale && fixedSize is { } physical) (w, h) = physical;
        if (w <= 0 || h <= 0) return;

        double scale = HostScaleFactor();
        double titleDip = TitleStrip.ActualHeight > 0 ? TitleStrip.ActualHeight : 40;

        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Nearest).WorkArea;
        var outer = AppWindow.Size;
        var client = AppWindow.ClientSize;
        int frameW = outer.Width > 0 && client.Width > 0 && outer.Width >= client.Width
            ? outer.Width - client.Width
            : Viewport.ActualWidth > 0 && outer.Width > 0
                ? Math.Max(0, outer.Width - (int)Math.Round(Viewport.ActualWidth * scale))
                : (int)Math.Round(16 * scale);
        int titlePx = (int)Math.Round(titleDip * scale);
        int frameAndTitleH = outer.Height > 0 && client.Height > 0 && outer.Height >= client.Height
            ? (outer.Height - client.Height) + titlePx
            : Viewport.ActualHeight > 0 && outer.Height > 0
                ? Math.Max(0, outer.Height - (int)Math.Round(Viewport.ActualHeight * scale))
                : (int)Math.Round((titleDip + 8) * scale);

        int minOuterW = windowed.PreferredMinimumWidth ?? (int)Math.Ceiling(760 * scale);
        int minOuterH = windowed.PreferredMinimumHeight ?? (int)Math.Ceiling(440 * scale);
        int minViewW = Math.Max(320, minOuterW - frameW);
        int maxViewW = Math.Max(minViewW, work.Width - frameW);
        int minViewH = Math.Max(200, minOuterH - frameAndTitleH);
        int maxViewH = Math.Max(minViewH, work.Height - frameAndTitleH);

        bool matchFramePixels = ((TargetEnhanced && DisplayModes == null) || SupportsDynamicExternalDisplay) && fixedSize != null;
        (int viewW, int viewH) = ConsoleDisplayPolicy.ComputeRestoredViewportSize(
            w, h, scale, matchFramePixels, minViewW, maxViewW, minViewH, maxViewH);

        int targetOuterW = viewW + frameW;
        int targetOuterH = viewH + frameAndTitleH;
        if (outer.Width == targetOuterW && outer.Height == targetOuterH) return;

        var requested = new SizeInt32(targetOuterW, targetOuterH);
        TrackAutoResize(outer, requested);
        updatingWindowSize = true;
        try
        {
            AppWindow.Resize(requested);

            var updated = AppWindow.Size;
            lastWindowSize = updated;
            if (updated.Width != requested.Width || updated.Height != requested.Height)
                TrackAutoResize(outer, updated);
            var pos = AppWindow.Position;
            int nextX = Math.Clamp(pos.X, work.X, Math.Max(work.X, work.X + work.Width - updated.Width));
            int nextY = Math.Clamp(pos.Y, work.Y, Math.Max(work.Y, work.Y + work.Height - updated.Height));
            if (nextX != pos.X || nextY != pos.Y) AppWindow.Move(new PointInt32(nextX, nextY));
        }
        finally
        {
            updatingWindowSize = false;
        }
    }

    private void SetPreferredMinimumSize(int? minWidth, int? minHeight = null)
    {
        bool widthChanged = minWidth.HasValue && windowed.PreferredMinimumWidth != minWidth.Value;
        bool heightChanged = minHeight.HasValue && windowed.PreferredMinimumHeight != minHeight.Value;
        if (!widthChanged && !heightChanged) return;
        var before = AppWindow.Size;
        updatingWindowSize = true;
        try
        {
            if (widthChanged) windowed.PreferredMinimumWidth = minWidth!.Value;
            if (heightChanged) windowed.PreferredMinimumHeight = minHeight!.Value;
        }
        finally
        {
            updatingWindowSize = false;
        }
        var after = AppWindow.Size;
        lastWindowSize = after;
        if (after.Width != before.Width || after.Height != before.Height)
            TrackAutoResize(before, after);
    }

    private void UpdateLayoutMetrics()
    {
        if (Root.XamlRoot is not { } root || closing) return;
        double scale = root.RasterizationScale;
        if (scale != layoutScale)
        {
            layoutScale = scale;
            SetPreferredMinimumSize((int)Math.Ceiling(760 * scale), (int)Math.Ceiling(440 * scale));
            SizeSurface();
            if (view == View.Connected && SupportsDynamicExternalDisplay && CanChangeDisplay &&
                ConsoleBackend.GetDesktopControls(connection) is { HasControl: true } controls)
            {
                if (fixedSize is { } size && desktopScale == 0)
                {
                    uint nextScale = EffectiveDesktopScale(size.Width);
                    if (nextScale != appliedGuestScale)
                        EnqueueExternalDisplayResize(controls.Connection, 0, 0, nextScale, dynamic: false, userInitiated: false);
                }
                else ScheduleAutoGuestResize();
            }
            else if (view == View.Connected && IsEnhanced && CanChangeDisplay && DisplayModes == null)
            {
                if (fixedSize is { } preset && desktopScale == 0 && connection?.Video?.SupportsResize == true)
                {
                    uint nextScale = EffectiveDesktopScale(preset.Width);
                    if (nextScale != appliedGuestScale && connection.Video.Resize(preset.Width, preset.Height, nextScale))
                        appliedGuestScale = nextScale;
                }
                else
                {
                    ScheduleAutoGuestResize();
                }
            }
            hasNativeShape = false;
            UpdateCursorShape();
        }
        double inset = Math.Max(0, AppWindow.TitleBar.RightInset / scale);
        if (CaptionInset.Width.Value != inset) CaptionInset.Width = new GridLength(inset);
        const double MinDragDip = 56;
        if (Actions.ActualWidth > 0)
        {
            double minClientDip = Math.Max(760, Math.Ceiling(Switcher.MinWidth + Actions.ActualWidth + inset + MinDragDip + 16));
            int frameW = AppWindow.Size.Width >= AppWindow.ClientSize.Width ? AppWindow.Size.Width - AppWindow.ClientSize.Width : 0;
            int minOuterPx = (int)Math.Ceiling(minClientDip * scale) + frameW;
            SetPreferredMinimumSize(minOuterPx);
        }
        double limit = Math.Clamp(Root.ActualWidth - inset - Actions.ActualWidth - MinDragDip - 16, 96, 248);
        if (Switcher.MaxWidth != limit) Switcher.MaxWidth = limit;
        var end = Actions.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(Actions.ActualWidth, 0));
        int topPx = (int)Math.Round(5 * scale);
        int bottomPx = (int)Math.Ceiling(Math.Max(0, TitleStrip.ActualHeight - 5) * scale);
        RectInt32[] rects = !fullscreen && end.X > 0 && bottomPx > topPx
            ? [new RectInt32(0, topPx, (int)Math.Ceiling(end.X * scale), bottomPx - topPx)]
            : [];
        if (!interactiveRects.SequenceEqual(rects))
        {
            interactiveRects = rects;
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            nonClient.SetRegionRects(NonClientRegionKind.Passthrough, rects);
        }
        if (fullscreen)
        {
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            nonClient.SetRegionRects(NonClientRegionKind.Caption, []);
        }
    }

    private void OnAppearance(object? sender, EventArgs e)
    {
        Root.RequestedTheme = Appearance.Settings.Theme;
        SyncNativeTheme();
        UpdateTitleBarTheme();
        Render();
    }

    private void OnSystemTheme(ThemeSettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (!closing) OnActualTheme(Root, args); });

    private void OnActualTheme(FrameworkElement sender, object args)
    {
        Appearance.UpdatePalette(Root.ActualTheme, theme.HighContrast);
        SyncNativeTheme();
        UpdateTitleBarTheme();
        if (!closing) Render();
    }

    private void UpdateTitleBarTheme()
    {
        bool light = Root.ActualTheme == ElementTheme.Light;
        bool highContrast = theme.HighContrast;
        var fg = highContrast
            ? ThemeHelper.ThemeColor(Root.ActualTheme, "TextFillColorPrimaryBrush")
            : light
                ? Windows.UI.Color.FromArgb(255, 25, 25, 25)
                : Microsoft.UI.Colors.White;
        var disabledFg = highContrast
            ? ThemeHelper.ThemeColor(Root.ActualTheme, "TextFillColorDisabledBrush")
            : light
                ? Windows.UI.Color.FromArgb(92, 0, 0, 0)
                : Windows.UI.Color.FromArgb(98, 255, 255, 255);
        AppWindow.TitleBar.ButtonForegroundColor = fg;
        AppWindow.TitleBar.ButtonHoverForegroundColor = fg;
        AppWindow.TitleBar.ButtonPressedForegroundColor = fg;
        byte inactive = light ? (byte)121 : (byte)153;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = highContrast
            ? fg
            : Windows.UI.Color.FromArgb(255, inactive, inactive, inactive);
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, light ? (byte)230 : (byte)55, light ? (byte)230 : (byte)55, light ? (byte)230 : (byte)55);
        AppWindow.TitleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, light ? (byte)215 : (byte)45, light ? (byte)215 : (byte)45, light ? (byte)215 : (byte)45);

        var fgBrush = new SolidColorBrush(fg);
        var disabledBrush = new SolidColorBrush(disabledFg);
        foreach (var host in new FrameworkElement[] { TitleStrip, Capsule })
        {
            host.Resources["SubtleButtonForeground"] = fgBrush;
            host.Resources["SubtleButtonForegroundPointerOver"] = fgBrush;
            host.Resources["SubtleButtonForegroundPressed"] = fgBrush;
            host.Resources["SubtleButtonForegroundDisabled"] = disabledBrush;
        }
        foreach (Button button in new[]
        {
            Switcher, Power, PowerDrop, Resolution, Zoom, SessionMode, Audio, Mic, Sas, Fps, Screenshot, Fullscreen,
            Pin, CapsuleSwitcher, CapsulePower, CapsuleResolution, CapsuleZoom, CapsuleMode, CapsuleAudio, CapsuleMic, CapsuleSas, CapsuleFps, CapsuleScreenshot, LeaveFullscreen
        })
        {
            button.Foreground = fgBrush;
        }
        FpsBadge.Background = highContrast
            ? ThemeHelper.ThemeBrush(Root.ActualTheme, "SolidBackgroundFillColorQuarternaryBrush")
            : new SolidColorBrush(light ? Windows.UI.Color.FromArgb(235, 249, 249, 249) : Windows.UI.Color.FromArgb(223, 34, 34, 34));
        FpsBadge.BorderBrush = highContrast
            ? ThemeHelper.ThemeBrush(Root.ActualTheme, "CardStrokeColorDefaultBrush")
            : new SolidColorBrush(light ? Windows.UI.Color.FromArgb(36, 0, 0, 0) : Windows.UI.Color.FromArgb(40, 255, 255, 255));
        FpsText.Foreground = fgBrush;
        Capsule.Background = highContrast
            ? ThemeHelper.ThemeBrush(Root.ActualTheme, "SolidBackgroundFillColorQuarternaryBrush")
            : new SolidColorBrush(light ? Windows.UI.Color.FromArgb(240, 249, 249, 249) : Windows.UI.Color.FromArgb(232, 28, 28, 28));
        Capsule.BorderBrush = highContrast
            ? ThemeHelper.ThemeBrush(Root.ActualTheme, "CardStrokeColorDefaultBrush")
            : new SolidColorBrush(light ? Windows.UI.Color.FromArgb(36, 0, 0, 0) : Windows.UI.Color.FromArgb(38, 255, 255, 255));
        CapsuleSep.Background = highContrast
            ? ThemeHelper.ThemeBrush(Root.ActualTheme, "DividerStrokeColorDefaultBrush")
            : new SolidColorBrush(light ? Windows.UI.Color.FromArgb(34, 0, 0, 0) : Windows.UI.Color.FromArgb(46, 255, 255, 255));
        CapsuleGripIcon.Foreground = fgBrush;
        CapsuleGripIcon.Opacity = highContrast ? 1.0 : 0.6;
    }

    private void SyncNativeTheme() => NativeTheme.Sync(
        WinRT.Interop.WindowNative.GetWindowHandle(this),
        Appearance.Settings.Theme,
        theme.HighContrast);

    private void OnLanguage(object? sender, EventArgs e) { Localize(); Render(); }

    private void SyncCompositorBoost()
    {
        bool shouldBoost = !closing &&
            view is View.Connected or View.WaitingForFrame &&
            connection != null &&
            (fullscreen || windowed.State != OverlappedPresenterState.Minimized);
        if (shouldBoost == compositorBoostHeld) return;
        if (shouldBoost)
        {
            compositorBoostHeld = ConsoleCompositorBoost.Acquire(
                (name, detail) => Diagnostics.AppDiagnostics.Write("Console", name, detail));
        }
        else
        {
            ReleaseCompositorBoost();
        }
    }

    private void ReleaseCompositorBoost()
    {
        if (!compositorBoostHeld) return;
        compositorBoostHeld = false;
        ConsoleCompositorBoost.Release(
            (name, detail) => Diagnostics.AppDiagnostics.Write("Console", name, detail));
    }

    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        active = args.WindowActivationState != WindowActivationState.Deactivated;
        pointerOverSurface = active && IsCursorPhysicallyInsideSurface();
        if (!active)
        {
            lastMouseClickTick = 0;
            ReleaseInput();
        }
        UpdateCursor();
        if (active)
        {
            if (!droppingFiles) clipboard?.Activated();
            bool activatedOnChrome = args.WindowActivationState == WindowActivationState.PointerActivated && !pointerOverSurface;
            if (!activatedOnChrome && Surface.FocusState != FocusState.Unfocused && Input != null && confirmation == null)
            {
                keyboardCaptured = true;
                SyncLocks();
            }
            SyncKeyboardHook();
        }
    }

    private void OnFullscreen(object sender, RoutedEventArgs args) => SetFullscreen(!fullscreen);

    private void SchedulePresenterResize()
    {
        immediateResizePending = !SupportsDynamicExternalDisplay;
        ScheduleAutoGuestResize(immediate: immediateResizePending, delayMs: 200);
    }

    private void SetFullscreen(bool value)
    {
        ReleaseInput();
        var sizeBefore = lastWindowSize.Width > 0 && lastWindowSize.Height > 0 ? lastWindowSize : AppWindow.Size;
        fullscreen = value;
        updatingFullscreen = true;
        try
        {
            var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
            if (value)
            {
                TitleStrip.Visibility = Visibility.Collapsed;
                Capsule.Visibility = Visibility.Visible;
                SetTitleBar(null);
                ExtendsContentIntoTitleBar = false;
                if (AppWindow.Presenter.Kind != AppWindowPresenterKind.FullScreen)
                    AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
                interactiveRects = [];
                nonClient.SetRegionRects(NonClientRegionKind.Passthrough, []);
                nonClient.SetRegionRects(NonClientRegionKind.Caption, []);
            }
            else
            {
                ExtendsContentIntoTitleBar = true;
                SetTitleBar(DragSpace);
                TitleStrip.Visibility = Visibility.Visible;
                Capsule.Visibility = Visibility.Collapsed;
                if (AppWindow.Presenter.Kind == AppWindowPresenterKind.FullScreen)
                    AppWindow.SetPresenter(windowed);
                interactiveRects = [];
                UpdateLayoutMetrics();
            }
        }
        finally
        {
            updatingFullscreen = false;
        }
        lastPresenterKind = AppWindow.Presenter.Kind;
        lastPresenterState = windowed.State;
        lastWindowSize = AppWindow.Size;
        SyncCompositorBoost();
        if (!value)
        {
            autoResizes.Clear();
            TrackAutoResize(sizeBefore, AppWindow.Size);
            immediateResizePending = !SupportsDynamicExternalDisplay;
        }
        if (!value && (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize)
        {
            FitWindowToAspect();
            if (UsesGuestDesktopScale) RestoreGuestSizeIfNeeded();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (!closing && !fullscreen && windowed.State == OverlappedPresenterState.Restored &&
                    (UsesGuestDesktopScale || zoom == 0) && !manualWindowSize)
                {
                    FitWindowToAspect();
                    SizeSurface();
                }
            });
        }
        else SchedulePresenterResize();
        double scale = HostScaleFactor();
        string fixedLabel = fixedSize is { } preset ? $"{preset.Width}x{preset.Height}" : "auto";
        Diagnostics.AppDiagnostics.Write("Console", "FullscreenChanged", $"value={value} fixed={fixedLabel} manual={manualWindowSize} client={AppWindow.ClientSize.Width}x{AppWindow.ClientSize.Height} viewport={Math.Round(Viewport.ActualWidth * scale)}x{Math.Round(Viewport.ActualHeight * scale)}");
        if (value) Pin.Focus(FocusState.Programmatic);
        else Fullscreen.Focus(FocusState.Programmatic);
        if (!value) ResetCapsuleTransientState();
        else
        {
            capsuleTimer.Stop();
            capsuleOutsideTicks = 0;
            if (!pinned) capsuleTimer.Start();
        }
        Render();
    }

    private void OnPin(object sender, RoutedEventArgs args)
    {
        pinned = !pinned;
        capsuleTimer.Stop();
        capsuleOutsideTicks = 0;
        if (!pinned && fullscreen && capsuleOpenMenus == 0) capsuleTimer.Start();
        _ = Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarPinned = pinned });
        Render();
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!fullscreen || pinned || capsuleDragging || capsuleOpenMenus > 0) return;
        bool visible = Capsule.Visibility == Visibility.Visible;
        var pos = e.GetCurrentPoint(Viewport).Position;
        // Dragging something inside the guest or locking relative mouse must not reveal the bar.
        if (!visible && (capturedPointer != null || relativeMouseActive || !IsInCapsuleZone(pos))) return;
        if (!visible || IsInCapsuleZone(pos)) capsuleOutsideTicks = 0;
        Capsule.Visibility = Visibility.Visible;
        // The timer polls the cursor and hides the bar once it has left the bar area.
        if (!capsuleTimer.IsEnabled) capsuleTimer.Start();
    }

    private void Notify(string text) => Notify(text, InfoBarSeverity.Error);

    private void Notify(string text, InfoBarSeverity severity)
    {
        if (!closing) Notice.Show(text, severity);
    }

    private static Visibility ShowWhen(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
}
