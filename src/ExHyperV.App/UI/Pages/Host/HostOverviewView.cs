using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostOverviewView : UserControl
{
    private sealed record OverviewNavItem(
        HostOverviewSection Section,
        string ResourceKey,
        string AutoId,
        string? Glyph = null,
        double Rotation = 0,
        bool IsNpuIcon = false);

    private static readonly OverviewNavItem[] Items =
    [
        new(HostOverviewSection.Env, "Host_Tab_Env", "HostOverviewNav_Env", "\uE9D5"),
        new(HostOverviewSection.Cpu, "Overview_Cpu", "HostOverviewNav_Cpu", "\uF58E", Rotation: 90),
        new(HostOverviewSection.Memory, "Overview_Memory", "HostOverviewNav_Mem", AppFonts.MemoryGlyph),
        new(HostOverviewSection.Gpu, "Overview_Gpu", "HostOverviewNav_Gpu", AppFonts.GpuGlyph),
        new(HostOverviewSection.Npu, "Dash_Sub_Npu", "HostOverviewNav_Npu", IsNpuIcon: true),
        new(HostOverviewSection.Storage, "Host_Overview_Sub_Storage", "HostOverviewNav_Storage", "\uEDA2"),
        new(HostOverviewSection.Network, "Host_Overview_Sub_Network", "HostOverviewNav_Net", "\uE839")
    ];

    private readonly Grid rootGrid = new() { Margin = new Thickness(16, 0, 16, 0), ColumnSpacing = 12 };
    private readonly ColumnDefinition navColumn = new() { Width = new GridLength(144) };
    private readonly ListView subNav = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly Grid rightHost = new();

    private readonly HostEnvironmentView envView = new();
    private HostCpuThreadMatrixView? cpuView;
    private HostMemoryRingView? memView;
    private HostGpuOverviewView? gpuView;
    private HostGpuOverviewView? npuView;
    private HostStorageOverviewView? storageView;
    private HostNetworkOverviewView? networkView;

    private HostPage? feedbackHost;
    private HostInventorySnapshot? currentInventory;
    private HostLiveSample? lastProcessorSample;
    private HostLiveSample? lastDeviceSample;
    private bool hasDeviceTelemetrySample;
    private int cpuWarmupSamples;
    private bool lastActiveSectionReady;
    private HostOverviewSection activeSection = HostOverviewSection.Env;
    private bool isFullscreen;

    public event Func<Task>? InventoryRefreshRequested;
    internal event Action<HostOverviewSection>? SectionChanged;
    internal event Action<bool>? FullscreenChanged;
    internal event Action? ActiveSectionReadinessChanged;

    public HostOverviewView()
    {
        rootGrid.ColumnDefinitions.Add(navColumn);
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        AutomationProperties.SetAutomationId(subNav, "HostOverviewSubNav");
        subNav.Resources["ListViewItemCornerRadius"] = new CornerRadius(4);
        subNav.ItemContainerTransitions = new TransitionCollection();
        foreach (var item in Items)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (item.IsNpuIcon)
            {
                var iconHost = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(AppVectorIcons.CreateNpuNavigationIcon());
                row.Children.Add(iconHost);
            }
            else if (item.Rotation != 0)
            {
                var iconHost = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(new FontIcon
                {
                    Glyph = item.Glyph!,
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                    RenderTransform = new RotateTransform { Angle = item.Rotation }
                });
                row.Children.Add(iconHost);
            }
            else if (!string.IsNullOrEmpty(item.Glyph))
            {
                row.Children.Add(new FontIcon
                {
                    Glyph = item.Glyph,
                    FontSize = 16,
                    Width = 18,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            row.Children.Add(new TextBlock
            {
                Text = L10n.Get(item.ResourceKey),
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            });
            var lvi = new ListViewItem
            {
                Content = row,
                Tag = item.Section,
                MinHeight = 44,
                Margin = new Thickness(0, 1, 0, 1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(14, 6, 8, 6)
            };
            AutomationProperties.SetAutomationId(lvi, item.AutoId);
            subNav.Items.Add(lvi);
        }

        subNav.SelectedIndex = 0;
        subNav.SelectionChanged += (_, _) =>
        {
            if (subNav.SelectedItem is not ListViewItem { Tag: HostOverviewSection section }) return;
            if (activeSection == section) return;
            activeSection = section;
            if (activeSection != HostOverviewSection.Network)
                networkView?.SetFullscreen(false);
            ShowActiveSection();
            SectionChanged?.Invoke(activeSection);
        };

        Grid.SetColumn(subNav, 0);
        Grid.SetColumn(rightHost, 1);
        rootGrid.Children.Add(subNav);
        rootGrid.Children.Add(rightHost);

        envView.InventoryRefreshRequested += async () =>
        {
            if (InventoryRefreshRequested != null)
                await InventoryRefreshRequested.Invoke();
        };
        envView.Visibility = Visibility.Collapsed;
        rightHost.Children.Add(envView);

        Content = rootGrid;
    }

    public HostOverviewSection ActiveSection => activeSection;
    public bool RequiresTelemetry => activeSection != HostOverviewSection.Env;
    internal bool IsNetworkInteractionActive => networkView?.IsInteractionOrMutationActive == true;

    private bool HasCpuReady
    {
        get
        {
            if (currentInventory?.HasSlices(HostInventorySlices.Compute) != true) return false;
            var state = lastProcessorSample?.CpuReport?.Sample.State;
            if (state == null || state == PerformanceSampleState.NotSampled) return false;
            return state != PerformanceSampleState.WarmingUp || cpuWarmupSamples >= 3;
        }
    }

    private bool HasMemoryReady =>
        currentInventory?.HasSlices(HostInventorySlices.Compute) == true &&
        (lastProcessorSample?.MemoryNodes is { Count: > 0 } ||
         lastProcessorSample?.Memory is { TotalGiB: > 0 } ||
         currentInventory.InitialMemoryNodes is { Count: > 0 } ||
         currentInventory.InitialMemory is { TotalGiB: > 0 });

    private bool HasAcceleratorReady(GpuDeviceKind kind)
    {
        if (currentInventory?.HasSlices(HostInventorySlices.Gpu) != true) return false;
        bool hasDevices = currentInventory.Gpus.Any(g => kind == GpuDeviceKind.Npu
            ? g.DeviceKind == GpuDeviceKind.Npu
            : g.DeviceKind != GpuDeviceKind.Npu);
        return !hasDevices || hasDeviceTelemetrySample;
    }

    internal bool IsActiveSectionReady => activeSection switch
    {
        HostOverviewSection.Env => currentInventory?.HasSlices(HostInventorySlices.Environment) == true,
        HostOverviewSection.Cpu => HasCpuReady,
        HostOverviewSection.Memory => HasMemoryReady,
        HostOverviewSection.Gpu => HasAcceleratorReady(GpuDeviceKind.Gpu),
        HostOverviewSection.Npu => HasAcceleratorReady(GpuDeviceKind.Npu),
        HostOverviewSection.Storage => currentInventory?.HasSlices(HostInventorySlices.Storage) == true,
        HostOverviewSection.Network => currentInventory?.Network != null,
        _ => true
    };

    public HostInventorySlices RequiredSlices => activeSection switch
    {
        HostOverviewSection.Env => HostInventorySlices.Environment,
        HostOverviewSection.Cpu => HostInventorySlices.Compute,
        HostOverviewSection.Memory => HostInventorySlices.Compute,
        HostOverviewSection.Gpu => HostInventorySlices.Gpu,
        HostOverviewSection.Npu => HostInventorySlices.Gpu,
        HostOverviewSection.Storage => HostInventorySlices.Storage,
        HostOverviewSection.Network => HostInventorySlices.Network,
        _ => HostInventorySlices.None
    };

    public HostTelemetryScope GetTelemetryScope() => activeSection switch
    {
        HostOverviewSection.Cpu => new(IncludeProcessor: true, IncludeDevices: false, IncludeVmMemory: false, IncludeVmGpu: false, IncludeVmStorage: false, IncludeVmNetwork: false, IncludeVmList: true),
        HostOverviewSection.Memory => new(IncludeProcessor: true, IncludeDevices: false, IncludeVmMemory: true, IncludeVmGpu: false, IncludeVmStorage: false, IncludeVmNetwork: false),
        HostOverviewSection.Gpu => new(IncludeProcessor: false, IncludeDevices: true, IncludeVmMemory: false, IncludeVmGpu: true, IncludeVmStorage: false, IncludeVmNetwork: false),
        HostOverviewSection.Npu => new(IncludeProcessor: false, IncludeDevices: true, IncludeVmMemory: false, IncludeVmGpu: true, IncludeVmStorage: false, IncludeVmNetwork: false),
        HostOverviewSection.Storage => new(IncludeProcessor: false, IncludeDevices: true, IncludeVmMemory: false, IncludeVmGpu: false, IncludeVmStorage: true, IncludeVmNetwork: false),
        HostOverviewSection.Network => new(false, false, false, false, false, false, IncludeNetworkRates: true),
        _ => default
    };

    internal void BindFeedbackHost(HostPage host)
    {
        feedbackHost = host;
        envView.BindFeedbackHost(host);
        networkView?.BindFeedbackHost(host);
    }

#if DEBUG
    internal void ShowNetworkForSnapshot(bool focused, bool openEditDrawer = false)
    {
        subNav.SelectedItem = subNav.Items.OfType<ListViewItem>().First(i => Equals(i.Tag, HostOverviewSection.Network));
        ShowActiveSection();
        networkView!.SetSnapshotState(focused, openEditDrawer);
    }

    internal void ShowCpuSharedForSnapshot(HostCpuThreadReport report, IReadOnlyList<HostRunningVmEntry> runningVms)
    {
        subNav.SelectedItem = subNav.Items.OfType<ListViewItem>().First(i => Equals(i.Tag, HostOverviewSection.Cpu));
        lastProcessorSample = new HostLiveSample { CpuReport = report, RunningVms = runningVms };
        lastDeviceSample = new HostLiveSample { RunningVms = runningVms };
        ShowActiveSection();
        cpuView?.UpdateRunningVms(runningVms);
        cpuView?.UpdateReport(report, currentInventory?.LogicalProcessorCount ?? Math.Max(1, Environment.ProcessorCount), currentInventory?.CpuModel);
    }

    internal void SelectSectionForSnapshot(HostOverviewSection section)
    {
        subNav.SelectedItem = subNav.Items.OfType<ListViewItem>().First(i => Equals(i.Tag, section));
        ShowActiveSection();
    }
#endif

    public void ExitFullscreen() => networkView?.SetFullscreen(false);
    internal bool TryInvokeNetworkWireHistory(bool isRedo) => networkView?.TryInvokeWireHistory(isRedo) == true;

    public void ApplyInventory(HostInventorySnapshot snapshot)
    {
        currentInventory = snapshot;
        var merged = MergeLatestSample();
        if (snapshot.HasSlices(HostInventorySlices.Environment))
            envView.ApplyInventory(snapshot);
        cpuView?.InitializeTopology(snapshot.LogicalProcessorCount, snapshot.CpuModel);
        memView?.UpdateTelemetry(snapshot, merged);
        if (snapshot.HasSlices(HostInventorySlices.Gpu))
        {
            gpuView?.UpdateTelemetry(snapshot, merged);
            npuView?.UpdateTelemetry(snapshot, merged);
        }
        if (snapshot.HasSlices(HostInventorySlices.Storage))
            storageView?.UpdateTelemetry(snapshot, merged);
        if (snapshot.Network != null)
            networkView?.UpdateTelemetry(snapshot, merged);
        ShowActiveSection();
    }

    internal void ApplyNetworkInventory(HostInventorySnapshot snapshot)
    {
        currentInventory = snapshot;
        if (activeSection == HostOverviewSection.Network) ShowActiveSection();
    }

    public void ApplyProcessorAndMemory(HostLiveSample sample)
    {
        lastProcessorSample = sample;
        if (sample.CpuReport?.Sample.State == PerformanceSampleState.WarmingUp)
            cpuWarmupSamples++;
        else if (sample.CpuReport != null)
            cpuWarmupSamples = 0;
        int lpCount = currentInventory?.LogicalProcessorCount ?? Math.Max(1, Environment.ProcessorCount);
        cpuView?.UpdateReport(sample.CpuReport, lpCount);
        memView?.UpdateTelemetry(currentInventory, MergeLatestSample());
        if (activeSection == HostOverviewSection.Cpu && (cpuView == null || cpuView.Visibility != Visibility.Visible) ||
            activeSection == HostOverviewSection.Memory && (memView == null || memView.Visibility != Visibility.Visible))
            ShowActiveSection();
    }

    public void ApplyDeviceSample(HostLiveSample sample)
    {
        if (sample.HasDeviceTelemetry) hasDeviceTelemetrySample = true;
        lastDeviceSample = lastDeviceSample == null
            ? sample
            : new HostLiveSample
            {
                HasDeviceTelemetry = sample.HasDeviceTelemetry || lastDeviceSample.HasDeviceTelemetry,
                CpuPercent = sample.CpuPercent ?? lastDeviceSample.CpuPercent,
                CpuFreqGHz = sample.CpuFreqGHz ?? lastDeviceSample.CpuFreqGHz,
                CpuReport = sample.CpuReport ?? lastDeviceSample.CpuReport,
                Memory = sample.Memory ?? lastDeviceSample.Memory,
                MemoryNodes = sample.MemoryNodes ?? lastDeviceSample.MemoryNodes,
                VmSummary = sample.VmSummary ?? lastDeviceSample.VmSummary,
                RunningVms = sample.RunningVms ?? lastDeviceSample.RunningVms,
                Disks = sample.Disks.Count > 0 ? sample.Disks : lastDeviceSample.Disks,
                Network = sample.Network,
                Gpus = sample.Gpus.Count > 0 ? sample.Gpus : lastDeviceSample.Gpus,
                VmGpus = sample.VmGpus ?? lastDeviceSample.VmGpus,
                VmStorage = sample.VmStorage ?? lastDeviceSample.VmStorage,
                VmStorageDisks = sample.VmStorageDisks ?? lastDeviceSample.VmStorageDisks
            };
        var merged = MergeLatestSample();
        if (activeSection == HostOverviewSection.Cpu && sample.RunningVms != null)
            cpuView?.UpdateRunningVms(sample.RunningVms);
        if (sample.VmSummary != null)
            memView?.UpdateTelemetry(currentInventory, merged);
        if (activeSection == HostOverviewSection.Gpu && (gpuView == null || gpuView.Visibility != Visibility.Visible) ||
            activeSection == HostOverviewSection.Npu && (npuView == null || npuView.Visibility != Visibility.Visible))
            ShowActiveSection();
        if (activeSection == HostOverviewSection.Gpu) gpuView?.UpdateTelemetry(currentInventory, merged);
        if (activeSection == HostOverviewSection.Npu) npuView?.UpdateTelemetry(currentInventory, merged);
        if (activeSection == HostOverviewSection.Storage) storageView?.UpdateTelemetry(currentInventory, merged);
        if (activeSection == HostOverviewSection.Network) networkView?.UpdateLiveSample(merged);
    }

    public void RefreshTheme()
    {
        cpuView?.RefreshTheme();
        memView?.RefreshTheme();
        gpuView?.RefreshTheme();
        npuView?.RefreshTheme();
        storageView?.RefreshTheme();
        networkView?.RefreshTheme();
    }

    private HostLiveSample? MergeLatestSample()
    {
        if (lastDeviceSample == null && lastProcessorSample == null) return null;
        if (lastDeviceSample == null) return lastProcessorSample;
        if (lastProcessorSample == null) return lastDeviceSample;
        return new HostLiveSample
        {
            HasDeviceTelemetry = lastDeviceSample.HasDeviceTelemetry,
            CpuPercent = lastProcessorSample.CpuPercent,
            CpuFreqGHz = lastDeviceSample.CpuFreqGHz,
            CpuReport = lastProcessorSample.CpuReport,
            Memory = lastProcessorSample.Memory,
            MemoryNodes = lastProcessorSample.MemoryNodes,
            VmSummary = lastDeviceSample.VmSummary,
            RunningVms = lastDeviceSample.RunningVms,
            Disks = lastDeviceSample.Disks,
            Network = lastDeviceSample.Network,
            Gpus = lastDeviceSample.Gpus,
            VmGpus = lastDeviceSample.VmGpus,
            VmStorage = lastDeviceSample.VmStorage,
            VmStorageDisks = lastDeviceSample.VmStorageDisks
        };
    }

    private void ShowActiveSection()
    {
        var merged = MergeLatestSample();
        bool hasEnv = currentInventory?.HasSlices(HostInventorySlices.Environment) == true;
        bool hasCpu = HasCpuReady;
        bool hasMem = HasMemoryReady;
        bool hasGpu = HasAcceleratorReady(GpuDeviceKind.Gpu);
        bool hasNpu = HasAcceleratorReady(GpuDeviceKind.Npu);
        bool hasStorage = currentInventory?.HasSlices(HostInventorySlices.Storage) == true;
        bool hasNetwork = currentInventory?.Network != null;

        switch (activeSection)
        {
            case HostOverviewSection.Cpu when cpuView == null && hasCpu:
                cpuView = new HostCpuThreadMatrixView();
                cpuView.InitializeTopology(currentInventory?.LogicalProcessorCount ?? Math.Max(1, Environment.ProcessorCount), currentInventory?.CpuModel);
                if (merged?.RunningVms != null)
                    cpuView.UpdateRunningVms(merged.RunningVms);
                if (lastProcessorSample != null)
                    cpuView.UpdateReport(lastProcessorSample.CpuReport, currentInventory?.LogicalProcessorCount ?? Math.Max(1, Environment.ProcessorCount), currentInventory?.CpuModel);
                rightHost.Children.Add(cpuView);
                break;

            case HostOverviewSection.Memory when memView == null && hasMem:
                memView = new HostMemoryRingView();
                memView.UpdateTelemetry(currentInventory, merged);
                rightHost.Children.Add(memView);
                break;

            case HostOverviewSection.Gpu when gpuView == null && hasGpu:
                gpuView = new HostGpuOverviewView(GpuDeviceKind.Gpu);
                gpuView.UpdateTelemetry(currentInventory, merged);
                rightHost.Children.Add(gpuView);
                break;

            case HostOverviewSection.Npu when npuView == null && hasNpu:
                npuView = new HostGpuOverviewView(GpuDeviceKind.Npu);
                npuView.UpdateTelemetry(currentInventory, merged);
                rightHost.Children.Add(npuView);
                break;

            case HostOverviewSection.Storage when storageView == null && hasStorage:
                storageView = new HostStorageOverviewView();
                storageView.UpdateTelemetry(currentInventory, merged);
                rightHost.Children.Add(storageView);
                break;

            case HostOverviewSection.Network when networkView == null && hasNetwork:
                networkView = new HostNetworkOverviewView();
                // An unchanged inventory only updates rates, so recheck the cached diagram on reattach.
                var diagramTheme = networkView.ActualTheme;
                networkView.ActualThemeChanged += (sender, _) => diagramTheme = sender.ActualTheme;
                networkView.Loaded += (sender, _) =>
                {
                    var view = (HostNetworkOverviewView)sender;
                    if (diagramTheme == view.ActualTheme) return;
                    diagramTheme = view.ActualTheme;
                    view.RefreshTheme();
                };
                if (feedbackHost != null) networkView.BindFeedbackHost(feedbackHost);
                networkView.InventoryRefreshRequested += async () =>
                {
                    if (InventoryRefreshRequested != null)
                        await InventoryRefreshRequested.Invoke();
                };
                networkView.FullscreenChanged += OnNetworkFullscreenChanged;
                networkView.UpdateTelemetry(currentInventory, merged);
                rightHost.Children.Add(networkView);
                break;
        }

        envView.Visibility = activeSection == HostOverviewSection.Env && hasEnv ? Visibility.Visible : Visibility.Collapsed;
        if (cpuView != null) cpuView.Visibility = activeSection == HostOverviewSection.Cpu && hasCpu ? Visibility.Visible : Visibility.Collapsed;
        if (memView != null) memView.Visibility = activeSection == HostOverviewSection.Memory && hasMem ? Visibility.Visible : Visibility.Collapsed;
        if (gpuView != null) gpuView.Visibility = activeSection == HostOverviewSection.Gpu && hasGpu ? Visibility.Visible : Visibility.Collapsed;
        if (npuView != null) npuView.Visibility = activeSection == HostOverviewSection.Npu && hasNpu ? Visibility.Visible : Visibility.Collapsed;
        if (storageView != null) storageView.Visibility = activeSection == HostOverviewSection.Storage && hasStorage ? Visibility.Visible : Visibility.Collapsed;
        if (networkView != null) networkView.Visibility = activeSection == HostOverviewSection.Network && hasNetwork ? Visibility.Visible : Visibility.Collapsed;
        UpdateRootMargin();

        // Re-sync layout & latest telemetry for cached subviews immediately when switched into view.
        if (activeSection == HostOverviewSection.Gpu && hasGpu) gpuView?.UpdateTelemetry(currentInventory, merged);
        else if (activeSection == HostOverviewSection.Npu && hasNpu) npuView?.UpdateTelemetry(currentInventory, merged);
        else if (activeSection == HostOverviewSection.Storage && hasStorage) storageView?.UpdateTelemetry(currentInventory, merged);
        else if (activeSection == HostOverviewSection.Network && hasNetwork) networkView?.UpdateTelemetry(currentInventory, merged);
        else if (activeSection == HostOverviewSection.Memory && hasMem) memView?.UpdateTelemetry(currentInventory, merged);
        else if (activeSection == HostOverviewSection.Cpu && hasCpu)
        {
            if (merged?.RunningVms != null) cpuView?.UpdateRunningVms(merged.RunningVms);
            if (lastProcessorSample != null)
                cpuView?.UpdateReport(lastProcessorSample.CpuReport, currentInventory?.LogicalProcessorCount ?? Math.Max(1, Environment.ProcessorCount), currentInventory?.CpuModel);
        }

        bool ready = IsActiveSectionReady;
        if (ready != lastActiveSectionReady)
        {
            lastActiveSectionReady = ready;
            ActiveSectionReadinessChanged?.Invoke();
        }
    }

    private void OnNetworkFullscreenChanged(bool fullscreen)
    {
        if (isFullscreen == fullscreen) return;
        isFullscreen = fullscreen;
        subNav.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
        navColumn.Width = fullscreen ? new GridLength(0) : new GridLength(144);
        rootGrid.ColumnSpacing = fullscreen ? 0 : 12;
        UpdateRootMargin();
        FullscreenChanged?.Invoke(fullscreen);
    }

    private void UpdateRootMargin()
    {
        rootGrid.Margin = isFullscreen
            ? new Thickness(0)
            : activeSection == HostOverviewSection.Network
                ? new Thickness(16, 0, 0, 0)
                : new Thickness(16, 0, 16, 0);
    }
}
