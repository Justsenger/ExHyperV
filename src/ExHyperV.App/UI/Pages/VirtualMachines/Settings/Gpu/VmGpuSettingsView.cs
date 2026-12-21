using ExHyperV.App.Backend;
using System.Collections.Concurrent;
using System.Numerics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

public sealed partial class VmGpuSettingsView : VmSettingsView
{

    private static readonly ConcurrentDictionary<(Guid VmId, GpuDeviceKind DeviceKind), (string AdapterId, string Detail)> unconfirmedRemovals = new();

    private readonly IHyperVBackend backend = AppBackend.Current;
    private readonly IVmQueryScope query;
    private readonly GpuDeviceKind deviceKind;
    private bool IsNpu => deviceKind == GpuDeviceKind.Npu;
    private (Guid VmId, GpuDeviceKind DeviceKind) RemovalStateKey => (VmId, deviceKind);
    private readonly ContentControl overview = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel assignedList = new() { Spacing = 10 };
    private readonly ContentControl selection = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly ScrollViewer pickerScroll;
    private readonly TextBlock emptyHostList = new()
    {
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        Margin = new Thickness(16)
    };
    private readonly StackPanel hostGpuList = new() { Spacing = 8 };
    private readonly StackPanel deployment = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly Button backListBtn = new() { Content = L10n.Get("Pcie_Back"), Height = 32 };
    private readonly Button beginSelectBtn = new() { Content = L10n.Get("Gpu_StartSetup"), Height = 32, IsEnabled = false };
    private readonly Button beginSelectDropBtn = new() { Height = 32, Width = 28, Padding = new Thickness(0), IsEnabled = false };
    private readonly Border beginSelectSep = new() { Width = 1, Margin = new Thickness(0, 1, 0, 1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Stretch, IsHitTestVisible = false };
    private readonly StackPanel selectionHeaderActions;
    private readonly SemaphoreSlim stopGate = new(1, 1);

    private CancellationTokenSource gpuReads = new();
    private bool closing;
    private bool working;
    private Task operation = Task.CompletedTask;
    private readonly List<string> gpuStopFailures = [];
    private IReadOnlyList<VmGpuAssignment> currentAssignments = [];
    private IReadOnlyList<HostGpuInfo> hostGpuCatalog = [];
    private readonly HashSet<string> selectedHostGpuIds = new(StringComparer.OrdinalIgnoreCase);
    private readonly DeviceWorkbench.AttachedDeviceList attached;
    private VmState powerState = VmState.Unknown;
    private bool powerStateKnown;

    private bool IsPowerStateActionable => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running;
    private bool CanMutateGpu => !unconfirmedRemovals.ContainsKey(RemovalStateKey) && IsPowerStateActionable;

    private string? ResolveMutationLockReason()
    {
        if (unconfirmedRemovals.TryGetValue(RemovalStateKey, out var pending))
            return pending.Detail;
        if (!powerStateKnown)
            return L10n.Get("VmList_StateUnavailable");
        return IsPowerStateActionable ? null : L10n.Get("Gpu_StateRequired");
    }

    private Task UnlockAndReloadAsync()
    {
        unconfirmedRemovals.TryRemove(RemovalStateKey, out _);
        InvalidateAssignments();
        return RunAsync(LoadAsync);
    }

    private void EnsureCanMutateGpu()
    {
        EnsureNoUnfinishedDeployment();
        if (!IsPowerStateActionable)
            throw new InvalidOperationException(ResolveMutationLockReason() ?? L10n.Get("Gpu_StateRequired"));
    }

    protected override void OnPowerStateChanged(VmState resolvedPower, bool isActiveView)
    {
        bool changed = !powerStateKnown || powerState != resolvedPower;
        powerState = resolvedPower;
        powerStateKnown = true;
        if (!changed || closing || IsStopped) return;
        if (overview.Visibility == Visibility.Visible)
            RenderAssignedList();
        else if (selection.Visibility == Visibility.Visible)
            UpdateBeginSelectionState();
        else if (quotaSubpage.Visibility == Visibility.Visible && activeQuotaAssignment != null)
            RenderQuotaSubpage(activeQuotaAssignment, preserveDraft: true);
    }

    public VmGpuSettingsView(Guid vmId, GpuDeviceKind deviceKind = GpuDeviceKind.Gpu) : base(vmId)
    {
        this.deviceKind = deviceKind;
        query = backend.Query.CreateScope();
        var accentStyle = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"];

        beginSelectBtn.Style = accentStyle;
        beginSelectBtn.CornerRadius = new CornerRadius(4, 0, 0, 4);
        beginSelectBtn.BorderThickness = new Thickness(1, 1, 0, 1);

        beginSelectDropBtn.Style = accentStyle;
        beginSelectDropBtn.CornerRadius = new CornerRadius(0, 4, 4, 0);
        beginSelectDropBtn.BorderThickness = new Thickness(0, 1, 1, 1);
        beginSelectDropBtn.Content = new FontIcon
        {
            Glyph = "\uE70D",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 10
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(beginSelectDropBtn, L10n.Get("Gpu_MoreSetupOptions"));

        var assignOnlyItem = new MenuFlyoutItem
        {
            Text = L10n.Get(IsNpu ? "Npu_AssignOnly" : "Gpu_AssignOnly"),
            Icon = new FontIcon
            {
                Glyph = "\uE710",
                FontFamily = AppFonts.SegoeFluent
            }
        };
        assignOnlyItem.Click += async (_, _) => await StartSelectedGpusDeploymentAsync(GpuDeploymentMode.AddWithoutDrivers);
        var setupMenu = new MenuFlyout
        {
            Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight
        };
        setupMenu.Items.Add(assignOnlyItem);
        beginSelectDropBtn.Flyout = setupMenu;

        beginSelectSep.Background = Brush("TextOnAccentFillColorPrimaryBrush");
        beginSelectSep.Opacity = 0.14;

        var beginSelectSplit = new Grid();
        beginSelectSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        beginSelectSplit.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(beginSelectBtn, 0);
        Grid.SetColumn(beginSelectDropBtn, 1);
        Grid.SetColumn(beginSelectSep, 1);
        beginSelectSplit.Children.Add(beginSelectBtn);
        beginSelectSplit.Children.Add(beginSelectDropBtn);
        beginSelectSplit.Children.Add(beginSelectSep);

        selectionHeaderActions = DeviceWorkbench.Actions(backListBtn, beginSelectSplit);

        backListBtn.Click += (_, _) => ShowOverview();
        beginSelectBtn.Click += async (_, _) => await StartSelectedGpusDeploymentAsync(GpuDeploymentMode.AddWithDrivers);

        emptyHostList.Text = L10n.Get(IsNpu ? "Npu_NoHostAdapters" : "Gpu_NoHostAdapters");
        emptyHostList.Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["DescriptionStyle"];
        pickerScroll = Scrollable(hostGpuList);

        overview.Content = assignedList;
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(overview);
        panel.Children.Add(BuildDeploymentPanel());

        var root = new Grid();
        var overviewScroll = Scrollable(panel);
        attached = new DeviceWorkbench.AttachedDeviceList(overviewScroll, assignedList);
        root.Children.Add(overviewScroll);
        root.Children.Add(selection);
        root.Children.Add(quotaSubpage);
        SetBody(root, handlesScrolling: true);
        InitializeQuotaExtensionHooks();

        static ScrollViewer Scrollable(UIElement content) => new()
        {
            Content = content,
            Padding = new Thickness(0, 0, 16, 20),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }

    private Task StartSelectedGpusDeploymentAsync(GpuDeploymentMode mode)
    {
        var chosen = hostGpuCatalog
            .Where(g => !string.IsNullOrWhiteSpace(g.InstanceId) && selectedHostGpuIds.Contains(g.InstanceId))
            .ToList();
        if (chosen.Count == 0) return Task.CompletedTask;
        var (quotaItems, quotaDrafts) = CollectSelectedGpuQuotas(chosen, mode);
        return RunGpuOperationAsync(() => StartDeploymentAsync(chosen, mode, quotaItems, quotaDrafts));
    }

    protected override async Task LoadAsync()
    {
        if (!CanReleaseWorkflow()) throw new ArgumentException(L10n.Get("Gpu_UnfinishedDeployment"));
        await RefreshAssignmentsAsync();
    }

    protected override bool CanRevalidate => !working && !closing && overview.Visibility == Visibility.Visible;

    private async Task RefreshAssignmentsAsync()
    {
        var stateTask = AppBackend.Current.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(CancellationToken);
        var assignTask = PresentSettingsAsync(VmSettingsCache.GpuAssignments, ApplyAssignments, AreAssignmentsEqual);
        await Task.WhenAll(stateTask, assignTask).WaitAsync(CancellationToken);
        var stateResult = await stateTask;
        bool nextKnown = stateResult.HasData;
        VmState nextPower = nextKnown ? stateResult.Data!.State : VmState.Unknown;
        if (powerStateKnown != nextKnown || powerState != nextPower)
        {
            powerStateKnown = nextKnown;
            powerState = nextPower;
            if (!closing && !IsStopped)
            {
                if (overview.Visibility == Visibility.Visible) RenderAssignedList();
                else if (selection.Visibility == Visibility.Visible) UpdateBeginSelectionState();
                else if (quotaSubpage.Visibility == Visibility.Visible && activeQuotaAssignment != null)
                    RenderQuotaSubpage(activeQuotaAssignment, preserveDraft: true);
            }
        }
    }

    private void InvalidateAssignments()
    {
        SettingsCache.Invalidate(VmId, VmSettingsCache.GpuAssignments);
        HostInventory.InvalidateGpus();
    }

    private void ApplyAssignments(IReadOnlyList<VmGpuAssignment> assignments)
    {
        if (closing || IsStopped) return;
        if (unconfirmedRemovals.TryGetValue(RemovalStateKey, out var pendingRemoval) &&
            !assignments.Any(a => string.Equals(a.AdapterId, pendingRemoval.AdapterId, StringComparison.OrdinalIgnoreCase)))
        {
            unconfirmedRemovals.TryRemove(RemovalStateKey, out _);
        }
        currentAssignments = assignments.Where(a => a.DeviceKind == deviceKind).ToList();
        RenderAssignedList();
    }

    private void RenderAssignedList()
    {
        if (closing || IsStopped) return;
        attached.Clear();
        assignedList.Children.Clear();
        if (unconfirmedRemovals.TryGetValue(RemovalStateKey, out var pendingRemoval))
            assignedList.Children.Add(BuildUnconfirmedRemovalBanner(pendingRemoval.Detail));
        assignedList.Children.Add(BuildAddGpuRowCard(isEmpty: currentAssignments.Count == 0));
        foreach (VmGpuAssignment gpu in currentAssignments)
            assignedList.Children.Add(BuildAssignedGpuCard(gpu));
        attached.Fit();
    }

    private Border BuildUnconfirmedRemovalBanner(string detail)
    {
        string cleanDetail = CoreMessageResolver.CleanDisplayText(detail);
        var (background, _, _, _) = FloatingNoticeBanner.ResolveBannerAppearance(InfoBarSeverity.Error);
        var icon = FloatingNoticeBanner.CreateNoticeBadge(ActualTheme, InfoBarSeverity.Error);
        var text = new TextBlock
        {
            Text = cleanDetail,
            FontSize = 13,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var refreshBtn = new Button
        {
            Content = L10n.Get("Action_RefreshStatus"),
            Height = 24,
            MinHeight = 24,
            Padding = new Thickness(10, 0, 10, 0),
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        refreshBtn.Click += (_, _) => _ = UnlockAndReloadAsync();

        var lead = new Grid { ColumnSpacing = 12 };
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        lead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        lead.Children.Add(icon);
        Grid.SetColumn(text, 1);
        lead.Children.Add(text);

        var banner = new Border
        {
            MinHeight = 36,
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 7, 12, 7),
            BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
            Background = ThemeHelper.ThemeBrush(this, background),
            Child = DeviceWorkbench.Split(lead, refreshBtn)
        };
        ToolTipService.SetToolTip(banner, cleanDetail);
        return banner;
    }

    private static Border WrapDisabledTooltip(FrameworkElement child, string tooltip)
    {
        var host = new Border
        {
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = child.HorizontalAlignment,
            VerticalAlignment = child.VerticalAlignment,
            Child = child
        };
        ToolTipService.SetToolTip(host, CoreMessageResolver.CleanDisplayText(tooltip));
        return host;
    }

    private UIElement BuildAssignedGpuCard(VmGpuAssignment gpu)
    {
        string cardKey = string.IsNullOrWhiteSpace(gpu.AdapterId)
            ? (gpu.HostDeviceInstanceId ?? gpu.Name ?? Guid.NewGuid().ToString())
            : gpu.AdapterId;

        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var iconBadge = BuildGpuIconBadge(gpu.Manu, gpu.Name, 38);
        Grid.SetColumn(iconBadge, 0);
        headerGrid.Children.Add(iconBadge);

        var quotaSlot = InspectGpuQuotaExtension();
        var savedQuota = !IsNpu && quotaSlot.Visible ? GetSavedGpuQuota(ResolveGpuQuotaAdapterKey(gpu)) : null;
        var quotaSummary = savedQuota != null ? FormatGpuQuotaCardSummary(savedQuota) : null;

        var title = new TextBlock
        {
            Text = NormalizeDeviceTitle(gpu.Name, gpu.DeviceKind == GpuDeviceKind.Npu),
            FontSize = 15,
            FontWeight = FontWeights.Normal,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        if (quotaSummary != null)
        {
            var identityStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            identityStack.Children.Add(title);
            identityStack.Children.Add(new TextBlock
            {
                Text = quotaSummary.Text,
                FontSize = 12,
                Foreground = quotaSummary.Caution
                    ? ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush")
                    : Brush("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            Grid.SetColumn(identityStack, 1);
            headerGrid.Children.Add(identityStack);
        }
        else
        {
            Grid.SetColumn(title, 1);
            headerGrid.Children.Add(title);
        }

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center
        };

        bool canMutate = CanMutateGpu;
        string? lockReason = canMutate ? null : ResolveMutationLockReason();

        UIElement? quotaControl = savedQuota != null
            ? BuildAssignedGpuQuotaActionButton(gpu, quotaSlot, savedQuota, quotaSummary, canMutate, lockReason)
            : null;
        if (quotaControl != null)
            actions.Children.Add(quotaControl);

        UIElement? updateControl = null;
        // The deployment command refreshes the host catalog by device ID. A missing
        // version in the assignment snapshot must not hide the GPU retry action.
        bool knownVersion = !string.IsNullOrWhiteSpace(gpu.DriverVersion) && gpu.DriverVersion.Trim() != "--";
        bool hasUpdate = gpu.HasDriverUpdate && (IsNpu || knownVersion);
        bool canRedeploy = !string.IsNullOrWhiteSpace(gpu.HostDeviceInstanceId)
            && gpu.HostDeviceInstanceId.Trim() != "--" && (!IsNpu || knownVersion);
        if (hasUpdate || canRedeploy)
        {
            updateControl = BuildDriverActionButton(gpu, hasUpdate, canMutate, lockReason);
            actions.Children.Add(updateControl);
        }

        var removeBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uF34D",
                FontFamily = AppFonts.FluentSystem,
                FontSize = 15.5
            },
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["RoundIconButtonStyle"],
            IsEnabled = canMutate
        };
        string removeLabel = L10n.Get(IsNpu ? "Npu_Remove" : "Gpu_Remove");
        if (canMutate) ToolTipService.SetToolTip(removeBtn, removeLabel);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(removeBtn, removeLabel);
        removeBtn.Tapped += (_, e) => e.Handled = true;
        removeBtn.Click += async (_, _) => await RunGpuOperationAsync(() => RemoveAssignmentAsync(gpu));
        FrameworkElement removeControl = !canMutate && !string.IsNullOrWhiteSpace(lockReason)
            ? WrapDisabledTooltip(removeBtn, lockReason)
            : removeBtn;
        if (!ReferenceEquals(removeControl, removeBtn))
            removeControl.Tapped += (_, e) => e.Handled = true;
        actions.Children.Add(removeControl);

        var chevronIcon = new FontIcon
        {
            Glyph = "\uE70D",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 12,
            Foreground = Brush("TextFillColorSecondaryBrush")
        };
        var chevronHost = new Grid
        {
            Width = 26,
            Height = 26,
            VerticalAlignment = VerticalAlignment.Center
        };
        chevronHost.Children.Add(chevronIcon);
        actions.Children.Add(chevronHost);

        Grid.SetColumn(actions, 2);
        headerGrid.Children.Add(actions);

        var detailsGrid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        detailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        detailsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        string manu = NormalizeVendorText(gpu.Manu);
        string vendor = NormalizeVendorText(gpu.Vendor);
        string memoryLabel = gpu.DeviceKind == GpuDeviceKind.Npu
            ? L10n.Get("Overview_NpuSharedMemory")
            : L10n.Get("Overview_GpuMemory");
        bool isUma = gpu.DeviceKind == GpuDeviceKind.Npu || gpu.MemoryBytes is <= 512UL * 1024 * 1024;
        ulong? displayMemoryBytes = isUma
            ? (gpu.SharedSystemMemoryBytes is > 0 ? gpu.SharedSystemMemoryBytes : gpu.MemoryBytes)
            : (gpu.MemoryBytes is > 0 ? gpu.MemoryBytes : gpu.SharedSystemMemoryBytes);
        string memoryText = displayMemoryBytes is > 0
            ? FormatMemoryCapacityBytes(displayMemoryBytes.Value)
            : "--";
        string? guestDriver = string.IsNullOrWhiteSpace(gpu.GuestDriverVersion) ? null : gpu.GuestDriverVersion;
        string hostDriver = string.IsNullOrWhiteSpace(gpu.DriverVersion) ? "--" : gpu.DriverVersion;
        string driverText = guestDriver != null
            ? (hasUpdate ? L10n.Format("Gpu_HostVersion", guestDriver, hostDriver) : guestDriver)
            : (hostDriver != "--" ? L10n.Format("Gpu_NotDeployed", hostDriver) : "--");

        var c0 = BuildKvCell(L10n.Get("Overview_GpuChipVendor"), manu);
        Grid.SetColumn(c0, 0);
        Grid.SetRow(c0, 0);
        detailsGrid.Children.Add(c0);

        var c1 = BuildKvCell(L10n.Get("Overview_GpuBoardVendor"), vendor);
        Grid.SetColumn(c1, 1);
        Grid.SetRow(c1, 0);
        detailsGrid.Children.Add(c1);

        var c2 = BuildKvCell(L10n.Get("Overview_GpuDriverVersion"), driverText);
        Grid.SetColumn(c2, 0);
        Grid.SetRow(c2, 1);
        detailsGrid.Children.Add(c2);

        var c3 = BuildKvCell(memoryLabel, memoryText);
        Grid.SetColumn(c3, 1);
        Grid.SetRow(c3, 1);
        detailsGrid.Children.Add(c3);

        string instanceText = string.IsNullOrWhiteSpace(gpu.HostDeviceInstanceId) ? "--" : gpu.HostDeviceInstanceId;
        var c4 = BuildKvCell(L10n.Get("Overview_GpuDevicePath"), instanceText);
        Grid.SetColumn(c4, 0);
        Grid.SetRow(c4, 2);
        Grid.SetColumnSpan(c4, 2);
        detailsGrid.Children.Add(c4);

        var transparent = new SolidColorBrush(Colors.Transparent);
        var hoverBrush = ThemeHelper.TryBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(14, 255, 255, 255));
        var headerHost = new Border
        {
            Padding = new Thickness(16, 12, 16, 12),
            MinHeight = 62,
            Background = transparent,
            CornerRadius = new CornerRadius(7),
            Child = headerGrid
        };
        var divider = new Border
        {
            Height = 1,
            Background = ThemeHelper.TryBrush("DividerStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            Visibility = Visibility.Collapsed
        };
        var bodyHost = new Border
        {
            Padding = new Thickness(16, 12, 16, 14),
            Visibility = Visibility.Collapsed,
            Child = detailsGrid
        };

        void ApplyExpandedVisual(bool expanded)
        {
            if (expanded == (bodyHost.Visibility == Visibility.Visible)) return;
            chevronIcon.Glyph = expanded ? "\uE70E" : "\uE70D";
            headerHost.CornerRadius = expanded ? new CornerRadius(7, 7, 0, 0) : new CornerRadius(7);
            divider.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            bodyHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        }

        var toggle = attached.Register(cardKey, bodyHost, ApplyExpandedVisual, autoExpand: !IsNpu);
        headerHost.PointerEntered += (_, _) => headerHost.Background = hoverBrush;
        headerHost.PointerExited += (_, _) => headerHost.Background = transparent;
        headerHost.PointerCanceled += (_, _) => headerHost.Background = transparent;
        headerHost.Tapped += (_, e) =>
        {
            if (e.Handled
                || (quotaControl != null && IsDescendantOf(e.OriginalSource as DependencyObject, quotaControl))
                || IsDescendantOf(e.OriginalSource as DependencyObject, removeControl)
                || (updateControl != null && IsDescendantOf(e.OriginalSource as DependencyObject, updateControl)))
            {
                return;
            }
            toggle();
        };

        var cardStack = new StackPanel();
        cardStack.Children.Add(headerHost);
        cardStack.Children.Add(divider);
        cardStack.Children.Add(bodyHost);

        return new Border
        {
            Background = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = cardStack
        };
    }

    private UIElement BuildDriverActionButton(VmGpuAssignment gpu, bool hasUpdate, bool enabled, string? lockReason)
    {
        var glyph = new FontIcon
        {
            Glyph = hasUpdate ? "\uE898" : "\uE72C",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 15,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var btn = new Button
        {
            Content = glyph,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["RoundIconButtonStyle"],
            IsEnabled = enabled
        };
        string tip = !hasUpdate
            ? L10n.Get("Gpu_RedeployDriver")
            : L10n.Format(string.IsNullOrWhiteSpace(gpu.GuestDriverVersion)
                ? "Gpu_InstallDriverVersion" : "Gpu_UpdateDriverVersion", gpu.DriverVersion);
        if (enabled) ToolTipService.SetToolTip(btn, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tip);
        btn.Tapped += (_, e) => e.Handled = true;
        btn.Click += async (_, _) => await UiEvent.RunAsync(() => RunGpuOperationAsync(() => UpdateDriversAsync(gpu)));

        if (!hasUpdate)
            return !enabled && !string.IsNullOrWhiteSpace(lockReason) ? WrapDisabledTooltip(btn, lockReason) : btn;

        var dot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Fill = new SolidColorBrush(Color.FromArgb(255, 255, 59, 48)),
            Stroke = ThemeHelper.TryBrush("SolidBackgroundFillColorTertiaryBrush", Color.FromArgb(255, 42, 42, 42)),
            StrokeThickness = 1.5,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 1, 0),
            Opacity = enabled ? 1.0 : 0.4,
            IsHitTestVisible = false
        };

        var host = new Grid
        {
            Width = 36,
            Height = 36,
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center
        };
        if (!enabled && !string.IsNullOrWhiteSpace(lockReason))
        {
            ToolTipService.SetToolTip(host, CoreMessageResolver.CleanDisplayText(lockReason));
            host.Tapped += (_, e) => e.Handled = true;
        }
        host.Children.Add(btn);
        host.Children.Add(dot);
        return host;
    }

    private Border BuildKvCell(string title, string value)
    {
        var headRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6
        };

        headRow.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });

        var valueText = new TextBlock
        {
            Text = value,
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            IsTextSelectionEnabled = true
        };
        if (!string.IsNullOrWhiteSpace(value) && value != "--")
            ToolTipService.SetToolTip(valueText, value);

        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(headRow);
        stack.Children.Add(valueText);

        return new Border
        {
            Background = Brush("VmKvWellBrush"),
            BorderBrush = Brush("VmKvWellBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 14, 10),
            Child = stack
        };
    }

    private UIElement BuildAddGpuRowCard(bool isEmpty)
    {
        var rowGrid = new Grid { ColumnSpacing = 12 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(7),
            Background = ThemeHelper.TryBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(16, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("DividerStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = "\uE710",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 16,
                Foreground = Brush("TextFillColorPrimaryBrush")
            }
        };
        Grid.SetColumn(badge, 0);
        rowGrid.Children.Add(badge);

        var title = new TextBlock
        {
            Text = L10n.Get(IsNpu ? "Npu_Add" : "Gpu_Add"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = Brush("TextFillColorPrimaryBrush")
        };
        Grid.SetColumn(title, 1);
        rowGrid.Children.Add(title);

        bool canMutate = CanMutateGpu;
        var button = new Button
        {
            Content = rowGrid,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["VmSelectorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = ThemeHelper.TryBrush(isEmpty ? "CardBackgroundFillColorDefaultBrush" : "SubtleFillColorTertiaryBrush", Color.FromArgb(10, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(16, 12, 16, 12),
            MinHeight = 64,
            IsEnabled = canMutate
        };
        button.Click += async (_, _) =>
        {
            if (working || closing || !CanMutateGpu) return;
            await RunAsync(ShowSelectionAsync);
            UpdateBeginSelectionState();
        };
        if (!canMutate && ResolveMutationLockReason() is { Length: > 0 } lockReason)
            return WrapDisabledTooltip(button, lockReason);
        return button;
    }

    private Task ShowSelectionAsync()
    {
        EnsureCanMutateGpu();
        selectedHostGpuIds.Clear();
        activeSelectionQuotaKey = null;
        return PresentAsync(HostInventory.TryGetGpus, () => HostInventory.GetGpusAsync(false, CancellationToken),
            ApplyHostGpus, () => !working && !closing && selection.Visibility == Visibility.Visible,
            areEqual: AreHostGpusEqual);
    }

    private static bool AreAssignmentsEqual(IReadOnlyList<VmGpuAssignment> left, IReadOnlyList<VmGpuAssignment> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.DeviceKind != b.DeviceKind ||
                !string.Equals(a.AdapterId, b.AdapterId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.HostDeviceInstanceId, b.HostDeviceInstanceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
                !string.Equals(a.Manu, b.Manu, StringComparison.Ordinal) ||
                !string.Equals(a.Vendor, b.Vendor, StringComparison.Ordinal) ||
                !string.Equals(a.DriverVersion, b.DriverVersion, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.GuestDriverVersion, b.GuestDriverVersion, StringComparison.OrdinalIgnoreCase) ||
                a.MemoryBytes != b.MemoryBytes ||
                a.SharedSystemMemoryBytes != b.SharedSystemMemoryBytes)
                return false;
        }
        return true;
    }

    private static bool AreHostGpusEqual(IReadOnlyList<HostGpuInfo> left, IReadOnlyList<HostGpuInfo> right)
    {
        if (ReferenceEquals(left, right)) return true;
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.DeviceKind != b.DeviceKind ||
                a.IsPartitionable != b.IsPartitionable ||
                !string.Equals(a.InstanceId, b.InstanceId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
                !string.Equals(a.Manu, b.Manu, StringComparison.Ordinal) ||
                !string.Equals(a.Vendor, b.Vendor, StringComparison.Ordinal) ||
                !string.Equals(a.DriverVersion, b.DriverVersion, StringComparison.OrdinalIgnoreCase) ||
                a.MemoryBytes != b.MemoryBytes ||
                a.SharedSystemMemoryBytes != b.SharedSystemMemoryBytes)
                return false;
        }
        return true;
    }

    private void ApplyHostGpus(IReadOnlyList<HostGpuInfo> catalog)
    {
        if (closing || IsStopped) return;
        hostGpuCatalog = catalog.Where(g => g.DeviceKind == deviceKind).ToList();
        RebuildHostGpuPickerRows();

        UpdateBeginSelectionState();
        overview.Visibility = deployment.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        selection.Visibility = Visibility.Visible;
        SetHeaderTrailingAction(selectionHeaderActions);
    }

    private void RebuildHostGpuPickerRows()
    {
        hostGpuList.Children.Clear();

        var existingKeys = currentAssignments
            .Select(a => a.HostDeviceInstanceId)
            .Where(k => !string.IsNullOrEmpty(k))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        selectedHostGpuIds.IntersectWith(hostGpuCatalog.Where(gpu => gpu.IsPartitionable && !existingKeys.Contains(gpu.InstanceId))
            .Select(gpu => gpu.InstanceId));
        if (!string.IsNullOrEmpty(activeSelectionQuotaKey) &&
            !hostGpuCatalog.Any(g => selectedHostGpuIds.Contains(g.InstanceId) &&
                string.Equals(ResolveGpuQuotaAdapterKey(g), activeSelectionQuotaKey, StringComparison.OrdinalIgnoreCase)))
        {
            activeSelectionQuotaKey = null;
        }
        selection.Content = hostGpuCatalog.Count == 0 ? emptyHostList : pickerScroll;

        var sortedGpus = hostGpuCatalog
            .OrderBy(g => !g.IsPartitionable ? 2 : (!string.IsNullOrEmpty(g.InstanceId) && existingKeys.Contains(g.InstanceId) ? 1 : 0))
            .ToList();

        var quotaSlot = InspectGpuQuotaExtension();
        foreach (HostGpuInfo gpu in sortedGpus)
        {
            string normalizedKey = gpu.InstanceId;
            bool alreadyAdded = !string.IsNullOrEmpty(normalizedKey) && existingKeys.Contains(normalizedKey);
            bool canSelect = gpu.IsPartitionable && !alreadyAdded;
            hostGpuList.Children.Add(BuildHostGpuPickerRow(gpu, alreadyAdded, canSelect, quotaSlot));
        }
    }

    private UIElement BuildHostGpuPickerRow(HostGpuInfo gpu, bool alreadyAdded, bool canSelect, GpuQuotaSlotState quotaSlot)
    {
        var checkBox = new CheckBox
        {
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = canSelect,
            IsChecked = false
        };

        var accentBar = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(0, 2, 2, 0),
            Background = Brush("VmAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(-16, 2, 0, 2),
            Visibility = Visibility.Collapsed
        };

        var rowGrid = new Grid { ColumnSpacing = 12 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(checkBox, 0);
        rowGrid.Children.Add(checkBox);

        var icon = BuildGpuIconBadge(gpu.Manu, gpu.Name, 38);
        Grid.SetColumn(icon, 1);
        rowGrid.Children.Add(icon);

        string boardVendor = NormalizeVendorText(gpu.Vendor) is not "--" and var v
            ? v
            : NormalizeVendorText(gpu.Manu);

        var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        infoStack.Children.Add(new TextBlock
        {
            Text = gpu.Name,
            FontSize = 14,
            FontWeight = FontWeights.Normal,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        infoStack.Children.Add(new TextBlock
        {
            Text = boardVendor,
            FontSize = 12,
            Foreground = Brush("TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1
        });
        Grid.SetColumn(infoStack, 2);
        rowGrid.Children.Add(infoStack);

        FrameworkElement? quotaBtn = null;
        Border? quotaDrawer = null;
        Action<bool> onQuotaSelectionChanged = _ => { };
        var badgeRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (!gpu.IsPartitionable || alreadyAdded)
        {
            badgeRow.Children.Add(new Border
            {
                Background = ThemeHelper.TryBrush("VmBadgeBrush", Color.FromArgb(14, 255, 255, 255)),
                BorderBrush = Brush("VmKvWellBorderBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = !gpu.IsPartitionable ? L10n.Get("Gpu_NoPartitionSupport") : L10n.Get("Gpu_AlreadyAdded"),
                    FontSize = 11,
                    Foreground = Brush("TextFillColorSecondaryBrush")
                }
            });
        }
        else if (canSelect && !IsNpu && quotaSlot.Visible)
        {
            (quotaBtn, quotaDrawer, onQuotaSelectionChanged) = BuildPickerRowQuotaControls(gpu, quotaSlot);
            if (quotaBtn != null)
                badgeRow.Children.Add(quotaBtn);
        }
        if (badgeRow.Children.Count > 0)
        {
            Grid.SetColumn(badgeRow, 3);
            rowGrid.Children.Add(badgeRow);
        }

        var containerGrid = new Grid();
        containerGrid.Children.Add(accentBar);
        containerGrid.Children.Add(rowGrid);

        var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
        var hoverBg = ThemeHelper.TryBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(14, 255, 255, 255));
        var selectedBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
        var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));
        var selectedStroke = AccentBorderBrush(0.35);

        var rowCard = new Border
        {
            Background = defaultBg,
            BorderBrush = defaultStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(16, 12, 16, 12),
            Opacity = canSelect ? 1.0 : 0.48,
            Child = containerGrid
        };

        void SyncVisual(bool selected)
        {
            rowCard.Background = selected ? selectedBg : defaultBg;
            rowCard.BorderBrush = selected ? selectedStroke : defaultStroke;
            accentBar.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            onQuotaSelectionChanged(selected);
        }

        void SetSelected(bool selected)
        {
            if (!canSelect || string.IsNullOrWhiteSpace(gpu.InstanceId)) return;
            if (selected) selectedHostGpuIds.Add(gpu.InstanceId);
            else
            {
                selectedHostGpuIds.Remove(gpu.InstanceId);
                if (string.Equals(activeSelectionQuotaKey, ResolveGpuQuotaAdapterKey(gpu), StringComparison.OrdinalIgnoreCase))
                    activeSelectionQuotaKey = null;
            }
            SyncVisual(selected);
            UpdateBeginSelectionState();
        }

        checkBox.IsChecked = selectedHostGpuIds.Contains(gpu.InstanceId);
        SyncVisual(checkBox.IsChecked == true);
        bool suppress = false;
        checkBox.Checked += (_, _) =>
        {
            if (suppress) return;
            SetSelected(true);
        };
        checkBox.Unchecked += (_, _) =>
        {
            if (suppress) return;
            SetSelected(false);
        };
        if (canSelect)
        {
            rowCard.PointerEntered += (_, _) =>
            {
                if (checkBox.IsChecked != true) rowCard.Background = hoverBg;
            };
            rowCard.PointerExited += (_, _) =>
            {
                rowCard.Background = checkBox.IsChecked == true ? selectedBg : defaultBg;
            };
            rowCard.PointerCanceled += (_, _) =>
            {
                rowCard.Background = checkBox.IsChecked == true ? selectedBg : defaultBg;
            };
            rowCard.PointerPressed += (_, e) =>
            {
                if (IsDescendantOf(e.OriginalSource as DependencyObject, checkBox)
                    || (quotaBtn != null && IsDescendantOf(e.OriginalSource as DependencyObject, quotaBtn)))
                    return;
                suppress = true;
                bool next = checkBox.IsChecked != true;
                checkBox.IsChecked = next;
                suppress = false;
                SetSelected(next);
            };
        }

        if (quotaDrawer != null)
        {
            var itemStack = new StackPanel { Spacing = 8 };
            itemStack.Children.Add(rowCard);
            itemStack.Children.Add(quotaDrawer);
            return itemStack;
        }

        return rowCard;
    }

    private void UpdateBeginSelectionState()
    {
        bool busy = working || closing || IsBusy;
        bool canBegin = !busy && CanMutateGpu && selectedHostGpuIds.Count > 0;
        backListBtn.IsEnabled = !busy;
        beginSelectBtn.IsEnabled = canBegin;
        beginSelectDropBtn.IsEnabled = canBegin;
        beginSelectSep.Opacity = canBegin ? 0.22 : 0.12;
    }

    private async Task UpdateDriversAsync(VmGpuAssignment assignment)
    {
        EnsureCanMutateGpu();
        var catalog = await HostInventory.GetGpusAsync(true, gpuReads.Token);
        if (closing || IsStopped) return;
        var gpu = catalog.SingleOrDefault(item =>
            string.Equals(item.InstanceId, assignment.HostDeviceInstanceId, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException(L10n.Get(IsNpu ? "Npu_HostMissing" : "Gpu_HostGpuMissing"));
        await StartDeploymentAsync((HostGpuInfo[])[gpu], GpuDeploymentMode.UpdateDrivers);
    }

    private async Task RemoveAssignmentAsync(VmGpuAssignment assignment)
    {
        if (closing || IsStopped) return;
        EnsureCanMutateGpu();
        BackendResult result;
        try { result = await Task.Run(() => backend.Settings.RemoveGpuPartitionAsync(query, VmId, assignment)); }
        catch (Exception ex) { result = BackendResult.Fail(ex.Message, exception: ex); }
        bool removalOutcomeUnknown = result.ErrorKind == BackendErrorKind.OutcomeUnknown;
        var presented = result.Success ? null : CoreMessageResolver.PresentError(result);
        string resolvedSummary = presented?.Summary ?? string.Empty;
        string resolvedDetail = presented?.Detail ?? string.Empty;
        string summary = removalOutcomeUnknown
            ? L10n.Get("Gpu_RemovalUnknown") + resolvedSummary
            : resolvedSummary;
        string detail = removalOutcomeUnknown
            ? L10n.Get("Gpu_RemovalUnknown") + resolvedDetail
            : resolvedDetail;
        if (removalOutcomeUnknown)
            unconfirmedRemovals[RemovalStateKey] = (assignment.AdapterId, summary);
        else
            unconfirmedRemovals.TryRemove(RemovalStateKey, out _);
        InvalidateAssignments();
        NotifyChanged();

        string? refreshError = null;
        try { await RefreshAssignmentsAsync(); }
        catch (Exception ex) { refreshError = L10n.Format("Gpu_RefreshAssignmentsFailed", CoreMessageResolver.ResolveException(ex)); }
        if (!result.Success || removalOutcomeUnknown)
        {
            string combinedSummary = string.Join(Environment.NewLine, new[] { summary, refreshError }.Where(text => !string.IsNullOrWhiteSpace(text)));
            string combinedDetail = string.Join(Environment.NewLine, new[] { detail, refreshError }.Where(text => !string.IsNullOrWhiteSpace(text)));
            if (removalOutcomeUnknown && !closing && !IsStopped)
                ShowError(combinedSummary, L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync, combinedDetail);
            else
                Notice(combinedSummary, InfoBarSeverity.Error, combinedDetail);
            return;
        }
        string gpuName = NormalizeDeviceTitle(assignment.Name, IsNpu);
        Notice(L10n.Format(IsNpu ? "Npu_AssignmentRemoved" : "Gpu_AssignmentRemoved", gpuName) + (refreshError == null ? string.Empty : "\n" + refreshError),
            refreshError == null ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
    }

    private static string NormalizeDeviceTitle(string? name, bool isNpu) =>
        string.IsNullOrWhiteSpace(name) || string.Equals(name, "Unknown Device", StringComparison.OrdinalIgnoreCase)
            ? L10n.Get(isNpu ? "Dash_Sub_Npu" : "Overview_Gpu")
            : name;

    private static string NormalizeVendorText(string? value) =>
        string.IsNullOrWhiteSpace(value)
        || string.Equals(value, "Default", StringComparison.OrdinalIgnoreCase)
        || string.Equals(value, "Unknown", StringComparison.OrdinalIgnoreCase)
            ? "--"
            : value;

    private void ShowOverview(bool force = false)
    {
        if ((!force && working) || closing) return;
        standaloneQuotaViewActive = false;
        standaloneQuotaWaitingForDecision = false;
        SetHeaderTrailingAction(null);
        overview.Visibility = Visibility.Visible;
        selection.Visibility = deployment.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        attached.Fit();
    }

    private Task RunGpuOperationAsync(Func<Task> action)
    {
        if (working || closing || IsStopped || IsBusy) return Task.CompletedTask;
        ClearOperationFeedback();
        working = true;
        RefreshActions();
        operation = RunOperationCoreAsync(action);
        return operation;
    }

    private async Task RunOperationCoreAsync(Func<Task> action)
    {
        BeginExternalWrite();
        try { await action(); }
        catch (OperationCanceledException) when (closing || IsStopped || CancellationToken.IsCancellationRequested)
        {
            // The view is already leaving. Its final snapshot remains available to cleanup.
        }
        catch (ActionableException ex)
        {
            if (closing && !IsStopped)
            {
                if (!gpuStopFailures.Contains(ex.Message)) gpuStopFailures.Add(ex.Message);
            }
            else
            {
                ShowError(ex.Message, ex.ActionLabel, ex.OnAction);
            }
            if (workflow != null) ApplySnapshot(workflow, workflow.GetStatus());
        }
        catch (Exception ex)
        {
            Notice(CoreMessageResolver.PresentException(ex), InfoBarSeverity.Error);
            if (workflow != null) ApplySnapshot(workflow, workflow.GetStatus());
        }
        finally
        {
            EndExternalWrite();
            working = false;
            RefreshActions();
        }
    }

    private void Notice(AppPresentedError presented, InfoBarSeverity severity) =>
        Notice(presented.Summary, severity, presented.Detail);

    private void Notice(string text, InfoBarSeverity severity, string? detail = null)
    {
        if (severity == InfoBarSeverity.Error)
        {
            if (closing && !IsStopped)
            {
                string summary = string.IsNullOrWhiteSpace(text) ? L10n.Get("Err_NoValidData") : text;
                if (!gpuStopFailures.Contains(summary)) gpuStopFailures.Add(summary);
                return;
            }
            ShowError(text, null, null, detail);
        }
        else if (!closing && !IsStopped)
        {
            if (severity == InfoBarSeverity.Success) ShowAppliedToast(text);
            else ShowInformation(text, severity);
        }
    }

    private bool CopyTextToClipboard(string value, string label)
    {
        try
        {
            var data = new DataPackage();
            data.SetText(value);
            Clipboard.SetContent(data);
            Clipboard.Flush();
            ShowAppliedToast(L10n.Format("Common_CopiedLabel", label));
            return true;
        }
        catch (Exception ex)
        {
            Notice(L10n.Format("Dev_CopyFailed", CoreMessageResolver.ResolveException(ex)), InfoBarSeverity.Error);
            return false;
        }
    }

    private static FrameworkElement BuildGpuIconBadge(string? manu, string? name, double size)
    {
        GpuIconVisual visual = GpuIconSource.GetVisual(manu, name);
        var host = new Grid { Width = size, Height = size };
        host.Children.Add(new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(visual.Background)
        });

        var img = new Image
        {
            Source = visual.Image,
            Width = size,
            Height = size,
            Stretch = Stretch.UniformToFill,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        var clipHost = new Grid
        {
            Width = size,
            Height = size,
            Background = new SolidColorBrush(Colors.Transparent),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        clipHost.Children.Add(img);
        AttachRoundedClip(clipHost, (float)size, 6f);
        host.Children.Add(clipHost);

        host.Children.Add(new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(6),
            BorderBrush = new SolidColorBrush(visual.BorderColor),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false
        });
        return host;
    }

    private static void AttachRoundedClip(FrameworkElement element, float fallbackSize, float radius)
    {
        void Apply()
        {
            try
            {
                float width = element.ActualWidth > 0 ? (float)element.ActualWidth : fallbackSize;
                float height = element.ActualHeight > 0 ? (float)element.ActualHeight : fallbackSize;
                var visual = ElementCompositionPreview.GetElementVisual(element);
                var compositor = visual.Compositor;
                var rect = compositor.CreateRoundedRectangleGeometry();
                rect.Size = new Vector2(width, height);
                rect.CornerRadius = new Vector2(radius, radius);
                visual.Clip = compositor.CreateGeometricClip(rect);
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or NotSupportedException)
            {
                // Rounded clipping is optional when the compositor is unavailable.
            }
        }

        Apply();
        element.Loaded += (_, _) => Apply();
        element.SizeChanged += (_, _) => Apply();
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (var current = node; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor)) return true;
        }
        return false;
    }

    private static Brush AccentBorderBrush(double opacity = 0.35)
    {
        if (Brush("VmAccentBrush") is SolidColorBrush accent)
        {
            byte a = (byte)Math.Clamp((int)Math.Round(opacity * 255), 0, 255);
            return new SolidColorBrush(Color.FromArgb(a, accent.Color.R, accent.Color.G, accent.Color.B));
        }
        return Brush("VmAccentBrush");
    }

    private static string FormatMemoryCapacityBytes(ulong bytes)
    {
        if (bytes == 0) return "0 MB";
        if (bytes >= 1024UL * 1024 * 1024)
        {
            double gb = bytes / (1024d * 1024 * 1024);
            return gb >= 10 || Math.Abs(gb - Math.Round(gb)) < 0.05 ? $"{gb:0} GB" : $"{gb:0.0} GB";
        }
        return ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatBytes(bytes, binary: false, maxDecimals: 0);
    }

#if DEBUG
    internal void ShowDebugOverviewSnapshot()
    {
        ShowOverview();
        if (assignedList.Children.Count == 0) RenderAssignedList();
    }

    internal async Task ShowDebugSelectionSnapshotAsync(string key)
    {
        await Task.Delay(200);
        for (int i = 0; i < 60 && IsBusy; i++)
            await Task.Delay(50);
        powerState = VmState.PoweredOff;
        powerStateKnown = true;
        if (key is "vm-gpu-redeploy" or "vm-gpu-update")
        {
            ShowOverview();
            ApplyAssignments((VmGpuAssignment[])[new VmGpuAssignment
            {
                HostDeviceInstanceId = @"ACPI\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\0",
                Name = "Qualcomm(R) Adreno(TM) X1-85 GPU",
                Manu = "Qualcomm Incorporated",
                Vendor = "Qualcomm Incorporated",
                MemoryBytes = 128UL * 1024 * 1024,
                SharedSystemMemoryBytes = 7987UL * 1024 * 1024,
                DriverVersion = "31.0.170.0",
                GuestDriverVersion = key == "vm-gpu-redeploy" ? "31.0.170.0" : "31.0.160.0"
            }]);
            return;
        }
        if (key is "vm-gpu-empty" or "vm-npu-empty")
        {
            ApplyHostGpus([]);
            return;
        }
        await ShowSelectionAsync();
        if (hostGpuList.Children.Count > 0 && hostGpuList.Children[0] is FrameworkElement firstCard)
        {
            var firstCheck = FindDescendant<CheckBox>(firstCard);
            if (firstCheck != null && firstCheck.IsEnabled)
                firstCheck.IsChecked = true;
        }
        UpdateBeginSelectionState();
    }

    private static T? FindDescendant<T>(DependencyObject root) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }
#endif
}
