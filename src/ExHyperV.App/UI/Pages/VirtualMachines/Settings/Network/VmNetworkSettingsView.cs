using ExHyperV.App.Backend;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;

public sealed partial class VmNetworkSettingsView : VmSettingsView
{
    private static readonly ConcurrentDictionary<Guid, string> UncertainOperations = new();
    private static readonly VmNetworkCardExpansion CardExpansion = new();
    private readonly StackPanel page = new() { Padding = new(0, 0, 0, 16) };
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };
    private readonly List<Action> updateIpTiles = [];
    private IReadOnlyDictionary<Guid, string> switches = new Dictionary<Guid, string>();
    private IReadOnlyDictionary<Guid, uint> iovCapacities = new Dictionary<Guid, uint>();
    private readonly Dictionary<Guid, (SwitchMode? Mode, string Label)> switchModes = [];
    private Action? switchModesChanged;
    private IReadOnlyList<VmNetworkAdapter> adapters = [];
    private VmNetworkPolicyDraft? policy;
    private bool loadedSnapshot, loading, running;
    private enum IpReadState { Pending, Reading, Finished }
    private IpReadState ipRead;
    private int ipReadVersion;
    private int generation;
    private VmState power;
    private VmState? powerDuringLoad;
    private bool CanWrite => loadedSnapshot && !IsStopped && !UncertainOperations.ContainsKey(VmId);
    private string? MacLock => AppBackend.Current.Settings.GetMacModificationCondition(power).CanModify
        ? null
        : CoreMessageResolver.ResolveConditionReason(AppBackend.Current.Settings.GetMacModificationCondition(power)) ?? L10n.Get("Net_StaticMacRequiresShutdown");

    private Task UnlockAndReloadAsync() => RunAsync(async () =>
    {
        var previous = HasUnsavedDraft ? policy : null;
        string previousBandwidth = bandwidthText, previousStorm = stormText;
        UncertainOperations.TryRemove(VmId, out var blocked);
        SettingsCache.Invalidate(VmId, VmSettingsCache.NetworkAdapters);
        try { await LoadAsync(); }
        catch
        {
            if (blocked != null) UncertainOperations.TryAdd(VmId, blocked);
            UpdatePolicy();
            throw;
        }
        if (previous != null)
            RestoreUnappliedPolicyDrafts(previous, previousBandwidth, previousStorm, [], securityPartApplied: false);
    });

    protected override void OnPowerStateChanged(VmState resolvedPower, bool isActiveView)
    {
        UpdatePowerState(resolvedPower);
    }

    public VmNetworkSettingsView(Guid vmId) : base(vmId)
    {
        scroll.Content = page;
        scroll.Padding = new Thickness(0, 0, 16, 0);
        SetBody(scroll, handlesScrolling: true);
        ActualThemeChanged += (_, _) =>
        {
            if (IsStopped || (!loadedSnapshot && !loading)) return;
            double offset = scroll.VerticalOffset;
            if (policy != null) RenderPolicy();
            else if (adding) RenderAdd();
            else RenderList();
            scroll.ChangeView(null, offset, null, disableAnimation: true);
        };
        IsEnabledChanged += (_, _) =>
        {
            if (IsEnabled && !IsStopped && loading)
            {
                loading = false;
                RenderList();
            }
        };
        RenderList();
    }

    private sealed record NetworkPageData(DeviceSettings<List<VmNetworkAdapter>> Devices,
        IReadOnlyDictionary<Guid, string> Switches, IReadOnlyDictionary<Guid, uint> Capacities);

    protected override bool CanRevalidate => policy == null && !adding;
    protected override bool HasPendingEdits => HasUnsavedDraft;
    internal override bool HasUnsavedDraft => policy is { } draft && (draft.IsDirty || !TryBandwidth(out _) || !TryStorm(out _));
    internal override bool CanApplyUnsavedDraft => !IsBusy && CanWrite && HasUnsavedDraft && apply?.IsEnabled == true;
    internal override Task<bool> TryApplyUnsavedDraftAsync() =>
        CanApplyUnsavedDraft && policy is { } draft
            ? RunSubmissionAsync(() => ApplyPolicyAsync(draft)) : Task.FromResult(false);

    internal override void DiscardUnsavedDraft()
    {
        if (policy == null) return;
        SetPolicySnapshot(policy.Saved);
        RenderPolicy();
        if (CanWrite) ClearOperationFeedback();
    }

    protected override async Task LoadAsync()
    {
        if (policy == null && PeekPage() == null)
        {
            loadedSnapshot = false;
            loading = true;
            RenderList();
        }

        try { await PresentAsync(PeekPage, ReadPageAsync, ApplySnapshot, () => CanRevalidate, recheckOnActivation: true); }
        catch (Exception ex) when (!IsStopped && ex is not OperationCanceledException)
        {
            loading = false;
            if (policy != null) RenderPolicy();
            else RenderList();
            throw new ActionableException(CoreMessageResolver.ResolveException(ex), L10n.Get("Common_Reload"), UnlockAndReloadAsync);
        }
    }

    private CacheSnapshot<NetworkPageData>? PeekPage()
    {
        var devices = SettingsCache.TryGet(VmId, VmSettingsCache.NetworkAdapters);
        var catalog = HostInventory.TryGetSwitches();
        var capacities = HostInventory.TryGetSwitchIovCapacities();
        return devices == null ? null : new(
            new(devices.Value, catalog?.Value ?? switches, capacities?.Value ?? iovCapacities),
            devices.IsFresh && catalog is { IsFresh: true } && capacities is { IsFresh: true });
    }

    private async Task<NetworkPageData> ReadPageAsync()
    {
        var devices = SettingsCache.LoadAsync(VmId, VmSettingsCache.NetworkAdapters, CancellationToken);
        var catalog = HostInventory.GetSwitchesAsync(false, CancellationToken);
        var capacities = HostInventory.GetSwitchIovCapacitiesAsync(false, CancellationToken);
        await Task.WhenAll(devices, catalog, capacities).WaitAsync(CancellationToken);
        return new(devices.Result, catalog.Result, capacities.Result);
    }

    private void ApplySnapshot(NetworkPageData data)
    {
        var editing = policy?.Saved.DeviceId;
        loading = false;
        switchModes.Clear();
        switches = data.Switches;
        iovCapacities = data.Capacities;
        generation = data.Devices.Context.Generation;
        power = powerDuringLoad ?? data.Devices.Context.State;
        var previous = running && power == VmState.Running ? adapters : [];
        running = power == VmState.Running;
        adapters = data.Devices.Items.Select(adapter => VmNetworkAddressRefresh.ForDisplay(adapter, previous)).ToArray();
        loadedSnapshot = true;
        ipRead = IpReadState.Pending;
        var current = adapters.FirstOrDefault(a => a.DeviceId == editing);
        if (current != null)
        {
            SetPolicySnapshot(current);
            RenderPolicy();
        }
        else if (HasUnsavedDraft)
        {
            loadedSnapshot = false;
            throw new InvalidOperationException(L10n.Get("Err_SettingsChangedDuringEdit"));
        }
        else
        {
            policy = null;
            RenderList();
        }
        if (UncertainOperations.TryGetValue(VmId, out var blocked))
            ShowError(blocked, L10n.Get("Common_Reload"), UnlockAndReloadAsync);
        if (switches.Count > 0 && adapters.Count > 0) TrackBackground(CompleteSwitchModesAsync(adapters));
    }

    internal void UpdatePowerState(VmState nextState)
    {
        if (IsStopped || nextState == VmState.Unknown) return;
        powerDuringLoad = nextState;
        bool wasRunning = running;
        bool nextRunning = nextState == VmState.Running;
        if (power == nextState && wasRunning == nextRunning) return;
        power = nextState;
        running = nextRunning;
        if (!loadedSnapshot) return;

        if (running != wasRunning)
        {
            ipRead = IpReadState.Pending;
            foreach (var adapter in adapters) adapter.IpAddresses.Clear();
        }
        if (adding)
        {
            if (LegacyLock != null) addLegacy = false;
            if (MacLock != null && addDraft != null) addDraft.IsStaticMac = false;
            RenderAdd();
        }
        else if (policy != null)
        {
            if (MacLock != null && policy.MacChanged) policy.RestoreMac();
            RenderPolicy();
        }
        else
        {
            RenderList();
        }
    }

    private async Task CompleteSwitchModesAsync(IReadOnlyList<VmNetworkAdapter> snapshot)
    {
        // The display snapshot can require host topology and NAT queries. Let the list
        // and editors work with the authoritative GUID catalog while that read completes.
        List<SwitchInfo> details;
        try { (details, _) = await AppBackend.Current.Host.GetNetworkInfoAsync().WaitAsync(CancellationToken); }
        catch (OperationCanceledException) when (IsStopped) { return; }
        catch (Exception ex) { Diagnostics.AppDiagnostics.Failure("VmNetworkSettings", "SwitchModeLookupFailed", ex); return; }
        if (IsStopped || !ReferenceEquals(snapshot, adapters)) return;
        foreach (var item in details)
        {
            if (!string.IsNullOrEmpty(item.StateError) || !Guid.TryParse(item.Id, out var id)) continue;
            string? mode = (item.SwitchType, item.SwitchKind) switch
            {
                (SwitchMode.NAT, _) => "NAT",
                (SwitchMode.Bridge, _) => L10n.Get("Net_Bridged"),
                (SwitchMode.Isolated, HyperVSwitchKind.Internal) => L10n.Get("Net_Isolated"),
                (SwitchMode.Isolated, HyperVSwitchKind.Private) => L10n.Get("Net_Private"),
                _ => null
            };
            if (mode != null) switchModes[id] = (item.SwitchType, mode);
        }
        switchModesChanged?.Invoke();
    }

    private void RefreshListIps()
    {
        if (running && ipRead == IpReadState.Pending && adapters.Any(a => a.IsConnected))
        {
            ipRead = IpReadState.Reading;
            TrackBackground(CompleteIpsAsync(adapters));
        }
        foreach (var update in updateIpTiles) update();
    }

    private async Task CompleteIpsAsync(IReadOnlyList<VmNetworkAdapter> snapshot)
    {
        // FillDynamicIpsAsync mutates its input. Publish results only for the current boot and snapshot.
        int version = ++ipReadVersion;
        var connected = snapshot.Where(a => a.IsConnected)
            .Select(a => (Adapter: a, Read: VmNetworkAddressRefresh.ForLookup(a))).ToArray();
        string? error = null;
        try
        {
            var result = await AppBackend.Current.Settings.FillDynamicIpsAsync(VmId, connected.Select(pair => pair.Read)).WaitAsync(CancellationToken);
            if (!result.Success) error = CoreMessageResolver.ResolveError(result);
        }
        catch (OperationCanceledException) when (IsStopped) { return; }
        catch (Exception ex) { error = CoreMessageResolver.ResolveException(ex); }
        if (IsStopped || !ReferenceEquals(snapshot, adapters) || ipRead != IpReadState.Reading || version != ipReadVersion) return;
        foreach (var (adapter, read) in connected)
            VmNetworkAddressRefresh.Publish(adapter, read, success: error == null);
        ipRead = IpReadState.Finished;
        if (error != null) ShowInformation(L10n.Get("Net_IpQueryIncomplete") + "\n" + error, InfoBarSeverity.Warning);
        if (policy == null && !adding)
        {
            foreach (var update in updateIpTiles) update();
        }
    }

    private void BeginPage(double spacing = 8)
    {
        if (!adding) SetHeaderTrailingAction(null);
        switchModesChanged = null;
        page.Spacing = spacing;
        page.Children.Clear();
        updateIpTiles.Clear();

    }

    private void BackToList()
    {
        adding = false;
        addDraft = null;
        policy = null;
        RenderList();
        ScrollToTop();
    }

    private void ScrollToTop() => scroll.ChangeView(null, 0, null, disableAnimation: true);

    private void RenderList()
    {
        BeginPage();
        if (loading)
        {
            page.Children.Add(new ProgressBar { IsIndeterminate = true });
            return;
        }
        var expandedIds = CardExpansion.GetExpanded(VmId, adapters);
        if (loadedSnapshot || adapters.Count > 0)
            page.Children.Add(BuildAddRowCard(adapters.Count == 0));
        foreach (var adapter in adapters) page.Children.Add(AdapterCard(adapter, expandedIds.Contains(adapter.DeviceId)));
        RefreshListIps();
    }

    private UIElement BuildAddRowCard(bool isEmpty)
    {
        var addCondition = AppBackend.Current.Settings.GetAddAdapterModificationCondition(generation, isLegacy: false, hasStaticMac: false, power);
        bool canAdd = CanWrite && addCondition.CanModify;
        var rowGrid = new Grid { ColumnSpacing = 12 };
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var badge = new Border
        {
            Width = 36,
            Height = 36,
            CornerRadius = new(4),
            Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            Child = new FontIcon
            {
                Glyph = "\uE710",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 16,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
            }
        };
        Grid.SetColumn(badge, 0);
        rowGrid.Children.Add(badge);

        var title = new TextBlock
        {
            Text = L10n.Get("Net_AddAdapter"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
        };
        Grid.SetColumn(title, 1);
        rowGrid.Children.Add(title);

        var button = new Button
        {
            Content = rowGrid,
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = ThemeHelper.ThemeBrush(this, isEmpty ? "CardBackgroundFillColorDefaultBrush" : "SubtleFillColorTertiaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(16, 12, 16, 12),
            MinHeight = 64,
            IsEnabled = canAdd
        };
        button.Click += (_, _) => OpenAdd();
        if (!addCondition.CanModify && CanWrite)
        {
            var wrapper = new Border
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = button
            };
            ToolTipService.SetToolTip(wrapper, CoreMessageResolver.ResolveConditionReason(addCondition));
            return wrapper;
        }
        return button;
    }

    private Border AdapterCard(VmNetworkAdapter adapter, bool expanded)
    {
        var heading = new WrapPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        heading.Children.Add(new TextBlock
        {
            Text = adapter.Name, FontSize = 15, FontWeight = FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1
        });
        var label = heading;
        var removeCondition = AppBackend.Current.Settings.GetRemoveAdapterModificationCondition(generation, adapter.IsLegacy, power);
        var configure = IconButton(this, "\uF6AA", L10n.Get("Net_ConfigurePort"), () => OpenPolicy(adapter), useFluentFont: true);
        var remove = IconButton(this, "\uF60A", L10n.Get("Net_RemoveAdapter"), async () => await RunAsync(() => RemoveAsync(adapter)), useFluentFont: true);
        configure.IsEnabled = CanWrite;
        remove.IsEnabled = CanWrite && removeCondition.CanModify;
        ((FontIcon)configure.Content).FontSize = ((FontIcon)remove.Content).FontSize = 16;
        configure.Tapped += (_, e) => e.Handled = true;
        remove.Tapped += (_, e) => e.Handled = true;
        UIElement removeHost = remove;
        if (!removeCondition.CanModify)
        {
            var removeTip = CoreMessageResolver.ResolveConditionReason(removeCondition);
            if (!string.IsNullOrWhiteSpace(removeTip))
            {
                var wrapper = new Border
                {
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Child = remove
                };
                ToolTipService.SetToolTip(wrapper, removeTip);
                removeHost = wrapper;
            }
        }

        var chevronIcon = new FontIcon
        {
            Glyph = expanded ? "\uE70E" : "\uE70D",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 12,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
        };
        var chevron = new Button
        {
            Width = 26, Height = 26, MinWidth = 0, MinHeight = 0, Padding = new(0),
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"], Content = chevronIcon
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chevron, expanded ? L10n.Get("Net_CollapseDetails") : L10n.Get("Net_ExpandDetails"));
        var actions = Actions(6, configure, removeHost, chevron);

        var headerGrid = new Grid { ColumnSpacing = 12 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var iconBadge = new Border
        {
            Width = 36, Height = 36, CornerRadius = new(4),
            Opacity = adapter.IsConnected ? 1 : 0.62,
            Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            Child = new FontIcon
            {
                Glyph = "\uE839",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 17
            }
        };
        Grid.SetColumn(iconBadge, 0);
        Grid.SetColumn(label, 1);
        Grid.SetColumn(actions, 2);
        headerGrid.Children.Add(iconBadge);
        headerGrid.Children.Add(label);
        headerGrid.Children.Add(actions);

        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hoverBrush = ThemeHelper.ThemeBrush(this, "SubtleFillColorTertiaryBrush");
        var headerHost = new Border
        {
            Padding = new(16, 12, 16, 12),
            MinHeight = 64,
            Background = transparent,
            CornerRadius = expanded ? new CornerRadius(4, 4, 0, 0) : new CornerRadius(4),
            Child = headerGrid
        };

        ContentControl IpTile(string ipLabel, AddressFamily family)
        {
            var host = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void Update()
            {
                bool readingIps = ipRead == IpReadState.Reading;
                var ips = running && adapter.IsConnected
                    ? adapter.IpAddresses.Where(s => IPAddress.TryParse(s, out var ip) && ip.AddressFamily == family).ToArray()
                    : [];
                string value = ips.Length == 0 ? (readingIps && adapter.IsConnected ? L10n.Get("Net_Querying") : L10n.Get("Common_NotRetrieved"))
                    : string.Join(L10n.Get("Common_CommaSeparator"), ips);
                host.Content = KvTile(this, ipLabel, value);
            }
            updateIpTiles.Add(Update);
            return host;
        }
        string? mac = adapter.HasReportedMac ? adapter.MacAddress : null;
        List<(FrameworkElement Cell, bool Wide)> tiles =
        [
            (KvTile(this, L10n.Get("Net_AdapterType"), adapter.IsLegacy ? L10n.Get("Net_LegacyAdapter") : L10n.Get("Net_StandardAdapter")), false),
            (KvTile(this, L10n.Get("Dev_Mac"), mac ?? L10n.Get("Net_Unassigned")), false),
            (IpTile(L10n.Get("Dev_Ipv4"), AddressFamily.InterNetwork), false),
            (IpTile(L10n.Get("Dev_Ipv6"), AddressFamily.InterNetworkV6), false)
        ];
        var details = KvGrid([.. tiles]);

        var divider = new Border
        {
            Height = 1,
            Background = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed
        };
        var bodyHost = new Border
        {
            Padding = new(16, 12, 16, 12),
            Visibility = expanded ? Visibility.Visible : Visibility.Collapsed,
            Child = details
        };

        void ApplyExpandedVisual(bool next)
        {
            expanded = next;
            CardExpansion.SetExpanded(VmId, adapter.DeviceId, next);
            chevronIcon.Glyph = next ? "\uE70E" : "\uE70D";
            headerHost.CornerRadius = next ? new CornerRadius(4, 4, 0, 0) : new CornerRadius(4);
            divider.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
            bodyHost.Visibility = next ? Visibility.Visible : Visibility.Collapsed;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chevron, next ? L10n.Get("Net_CollapseDetails") : L10n.Get("Net_ExpandDetails"));
            if (next && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            {
                var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(120), FillBehavior = FillBehavior.Stop };
                Storyboard.SetTarget(fade, bodyHost);
                Storyboard.SetTargetProperty(fade, "Opacity");
                new Storyboard { Children = { fade } }.Begin();
            }
        }

        chevron.Click += (_, _) => ApplyExpandedVisual(!expanded);
        headerHost.PointerEntered += (_, _) => headerHost.Background = hoverBrush;
        headerHost.PointerExited += (_, _) => headerHost.Background = transparent;
        headerHost.PointerCanceled += (_, _) => headerHost.Background = transparent;
        headerHost.Tapped += (_, e) =>
        {
            if (e.Handled) return;
            for (var node = e.OriginalSource as DependencyObject; node != null && node != headerHost; node = VisualTreeHelper.GetParent(node))
                if (node is Button) return;
            ApplyExpandedVisual(!expanded);
        };

        return new Border
        {
            Background = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            CornerRadius = new(4),
            Child = new StackPanel { Children = { headerHost, divider, bodyHost } }
        };
    }

    private static IEnumerable<string> PolicyLabels(VmNetworkAdapter a, bool header)
    {
        if (header && a.IsLegacy) yield return L10n.Get("Net_Legacy");
        if (a.VlanMode == VlanOperationMode.Access && a.AccessVlanId > 0) yield return $"VLAN {a.AccessVlanId}";
        if (a.VlanMode == VlanOperationMode.Trunk) yield return $"Trunk ({a.NativeVlanId})";
        if (a.VlanMode == VlanOperationMode.Private) yield return $"PVLAN {a.PvlanPrimaryId}";
        if (a.BandwidthLimitBitsPerSecond > 0)
        {
            bool giga = a.BandwidthLimitBitsPerSecond % 1_000_000_000 == 0;
            string number = giga ? (a.BandwidthLimitBitsPerSecond / 1_000_000_000).ToString()
                : VmNetworkPolicyDraft.FormatBandwidthMbps(a.BandwidthLimitBitsPerSecond);
            yield return L10n.Format("Net_LimitRate", number) + (giga ? (header ? " Gbps" : "G") : (header ? " Mbps" : "M"));
        }
        if (a.SriovEnabled) yield return "SR-IOV";
        if (a.MacSpoofingAllowed) yield return L10n.Get("Net_AllowMacSpoofing");
        if (!header)
        {
            if (a.DhcpGuardEnabled) yield return L10n.Get("Net_DhcpGuard");
            if (a.RouterGuardEnabled) yield return L10n.Get("Net_RouterGuard");
            if (a.TeamingAllowed) yield return L10n.Get("Net_Teaming");
        }
        if (a.MonitorMode == PortMonitorMode.Source) yield return header ? L10n.Get("Net_MirrorSourceSummary") : L10n.Get("Net_MirrorSource");
        if (a.MonitorMode == PortMonitorMode.Destination) yield return header ? L10n.Get("Net_MirrorDestinationSummary") : L10n.Get("Net_MirrorDestination");
        if (!header && a.StormLimit > 0) yield return L10n.Format("Net_StormLimitSummary", a.StormLimit);
    }

    private static Button Command(string label, Action click, bool accent = false, bool enabled = true)
    {
        var button = new Button { Content = label, IsEnabled = enabled };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => click();
        return button;
    }

    private async Task RemoveAsync(VmNetworkAdapter adapter)
    {
        if (!CanWrite) return;
        var result = await AppBackend.Current.Settings.RemoveNetworkAdapterAsync(VmId, adapter);
        if (result.Success) CardExpansion.SetExpanded(VmId, adapter.DeviceId, false);
        await FinishWriteAsync(L10n.Format("Net_Removed", adapter.Name), result.Success ? null : CoreMessageResolver.ResolveError(result), result.ErrorKind);
    }

    private async Task<bool> FinishWriteAsync(string success, string? error, BackendErrorKind kind, Action? afterReload = null)
    {
        adding = false;
        if (kind == BackendErrorKind.OutcomeUnknown)
            UncertainOperations[VmId] = L10n.Format("Net_PausedUnknown", error);
        SettingsCache.Invalidate(VmId, VmSettingsCache.NetworkAdapters);
        NotifyChanged();
        try { await LoadAsync(); }
        catch (Exception ex)
        {
            string detail = L10n.Format("Net_RefreshFailure", error ?? success, CoreMessageResolver.ResolveException(ex));
            ShowError(detail, L10n.Get("Common_Reload"), UnlockAndReloadAsync);
            return false;
        }
        afterReload?.Invoke();
        if (UncertainOperations.TryGetValue(VmId, out var uncertainMessage))
            ShowError(uncertainMessage, L10n.Get("Common_Reload"), UnlockAndReloadAsync);
        else if (error != null) ShowError(error);
        else if (!IsStopped)
        {
            ShowAppliedToast(success);
            return true;
        }
        return false;
    }
}
