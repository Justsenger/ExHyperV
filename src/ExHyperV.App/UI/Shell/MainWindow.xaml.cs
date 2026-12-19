
using System.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.Host;
using ExHyperV.App.UI.Pages.Settings;
using ExHyperV.App.UI.Pages.VirtualMachines;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Input;
using Microsoft.UI.System;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.UI.Xaml;
using Windows.System;

namespace ExHyperV.App.UI.Shell;

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<string, FrameworkElement> pages = new();
    private bool closeAfterCleanup;
    private bool cleanupInProgress;
    private bool pendingCloseAfterPrepare;
    private WindowTrayIcon? tray;
    private string? pendingStartupUpdate;
    private bool closed;
    private bool initialSizeApplied;
    private bool initialPaneClosed;
    private bool isImmersive;
    private bool paneOpenBeforeImmersive;
    private XamlRoot? titleBarRoot;
    private readonly ThemeSettings themeSettings;
    private bool wasDeactivated;
    private bool lastContentVisible = true;
    private long lastFocusNotifyTimestamp;
    private static readonly TimeSpan FocusSyncCooldown = TimeSpan.FromSeconds(2.5);
#if DEBUG
    private bool suppressDebugNavigation;
    private bool debugNetworkRoute;
    private readonly TaskCompletionSource debugLoadedTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
#endif

    public MainWindow()
    {
        InitializeComponent();
        ExHyperV.App.UI.Shared.Feedback.WindowNoticePresenter.Install(this, Root);
        Navigation.DisplayModeChanged += OnNavigationDisplayModeChanged;
        Navigation.SizeChanged += OnNavigationSizeChanged;
        UpdateNavigationContentInset();
        AppWindow.SetIcon(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico"));
        ConsoleAppShortcutService.ApplyHostWindowTaskbarIdentity(WinRT.Interop.WindowNative.GetWindowHandle(this));
        themeSettings = ThemeSettings.CreateForWindowId(AppWindow.Id);
        themeSettings.Changed += OnSystemThemeChanged;
        var initialSettings = ((App)Application.Current).Appearance.Settings;
        Root.RequestedTheme = initialSettings.Theme;
        lastAppliedPalette = (initialSettings.Theme, initialSettings.AccentEnabled, initialSettings.AccentColor);
        SyncNativeTheme();
        ((App)Application.Current).Appearance.Changed += OnAppearanceChanged;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        Root.Loaded += OnRootLoaded;
        Root.KeyDown += OnRootKeyDown;
        Root.ActualThemeChanged += OnThemeChanged;
        AppWindow.Changed += OnAppWindowChanged;
        Activated += OnActivated;
        ApplyNavigationLocalization();
        L10n.LanguageChanged += OnLanguageChanged;
        Navigation.SelectedItem = Navigation.MenuItems[0];
        AppWindow.Closing += OnClosing;
        Closed += OnClosed;
    }

    private void ApplyNavigationLocalization()
    {
        App.SyncWinUiLanguageOverride();
        Root.Language = L10n.UiCulture.Name;
        NavVirtualMachines.Content = L10n.Get("Nav_VirtualMachines");
        NavHost.Content = L10n.Get("Nav_Host");
        NavSettings.Content = L10n.Get("Nav_Settings");
    }

    private void OnLanguageChanged(object? sender, EventArgs args)
    {
        ((App)Application.Current).HostInventory.InvalidateAll();
        ApplyNavigationLocalization();
        ShellNotice.Hide();
        ClearCachedPages();
        if (Navigation.SelectedItem is NavigationViewItem { Tag: string route }) ShowPage(route);
    }

    private async Task PrepareLanguageChangeAsync()
    {
        if (cleanupInProgress) throw new OperationCanceledException();
        cleanupInProgress = true;
        Root.IsHitTestVisible = false;
        try
        {
            // A pending VM operation can veto disposal. Keep its page reachable in that case.
            foreach (var entry in pages.ToArray())
            {
                if (entry.Value is VirtualMachinesPage vm)
                {
                    await vm.StopAsync();
                    DetachPage(vm);
                    EvictFromFrameCache(vm);
                    pages.Remove(entry.Key);
                }
                else if (entry.Value is HostPage host)
                {
                    await host.PrepareCloseAsync(Root.XamlRoot);
                    await host.StopAsync();
                    DetachPage(host);
                    EvictFromFrameCache(host);
                    pages.Remove(entry.Key);
                }
            }
        }
        finally
        {
            Root.IsHitTestVisible = true;
            cleanupInProgress = false;
            if (pendingCloseAfterPrepare && !closed && !closeAfterCleanup)
            {
                pendingCloseAfterPrepare = false;
                if (!Root.DispatcherQueue.TryEnqueue(() => _ = UiEvent.RunAsync(CloseAfterCleanupAsync)))
                    _ = UiEvent.RunAsync(CloseAfterCleanupAsync);
            }
        }
    }

    private void OnRootLoaded(object sender, RoutedEventArgs args)
    {
        ((App)Application.Current).Appearance.UpdatePalette(Root.ActualTheme, themeSettings.HighContrast);
        SyncNativeTheme();
        if (titleBarRoot == null && Root.XamlRoot != null)
        {
            titleBarRoot = Root.XamlRoot;
            titleBarRoot.Changed += OnXamlRootChanged;
        }
        // AppWindow uses physical pixels; the WPF reference window is 1100 × 800 DIPs.
        if (!initialSizeApplied)
        {
            initialSizeApplied = true;
            double scale = Root.XamlRoot?.RasterizationScale ?? 1;
            var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            int width = Math.Min((int)Math.Round(1140 * scale), Math.Max(320, area.Width - (int)(32 * scale)));
            int height = Math.Min((int)Math.Round(800 * scale), Math.Max(240, area.Height - (int)(32 * scale)));
            AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(
                area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
            Navigation.IsPaneOpen = false;
            Root.DispatcherQueue.TryEnqueue(() => Navigation.IsPaneOpen = false);
        }
        UpdateTitleBar();
#if DEBUG
        debugLoadedTcs.TrySetResult();
#endif
    }

    private void OnThemeChanged(FrameworkElement sender, object args)
    {
        ((App)Application.Current).Appearance.UpdatePalette(Root.ActualTheme, themeSettings.HighContrast);
        SyncNativeTheme();
        UpdateTitleBar();
    }
    private (ElementTheme Theme, bool AccentEnabled, string AccentColor)? lastAppliedPalette;
    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        var appearance = ((App)Application.Current).Appearance;
        var current = (appearance.Settings.Theme, appearance.Settings.AccentEnabled, appearance.Settings.AccentColor);
        if (!appearance.Settings.AutoCheckUpdate) pendingStartupUpdate = null;
        if (lastAppliedPalette == current) return;
        lastAppliedPalette = current;
        Root.RequestedTheme = current.Theme;
        appearance.UpdatePalette(Root.ActualTheme, themeSettings.HighContrast);
        SyncNativeTheme();
    }
    private void OnSystemThemeChanged(ThemeSettings sender, object args) => Root.DispatcherQueue.TryEnqueue(() =>
    {
        ((App)Application.Current).Appearance.UpdatePalette(Root.ActualTheme, themeSettings.HighContrast);
        SyncNativeTheme();
    });

    private void SyncNativeTheme() => NativeTheme.Sync(
        WinRT.Interop.WindowNative.GetWindowHandle(this),
        ((App)Application.Current).Appearance.Settings.Theme,
        themeSettings.HighContrast);
    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateTitleBar();
    private bool ContentVisible => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    private void OnAppWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        UpdateTitleBar();
        bool visible = ContentVisible;
        foreach (var page in pages.Values)
        {
            if (page is HostPage host) host.SetWindowVisible(visible);
            else if (page is VirtualMachinesPage vms) vms.SetWindowVisible(visible);
        }
        bool restored = visible && !lastContentVisible;
        lastContentVisible = visible;
        if (!visible) wasDeactivated = true;
        else if (restored) NotifyActivePageFocusReturned();
    }
    private void OnActivated(object sender, WindowActivatedEventArgs args)
    {
        bool active = args.WindowActivationState != WindowActivationState.Deactivated;
        TitleContent.Opacity = active ? 1 : .55;
        if (!active)
        {
            wasDeactivated = true;
            return;
        }
        if (!wasDeactivated) return;
        wasDeactivated = false;
        NotifyActivePageFocusReturned();
    }

    private void NotifyActivePageFocusReturned()
    {
        if (closed || closeAfterCleanup || cleanupInProgress || !ContentVisible) return;
        long now = Stopwatch.GetTimestamp();
        if (lastFocusNotifyTimestamp != 0 && Stopwatch.GetElapsedTime(lastFocusNotifyTimestamp) < FocusSyncCooldown)
            return;
        lastFocusNotifyTimestamp = now;
        if (PageContent.Content is VirtualMachinesPage vms)
            vms.NotifyWindowFocused();
        else if (PageContent.Content is HostPage host)
            host.NotifyWindowFocused();
    }

    private void OnNavigationDisplayModeChanged(NavigationView sender, NavigationViewDisplayModeChangedEventArgs args)
    {
        if (!initialPaneClosed && args.DisplayMode == NavigationViewDisplayMode.Expanded)
        {
            initialPaneClosed = true;
            sender.IsPaneOpen = false;
        }
        if (isImmersive)
            EnforceImmersivePaneCollapsed();
        UpdateNavigationContentInset();
    }

    private void OnNavigationSizeChanged(object sender, SizeChangedEventArgs args)
    {
        if (isImmersive)
            EnforceImmersivePaneCollapsed();
    }

    private void EnforceImmersivePaneCollapsed()
    {
        if (Navigation.IsPaneOpen)
            Navigation.IsPaneOpen = false;
        if (Navigation.CompactPaneLength != 0)
            Navigation.CompactPaneLength = 0;
        VisualStateManager.GoToState(Navigation, "PaneCollapsed", false);
    }

    private void OnRootKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!isImmersive || args.Handled || args.Key != VirtualKey.Escape) return;
        if (Root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(Root.XamlRoot).Count > 0) return;
        if (PageContent.Content is HostPage host) host.ExitFullscreen();
        else if (PageContent.Content is VirtualMachinesPage vms) vms.ExitFullscreen();
        else SetImmersiveMode(false);
        args.Handled = true;
    }

    private void UpdateNavigationContentInset()
    {
        // Minimal mode puts the toggle above the content instead of reserving a left rail.
        PageContent.Margin = new Thickness(0, !isImmersive && Navigation.IsPaneVisible && Navigation.DisplayMode == NavigationViewDisplayMode.Minimal ? 48 : 0, 0, 0);
    }

    internal void SetImmersiveMode(bool immersive)
    {
        if (isImmersive == immersive) return;
        if (immersive)
        {
            paneOpenBeforeImmersive = Navigation.IsPaneOpen;
            isImmersive = true;
            ApplyImmersiveVisuals(immersive: true);
            return;
        }

        isImmersive = false;
        ApplyImmersiveVisuals(immersive: false);
    }

    private void ApplyImmersiveVisuals(bool immersive)
    {
        var nonClient = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        if (immersive)
        {
            TitleBarRow.Height = new GridLength(0);
            AppTitleBar.Visibility = Visibility.Collapsed;
            SetTitleBar(null);
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
            nonClient.SetRegionRects(NonClientRegionKind.Caption, []);
            nonClient.SetRegionRects(NonClientRegionKind.Passthrough, []);

            // Avoid toggling Navigation.IsPaneVisible: restoring it in Expanded mode synchronously
            // sets IsPaneOpen=true in WinUI 3, triggering an unwanted open-then-close slide.
            EnforceImmersivePaneCollapsed();
            ShellFrame.BorderThickness = new Thickness(0);
            ShellFrame.CornerRadius = new CornerRadius(0);
        }
        else
        {
            TitleBarRow.Height = new GridLength(48);
            AppTitleBar.Visibility = Visibility.Visible;
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            SetTitleBar(AppTitleBar);
            UpdateTitleBar();

            Navigation.CompactPaneLength = 48;
            VisualStateManager.GoToState(Navigation, "PaneVisible", false);
            if (Navigation.IsPaneOpen != paneOpenBeforeImmersive)
                Navigation.IsPaneOpen = paneOpenBeforeImmersive;
            ShellFrame.ClearValue(Border.BorderThicknessProperty);
            ShellFrame.ClearValue(Border.CornerRadiusProperty);
        }
        UpdateNavigationContentInset();
    }

    private void UpdateTitleBar()
    {
        if (isImmersive) return;
        double scale = Root.XamlRoot?.RasterizationScale ?? 1;
        bool dark = Root.ActualTheme == ElementTheme.Dark;
        double leftInset = AppWindow.TitleBar.LeftInset / scale;
        double rightInset = AppWindow.TitleBar.RightInset / scale;
        // Minimize/restore can briefly report negative caption insets. Preserve
        // the last valid layout until a subsequent window/DPI change refreshes it.
        // GridLength rejects negative, NaN and infinite values; letting that
        // exception escape AppWindow.Changed terminates the process.
        if (double.IsFinite(scale) && scale > 0 &&
            double.IsFinite(leftInset) && leftInset >= 0 &&
            double.IsFinite(rightInset) && rightInset >= 0)
        {
            TitleLeftInset.Width = new GridLength(leftInset);
            TitleRightInset.Width = new GridLength(rightInset);
        }
        if (TitleText.Foreground is SolidColorBrush foreground)
        {
            AppWindow.TitleBar.ButtonForegroundColor = foreground.Color;
            AppWindow.TitleBar.ButtonHoverForegroundColor = foreground.Color;
            AppWindow.TitleBar.ButtonPressedForegroundColor = foreground.Color;
            byte inactive = dark ? (byte)153 : (byte)121;
            AppWindow.TitleBar.ButtonInactiveForegroundColor = Windows.UI.Color.FromArgb(255, inactive, inactive, inactive);
        }
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Windows.UI.Color.FromArgb(255, dark ? (byte)55 : (byte)230, dark ? (byte)55 : (byte)230, dark ? (byte)55 : (byte)230);
        AppWindow.TitleBar.ButtonPressedBackgroundColor = Windows.UI.Color.FromArgb(255, dark ? (byte)45 : (byte)215, dark ? (byte)45 : (byte)215, dark ? (byte)45 : (byte)215);
    }

    private async void OnSelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args) => await UiEvent.RunAsync(() =>
    {
#if DEBUG
        if (suppressDebugNavigation) return Task.CompletedTask;
#endif
        if (args.SelectedItem is NavigationViewItem { Tag: string route } item && IsNavigationPageItem(item))
            ShowPage(route, animateEntrance: PageContent.Content is Page);
        return Task.CompletedTask;
    });

    private bool IsNavigationPageItem(NavigationViewItem item) =>
        ReferenceEquals(item, NavVirtualMachines) || ReferenceEquals(item, NavHost) || ReferenceEquals(item, NavSettings);

    private void ShowPage(string route, bool animateEntrance = false)
    {
#if DEBUG
        if (route == "host" && debugNetworkRoute) route = "snapshot-network-host";
#endif
        Type pageType = route switch
        {
            "virtual-machines" => typeof(VirtualMachinesPage),
            "settings" => typeof(SettingsPage),
            "host" => typeof(HostPage),
#if DEBUG
            "snapshot-network-host" => typeof(HostPage),
#endif
            _ => throw new InvalidOperationException($"Unknown page: {route}")
        };
#if DEBUG
        // Frame caches one page per type; keep the normal and snapshot HostPage modes from colliding.
        string? previousHostRoute = route switch
        {
            "host" => "snapshot-network-host",
            "snapshot-network-host" => "host",
            _ => null
        };
        HostPage? retiredHost = null;
        if (previousHostRoute != null && pages.Remove(previousHostRoute, out var previousHost))
        {
            DetachPage(previousHost);
            EvictFromFrameCache(previousHost);
            retiredHost = previousHost as HostPage;
        }
#endif
        SetImmersiveMode(false);
        Diagnostics.AppDiagnostics.Write("Navigation", "PageSelected", $"page={pageType.Name}");
        ShellFrame.Style = (Style)Root.Resources["ShellPageFrame"];
        if (!PageContent.Navigate(
                pageType,
                route,
                animateEntrance
                    ? new EntranceNavigationTransitionInfo()
                    : new SuppressNavigationTransitionInfo()))
            throw new InvalidOperationException($"Navigation failed: {route}");
        if (PageContent.Content is not FrameworkElement page)
            throw new InvalidOperationException($"Page content missing: {route}");
        if (pages.TryGetValue(route, out var cached) && !ReferenceEquals(cached, page))
        {
            DetachPage(cached);
            pages.Remove(route);
        }
        if (!pages.ContainsKey(route))
        {
            AttachPage(page);
            pages.Add(route, page);
        }
        if (page is HostPage host) host.SetWindowVisible(ContentVisible);
        else if (page is VirtualMachinesPage vms) vms.SetWindowVisible(ContentVisible);
#if DEBUG
        if (retiredHost != null) _ = UiEvent.RunAsync(() => retiredHost.StopAsync());
#endif
    }

    private void AttachPage(FrameworkElement page)
    {
        switch (page)
        {
            case VirtualMachinesPage vms:
                vms.ImmersiveRequested += SetImmersiveMode;
                break;
            case HostPage host:
                host.ImmersiveRequested += SetImmersiveMode;
                break;
            case SettingsPage settings:
                settings.PrepareLanguageChange = PrepareLanguageChangeAsync;
                break;
        }
    }

    private void DetachPage(FrameworkElement page)
    {
        switch (page)
        {
            case VirtualMachinesPage vms:
                vms.ImmersiveRequested -= SetImmersiveMode;
                break;
            case HostPage host:
                host.ImmersiveRequested -= SetImmersiveMode;
                break;
            case SettingsPage settings:
                settings.PrepareLanguageChange = null;
                break;
        }
    }

    private static void EvictFromFrameCache(FrameworkElement page)
    {
        if (page is Page nativePage && nativePage.NavigationCacheMode != NavigationCacheMode.Disabled)
            nativePage.NavigationCacheMode = NavigationCacheMode.Disabled;
    }

    private void ClearCachedPages()
    {
        foreach (var page in pages.Values.ToArray())
        {
            DetachPage(page);
            EvictFromFrameCache(page);
        }
        pages.Clear();
    }

    internal bool TryHideToTray()
    {
        if (tray != null) return true;
        tray = new WindowTrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this),
            () => DispatcherQueue.TryEnqueue(RestoreWindow),
            () => DispatcherQueue.TryEnqueue(async () => await UiEvent.RunAsync(async () =>
            {
                if (closed || closeAfterCleanup || cleanupInProgress) return;
                await CloseAfterCleanupAsync();
            })),
            SyncNativeTheme);
        if (!tray.Show())
        {
            tray.Dispose();
            tray = null;
            ShellNotice.Show(L10n.Get("Settings_TrayUnavailable"));
            return false;
        }
        AppWindow.Hide();
        return true;
    }

    internal void RestoreFromActivation()
    {
        if (closed || closeAfterCleanup || cleanupInProgress) return;
        Diagnostics.AppDiagnostics.Write("Lifecycle", "PrimaryInstanceActivated", $"fromTray={tray != null} visible={AppWindow.IsVisible}");
        RestoreWindow();
    }

    private void RestoreWindow()
    {
        if (closed || closeAfterCleanup || cleanupInProgress) return;
        ShowMainWindowCore();
        ShowPendingStartupUpdate();
    }

    private void ShowMainWindowCore()
    {
        ((App)Application.Current).MarkMainWindowShown();
        PerfCounterWarmup.Start();
        tray?.Dispose();
        tray = null;
        AppWindow.Show();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        SingleInstanceCoordinator.BringWindowToFront(WinRT.Interop.WindowNative.GetWindowHandle(this));
    }

    internal async void CheckForStartupUpdate()
    {
        try
        {
            var update = await AppUpdates.CheckAsync();
            if (update == null || closed || !((App)Application.Current).Appearance.Settings.AutoCheckUpdate) return;
            pendingStartupUpdate = update;
            ShowPendingStartupUpdate();
        }
        catch (Exception error) { Diagnostics.AppDiagnostics.Failure("Updates", "StartupCheckFailed", error); }
    }

    private void ShowPendingStartupUpdate()
    {
        if (pendingStartupUpdate == null || tray != null || !AppWindow.IsVisible || cleanupInProgress || closed) return;
        string update = pendingStartupUpdate;
        pendingStartupUpdate = null;
        ShellNotice.Show(L10n.Format("Settings_UpdateFound", update), InfoBarSeverity.Informational);
    }

    private async void OnClosed(object sender, WindowEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        closed = true;
        ((App)Application.Current).ReleaseSingleInstance();
        tray?.Dispose();
        tray = null;
        L10n.LanguageChanged -= OnLanguageChanged;
        try
        {
            // Window.Close() can bypass AppWindow.Closing; normal title-bar closure already stopped active pages above.
            if (!closeAfterCleanup)
            {
                await ConsoleWindow.CloseAllAsync();
                foreach (var page in pages.Values.OfType<VirtualMachinesPage>().ToArray())
                {
                    try { await page.StopAsync(); }
                    catch (Exception error) { System.Diagnostics.Trace.TraceError("VM page cleanup failed: {0}", error); }
                }
                foreach (var page in pages.Values.OfType<HostPage>().ToArray())
                {
                    try { await page.StopAsync(); }
                    catch (Exception error) { System.Diagnostics.Trace.TraceError("Host page cleanup failed: {0}", error); }
                }
            }
            ((App)Application.Current).Appearance.Changed -= OnAppearanceChanged;
            themeSettings.Changed -= OnSystemThemeChanged;
            if (titleBarRoot != null) titleBarRoot.Changed -= OnXamlRootChanged;
            Root.Loaded -= OnRootLoaded;
            Root.KeyDown -= OnRootKeyDown;
            Root.ActualThemeChanged -= OnThemeChanged;
            AppWindow.Changed -= OnAppWindowChanged;
            AppWindow.Closing -= OnClosing;
            Activated -= OnActivated;
            Navigation.DisplayModeChanged -= OnNavigationDisplayModeChanged;
            Navigation.SizeChanged -= OnNavigationSizeChanged;
            foreach (var page in pages.Values.OfType<VirtualMachinesPage>()) page.ViewModel.Cancel();
            ClearCachedPages();
            PageContent.Content = null;
        }
        finally
        {
            ((App)Application.Current).Shutdown();
        }
    });

    private async void OnClosing(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowClosingEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (closed || closeAfterCleanup) return;
        args.Cancel = true;
        if (cleanupInProgress)
        {
            pendingCloseAfterPrepare = true;
            return;
        }
        if (((App)Application.Current).Appearance.Settings.CloseBehavior == WindowCloseBehavior.Tray)
        {
            TryHideToTray();
            return;
        }
        await CloseAfterCleanupAsync();
    });

    internal Task CloseFromShortcutIdleAsync() =>
        closed || closeAfterCleanup || cleanupInProgress ? Task.CompletedTask : CloseAfterCleanupAsync();

    private async Task CloseAfterCleanupAsync()
    {
        if (cleanupInProgress) return;
        pendingCloseAfterPrepare = false;
        var active = pages.Values.OfType<VirtualMachinesPage>().ToArray();
        var hostPages = pages.Values.OfType<HostPage>().ToArray();
        cleanupInProgress = true;
        Root.IsHitTestVisible = false;
        try
        {
            // Give active VM and host operations a chance to cancel exit before hiding the main window.
            foreach (var page in active)
                await page.PrepareCloseAsync();
            foreach (var host in hostPages)
                await host.PrepareCloseAsync(Root.XamlRoot, () =>
                {
                    if (!AppWindow.IsVisible) ShowMainWindowCore();
                });
            ((App)Application.Current).ReleaseSingleInstance();
            AppWindow.Hide();
            await Task.WhenAll(active.Select(page => page.StopAsync()));
            await Task.WhenAll(hostPages.Select(page => page.StopAsync()));
            await ConsoleWindow.CloseAllAsync();
            closeAfterCleanup = true;
            AppWindow.Closing -= OnClosing;
            ConsoleAppShortcutService.ClearWindowTaskbarIdentity(WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (!Root.DispatcherQueue.TryEnqueue(Close)) Close();
        }
        catch (OperationCanceledException)
        {
            closeAfterCleanup = false;
            ((App)Application.Current).ResumeSingleInstanceAfterCancelledClose();
            Root.IsHitTestVisible = true;
            cleanupInProgress = false;
            if (!AppWindow.IsVisible) ShowMainWindowCore();
            ShowPendingStartupUpdate();
        }
        catch (Exception exception)
        {
            closeAfterCleanup = false;
            ((App)Application.Current).ResumeSingleInstanceAfterCancelledClose();
            Root.IsHitTestVisible = true;
            cleanupInProgress = false;
            if (!AppWindow.IsVisible) ShowMainWindowCore();
            ShowPendingStartupUpdate();
            var dialog = new ContentDialog { XamlRoot = Root.XamlRoot, Title = L10n.Get("Main_CloseFailedTitle"), Content = CoreMessageResolver.ResolveException(exception), CloseButtonText = L10n.Get("Main_CloseFailedButton") };
            await dialog.ShowAsync();
        }
    }

#if DEBUG
    internal FrameworkElement DebugSnapshotRoot => Root;

    internal Task WaitUntilDebugLoadedAsync() => debugLoadedTcs.Task;

    internal void PrepareDebugSnapshotViewport(int width, int height, ElementTheme? theme)
    {
        initialSizeApplied = true;
        if (theme is { } explicitTheme)
        {
            Root.RequestedTheme = explicitTheme;
            ((App)Application.Current).Appearance.UpdatePalette(explicitTheme, themeSettings.HighContrast);
        }
        AppWindow.Resize(new Windows.Graphics.SizeInt32(width, height));
    }

    internal void ApplyDebugSnapshotViewport(int width, int height, ElementTheme? theme)
    {
        if (theme is { } explicitTheme)
        {
            Root.RequestedTheme = explicitTheme;
            ((App)Application.Current).Appearance.UpdatePalette(Root.ActualTheme, themeSettings.HighContrast);
            SyncNativeTheme();
            UpdateTitleBar();
        }
        double scale = Root.XamlRoot?.RasterizationScale ?? 1.0;
        int pixelW = Math.Max(320, (int)Math.Round(width * scale));
        int pixelH = Math.Max(240, (int)Math.Round(height * scale));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(pixelW, pixelH));
        Navigation.IsPaneOpen = false;
        Root.Background = new SolidColorBrush(Root.ActualTheme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(255, 243, 243, 243)
            : Windows.UI.Color.FromArgb(255, 32, 32, 32));
    }

    internal void ResetDebugShellChromeForSnapshot()
    {
        SetImmersiveMode(false);
        Navigation.IsPaneOpen = false;
        ShellNotice.Hide();
    }

    private void SelectDebugPage(NavigationViewItem item, string route)
    {
        bool previous = suppressDebugNavigation;
        suppressDebugNavigation = true;
        try
        {
            Navigation.SelectedItem = item;
            ShowPage(route);
        }
        finally
        {
            suppressDebugNavigation = previous;
        }
    }

    internal async Task<string?> NavigateDebugSnapshotPageAsync(string target)
    {
        if (target.StartsWith("shell-", StringComparison.OrdinalIgnoreCase))
        {
            SelectDebugPage(NavVirtualMachines, "virtual-machines");
            if (PageContent.Content is VirtualMachinesPage shellVms)
                await shellVms.ApplyDebugTopologyTargetAsync("virtual-machines");

            if (string.Equals(target, "shell-nav-expanded", StringComparison.OrdinalIgnoreCase))
                Navigation.IsPaneOpen = true;
            else if (string.Equals(target, "shell-notice-error", StringComparison.OrdinalIgnoreCase))
                ShellNotice.Show(L10n.Get("Err_GenericDefault"), InfoBarSeverity.Error);
            else if (string.Equals(target, "shell-close-failed", StringComparison.OrdinalIgnoreCase) && Root.XamlRoot != null)
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot,
                    RequestedTheme = Root.ActualTheme,
                    Title = L10n.Get("Main_CloseFailedTitle"),
                    Content = L10n.Get("Err_GenericDefault"),
                    CloseButtonText = L10n.Get("Main_CloseFailedButton")
                };
                _ = dlg.ShowAsync();
            }

            await Task.Delay(180);
            return "sample";
        }

        debugNetworkRoute = Diagnostics.DebugUiSnapshot.IsNetworkTarget(target) || string.Equals(target, "host", StringComparison.OrdinalIgnoreCase);
        bool isSettingsSub = string.Equals(target, "settings", StringComparison.OrdinalIgnoreCase) ||
                             target.StartsWith("settings-", StringComparison.OrdinalIgnoreCase);
        bool isVmSub = string.Equals(target, "virtual-machines", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(target, "dashboard-preview", StringComparison.OrdinalIgnoreCase) ||
                       target.StartsWith("vm-", StringComparison.OrdinalIgnoreCase);
        string route = debugNetworkRoute
            ? "host"
            : isSettingsSub
                ? "settings"
                : isVmSub
                    ? "virtual-machines"
                    : target;
        SelectDebugPage(route switch
        {
            "host" => NavHost,
            "settings" => NavSettings,
            _ => NavVirtualMachines
        }, route);
        if (debugNetworkRoute && PageContent.Content is HostPage host)
        {
            string hostTarget = string.Equals(target, "host", StringComparison.OrdinalIgnoreCase) ? "host-env" : target;
            return await host.ShowNetworkSnapshotAsync(hostTarget);
        }
        if (PageContent.Content is SettingsPage settingsPage)
        {
            await settingsPage.ApplyDebugSnapshotTargetAsync(target);
            return "sample";
        }
        if (PageContent.Content is VirtualMachinesPage vms)
        {
            await vms.ApplyDebugTopologyTargetAsync(target);
            return "sample";
        }

        await Task.Delay(350);
        return null;
    }

    internal void ShowDebugFeedbackForSnapshot(string target, string kind, string text, bool openDetails, bool hidePower = false)
    {
        if (target.StartsWith("shell-", StringComparison.OrdinalIgnoreCase))
        {
            var sev = kind switch
            {
                "banner-warning" => InfoBarSeverity.Warning,
                "banner-info" => InfoBarSeverity.Informational,
                "toast" => InfoBarSeverity.Success,
                _ => InfoBarSeverity.Error
            };
            if (openDetails) ShellNotice.ShowDebugDetailsDialog(text, sev);
            else ShellNotice.Show(text, sev);
            return;
        }
        if (PageContent.Content is HostPage host && (Diagnostics.DebugUiSnapshot.IsNetworkTarget(target) || target == "host"))
        {
            host.ShowDebugFeedbackForSnapshot(kind, text, openDetails);
            return;
        }
        if (PageContent.Content is SettingsPage sp && (target == "settings" || target.StartsWith("settings-", StringComparison.OrdinalIgnoreCase)))
        {
            sp.ShowDebugFeedbackForSnapshot(kind, text, openDetails);
            return;
        }
        if (PageContent.Content is VirtualMachinesPage vms)
        {
            vms.ShowDebugFeedbackForSnapshot(kind, text, openDetails, hidePower);
        }
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        ShellNotice.Hide();
        if (PageContent.Content is HostPage host) host.ClearDebugFeedbackForSnapshot();
        if (PageContent.Content is SettingsPage sp) sp.ClearDebugFeedbackForSnapshot();
        if (PageContent.Content is VirtualMachinesPage vms) vms.ClearDebugFeedbackForSnapshot();
    }

    internal async Task OpenWizardForSnapshotAsync(string stage)
    {
        SelectDebugPage(NavVirtualMachines, "virtual-machines");
        if (PageContent.Content is VirtualMachinesPage vms)
        {
            await vms.OpenWizardForSnapshotAsync(stage);
        }
    }

    internal async Task ShutdownFromDebugSnapshotAsync()
    {
        try
        {
            foreach (var page in pages.Values.OfType<VirtualMachinesPage>().ToArray())
                await page.StopAsync();
            foreach (var page in pages.Values.OfType<HostPage>().ToArray())
                await page.StopAsync();
        }
        catch
        {
        }
        closeAfterCleanup = true;
        closed = true;
        AppWindow.Closing -= OnClosing;
        Close();
    }
#endif
}
