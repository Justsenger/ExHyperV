using ExHyperV.App.Backend;
using System.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ExHyperV.App.UI.Pages.Host;

public sealed partial class HostPage : Page, IDashboardFeedbackHost
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan TelemetryGracePeriod = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan SlowSliceSyncInterval = TimeSpan.FromSeconds(15);

    private readonly HostTelemetrySampler sampler = new();
    private readonly HostOverviewView overviewView = new();
    private HostSettingsView? settingsView;

    private readonly DispatcherTimer sliceSyncTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer telemetryGraceTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer loadingBarDelayTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private bool loadingBarPending;
    private long lastSlowSliceSyncTimestamp;

    private IHostDeviceTelemetry? deviceTelemetry;
    private IHostNetworkTelemetry? networkTelemetry;
    private IVmQueryScope? hostVmQuery;
    private long processorGraceUntil;
    private long deviceGraceUntil;
    private HostTelemetryScope lastDeviceScope;
    private readonly object telemetryWakeGate = new();
    private TaskCompletionSource? processorWake;
    private bool processorWakePending;
    private TaskCompletionSource? deviceWake;
    private bool deviceWakePending;

    private HostInventorySnapshot inventory = HostTelemetrySampler.CreateInitialSnapshotWithPrewarm();
    private CancellationTokenSource? inventoryCts;
    private Task inventoryTask = Task.CompletedTask;
    private HostInventorySlices inFlightSlices = HostInventorySlices.None;
    private CancellationTokenSource? processorCts;
    private CancellationTokenSource? deviceCts;
    private Task processorTask = Task.CompletedTask;
    private Task deviceTask = Task.CompletedTask;
    private Task activeDeviceSampleTask = Task.CompletedTask;
    private bool pageActive;
    private bool windowVisible = true;
    private bool stopping;
    private int forceNextVmRefresh;
    private readonly HashSet<Task> pendingOperations = [];
    private (string? Text, InfoBarSeverity Severity, string? Detail)? deferredNotice;
    private int activeTabIndex;
    private bool selectingTab;
    private bool appearanceHooked;
    private bool isImmersive;

    internal event Action<bool>? ImmersiveRequested;
    internal bool IsPageActive => pageActive && !stopping;
    internal bool HasPendingWriteOperations => pendingOperations.Any(task => !task.IsCompleted) || settingsView is { IsBusy: true };

    internal void InvalidateNetworkInventory()
    {
        inventory = inventory with { LoadedSlices = inventory.LoadedSlices & ~HostInventorySlices.Network };
        (Application.Current as App)?.InvalidateHostSwitchInventory();
    }

    internal void SetWindowVisible(bool visible)
    {
        if (windowVisible == visible) return;
        windowVisible = visible;
        if (!visible)
        {
            sliceSyncTimer.Stop();
            inventoryCts?.Cancel();
        }
        else if (pageActive && !stopping)
        {
            if (TabBodyHost.RequestedTheme != ActualTheme) RefreshChildThemes();
            SyncSliceTimerState();
        }
        EnsureTelemetryState(wakeRunning: visible);
    }

    internal void NotifyWindowFocused()
    {
#if DEBUG
        if (IsNetworkSnapshotPage) return;
#endif
        if (!pageActive || !windowVisible || stopping) return;
        if (TabBodyHost.RequestedTheme != ActualTheme) RefreshChildThemes();
        sliceSyncTimer.Stop();
        SyncSliceTimerState();
        Interlocked.Exchange(ref forceNextVmRefresh, 1);
        EnsureTelemetryState(wakeRunning: true);
        TriggerActiveBackgroundSync();
    }

    internal async Task RunHostOperationAsync(Func<Task> action)
    {
        if (!pageActive || stopping) return;
        ClearSettingsError();
        var task = action();
        pendingOperations.Add(task);
        try { await task; }
        catch (Exception ex) { ShowSettingsNotice(CoreMessageResolver.ResolveException(ex)); }
        finally { pendingOperations.Remove(task); }
    }

    public HostPage()
    {
        InitializeComponent();

        var undoAccel = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Z, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        undoAccel.Invoked += Undo_Invoked;
        var redoYAccel = new KeyboardAccelerator { Key = Windows.System.VirtualKey.Y, Modifiers = Windows.System.VirtualKeyModifiers.Control };
        redoYAccel.Invoked += Redo_Invoked;
        var redoShiftZAccel = new KeyboardAccelerator
        {
            Key = Windows.System.VirtualKey.Z,
            Modifiers = Windows.System.VirtualKeyModifiers.Control | Windows.System.VirtualKeyModifiers.Shift
        };
        redoShiftZAccel.Invoked += Redo_Invoked;
        KeyboardAccelerators.Add(undoAccel);
        KeyboardAccelerators.Add(redoYAccel);
        KeyboardAccelerators.Add(redoShiftZAccel);

        PageTabs.SetItems(
            L10n.Get("Host_Tab_Overview"),
            L10n.Get("Host_Tab_Settings"));
        PageTabs.SetGlyphs("\uE80F", "\uE713");
        PageTabs.AttachHorizontalScroll(PageTabsScroll);
        SelectTab(0);
        PageTabs.SelectionChanged += OnTabSelectionChanged;

        overviewView.BindFeedbackHost(this);
        overviewView.InventoryRefreshRequested += RefreshActiveSlicesAsync;
        overviewView.SectionChanged += OnOverviewSectionChanged;
        overviewView.FullscreenChanged += SetImmersive;
        overviewView.ActiveSectionReadinessChanged += SyncLoadingBarForActiveView;

        TabBodyHost.Children.Add(overviewView);
        overviewView.ApplyInventory(inventory);
        UpdateVisibleTab();

        sliceSyncTimer.Tick += (_, _) => OnSliceSyncTick();
        telemetryGraceTimer.Tick += (_, _) => EnsureTelemetryState();
        loadingBarDelayTimer.Tick += (_, _) =>
        {
            loadingBarDelayTimer.Stop();
            if (!loadingBarPending || !pageActive || stopping) return;
            LoadingBar.IsIndeterminate = true;
            LoadingBar.Visibility = Visibility.Visible;
        };

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshChildThemes();
    }

    internal async Task PrepareCloseAsync(XamlRoot? hostXamlRoot = null, Action? beforePrompt = null)
    {
        if (!HasPendingWriteOperations) return;
        var inFlight = pendingOperations.Where(task => !task.IsCompleted).ToArray();
        if (inFlight.Length > 0)
            await Task.WhenAny(Task.WhenAll(inFlight), Task.Delay(150));
        if (!HasPendingWriteOperations) return;

        beforePrompt?.Invoke();
        var dialogRoot = hostXamlRoot ?? XamlRoot;
        if (dialogRoot == null)
            throw new OperationCanceledException();

        var confirm = new ContentDialog
        {
            XamlRoot = dialogRoot,
            RequestedTheme = ActualTheme,
            Title = L10n.Get("Host_CloseBusyTitle"),
            Content = L10n.Get("Host_CloseBusyMessage"),
            PrimaryButtonText = L10n.Get("Host_CloseBusyConfirm"),
            CloseButtonText = L10n.Get("Host_CloseBusyWait"),
            DefaultButton = ContentDialogButton.Close
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary)
            throw new OperationCanceledException();
    }

    public async Task StopAsync()
    {
        SetImmersive(false);
        overviewView.ExitFullscreen();
        HideSuccessToast();
        DetachAppearance();
        stopping = true;
        pageActive = false;
        processorGraceUntil = 0;
        deviceGraceUntil = 0;
        telemetryGraceTimer.Stop();
        sliceSyncTimer.Stop();
        HideLoadingBar();
        inventoryCts?.Cancel();
        processorCts?.Cancel();
        deviceCts?.Cancel();
        var deviceDrain = Task.WhenAll(deviceTask, activeDeviceSampleTask);
        var drainTask = Task.WhenAll(pendingOperations.Append(processorTask).Append(deviceDrain).Append(inventoryTask).ToArray());
        var dev = deviceTelemetry;
        deviceTelemetry = null;
        var net = networkTelemetry;
        networkTelemetry = null;
        var vmQuery = hostVmQuery;
        hostVmQuery = null;
        await UiEvent.WaitBoundedAsync(drainTask, UiEvent.ShutdownDrainTimeout, nameof(HostPage));
        if (deviceDrain.IsCompleted)
        {
            dev?.Dispose();
            net?.Dispose();
            await UiEvent.DisposeAsyncBounded(vmQuery, $"{nameof(HostPage)}.VmQuery");
        }
        else
        {
            UiEvent.DisposeAfter(deviceDrain, dev, net, vmQuery);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
#if DEBUG
        // The snapshot bridge owns one bounded inventory read and a frozen projection for this page.
        if (IsNetworkSnapshotPage) return;
#endif
        stopping = false;
        pageActive = true;
        SyncSliceTimerState();
        AttachAppearance();
        // Cached pages can miss the appearance event while detached from the window.
        RefreshChildThemes();

        await inventoryTask;
        if (!pageActive || stopping) return;
        if (deferredNotice is { } notice)
        {
            deferredNotice = null;
            ShowSettingsNotice(notice.Text, notice.Severity, notice.Detail);
        }
        await EnsureActiveViewWithRevalidationAsync();
    }, message => ShowSettingsNotice(message));

    private void OnUnloaded(object sender, RoutedEventArgs args)
    {
        overviewView.ExitFullscreen();
        SetImmersive(false);
        DetachAppearance();
        pageActive = false;
        sliceSyncTimer.Stop();
        HideLoadingBar();
        inventoryCts?.Cancel();
        EnsureTelemetryState();
    }

    private async void OnTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (selectingTab) return;
        int index = sender.SelectedIndex();
        if (index < 0 || index > 1)
        {
            SelectTab(activeTabIndex);
            return;
        }
        if (activeTabIndex == index)
        {
            SelectTab(activeTabIndex);
            return;
        }
        if (activeTabIndex == 0 && index != 0)
            overviewView.ExitFullscreen();
        activeTabIndex = index;
        UpdateVisibleTab();
        EnsureTelemetryState(wakeRunning: index == 0);
        await EnsureActiveViewWithRevalidationAsync();
    }, message => ShowSettingsNotice(message));

    private void SelectTab(int index)
    {
        if (index < 0 || index >= PageTabs.Items.Count) return;
        bool previous = selectingTab;
        selectingTab = true;
        try { PageTabs.Select(index); }
        finally { selectingTab = previous; }
    }

    private async void OnOverviewSectionChanged(HostOverviewSection section) => await UiEvent.RunAsync(async () =>
    {
        if (section is HostOverviewSection.Cpu or HostOverviewSection.Memory or HostOverviewSection.Gpu or HostOverviewSection.Npu or HostOverviewSection.Storage or HostOverviewSection.Network)
            Interlocked.Exchange(ref forceNextVmRefresh, 1);
        UpdateVisibleTab();
        EnsureTelemetryState(wakeRunning: true);
        await EnsureActiveViewWithRevalidationAsync();
    }, message => ShowSettingsNotice(message));

    private async Task EnsureActiveViewWithRevalidationAsync()
    {
        bool hadRequired = (RequiredSlicesForActiveView() & ~inventory.LoadedSlices) == HostInventorySlices.None;
        await EnsureRequiredSlicesAsync();
        if (hadRequired && pageActive && windowVisible && !stopping)
            TriggerActiveBackgroundSync();
    }

    internal void ExitFullscreen() => overviewView.ExitFullscreen();

    private void SetImmersive(bool immersive)
    {
        if (isImmersive == immersive) return;
        isImmersive = immersive;
        PageTabsScroll.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        ImmersiveRequested?.Invoke(immersive);
    }

    private async void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        args.Handled = true;
        await RefreshActiveSlicesAsync();
    }, message => ShowSettingsNotice(message));

    private bool IsTextInputFocused()
    {
        if (XamlRoot == null) return false;
        if (FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused) return false;
        for (DependencyObject? cur = focused; cur != null; cur = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(cur))
        {
            if (cur is TextBox or PasswordBox or RichEditBox or NumberBox or AutoSuggestBox)
                return true;
        }
        return false;
    }

    private void Undo_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activeTabIndex != 0 || overviewView.ActiveSection != HostOverviewSection.Network || IsTextInputFocused())
            return;
        if (overviewView.TryInvokeNetworkWireHistory(isRedo: false))
            args.Handled = true;
    }

    private void Redo_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (activeTabIndex != 0 || overviewView.ActiveSection != HostOverviewSection.Network || IsTextInputFocused())
            return;
        if (overviewView.TryInvokeNetworkWireHistory(isRedo: true))
            args.Handled = true;
    }

    private HostInventorySlices RequiredSlicesForActiveView() => activeTabIndex switch
    {
        0 => overviewView.RequiredSlices,
        1 => HostInventorySlices.Environment | HostInventorySlices.Settings,
        _ => HostInventorySlices.None
    };

    private const HostInventorySlices AllPreloadSlices =
        HostInventorySlices.Environment | HostInventorySlices.Compute | HostInventorySlices.Gpu | HostInventorySlices.Storage | HostInventorySlices.Network | HostInventorySlices.Settings;

    private void UpdateVisibleTab()
    {
        overviewView.Visibility = activeTabIndex == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool hasSettings = inventory.HasSlices(HostInventorySlices.Settings);
        if (activeTabIndex == 1 && hasSettings && settingsView == null)
        {
            settingsView = new HostSettingsView();
            settingsView.BindFeedbackHost(this);
            settingsView.InventoryRefreshRequested += RefreshActiveSlicesAsync;
            settingsView.ApplyInventory(inventory);
            TabBodyHost.Children.Add(settingsView);
        }
        if (settingsView != null) settingsView.Visibility = activeTabIndex == 1 && hasSettings ? Visibility.Visible : Visibility.Collapsed;

        bool bodyReady = activeTabIndex switch
        {
            0 => true,
            1 => hasSettings,
            _ => false
        };
        TabBodyHost.Visibility = bodyReady ? Visibility.Visible : Visibility.Collapsed;
    }

    private Task RefreshActiveSlicesAsync()
    {
        var activeSlices = RequiredSlicesForActiveView();
        if (activeSlices == HostInventorySlices.None)
            activeSlices = HostInventorySlices.Environment | HostInventorySlices.Compute;

        if (activeSlices.HasFlag(HostInventorySlices.Network))
            (Application.Current as App)?.InvalidateHostSwitchInventory();

        if (!pageActive || stopping)
        {
            inventory = inventory with { LoadedSlices = inventory.LoadedSlices & ~activeSlices };
            return Task.CompletedTask;
        }

        return EnsureRequiredSlicesAsync(activeSlices, forceRestart: true);
    }

    private void SyncSliceTimerState()
    {
#if DEBUG
        if (IsNetworkSnapshotPage)
        {
            sliceSyncTimer.Stop();
            return;
        }
#endif
        if (pageActive && windowVisible && !stopping)
        {
            if (!sliceSyncTimer.IsEnabled) sliceSyncTimer.Start();
        }
        else
        {
            sliceSyncTimer.Stop();
        }
    }

    private void OnSliceSyncTick()
    {
#if DEBUG
        if (IsNetworkSnapshotPage) return;
#endif
        if (!pageActive || !windowVisible || stopping || inventoryCts != null) return;
        var required = RequiredSlicesForActiveView();
        if (required == HostInventorySlices.None) return;

        if (required.HasFlag(HostInventorySlices.Network))
        {
            if (HasPendingWriteOperations || overviewView.IsNetworkInteractionActive) return;
            StartSliceLoad(HostInventorySlices.Network, showProgress: false, forceRestart: false, backgroundSync: true);
            return;
        }

        if (lastSlowSliceSyncTimestamp != 0 && Stopwatch.GetElapsedTime(lastSlowSliceSyncTimestamp) < SlowSliceSyncInterval)
            return;

        TriggerActiveBackgroundSync();
    }

    private void TriggerActiveBackgroundSync()
    {
        if (!pageActive || !windowVisible || stopping || inventoryCts != null) return;
        var required = RequiredSlicesForActiveView();
        if (required == HostInventorySlices.None) return;
        if (activeTabIndex == 1 && settingsView is { CanAcceptBackgroundRefresh: false })
            required &= ~HostInventorySlices.Settings;
        if (required.HasFlag(HostInventorySlices.Network) && (HasPendingWriteOperations || overviewView.IsNetworkInteractionActive))
            required &= ~HostInventorySlices.Network;
        if (required == HostInventorySlices.None) return;

        if (!required.HasFlag(HostInventorySlices.Network))
            lastSlowSliceSyncTimestamp = Stopwatch.GetTimestamp();

        StartSliceLoad(required, showProgress: false, forceRestart: false, backgroundSync: true);
    }

    private Task EnsureRequiredSlicesAsync(HostInventorySlices? explicitSlices = null, bool showProgress = true, bool forceRestart = false, bool backgroundSync = false)
    {
        if (!pageActive || stopping) return Task.CompletedTask;
        var required = explicitSlices ?? RequiredSlicesForActiveView();
        var missing = explicitSlices ?? (required & ~inventory.LoadedSlices);
        if (missing == HostInventorySlices.None)
        {
            SyncLoadingBarForActiveView();
            UpdateVisibleTab();
            EnsureTelemetryState(wakeRunning: true);
            ScheduleBackgroundPreload();
            return Task.CompletedTask;
        }

        if (!forceRestart && inventoryCts is { IsCancellationRequested: false } && (missing & ~inFlightSlices) == HostInventorySlices.None)
        {
            if (showProgress)
                ScheduleLoadingBar();
            return inventoryTask;
        }

        StartSliceLoad(missing, showProgress, forceRestart, backgroundSync);
        return inventoryTask;
    }

    private void StartSliceLoad(HostInventorySlices missing, bool showProgress, bool forceRestart, bool backgroundSync)
    {
        if (!pageActive || stopping || missing == HostInventorySlices.None) return;
        if (!forceRestart && inventoryCts is { IsCancellationRequested: false } && (missing & ~inFlightSlices) == HostInventorySlices.None)
            return;

        var combined = missing | (inFlightSlices & ~inventory.LoadedSlices);
        inventoryCts?.Cancel();
        var cts = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        inventoryCts = cts;
        inFlightSlices = combined;
        inventoryTask = RunSliceLoadAsync(inventoryTask, cts, combined, showProgress, backgroundSync);
    }

    private void ScheduleBackgroundPreload()
    {
        if (!pageActive || stopping) return;
        var remaining = AllPreloadSlices & ~inventory.LoadedSlices;
        if (inventory.Network is { Ready: false }) remaining &= ~HostInventorySlices.Network;
        if (remaining == HostInventorySlices.None) return;
        if (inventoryCts is { IsCancellationRequested: false }) return;
        StartSliceLoad(remaining, showProgress: false, forceRestart: false, backgroundSync: true);
    }

    private async Task RunSliceLoadAsync(Task previous, CancellationTokenSource cts, HostInventorySlices slicesToLoad, bool showProgress, bool backgroundSync)
    {
        var token = cts.Token;
        bool applied = false;
        try
        {
            try { await previous; }
            catch (OperationCanceledException) { }
            token.ThrowIfCancellationRequested();
            if (!pageActive || stopping) return;

            var remaining = slicesToLoad;
            if (remaining != HostInventorySlices.None)
            {
                if (showProgress && (RequiredSlicesForActiveView() & ~inventory.LoadedSlices) != HostInventorySlices.None)
                    ScheduleLoadingBar();
                var baseSnapshot = inventory;
                var updated = await Task.Run(() => sampler.LoadSlicesAsync(baseSnapshot, remaining, token), token).WaitAsync(token);
                if (backgroundSync && remaining == HostInventorySlices.Network &&
                    baseSnapshot.Network is { Ready: true } && updated.Network is { Ready: false })
                {
                    await Task.Delay(350, token);
                    token.ThrowIfCancellationRequested();
                    if (!pageActive || stopping) return;
                    updated = await Task.Run(() => sampler.LoadSlicesAsync(baseSnapshot, remaining, token), token).WaitAsync(token);
                }
                token.ThrowIfCancellationRequested();
                if (!pageActive || stopping) return;
                inventory = updated;
                if (updated.HasSlices(HostInventorySlices.Environment))
                    HostTelemetrySampler.UpdatePrewarmedEnvironment(updated);
                applied = true;

                bool onlyNetwork = remaining == HostInventorySlices.Network;
                bool networkChanged = remaining.HasFlag(HostInventorySlices.Network) && updated.Network?.SameStructure(baseSnapshot.Network) != true;
                bool changed = !onlyNetwork || networkChanged;
                if (networkChanged)
                    (Application.Current as App)?.InvalidateHostSwitchInventory();
                if (onlyNetwork) overviewView.ApplyNetworkInventory(updated);
                else overviewView.ApplyInventory(updated);
                if (changed)
                {
                    if (!onlyNetwork && updated.HasSlices(HostInventorySlices.Settings))
                    {
                        if (backgroundSync) settingsView?.ApplyBackgroundInventory(updated);
                        else settingsView?.ApplyInventory(updated);
                    }
                }
                if (activeTabIndex == 0 && (remaining & (HostInventorySlices.Gpu | HostInventorySlices.Storage | HostInventorySlices.Network)) != 0)
                    Interlocked.Exchange(ref forceNextVmRefresh, 1);
            }

            SyncLoadingBarForActiveView();
            UpdateVisibleTab();
            EnsureTelemetryState();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (ReferenceEquals(inventoryCts, cts) && pageActive && !stopping)
            {
                if (windowVisible && slicesToLoad.HasFlag(HostInventorySlices.Network))
                {
                    var message = L10n.Get("Host_Net_QueryTimeout");
                    inventory = inventory with { LoadedSlices = inventory.LoadedSlices & ~HostInventorySlices.Network,
                        Network = new([], [], new Dictionary<Guid, VmNetworkUsageEntry>(), message, message) };
                    overviewView.ApplyNetworkInventory(inventory);
                }
                HideLoadingBar();
                UpdateVisibleTab();
            }
        }
        catch (Exception ex)
        {
            if (!pageActive || stopping) return;
            if (ReferenceEquals(inventoryCts, cts))
            {
                HideLoadingBar();
                UpdateVisibleTab();
                if (showProgress)
                    ShowSettingsNotice(CoreMessageResolver.ResolveException(ex), InfoBarSeverity.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(inventoryCts, cts))
            {
                inventoryCts = null;
                inFlightSlices = HostInventorySlices.None;
            }
            cts.Dispose();
            if (applied && pageActive && !stopping)
                ScheduleBackgroundPreload();
        }
    }

    private HostTelemetryScope GetActiveTelemetryScope()
    {
        if (!pageActive || !windowVisible || stopping) return default;
        if (activeTabIndex == 0)
        {
            var scope = overviewView.GetTelemetryScope();
            var neededSlice = overviewView.RequiredSlices;
            if (neededSlice != HostInventorySlices.None && !inventory.HasSlices(neededSlice) && !(neededSlice == HostInventorySlices.Network && inventory.Network != null))
                return default;
            return scope;
        }
        return default;
    }

    private static bool HasDeviceScope(HostTelemetryScope scope) =>
        scope.IncludeDevices || scope.IncludeVmMemory || scope.IncludeVmList || scope.IncludeNetworkRates;

    private HostTelemetryScope GetEffectiveDeviceScope()
    {
        var active = GetActiveTelemetryScope();
        return HasDeviceScope(active) ? active : lastDeviceScope;
    }

    private void SignalWake(ref bool pending, ref TaskCompletionSource? tcs)
    {
        TaskCompletionSource? toComplete;
        lock (telemetryWakeGate)
        {
            pending = true;
            toComplete = tcs;
            tcs = null;
        }
        toComplete?.TrySetResult();
    }

    private async Task WaitHostIntervalOrWakeAsync(bool isProcessor, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task wakeTask;
        lock (telemetryWakeGate)
        {
            if (isProcessor)
            {
                if (processorWakePending) { processorWakePending = false; return; }
                processorWake ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wakeTask = processorWake.Task;
            }
            else
            {
                if (deviceWakePending) { deviceWakePending = false; return; }
                deviceWake ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                wakeTask = deviceWake.Task;
            }
        }

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task delayTask = Task.Delay(SampleInterval, delayCts.Token);
        Task completed = await Task.WhenAny(delayTask, wakeTask);
        if (ReferenceEquals(completed, wakeTask))
        {
            delayCts.Cancel();
            token.ThrowIfCancellationRequested();
            lock (telemetryWakeGate)
            {
                if (isProcessor) processorWakePending = false;
                else deviceWakePending = false;
            }
            return;
        }
        await delayTask;
    }

    private void EnsureTelemetryState(bool wakeRunning = false)
    {
        if (!windowVisible || stopping)
        {
            processorGraceUntil = 0;
            deviceGraceUntil = 0;
            telemetryGraceTimer.Stop();
            processorCts?.Cancel();
            deviceCts?.Cancel();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        long graceTicks = (long)(TelemetryGracePeriod.TotalSeconds * Stopwatch.Frequency);
        var scope = GetActiveTelemetryScope();
        bool needProcessorNow = scope.IncludeProcessor;
        bool needDevicesNow = HasDeviceScope(scope);
        if (needDevicesNow) lastDeviceScope = scope;

        bool procRunning = processorCts is { IsCancellationRequested: false };
        bool wantProcessor = needProcessorNow;
        if (needProcessorNow)
        {
            processorGraceUntil = 0;
        }
        else if (procRunning)
        {
            if (processorGraceUntil == 0) processorGraceUntil = now + graceTicks;
            wantProcessor = now < processorGraceUntil;
        }
        else
        {
            processorGraceUntil = 0;
        }

        bool devRunning = deviceCts is { IsCancellationRequested: false };
        bool wantDevices = needDevicesNow;
        if (needDevicesNow)
        {
            deviceGraceUntil = 0;
        }
        else if (devRunning && HasDeviceScope(lastDeviceScope))
        {
            if (deviceGraceUntil == 0) deviceGraceUntil = now + graceTicks;
            wantDevices = now < deviceGraceUntil;
        }
        else
        {
            deviceGraceUntil = 0;
        }

        if (!wantProcessor)
        {
            processorGraceUntil = 0;
            processorCts?.Cancel();
        }
        else if (!procRunning)
        {
            lock (telemetryWakeGate) processorWakePending = false;
            var cts = new CancellationTokenSource();
            processorCts = cts;
            processorTask = RunProcessorLoopAsync(processorTask, cts);
        }
        else if (wakeRunning && needProcessorNow)
        {
            SignalWake(ref processorWakePending, ref processorWake);
        }

        if (!wantDevices)
        {
            deviceGraceUntil = 0;
            deviceCts?.Cancel();
        }
        else if (!devRunning)
        {
            lock (telemetryWakeGate) deviceWakePending = false;
            var cts = new CancellationTokenSource();
            deviceCts = cts;
            deviceTask = RunDeviceLoopAsync(deviceTask, cts);
        }
        else if (wakeRunning && needDevicesNow)
        {
            SignalWake(ref deviceWakePending, ref deviceWake);
        }

        bool anyGrace = processorGraceUntil > 0 || deviceGraceUntil > 0;
        if (anyGrace && !telemetryGraceTimer.IsEnabled) telemetryGraceTimer.Start();
        else if (!anyGrace && telemetryGraceTimer.IsEnabled) telemetryGraceTimer.Stop();
    }

    private async Task RunProcessorLoopAsync(Task previous, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            Diagnostics.AppDiagnostics.Write("HostMonitor", "ProcessorLoopStarted");
            await SampleProcessorLoopAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Leaving CPU/Memory telemetry ends this sampling loop.
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Host processor loop stopped: {0}", ex);
        }
        finally
        {
            Diagnostics.AppDiagnostics.Write("HostMonitor", "ProcessorLoopStopped");
            if (ReferenceEquals(processorCts, cts)) processorCts = null;
            cts.Dispose();
        }
    }

    private async Task RunDeviceLoopAsync(Task previous, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            await previous;
            token.ThrowIfCancellationRequested();
            Diagnostics.AppDiagnostics.Write("HostMonitor", "DeviceLoopStarted");
            await SampleDeviceLoopAsync(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Leaving device/overview telemetry ends this sampling loop.
            UiEvent.ObserveFault(activeDeviceSampleTask, nameof(HostPage));
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Host device loop stopped: {0}", ex);
        }
        finally
        {
            Diagnostics.AppDiagnostics.Write("HostMonitor", "DeviceLoopStopped");
            if (ReferenceEquals(deviceCts, cts)) deviceCts = null;
            cts.Dispose();
        }
    }

    private async Task SampleProcessorLoopAsync(CancellationToken token)
    {
        // Reading topology and starting ETW are synchronous even when the scheduler probe completes inline.
        var cpuTask = Task.Run(() => AppBackend.Current.Host.CreateCpuThreadMonitorAsync(), token);
        IHostCpuThreadMonitor? cpu = null;
        Task? sampleTask = null;
        try
        {
            cpu = await cpuTask.WaitAsync(token);
            var warmup = Stopwatch.StartNew();
            do
            {
                var currentSampleTask = Task.Run(() => HostTelemetrySampler.SampleProcessorAndMemory(cpu), token);
                sampleTask = currentSampleTask;
                var sample = await currentSampleTask.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (!stopping) overviewView.ApplyProcessorAndMemory(sample);
                if (sample.CpuReport?.Sample.State == ExHyperV.Models.PerformanceSampleState.WarmingUp &&
                    warmup.Elapsed < SampleInterval)
                {
                    await Task.Delay(150, token);
                    continue;
                }
                await WaitHostIntervalOrWakeAsync(isProcessor: true, token);
            } while (!token.IsCancellationRequested);
        }
        finally
        {
            if (cpu != null)
            {
                if (sampleTask == null || sampleTask.IsCompleted)
                    await UiEvent.DisposeAsyncBounded(cpu, "HostCpu");
                else
                    UiEvent.DisposeAfter(sampleTask, cpu);
            }
            else if (!cpuTask.IsCompleted)
            {
                UiEvent.DisposeResultAfter(cpuTask);
            }
        }
    }

    private async Task SampleDeviceLoopAsync(CancellationToken token)
    {
        // Cancellation can end the previous loop while its sample still owns the services.
        await activeDeviceSampleTask.WaitAsync(token).ConfigureAwait(
            ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        token.ThrowIfCancellationRequested();
        var devices = deviceTelemetry ??= AppBackend.Current.Host.CreateDeviceTelemetry();
        var network = networkTelemetry ??= AppBackend.Current.Host.CreateNetworkTelemetry();
        var vmQuery = hostVmQuery ??= AppBackend.Current.Query.CreateScope();
        int tick = 0;
        while (!token.IsCancellationRequested)
        {
            if (inventory is { } currentInv)
            {
                var scope = GetEffectiveDeviceScope();
                if (HasDeviceScope(scope))
                {
                    bool forced = Interlocked.Exchange(ref forceNextVmRefresh, 0) != 0;
                    bool refreshVms = forced || (tick++ % 2 == 0);
                    var sample = await StartDeviceSample(() => HostTelemetrySampler.SampleDevicesAsync(currentInv, devices, network, scope, refreshVms, token, vmQuery), token).WaitAsync(token);
                    token.ThrowIfCancellationRequested();
                    if (!stopping && ReferenceEquals(currentInv, inventory))
                    {
                        overviewView.ApplyDeviceSample(sample);
                    }
                }
            }
            await WaitHostIntervalOrWakeAsync(isProcessor: false, token);
        }
    }

    private Task<HostLiveSample> StartDeviceSample(Func<Task<HostLiveSample>> sample, CancellationToken token)
    {
        var work = Task.Run(sample, token);
        activeDeviceSampleTask = work;
        return work;
    }

    private void SyncLoadingBarForActiveView()
    {
#if DEBUG
        if (IsNetworkSnapshotPage)
        {
            HideLoadingBar();
            return;
        }
#endif
        if (!pageActive || stopping)
        {
            HideLoadingBar();
            return;
        }
        bool ready = activeTabIndex switch
        {
            0 => overviewView.IsActiveSectionReady,
            1 => inventory.HasSlices(HostInventorySlices.Settings),
            _ => true
        };
        if (ready) HideLoadingBar();
        else ScheduleLoadingBar();
    }

    private void ScheduleLoadingBar()
    {
        if (loadingBarPending || LoadingBar.Visibility == Visibility.Visible) return;
        loadingBarPending = true;
        loadingBarDelayTimer.Start();
    }

    private void HideLoadingBar()
    {
        loadingBarPending = false;
        loadingBarDelayTimer.Stop();
        LoadingBar.IsIndeterminate = false;
        LoadingBar.Visibility = Visibility.Collapsed;
    }

    private void RefreshChildThemes()
    {
        if (TabBodyHost.RequestedTheme != ActualTheme) TabBodyHost.RequestedTheme = ActualTheme;
        overviewView.RefreshTheme();
        settingsView?.RefreshTheme();
    }

    private void AttachAppearance()
    {
        if (appearanceHooked) return;
        if (Application.Current is App { Appearance: { } appearance })
        {
            appearance.Changed += OnAppearanceChanged;
            appearanceHooked = true;
        }
    }

    private void DetachAppearance()
    {
        if (!appearanceHooked) return;
        if (Application.Current is App { Appearance: { } appearance })
            appearance.Changed -= OnAppearanceChanged;
        appearanceHooked = false;
    }

    private void OnAppearanceChanged(object? sender, EventArgs args)
    {
        DispatcherQueue?.TryEnqueue(() =>
        {
            if (!pageActive || stopping) return;
            RefreshChildThemes();
        });
    }

    // IDashboardFeedbackHost implementation
    public bool HasSettingsError => deferredNotice?.Severity == InfoBarSeverity.Error ||
        (HostNoticeBanner.IsOpen && HostNoticeBanner.Severity == InfoBarSeverity.Error);

    private void ClearSettingsError()
    {
        if (!HasSettingsError) return;
        if (deferredNotice?.Severity == InfoBarSeverity.Error) deferredNotice = null;
        HostNoticeBanner.Clear(NoticePriority.Error);
    }

    public void ShowSuccessToast(string? text = null)
    {
        if (!pageActive || stopping || HasSettingsError) return;
        HostNoticeBanner.ShowSuccess(text);
    }

    public void HideSuccessToast() => HostNoticeBanner.HideSuccess();

    public void ShowSettingsNotice(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, string? detail = null)
    {
        if (!pageActive || stopping) { deferredNotice = (text, severity, detail); return; }
        HideSuccessToast();
        HostNoticeBanner.Show(text, severity, detail);
    }

    public void ClearSettingsNotice()
    {
        deferredNotice = null;
        HostNoticeBanner.Hide();
    }

}
