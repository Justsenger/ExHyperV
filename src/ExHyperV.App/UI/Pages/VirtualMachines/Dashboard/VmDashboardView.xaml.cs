using ExHyperV.App.Backend;
using System.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Processor;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView : UserControl, IDashboardFeedbackHost
{
    private CancellationTokenSource? cancellation;
    private readonly HashSet<CancellationTokenSource> activeSources = [];
    private bool stopped;
    private bool windowVisible = true;
    private bool pageAttached = true;
    private long overviewHiddenSinceTimestamp;
    private readonly object visibilityGate = new();
    private TaskCompletionSource? resumeWait;
    private readonly object pollWakeGate = new();
    private TaskCompletionSource? pollWake;
    private bool pollWakePending;
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? graceStopTimer;
    private IVmQueryScope? sharedQuery;
    private static readonly TimeSpan ConfigurationRevalidateInterval = TimeSpan.FromSeconds(15);
    private bool forceNextConfigRevalidate;

    internal void NotifyWindowFocused()
    {
        if (stopped || !pageAttached || !windowVisible || current == null) return;
        forceNextConfigRevalidate = true;
        WakeMetricPoll();
        RevalidateActiveSettingsView(fromFocus: true);
    }

    internal void SetWindowVisible(bool visible)
    {
        TaskCompletionSource? toComplete = null;
        lock (visibilityGate)
        {
            if (windowVisible == visible) return;
            windowVisible = visible;
            if (visible)
            {
                toComplete = resumeWait;
                resumeWait = null;
            }
            else
            {
                resumeWait ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
        }
        toComplete?.TrySetResult();
        if (visible)
        {
            WakeMetricPoll();
        }
        else
        {
            FreezeUptimeClock();
            HidePreviewHover();
        }
    }

    private void MarkOverviewHidden()
    {
        if (overviewHiddenSinceTimestamp == 0)
            overviewHiddenSinceTimestamp = Stopwatch.GetTimestamp();
    }

    private void MarkOverviewVisible()
    {
        overviewHiddenSinceTimestamp = 0;
        RedrawOverviewCharts();
        WakeMetricPoll();
    }

    private bool ShouldCollectOverviewMetrics()
    {
        if (stateVerified && state == VmState.PoweredOff) return false;
        if (activeTopKey == "overview") return true;
        long hiddenAt = overviewHiddenSinceTimestamp;
        return hiddenAt == 0 || Stopwatch.GetElapsedTime(hiddenAt) < BackgroundMetricGrace;
    }

    private void WakeMetricPoll()
    {
        TaskCompletionSource? toComplete;
        lock (pollWakeGate)
        {
            pollWakePending = true;
            toComplete = pollWake;
            pollWake = null;
        }
        toComplete?.TrySetResult();
    }

    private async Task<long> WaitForNextMetricPollAsync(long previousDeadline, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        Task wakeTask;
        lock (pollWakeGate)
        {
            if (pollWakePending)
            {
                pollWakePending = false;
                return Stopwatch.GetTimestamp();
            }
            pollWake ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            wakeTask = pollWake.Task;
        }

        long period = (long)(MetricInterval.TotalSeconds * Stopwatch.Frequency);
        long next = previousDeadline + period;
        long now = Stopwatch.GetTimestamp();
        if (next <= now) next += ((now - next) / period + 1) * period;

        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task delayTask = Task.Delay(Stopwatch.GetElapsedTime(now, next), delayCts.Token);
        Task completed = await Task.WhenAny(delayTask, wakeTask);
        if (ReferenceEquals(completed, wakeTask))
        {
            delayCts.Cancel();
            token.ThrowIfCancellationRequested();
            lock (pollWakeGate) pollWakePending = false;
            return Stopwatch.GetTimestamp();
        }

        await delayTask;
        return next;
    }

    private void CancelGraceStopTimer() => graceStopTimer?.Stop();

    internal void PauseWithGrace()
    {
        StopDeviceAccess();
        HidePreviewHover();
        pageAttached = false;
        SaveCurrentTelemetryHistory();
        if (stopped || cancellation is not { IsCancellationRequested: false }) return;
        if (graceStopTimer == null)
        {
            graceStopTimer = DispatcherQueue.CreateTimer();
            graceStopTimer.IsRepeating = false;
            graceStopTimer.Interval = BackgroundMetricGrace;
            graceStopTimer.Tick += (_, _) =>
            {
                if (!pageAttached && !stopped)
                    Stop();
            };
        }
        graceStopTimer.Stop();
        graceStopTimer.Start();
    }

    internal void ResumeMonitoring(Guid id)
    {
        CancelGraceStopTimer();
        pageAttached = true;
        if (stopped) return;
        if (current?.Id == id && cancellation is { IsCancellationRequested: false })
        {
            RedrawOverviewCharts();
            if (stateVerified && state == VmState.Running && Stopwatch.GetTimestamp() < uptimeExpires && !uptimeTimer.IsRunning)
                uptimeTimer.Start();
            WakeMetricPoll();
            return;
        }
        StartMonitoring(id);
    }

    private async Task<bool> WaitWhileHiddenAsync(CancellationToken token)
    {
        bool waited = false;
        while (true)
        {
            Task? pending;
            lock (visibilityGate)
            {
                if (windowVisible) return waited;
                resumeWait ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pending = resumeWait.Task;
            }
            waited = true;
            await pending.WaitAsync(token);
        }
    }
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private readonly Dictionary<int, VmUsageChart> charts = new();
    private readonly List<Task> work = new();

    private Task TrackDashboardWork(Task task)
    {
        work.RemoveAll(t => t.IsCompleted);
        work.Add(task);
        return task;
    }
    private readonly VmUsageChart memoryChart = new(L10n.Get("Overview_MemoryUsageTrend"), VmUsageChartKind.Memory, chartHeight: 148);
    private bool? hasGpu;
    private bool? gpuDriverBound;
    private VmListItem? current;
    private VmState? state;
    private Guid? activePowerVmId;
    private VmPowerAction? activePowerAction;
    private long powerGeneration;
    private ContentDialog? _activeConfirmationDialog;
    private XamlRoot? windowRoot;
    private bool IsPowerPending => activePowerVmId == current?.Id && current != null;

    private bool CanRunPower(VmPowerAction action) =>
        !IsPowerPending || (activePowerAction != VmPowerAction.TurnOff
            && action != activePowerAction
            && action is VmPowerAction.TurnOff or VmPowerAction.Restart);
    private bool stateVerified;
    private bool transientServiceBanner;
    private VmInfoCache? cache;
    private VmQueryRow? displayedConfiguration;
    public Task PendingWork { get; private set; } = Task.CompletedTask;
    public Task PowerWork { get; private set; } = Task.CompletedTask;

    private static readonly VmQueryField[] OverviewFields = [
        VmProcessorFields.Count, VmProcessorFields.ExposeVirtualizationExtensions, VmProcessorFields.SmtMode,
        VmMemoryFields.Startup, VmMemoryFields.DynamicMemoryEnabled, VmMemoryFields.Minimum, VmMemoryFields.Maximum,
        VmMetadataFields.Key, VmMetadataFields.Value];

    internal static readonly VmQueryField[] ConfigurationFields = [
        VmIdentityFields.Name, VmIdentityFields.State, VmIdentityFields.Uptime, VmIdentityFields.Generation,
        VmIdentityFields.ConfigurationVersion, VmIdentityFields.ConfigurationFilePath, .. OverviewFields,
        VmStorageFields.Path, VmStorageFields.DriveType, VmStorageFields.DiskType, VmStorageFields.VirtualDiskType,
        VmStorageFields.ParentPath, VmStorageFields.DiffDepth, VmStorageFields.BasePath,
        VmStorageFields.CapacityBytes, VmStorageFields.FileSizeBytes, VmStorageFields.DiskModel,
        VmStorageFields.ControllerType, VmStorageFields.ControllerNumber, VmStorageFields.ControllerLocation, VmStorageFields.DiskNumber,
        VmNetworkFields.Name, VmNetworkFields.SwitchName, VmNetworkFields.MacAddress, VmNetworkFields.IpAddresses, VmNetworkFields.IsConnected,
        VmGpuFields.Name, VmGpuFields.Manu, VmGpuFields.Vendor, VmGpuFields.DriverVersion, VmGpuFields.MemoryBytes, VmGpuFields.SharedSystemMemoryBytes, VmGpuFields.HostDeviceInstanceId, VmGpuFields.DeviceKind];

    private static readonly VmQueryField[] IdentityFields = [VmIdentityFields.State, VmIdentityFields.Uptime];
    private static readonly VmQueryField[] FirstSampleFields = [
        .. IdentityFields, VmIdentityFields.Generation, VmIdentityFields.ConfigurationVersion,
        VmProcessorFields.Count, VmProcessorFields.ExposeVirtualizationExtensions, VmProcessorFields.SmtMode,
        VmMemoryFields.Startup, VmMemoryFields.DynamicMemoryEnabled, VmMemoryFields.Minimum, VmMemoryFields.Maximum,
        VmMemoryFields.AssignedMiB,
        // Enough to identify each resource without reading VHD chains, IPs or driver metadata.
        VmStorageFields.Path, VmStorageFields.DriveType, VmStorageFields.DiskType,
        VmNetworkFields.Name, VmNetworkFields.SwitchName, VmNetworkFields.IsConnected,
        VmGpuFields.Name, VmGpuFields.DeviceKind];

    private static readonly VmQueryField[] FastMetricFields = [
        VmIdentityFields.State, VmIdentityFields.Uptime, VmProcessorFields.UsagePercent,
        VmProcessorMetricFields.Index, VmProcessorMetricFields.UsagePercent,
        VmMemoryFields.AssignedMiB, VmMemoryFields.AvailablePercent, VmMemoryFields.PressurePercent, VmMemoryFields.DemandMiB, VmMemoryFields.SmartPagingMiB,
        VmStorageFields.ReadBytesPerSecond, VmStorageFields.WriteBytesPerSecond,
        VmNetworkFields.SendBytesPerSecond, VmNetworkFields.ReceiveBytesPerSecond];
    private static readonly VmQueryField[] FastNetworkMetricFields = [.. FastMetricFields, VmNetworkFields.IpAddresses];
    private static readonly VmQueryField[] GpuMetricFields = [
        VmGpuPerformanceFields.Gpu3d, VmGpuPerformanceFields.GpuCopy, VmGpuPerformanceFields.GpuEncode, VmGpuPerformanceFields.GpuDecode, VmGpuPerformanceFields.GpuCompute, VmGpuPerformanceFields.HasGpuEngineInstance,
        VmGpuPerformanceFields.DedicatedMemoryUsedBytes, VmGpuPerformanceFields.SharedMemoryUsedBytes, VmGpuPerformanceFields.LocalMemoryUsedBytes,
        VmGpuPerformanceFields.AdapterGpu3d, VmGpuPerformanceFields.AdapterGpuCopy, VmGpuPerformanceFields.AdapterGpuEncode, VmGpuPerformanceFields.AdapterGpuDecode, VmGpuPerformanceFields.AdapterGpuCompute, VmGpuPerformanceFields.AdapterHasEngineInstance,
        VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes, VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes, VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes];
    private static readonly VmQueryField[] GpuOnlyMetricFields = [.. IdentityFields, .. GpuMetricFields];
    private static readonly VmQueryField[] MetricFields = [.. FastMetricFields, .. GpuMetricFields];
    private static readonly VmQueryField[] NetworkMetricFields = [.. MetricFields, VmNetworkFields.IpAddresses];

    private static bool IsGpuWarmingUp(VmQueryRow sample)
    {
        if (sample.Get(VmGpuPerformanceFields.Gpu3d).State == VmQueryValueState.WarmingUp
            || sample.Get(VmGpuPerformanceFields.GpuCompute).State == VmQueryValueState.WarmingUp)
            return true;
        foreach (var adapter in sample.GetCollection(VmQueryCollection.GpuAssignments).Rows)
        {
            if (adapter.Get(VmGpuPerformanceFields.AdapterGpu3d).State == VmQueryValueState.WarmingUp
                || adapter.Get(VmGpuPerformanceFields.AdapterGpuCompute).State == VmQueryValueState.WarmingUp)
                return true;
        }
        return false;
    }

    public VmDashboardView()
    {
        InitializeComponent();
        GenerationIconHost.Content = AppVectorIcons.CreateGenerationIcon(16);
        OverviewRailScroll.AttachScrollbarClearance(bottomSpacing: 0);
        OverviewDetailScroll.AttachScrollbarClearance(bottomSpacing: 0);
        ApplyLocalization();
        InitializeUptimeClock();
        InitializePreviewHover();
        InitializeNavigation();
        InitializeOverview();
        InitializeGpuCharts();
        Loaded += (_, _) =>
        {
            // The settings route detaches this page before language changes and exit.
            windowRoot = XamlRoot;
            CancelGraceStopTimer();
            pageAttached = true;
            AttachAppearanceEvents();
            if (deviceAccess == null && activeTopKey == "devices" && current != null) BeginDeviceAccess(current);
            UpdateOverviewTheme();
            RedrawOverviewCharts();
        };
        ActualThemeChanged += (_, _) =>
        {
            UpdateDeviceTheme();
            UpdateOverviewTheme();
        };
        Unloaded += (_, _) =>
        {
            DetachAppearanceEvents();
            PauseWithGrace();
        };
    }

    internal async Task PrepareCloseAsync()
    {
        ++selectionVersion;
        if (!await ConfirmLeaveUnsavedDraftAsync())
            throw new OperationCanceledException();
        if (stopSettings != null || closingSettings is { IsCompleted: false })
            await CloseSettings();
    }

    public void Stop()
    {
        // A background monitoring timeout must not dismiss a draft prompt on the settings route.
        if (pageAttached || stopped || activeUnsavedPrompt == null) _activeConfirmationDialog?.Hide();
        CancelGraceStopTimer();
        SaveCurrentTelemetryHistory();
        StopDeviceAccess();
        FreezeUptimeClock();
        HidePreviewHover();
        cancellation?.Cancel();
        foreach (var source in activeSources.ToArray())
            source.Cancel();
    }

    public async Task StopAsync()
    {
        ++powerGeneration;
        ++selectionVersion;
        if (activePowerVmId is { } prevPowerVmId)
            ConsoleWindow.NotifyExternalPowerAction(prevPowerVmId, null);
        activePowerVmId = null;
        activePowerAction = null;
        await CloseSettings();
        stopped = true;
        Stop();
        var drainTask = Task.WhenAll(work.Concat(settingsWork).ToArray());
        var query = sharedQuery;
        sharedQuery = null;
        await UiEvent.WaitBoundedAsync(drainTask, UiEvent.ShutdownDrainTimeout, nameof(VmDashboardView));
        if (drainTask.IsCompleted)
            await UiEvent.DisposeAsyncBounded(query, $"{nameof(VmDashboardView)}.VmQuery");
        else
            UiEvent.DisposeAfter(drainTask, query);
        telemetryHistory.Clear();
    }

    internal event Action<bool>? ImmersiveRequested;
    internal event Action<Guid>? VmRemoved;
    private bool settingsImmersive;

    public VmListItem? SelectedVm => current;
    private int selectionVersion;

    public async Task<bool> SelectAsync(VmListItem? vm)
    {
        if (stopped) return false;
        int version = ++selectionVersion;
        int pageIndex = Math.Max(0, Array.IndexOf(topTabKeys, activeTopKey));
        int sectionIndex = SettingsNavigation.SelectedIndex;
        string deviceSub = activeDeviceSubKey;
        string advSub = activeAdvancedSubKey;
        if (!await ConfirmLeaveUnsavedDraftAsync() || version != selectionVersion) return false;
        if (!await TryCloseSettingsAsync()) return false;
        if (stopped) return false;
        if (version == selectionVersion)
        {
            Select(vm);
            if (vm != null && pageIndex > 0 && pageIndex < topTabKeys.Length)
            {
                string key = topTabKeys[pageIndex];
                OpenTopTab(key, key == "devices" ? deviceSub : key == "advanced" ? advSub : null);
                if (sectionedSettings != null && SettingsNavigation.Items.Count > 0)
                {
                    int restored = Math.Clamp(sectionIndex, 0, SettingsNavigation.Items.Count - 1);
                    selectingSettings = true;
                    try { SettingsNavigation.SelectedIndex = restored; }
                    finally { selectingSettings = false; }
                    sectionedSettings.ShowSection(restored);
                }
            }
            else
            {
                activeTopKey = "overview";
                overviewHiddenSinceTimestamp = 0;
                SelectTab(0);
            }
        }
        return true;
    }

    private void Select(VmListItem? vm)
    {
        Stop();
        if (stopped) return;
        if (current != null) current.PropertyChanged -= OnSelectedVmChanged;
        current = vm;
        if (current != null) current.PropertyChanged += OnSelectedVmChanged;
        state = vm?.PowerState;
        stateVerified = false;
        displayedConfiguration = null;
        ClearNetworkAddresses();
        Body.Visibility = vm == null ? Visibility.Collapsed : Visibility.Visible;
        if (vm == null)
        {
            PowerMenu.Visibility = Visibility.Collapsed;
            PowerMenu.IsEnabled = false;
            return;
        }

        VmName.Text = vm.Name;
        StateText.Text = vm.State;
        UptimeText.Text = vm.Uptime;
        ToolTipService.SetToolTip(VmName, vm.Id.ToString());
        OsText.Text = VersionText.Text = "";
        GuidText.Text = vm.Id.ToString("D").ToUpperInvariant();
        ToolTipService.SetToolTip(GuidBadgeButton, GuidText.Text);
        GenerationPanel.Visibility = Visibility.Collapsed;
        VersionPanel.Visibility = Visibility.Collapsed;
        hasGpu = gpuDriverBound = null;
        GpuCharts.Visibility = Visibility.Collapsed;
        lastPowerAppearance = null;
        lastMemoryKvState = null;
        ClearPreviewSignal();
        if (vm.OsIconName is { } knownOs) ApplyOperatingSystem(knownOs);
        else OsImage.Source = null;
        ShowVmArtwork(vm.IsRunning);
        transientServiceBanner = false;
        HideSuccessToast();
        SetPageTabsTrailingAction(null);
        DashboardNoticeBanner.Hide();
        SettingsNoticeSource.Hide();
        OverviewPane.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Visible;
        PowerButton.Visibility = Visibility.Visible;
        UpdatePowerAppearance();

        charts.Clear();
        CoreCharts.Children.Clear();
        diskRates.Clear();
        networkRates.Clear();
        ClearAllGpuCharts();
        ResetDeviceSelection();
        ResetOverviewTelemetry();
        memoryChart.Clear();

        pendingHistoryRestoreVmId = null;
        if (cache?.GetSnapshot(vm.Id) is { } cached)
        {
            ShowConfiguration(cached);
            if (vm.IsRunning) TryRestoreTelemetryHistory(vm.Id);
            LoadingBar.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (vm.IsRunning) pendingHistoryRestoreVmId = vm.Id;
            RebuildOverviewRail();
        }

        StartMonitoring(vm.Id);
    }

    internal void StartMonitoring(Guid id)
    {
        Stop();
        if (stopped) return;
        lock (pollWakeGate) pollWakePending = false;
        var source = new CancellationTokenSource();
        activeSources.Add(source);
        cancellation = source;
        PendingWork = RunAsync(id, source);
        work.RemoveAll(task => task.IsCompleted);
        work.Add(PendingWork);
    }

    private void OnSelectedVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (current == null) return;
        if (args.PropertyName == nameof(VmListItem.Name))
            VmName.Text = current.Name;
        else if (args.PropertyName == nameof(VmListItem.PowerState) && !stateVerified && state != current.PowerState)
        {
            state = current.PowerState;
            StateText.Text = current.State;
            ShowVmArtwork(current.IsRunning);
            UpdatePowerAppearance();
        }
    }

    private async Task LoadFirstConfigurationAsync(Guid id, long started, CancellationToken token)
    {
        int? revision = cache?.GetRevision(id);
        BackendResult<VmQueryResult> first;
        try
        {
            var scope = AppBackend.Current.Query.CreateScope();
            var read = Task.Run(() => scope.QueryAsync(new VmQueryRequest(FirstSampleFields, (Guid[])[id]), token), token);
            try { first = await read.WaitAsync(token); }
            finally { UiEvent.DisposeAfter(read, scope); }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception ex)
        {
            // Only the complete configuration read owns the error banner.
            ExHyperV.App.Diagnostics.AppDiagnostics.Write("Dashboard", "FirstConfigurationFailed", ex.GetType().Name);
            return;
        }
        if (token.IsCancellationRequested || current?.Id != id || displayedConfiguration != null ||
            cache?.GetRevision(id) != revision || !first.HasData ||
            first.Data!.VirtualMachines.FirstOrDefault() is not { } basic) return;

        if (!stateVerified) ShowIdentity(basic, live: true, queryElapsed: Stopwatch.GetElapsedTime(started));
        ShowProcessorAndMemory(basic);
        ShowDevices(basic, preview: true);
        ExHyperV.App.Diagnostics.AppDiagnostics.Write("Dashboard", "FirstConfiguration",
            $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} disks={diskEntries.Count} networks={networkEntries.Count} gpus={gpuEntries.Count}");
        if (stateVerified && state is VmState.PoweredOff or VmState.Saved or VmState.Suspended) SetOverviewInactive();
    }

    private async Task RunAsync(Guid id, CancellationTokenSource source)
    {
        var token = source.Token;
        bool acquired = false;
        Task firstWork = Task.CompletedTask;
        Task detailWork = Task.CompletedTask;
        Task previewWork = Task.CompletedTask;
        IDisposable? warmupSubscription = null;
        bool previewStarted = false;
        void StartPreviewIfRunning()
        {
            if (previewStarted || token.IsCancellationRequested || current?.Id != id ||
                !stateVerified || state != VmState.Running) return;
            previewStarted = true;
            previewWork = RunPreviewAsync(id, source);
        }

        try
        {
            long started = Stopwatch.GetTimestamp();
            if (displayedConfiguration == null)
            {
                firstWork = LoadFirstConfigurationAsync(id, started, token);
                UiEvent.ObserveFault(firstWork, "DashboardFirstConfiguration");
            }
            detailWork = LoadDeviceConfigurationAsync(id, started, token);
            await queryGate.WaitAsync(token);
            acquired = true;
            var query = sharedQuery ??= AppBackend.Current.Query.CreateScope();
            long nextPoll = Stopwatch.GetTimestamp();
            long lastConfigCheck = started;
            long lastDiskFileSizePoll = 0;
            int consecutiveServiceMisses = 0;
            int consecutiveEmptyVmList = 0;
            bool firstMetricsLogged = false;
            bool firstGpuMetricsLogged = false;
            bool gpuWarmupRetry = false;
            int gpuWarmupRetries = 0;
            if (!PerfCounterWarmup.IsReady)
                warmupSubscription = PerfCounterWarmup.SubscribeReady(WakeMetricPoll);
            while (!token.IsCancellationRequested)
            {
                if (await WaitWhileHiddenAsync(token))
                    nextPoll = Stopwatch.GetTimestamp();
                long queryStarted = Stopwatch.GetTimestamp();
                bool isGpuRetry = gpuWarmupRetry;
                gpuWarmupRetry = false;
                bool collectMetrics = ShouldCollectOverviewMetrics();
                bool includeGpu = false;
                VmQueryField[] fields;
                if (!collectMetrics)
                {
                    isGpuRetry = false;
                    fields = IdentityFields;
                }
                else if (isGpuRetry && hasGpu != false && PerfCounterWarmup.IsReady)
                {
                    includeGpu = true;
                    fields = GpuOnlyMetricFields;
                }
                else
                {
                    isGpuRetry = false;
                    if (hasGpu != false) PerfCounterWarmup.Start();
                    includeGpu = hasGpu != false && PerfCounterWarmup.IsReady;
                    // Addresses only appear in the network details. Asking the guest for
                    // them on every CPU or GPU chart update also wakes its management service.
                    bool includeIp = pageAttached && activeTopKey == "overview" && selectedOverviewKey.StartsWith("net:", StringComparison.Ordinal);
                    fields = includeGpu
                        ? (includeIp ? NetworkMetricFields : MetricFields)
                        : (includeIp ? FastNetworkMetricFields : FastMetricFields);
                }
                (string Key, string Path)[] diskSizeTargets = [];
                if (pageAttached && activeTopKey == "overview" && !isGpuRetry &&
                    (lastDiskFileSizePoll == 0 || Stopwatch.GetElapsedTime(lastDiskFileSizePoll).TotalSeconds >= 5))
                {
                    diskSizeTargets = SnapshotPollableDiskPaths();
                    if (diskSizeTargets.Length > 0)
                        lastDiskFileSizePoll = queryStarted;
                }
                var sampleTask = Task.Run(async () =>
                {
                    var sampleResult = await query.QueryAsync(new VmQueryRequest(fields, (Guid[])[id]), token);
                    var observedSizes = diskSizeTargets.Length > 0 ? ReadDiskFileSizes(diskSizeTargets) : null;
                    return (sampleResult, observedSizes);
                }, token);
                using var sampleCancelReg = token.Register(() => UiEvent.ObserveFault(sampleTask, "DashboardSample"));
                // Capture can start as soon as configuration confirms the VM is running,
                // even while the first performance counters are still warming up.
                if (!firstWork.IsCompleted && !detailWork.IsCompleted)
                    await Task.WhenAny(firstWork, detailWork).WaitAsync(token);
                StartPreviewIfRunning();
                var (metrics, diskSizes) = await sampleTask.WaitAsync(token);
                var queryElapsed = Stopwatch.GetElapsedTime(queryStarted);
                token.ThrowIfCancellationRequested();
                if (diskSizes is { Count: > 0 } && current?.Id == id)
                    ApplyDiskFileSizes(diskSizes);
                if (metrics.HasData && metrics.Data!.VirtualMachines.Count == 0)
                {
                    if (Settings.VmSettingsView.HasActiveSettingsWrite || ++consecutiveEmptyVmList < 2)
                    {
                        nextPoll = await WaitForNextMetricPollAsync(nextPoll, token);
                        continue;
                    }
                    if (await ConfirmVmRemovalAsync(id, token))
                    {
                        NotifyVmRemoved(id);
                        return;
                    }
                    consecutiveEmptyVmList = 0;
                    nextPoll = await WaitForNextMetricPollAsync(nextPoll, token);
                    continue;
                }
                bool retryGpuWarmup = false;
                if (metrics.HasData && metrics.Data!.VirtualMachines.FirstOrDefault() is { } sample)
                {
                    consecutiveServiceMisses = 0;
                    consecutiveEmptyVmList = 0;
                    if (transientServiceBanner)
                    {
                        transientServiceBanner = false;
                        DashboardNoticeBanner.Clear(NoticePriority.Warning);
                        forceNextConfigRevalidate = true;
                    }
                    ShowIdentity(sample, live: true, queryElapsed: queryElapsed);
                    if (stateVerified && state == VmState.Running)
                    {
                        if (isGpuRetry)
                        {
                            UpdateGpuCharts(sample);
                            telemetryDirty = true;
                        }
                        else if (fields != IdentityFields)
                        {
                            UpdateOverviewLiveMetrics(sample, includeGpu);
                            if (!firstMetricsLogged)
                            {
                                firstMetricsLogged = true;
                                ExHyperV.App.Diagnostics.AppDiagnostics.Write("Dashboard", "FirstMetrics",
                                    $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} gpuIncluded={includeGpu}");
                            }
                        }
                        if (includeGpu)
                        {
                            if (IsGpuWarmingUp(sample))
                            {
                                if (gpuWarmupRetries < 2)
                                {
                                    gpuWarmupRetries++;
                                    retryGpuWarmup = true;
                                }
                            }
                            else
                            {
                                gpuWarmupRetries = 0;
                                if (!firstGpuMetricsLogged)
                                {
                                    firstGpuMetricsLogged = true;
                                    ExHyperV.App.Diagnostics.AppDiagnostics.Write("Dashboard", "FirstGpuMetrics",
                                        $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
                                }
                            }
                        }
                    }
                    else if (stateVerified && state is (VmState.PoweredOff or VmState.Saved or VmState.FastSaved or VmState.Suspended or VmState.Hibernated))
                    {
                        gpuWarmupRetries = 0;
                        InvalidateTelemetryHistory(id);
                        if (activeTopKey == "overview") SetOverviewInactive();
                    }
                }
                else if (!metrics.HasData)
                {
                    consecutiveEmptyVmList = 0;
                    bool serviceUnavailable = CoreMessageResolver.IsServiceUnavailable(metrics.Code, metrics.ErrorSource, metrics.Exception);
                    if (serviceUnavailable) forceNextConfigRevalidate = true;
                    if (serviceUnavailable && Settings.VmSettingsView.HasActiveSettingsWrite)
                    {
                        consecutiveServiceMisses = 0;
                    }
                    else if (serviceUnavailable && ++consecutiveServiceMisses < 2)
                    {
                        // 单次瞬断先静默重连一次。
                    }
                    else
                    {
                        FreezeUptimeClock();
                        stateVerified = false;
                        lastPowerAppearance = null;
                        PowerButton.IsEnabled = PowerMenu.IsEnabled = false;
                        transientServiceBanner = serviceUnavailable;
                        ShowError(CoreMessageResolver.ResolveError(metrics),
                            serviceUnavailable ? InfoBarSeverity.Warning : InfoBarSeverity.Error);
                    }
                }
                StartPreviewIfRunning();
                if (retryGpuWarmup)
                {
                    gpuWarmupRetry = true;
                    await Task.Delay(GpuWarmupInterval, token);
                    continue;
                }
                bool shouldCheckConfig = forceNextConfigRevalidate ||
                    Stopwatch.GetElapsedTime(lastConfigCheck) >= ConfigurationRevalidateInterval;
                if (shouldCheckConfig && metrics.HasData && pageAttached && windowVisible && !IsPowerPending &&
                    !Settings.VmSettingsView.HasActiveSettingsWrite && detailWork.IsCompleted)
                {
                    bool fromExplicitTrigger = forceNextConfigRevalidate;
                    forceNextConfigRevalidate = false;
                    lastConfigCheck = Stopwatch.GetTimestamp();
                    await RevalidateConfigurationSilentAsync(id, query, token);
                    if (!fromExplicitTrigger && !token.IsCancellationRequested && current?.Id == id)
                        RevalidateActiveSettingsView(fromFocus: false);
                }
                nextPoll = await WaitForNextMetricPollAsync(nextPoll, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopping the dashboard cancels the pending poll.
        }
        catch (Exception exception)
        {
            if (!token.IsCancellationRequested)
            {
                ShowError(CoreMessageResolver.ResolveException(exception));
                LoadingBar.Visibility = Visibility.Collapsed;
            }
        }
        finally
        {
            warmupSubscription?.Dispose();
            source.Cancel();
            try { await UiEvent.WaitBoundedAsync(Task.WhenAll(previewWork, firstWork, detailWork), UiEvent.ShutdownDrainTimeout, "Dashboard.DetailDrain"); }
            finally
            {
                if (acquired) queryGate.Release();
                activeSources.Remove(source);
                if (ReferenceEquals(cancellation, source))
                {
                    FreezeUptimeClock();
                    cancellation = null;
                }
                source.Dispose();
            }
        }
    }

    private async Task LoadDeviceConfigurationAsync(Guid id, long started, CancellationToken token)
    {
        try
        {
            VmQueryRow row;
            if (cache != null) row = await cache.LoadDetailsAsync(id, token);
            else
            {
                var query = AppBackend.Current.Query.CreateScope();
                var responseTask = Task.Run(() => query.QueryAsync(new VmQueryRequest(ConfigurationFields, (Guid[])[id]), token), token);
                BackendResult<VmQueryResult> response;
                try
                {
                    response = await responseTask.WaitAsync(token);
                }
                finally
                {
                    UiEvent.DisposeAfter(responseTask, query);
                }
                if (!response.HasData) throw new InvalidOperationException(
                    response.Success ? L10n.Get("Dash_ReadVmError") : CoreMessageResolver.ResolveError(response));
                row = response.Data!.VirtualMachines.FirstOrDefault()
                    ?? throw new VmRemovedFromHostException(id, L10n.Get("Dash_VmNotInHost"));
            }
            token.ThrowIfCancellationRequested();
            if (displayedConfiguration == null && !stateVerified)
                ShowIdentity(row, live: true, queryElapsed: Stopwatch.GetElapsedTime(started));
            if (!ReferenceEquals(displayedConfiguration, row)) ShowConfiguration(row, preserveLiveIdentity: stateVerified);
            if (pendingHistoryRestoreVmId == id)
            {
                pendingHistoryRestoreVmId = null;
                if (state == VmState.Running) TryRestoreTelemetryHistory(id);
            }
            ExHyperV.App.Diagnostics.AppDiagnostics.Write("Dashboard", "DevicesReady", $"elapsedMs={Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0}");
            LoadingBar.Visibility = Visibility.Collapsed;
            OverviewPane.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (VmRemovedFromHostException)
        {
            if (!token.IsCancellationRequested) RequestVmRecheck(id);
        }
        catch (Exception ex)
        {
            if (token.IsCancellationRequested) return;
            LoadingBar.Visibility = Visibility.Collapsed;
            ShowError(CoreMessageResolver.ResolveException(ex));
        }
    }

    // Detail queries can race VMMS restarts. Only the live poll may confirm removal.
    private void RequestVmRecheck(Guid id)
    {
        if (stopped || current?.Id != id) return;
        forceNextConfigRevalidate = true;
        WakeMetricPoll();
    }

    private async Task<bool> ConfirmVmRemovalAsync(Guid id, CancellationToken token)
    {
        try
        {
            var status = await AppBackend.Current.Host.GetHyperVDiagnosticsAsync().WaitAsync(token);
            if (token.IsCancellationRequested || stopped || current?.Id != id) return false;
            if (status.Vmms.State == HyperVCheckState.Passed && status.Wmi.State == HyperVCheckState.Passed)
            {
                var result = await Task.Run(async () =>
                {
                    await using var scope = AppBackend.Current.Query.CreateScope();
                    return await scope.QueryAsync(new VmQueryRequest(IdentityFields, (Guid[])[id]), token);
                }, token).WaitAsync(token);
                if (token.IsCancellationRequested || stopped || current?.Id != id) return false;
                if (result.HasData)
                {
                    if (result.Data!.VirtualMachines.Count != 0)
                    {
                        forceNextConfigRevalidate = true;
                        return false;
                    }
                    // VMMS may have stopped between the probe and the independent read.
                    var verified = await AppBackend.Current.Host.GetHyperVDiagnosticsAsync().WaitAsync(token);
                    if (verified.IsReady)
                        return !token.IsCancellationRequested && !stopped && current?.Id == id &&
                            !Settings.VmSettingsView.HasActiveSettingsWrite;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            ExHyperV.App.Diagnostics.AppDiagnostics.Failure("Dashboard", "ConfirmVmRemovalFailed", ex);
        }
        if (!token.IsCancellationRequested && !stopped && current?.Id == id)
        {
            forceNextConfigRevalidate = true;
            FreezeUptimeClock();
            stateVerified = false;
            lastPowerAppearance = null;
            PowerButton.IsEnabled = PowerMenu.IsEnabled = false;
            if (!transientServiceBanner)
            {
                transientServiceBanner = true;
                ShowError(L10n.Get("Err_VmmsUnavailable"), InfoBarSeverity.Warning);
            }
        }
        return false;
    }

    private void NotifyVmRemoved(Guid id)
    {
        if (stopped || current?.Id != id) return;
        InvalidateTelemetryHistory(id);
        state = null;
        stateVerified = false;
        PowerButton.Visibility = PowerMenu.Visibility = Visibility.Collapsed;
        LoadingBar.Visibility = Visibility.Collapsed;
        string removedName = current.Name;
        VmRemoved?.Invoke(id);
        if (!stopped && current?.Id == id)
            ShowError(L10n.Format("Dash_VmRemoved", removedName), InfoBarSeverity.Warning);
    }

    internal void ClearRemovedVm(Guid vmId)
    {
        if (current?.Id != vmId) return;
        selectionVersion++;
        InvalidateTelemetryHistory(vmId);
        DiscardSettingsForRemovedVm();
        Select(null);
    }

    public void SetCache(VmInfoCache value) => cache = value;

    private void ShowIdentity(VmQueryRow row, bool live = false, TimeSpan queryElapsed = default)
    {
        // The selected list item tracks renames. A cached identity can predate the rename.
        if (current != null) VmName.Text = current.Name;
        if (row.Get(VmIdentityFields.Generation) is { HasValue: true } generation)
        {
            GenerationText.Text = L10n.Format("Dash_GenFormat", generation.Value);
            GenerationPanel.Visibility = Visibility.Visible;
        }
        if (row.Get(VmIdentityFields.ConfigurationVersion) is { HasValue: true } version && !string.IsNullOrWhiteSpace(version.Value))
        {
            VersionText.Text = L10n.Format("Dash_VersionFormat", version.Value);
            VersionPanel.Visibility = Visibility.Visible;
        }
        if (row.Get(VmIdentityFields.State) is { HasValue: true } status)
        {
            bool powerChanged = state.HasValue && status.Value != state.Value;
            if (status.Value != state) runtimeVersion++;
            if (powerChanged && current != null)
                cache?.Settings.InvalidateVm(current.Id);
            if (status.Value == VmState.Running && state is not null and not VmState.Running)
            {
                ClearOverviewMetricsOnStart();
                ClearDashboardErrorBanner();
            }
            else if (status.Value is VmState.PoweredOff or VmState.Saved or VmState.FastSaved or VmState.Suspended or VmState.Hibernated && current != null)
            {
                InvalidateTelemetryHistory(current.Id);
            }
            state = status.Value;
            ShowVmArtwork(state == VmState.Running);
            if (live) stateVerified = true;
            StateText.Text = VirtualMachinesPageViewModel.StateText(status.Value);
            if (live && current != null) current.PowerState = status.Value;
            UpdatePowerAppearance();
            PowerButton.Visibility = state != null ? Visibility.Visible : Visibility.Collapsed;
        }
        else if (live)
        {
            stateVerified = false;
            PowerButton.IsEnabled = false;
            PowerMenu.IsEnabled = false;
        }
        if (live)
        {
            var resolvedPower = stateVerified && state.HasValue ? state.Value : VmState.Unknown;
            NotifySettingsPowerState(resolvedPower);
        }
        UpdateUptimeClock(row, live, queryElapsed);
    }

    private static string MissingText => L10n.Get("Common_Unavailable");
    private static bool IsMissingText(string? value) => string.IsNullOrWhiteSpace(value) || string.Equals(value, MissingText, StringComparison.Ordinal);

    private static string Text<T>(VmQueryRow row, VmQueryField<T> field)
        => row.Get(field) is { HasValue: true } result ? result.Value?.ToString() ?? "" : MissingText;

    private async Task RevalidateConfigurationSilentAsync(Guid id, IVmQueryScope query, CancellationToken token)
    {
        try
        {
            int expectedRev = cache?.GetRevision(id) ?? 0;
            var queryTask = Task.Run(() => query.QueryAsync(new VmQueryRequest(ConfigurationFields, (Guid[])[id]), token), token);
            BackendResult<VmQueryResult> result;
            try
            {
                result = await queryTask.WaitAsync(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                UiEvent.ObserveFault(queryTask, "DashboardRevalidate");
                throw;
            }
            token.ThrowIfCancellationRequested();
            if (stopped || !IsLoaded || current?.Id != id || !result.HasData) return;
            if (result.Data!.VirtualMachines.FirstOrDefault() is not { } row) return;

            if (cache?.UpdateDetailsIfUnchanged(id, expectedRev, row) == false) return;
            LoadingBar.Visibility = Visibility.Collapsed;
            if (displayedConfiguration is { } previous &&
                (!FieldEqual(previous, row, VmProcessorFields.Count) ||
                 !FieldEqual(previous, row, VmProcessorFields.ExposeVirtualizationExtensions) ||
                 !FieldEqual(previous, row, VmProcessorFields.SmtMode) ||
                 !FieldEqual(previous, row, VmMemoryFields.Startup) ||
                 !FieldEqual(previous, row, VmMemoryFields.DynamicMemoryEnabled) ||
                 !FieldEqual(previous, row, VmMemoryFields.Minimum) ||
                 !FieldEqual(previous, row, VmMemoryFields.Maximum)))
                cache?.Settings.InvalidateCompute(id);
            if (ConfigurationHasChanged(displayedConfiguration, row))
            {
                ShowConfiguration(row, preserveLiveIdentity: true);
            }
            else
            {
                ShowIdentity(row, live: stateVerified);
                UpdateNetworkAddresses(row);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ExHyperV.App.Diagnostics.AppDiagnostics.Failure("Dashboard", "SilentConfigRevalidateFailed", ex);
        }
    }

    private static bool FieldEqual<T>(VmQueryRow a, VmQueryRow b, VmQueryField<T> field)
    {
        var va = a.Get(field);
        var vb = b.Get(field);
        if (va.HasValue != vb.HasValue || va.State != vb.State) return false;
        return !va.HasValue || EqualityComparer<T>.Default.Equals(va.Value, vb.Value);
    }

    private static bool CollectionRowsEqual(VmQueryRow a, VmQueryRow b, VmQueryCollection collection, Func<VmQueryRow, VmQueryRow, bool> rowComparer)
    {
        var ca = a.GetCollection(collection);
        var cb = b.GetCollection(collection);
        if (ca.State != cb.State || ca.Rows.Count != cb.Rows.Count) return false;
        for (int i = 0; i < ca.Rows.Count; i++)
        {
            var ra = ca.Rows[i];
            var rb = cb.Rows[i];
            if (!string.Equals(ra.Key, rb.Key, StringComparison.Ordinal) || !rowComparer(ra, rb))
                return false;
        }
        return true;
    }

    private static bool ConfigurationHasChanged(VmQueryRow? previous, VmQueryRow next)
    {
        if (previous == null) return true;
        if (!FieldEqual(previous, next, VmIdentityFields.Name) ||
            !FieldEqual(previous, next, VmIdentityFields.Generation) ||
            !FieldEqual(previous, next, VmIdentityFields.ConfigurationVersion) ||
            !FieldEqual(previous, next, VmIdentityFields.ConfigurationFilePath) ||
            !FieldEqual(previous, next, VmProcessorFields.Count) ||
            !FieldEqual(previous, next, VmProcessorFields.ExposeVirtualizationExtensions) ||
            !FieldEqual(previous, next, VmProcessorFields.SmtMode) ||
            !FieldEqual(previous, next, VmMemoryFields.Startup) ||
            !FieldEqual(previous, next, VmMemoryFields.DynamicMemoryEnabled) ||
            !FieldEqual(previous, next, VmMemoryFields.Minimum) ||
            !FieldEqual(previous, next, VmMemoryFields.Maximum))
            return true;

        if (!CollectionRowsEqual(previous, next, VmQueryCollection.Metadata, static (a, b) =>
                FieldEqual(a, b, VmMetadataFields.Key) && FieldEqual(a, b, VmMetadataFields.Value)))
            return true;

        if (!CollectionRowsEqual(previous, next, VmQueryCollection.Storage, static (a, b) =>
                FieldEqual(a, b, VmStorageFields.Path) &&
                FieldEqual(a, b, VmStorageFields.DriveType) &&
                FieldEqual(a, b, VmStorageFields.DiskType) &&
                FieldEqual(a, b, VmStorageFields.VirtualDiskType) &&
                FieldEqual(a, b, VmStorageFields.ParentPath) &&
                FieldEqual(a, b, VmStorageFields.DiffDepth) &&
                FieldEqual(a, b, VmStorageFields.BasePath) &&
                FieldEqual(a, b, VmStorageFields.CapacityBytes) &&
                FieldEqual(a, b, VmStorageFields.FileSizeBytes) &&
                FieldEqual(a, b, VmStorageFields.DiskModel) &&
                FieldEqual(a, b, VmStorageFields.ControllerType) &&
                FieldEqual(a, b, VmStorageFields.ControllerNumber) &&
                FieldEqual(a, b, VmStorageFields.ControllerLocation) &&
                FieldEqual(a, b, VmStorageFields.DiskNumber)))
            return true;

        if (!CollectionRowsEqual(previous, next, VmQueryCollection.NetworkAdapters, static (a, b) =>
                FieldEqual(a, b, VmNetworkFields.Name) &&
                FieldEqual(a, b, VmNetworkFields.SwitchName) &&
                FieldEqual(a, b, VmNetworkFields.MacAddress) &&
                FieldEqual(a, b, VmNetworkFields.IsConnected)))
            return true;

        if (!CollectionRowsEqual(previous, next, VmQueryCollection.GpuAssignments, static (a, b) =>
                FieldEqual(a, b, VmGpuFields.Name) &&
                FieldEqual(a, b, VmGpuFields.Manu) &&
                FieldEqual(a, b, VmGpuFields.Vendor) &&
                FieldEqual(a, b, VmGpuFields.DriverVersion) &&
                FieldEqual(a, b, VmGpuFields.MemoryBytes) &&
                FieldEqual(a, b, VmGpuFields.SharedSystemMemoryBytes) &&
                FieldEqual(a, b, VmGpuFields.HostDeviceInstanceId) &&
                FieldEqual(a, b, VmGpuFields.DeviceKind)))
            return true;

        return false;
    }

    private void ShowConfiguration(VmQueryRow row, bool preserveLiveIdentity = false)
    {
        displayedConfiguration = row;
        if (!preserveLiveIdentity) ShowIdentity(row);
        ToolTipService.SetToolTip(VmName, $"{current?.Id}\n{Text(row, VmIdentityFields.ConfigurationFilePath)}");
        ShowProcessorAndMemory(row);
        ShowDevices(row);
        ShowOperatingSystem(row);
    }

    private void EnsureCoreCharts(int coreCount)
    {
        if (coreCount <= 0 || charts.Count == coreCount) return;
        charts.Clear();
        CoreCharts.Children.Clear();
        for (int i = 0; i < coreCount; i++)
        {
            var chart = new VmUsageChart(i.ToString(), VmUsageChartKind.Processor, VmUsageChart.ProcessorHeight);
            charts.Add(i, chart);
            CoreCharts.Children.Add(chart);
        }
        LayoutCoreCharts();
    }

    private void ShowProcessorAndMemory(VmQueryRow row)
    {
        var count = row.Get(VmProcessorFields.Count);
        if (count.HasValue)
        {
            EnsureCoreCharts(count.Value);
            LayoutCoreCharts();
        }
        UpdateOverviewConfiguration(row);
    }

    private void ShowOperatingSystem(VmQueryRow row)
    {
        if (OsIconSource.ReadName(row) is { } name) ApplyOperatingSystem(name);
    }

    private void ApplyOperatingSystem(string? osType)
    {
        var name = OsIconSource.GetResourceName(osType);
        var image = OsIconSource.Get(name);
        OsText.Text = name;
        OsImage.Source = image;
        if (current != null)
        {
            current.OsIconName = name;
            Console.ConsoleWindow.SyncVmIdentity(current.Id, current.Name, name);
        }
    }

    private void ShowVmArtwork(bool running)
    {
        SystemIconPanel.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        MonitorPreview.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        if (!running) ClearPreviewSignal();
    }

    public async Task TriggerPowerActionAsync(VmListItem vm, VmState? originalState, VmPowerAction? requestedAction = null)
    {
        if (current == null || current.Id != vm.Id || IsPowerPending) return;
        PowerWork = ChangePowerAsync(current, originalState ?? state, requestedAction);
        await PowerWork;
    }

    private async void OnPowerClick(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (current == null || IsPowerPending) return;
        PowerWork = ChangePowerAsync(current, state);
        await PowerWork;
    }, message => ShowError(message));

    private async Task ChangePowerAsync(VmListItem vm, VmState? originalState, VmPowerAction? requestedAction = null)
    {
        bool defaultSave = string.Equals(
            ((App)Application.Current).Appearance?.Settings.DefaultPowerAction,
            "Save",
            StringComparison.OrdinalIgnoreCase);
        var action = requestedAction ?? (originalState == VmState.Running
            ? (defaultSave ? VmPowerAction.Save : VmPowerAction.Stop)
            : VmPowerAction.Start);
        if (_activeConfirmationDialog != null || !CanRunPower(action)) return;
        var backend = AppBackend.Current;
        long generation = ++powerGeneration;
        activePowerVmId = vm.Id;
        activePowerAction = action;
        ConsoleWindow.NotifyExternalPowerAction(vm.Id, action, originalState);
        ClearDashboardErrorBanner();
        UpdatePowerAppearance();
        bool CurrentOperation() => generation == powerGeneration;
        bool CurrentVmOperation() => generation == powerGeneration && current?.Id == vm.Id;
        try
        {
            if (action == VmPowerAction.TurnOff)
            {
                if (!CurrentVmOperation() || XamlRoot is not { } xamlRoot) return;
                if (!await VmPowerFallback.ConfirmTurnOffAsync(xamlRoot, ActualTheme, vm.Name, dialog => _activeConfirmationDialog = dialog)
                    || !CurrentVmOperation()) return;
            }

            var session = backend.Lifecycle.CreatePowerSession(vm.Id, action, vm.Name);
            await session.AdvanceAsync();
            while (session.Stage == VmPowerOperationStage.AwaitingConfirmation && session.Confirmation is { } repair)
            {
                if (!CurrentVmOperation() || XamlRoot == null || _activeConfirmationDialog != null)
                {
                    await session.SubmitDecisionAsync(repair.RequestId, approve: false);
                    break;
                }
                var (approved, gpuSelections) = await PromptPowerRepairAsync(repair);
                await session.SubmitDecisionAsync(repair.RequestId, approved, gpuSelections);
                if (!CurrentOperation()) break;
                if (session.Stage == VmPowerOperationStage.ReadyToRetry)
                    await session.AdvanceAsync();
            }

            cache?.Invalidate(vm.Id);
            if (!CurrentOperation()) return;
            if (session.Stage == VmPowerOperationStage.Completed)
            {
                if (!string.IsNullOrWhiteSpace(session.RepairNotice) && CurrentVmOperation())
                {
                    ShowError(session.RepairNotice, InfoBarSeverity.Informational);
                    EnqueueRefreshConfiguration(vm.Id);
                }
                if (action is VmPowerAction.Start or VmPowerAction.Restart)
                    await RestoreAffinityAfterStartAsync(backend.Settings, vm.Id);
                if (!CurrentOperation()) return;
                if (action == VmPowerAction.Start
                    && originalState == VmState.PoweredOff
                    && (((App)Application.Current).Appearance?.Settings.GetAutoOpenConsole(vm.Id) ?? false)
                    && CurrentVmOperation())
                {
                    OnConnectClick(this, new RoutedEventArgs());
                }
            }
            else if (session.Stage == VmPowerOperationStage.Failed && session.Failure is { } failure)
            {
                if (action == VmPowerAction.Restart && VmPowerFallback.CanEscalate(failure))
                {
                    var (escalated, resetResult) = await VmPowerFallback.TryForceResetAsync(backend.Lifecycle, vm.Id, failure);
                    cache?.Invalidate(vm.Id);
                    if (!CurrentOperation()) return;
                    if (escalated)
                    {
                        await RestoreAffinityAfterStartAsync(backend.Settings, vm.Id);
                        if (CurrentVmOperation()) ShowError(L10n.Format("Dash_Power_RestartEscalated", vm.Name), InfoBarSeverity.Warning);
                    }
                    else if (CurrentVmOperation())
                    {
                        ShowError(CoreMessageResolver.ResolveError(resetResult));
                    }
                }
                else if (action == VmPowerAction.Stop && VmPowerFallback.CanEscalate(failure)
                    && CurrentVmOperation() && XamlRoot != null && _activeConfirmationDialog == null)
                {
                    string reason = CoreMessageResolver.ResolveError(failure);
                    if (await VmPowerFallback.ConfirmForceTurnOffAsync(XamlRoot, ActualTheme, vm.Name, reason, dialog => _activeConfirmationDialog = dialog)
                        && CurrentVmOperation())
                    {
                        activePowerAction = VmPowerAction.TurnOff;
                        ConsoleWindow.NotifyExternalPowerAction(vm.Id, VmPowerAction.TurnOff, originalState);
                        var turnOff = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(vm.Id, VmPowerAction.TurnOff));
                        cache?.Invalidate(vm.Id);
                        if (!turnOff.Success && CurrentVmOperation())
                            ShowError(CoreMessageResolver.ResolveError(turnOff));
                    }
                }
                else if (CurrentVmOperation())
                {
                    ShowError(CoreMessageResolver.PresentError(failure));
                }
            }
            else if (session.Stage == VmPowerOperationStage.Failed && CurrentVmOperation())
            {
                ShowError(CoreMessageResolver.PresentRaw(session.Error));
            }
        }
        catch (Exception ex) { if (CurrentVmOperation()) ShowError(CoreMessageResolver.PresentException(ex)); }
        finally
        {
            if (generation == powerGeneration)
            {
                activePowerVmId = null;
                activePowerAction = null;
                ConsoleWindow.NotifyExternalPowerAction(vm.Id, null);
                if (state != null) UpdatePowerAppearance();
                else
                {
                    PowerButton.IsEnabled = false;
                    PowerMenu.IsEnabled = false;
                }
            }
        }
    }

    private async Task<(bool Approved, Dictionary<Guid, string>? GpuSelections)> PromptPowerRepairAsync(VmPowerRepairConfirmation repair)
    {
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock { Text = repair.Message, TextWrapping = TextWrapping.Wrap });

        var pickers = new List<(Guid InstanceId, ComboBox Box)>();
        foreach (var target in repair.GpuTargets.Where(t => t.RequiresSelection))
        {
            if (!Guid.TryParse(target.Instance.Trim('{', '}', '_', ' '), out var instanceGuid)) continue;
            var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var candidate in target.Candidates)
            {
                box.Items.Add(new ComboBoxItem
                {
                    Content = candidate.DeviceInstanceId,
                    Tag = candidate.Id
                });
            }
            if (box.Items.Count > 0) box.SelectedIndex = 0;
            panel.Children.Add(new TextBlock
            {
                Text = L10n.Format("Dash_PowerRepair_SelectGpu", target.VdevNumber),
                FontSize = 12.5
            });
            panel.Children.Add(box);
            pickers.Add((instanceGuid, box));
        }

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = repair.Title,
            Content = panel,
            PrimaryButtonText = repair.ConfirmText,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None
        };
        _activeConfirmationDialog = dialog;
        try
        {
            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
                return (false, null);
        }
        finally
        {
            _activeConfirmationDialog = null;
        }

        if (pickers.Count == 0)
            return (true, null);

        var selections = new Dictionary<Guid, string>();
        foreach (var (instanceId, box) in pickers)
        {
            if (box.SelectedItem is ComboBoxItem { Tag: string id })
                selections[instanceId] = id;
        }
        return (true, selections);
    }

    private async Task RestoreAffinityAfterStartAsync(IVmSettingsBackend settings, Guid vmId)
    {
        if (VmCpuAffinitySettingsView.HasUnknownOperation(vmId)) return;
        try
        {
            var result = await Task.Run(() => settings.ApplySavedAffinityAfterStartAsync(vmId));
            if (current?.Id == vmId && result is CpuAffinityService.StartupApplyStatus.Exhausted
                or CpuAffinityService.StartupApplyStatus.InvalidConfiguration or CpuAffinityService.StartupApplyStatus.ReselectionRequired)
                ShowError(L10n.Format("Dash_AffinityRestoreFailed", current.Name), InfoBarSeverity.Warning, result.ToString());
        }
        catch (BackendOperationException exception)
        {
            if (exception.Result.ErrorKind == BackendErrorKind.OutcomeUnknown)
                VmCpuAffinitySettingsView.MarkUnknownOperation(vmId);
            if (current?.Id == vmId) ShowError(L10n.Format("Dash_AffinityRestoreFailed", current.Name), InfoBarSeverity.Warning, CoreMessageResolver.ResolveError(exception.Result));
        }
        finally { cache?.Settings.Invalidate(vmId, VmSettingsCache.Affinity); }
    }

    private void ApplyLocalization()
    {
        ToolTipService.SetToolTip(SystemIconPanel, L10n.Get("Dash_IconPickerTooltip"));
        ToolTipService.SetToolTip(OsBadgeButton, L10n.Get("Dash_IconPickerTooltip"));
        AutomationProperties.SetName(PowerMenu, L10n.Get("Dash_MorePowerActions"));
        PowerMenuRestart.Text = L10n.Get("Dash_Power_Restart");
        PowerMenuSuspend.Text = L10n.Get("Dash_Power_Pause");
        PowerMenuSave.Text = L10n.Get("Dash_Power_SaveState");
        PowerMenuTurnOff.Text = L10n.Get("Dash_Power_ForceTurnOff");
        ConnectButton.Content = L10n.Get("Dash_Connect");
        string shortcutTip = L10n.Get("Console_AppShortcutTip");
        ToolTipService.SetToolTip(ConnectShortcutButton, shortcutTip);
        AutomationProperties.SetName(ConnectShortcutButton, shortcutTip);
        ConnectShortcutDesktop.Text = L10n.Get("Console_AppShortcutDesktop");
        ConnectShortcutSaveAs.Text = L10n.Get("Console_AppShortcutSaveAs");
        string gearTip = L10n.Get("Dash_OpenGearTooltip");
        ToolTipService.SetToolTip(OverviewDetailGear, gearTip);
        AutomationProperties.SetName(OverviewDetailGear, gearTip);
        AutomationProperties.SetName(SettingsNavigation, L10n.Get("Dash_SettingsNavAria"));
        AutomationProperties.SetName(SettingsLoadingBar, L10n.Get("Dash_LoadingSettingsAria"));
    }

    bool IDashboardFeedbackHost.HasSettingsError =>
        SettingsNoticeSource.IsOpen && SettingsNoticeSource.Severity == InfoBarSeverity.Error;

    void IDashboardFeedbackHost.ShowSuccessToast(string? text) => ShowSuccessToast(text);
    void IDashboardFeedbackHost.HideSuccessToast() => HideSuccessToast();
    void IDashboardFeedbackHost.ShowSettingsNotice(string? text, InfoBarSeverity severity, string? detail)
    {
        HideSuccessToast();
        SettingsNoticeSource.Show(text, severity, detail);
    }

    void IDashboardFeedbackHost.ClearSettingsNotice() => ClearSettingsNotice();
    void IDashboardFeedbackHost.SetPageTabsTrailingAction(UIElement? content) => SetPageTabsTrailingAction(content);

    private void SetPageTabsTrailingAction(UIElement? content)
    {
        PageTabsTrailingHost.Content = content;
        PageTabsTrailingHost.Visibility = content != null ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ClearSettingsNotice() => SettingsNoticeSource.Hide();

    private void ShowSuccessToast(string? text) => SettingsNoticeSource.ShowSuccess(text);
    private void HideSuccessToast() => SettingsNoticeSource.HideSuccess();

    private void ShowError(string? message, InfoBarSeverity severity = InfoBarSeverity.Error, string? detail = null)
    {
        HideSuccessToast();
        if (severity != InfoBarSeverity.Warning) transientServiceBanner = false;
        DashboardNoticeBanner.Show(message, severity, detail: detail);
    }

    private void ShowError(AppPresentedError presented, InfoBarSeverity? severity = null) =>
        ShowError(presented.Summary, severity ?? NoticePolicy.Failure(presented), presented.Detail);

    private void ClearDashboardErrorBanner() => DashboardNoticeBanner.Clear(NoticePriority.Error);

    private void OnErrorClosed(object? sender, EventArgs args) => transientServiceBanner = false;

    private void OnSettingsNoticeClosed(object? sender, EventArgs args)
    {
        if (!SettingsNoticeSource.IsOpen) activeSubView?.Feedback.ClearSettingsNotice();
    }
}
