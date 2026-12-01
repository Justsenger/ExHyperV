
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostSwitchesView : UserControl
{
    private readonly Grid root = new() { Margin = new Thickness(16, 0, 16, 16), RowSpacing = 12 };
    private readonly Button refreshBtn = SettingsActionButton.CreateRect(L10n.Get("Host_Switches_Refresh"));
    private readonly ProgressRing busyRing = new() { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };
    private readonly ScrollViewer listScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly StackPanel cardsPanel = new() { Spacing = 8 };
    private readonly TextBlock emptyState = new()
    {
        Text = L10n.Get("Host_Switches_Empty"),
        FontSize = 13.5,
        Opacity = 0.65,
        Margin = new Thickness(4, 12, 4, 0),
        Visibility = Visibility.Collapsed
    };

    private HostInventorySnapshot? currentInventory;
    private HostPage? feedbackHost;
    private readonly HashSet<string> expandedIds = new(StringComparer.OrdinalIgnoreCase);
    private bool busy;

    public event Func<Task>? InventoryRefreshRequested;

    public HostSwitchesView()
    {
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        toolbar.Children.Add(refreshBtn);
        toolbar.Children.Add(busyRing);

        refreshBtn.Click += async (_, _) =>
        {
            if (busy || InventoryRefreshRequested == null) return;
            await RunBusyAsync(InventoryRefreshRequested);
        };

        var bodyStack = new StackPanel { Spacing = 8 };
        bodyStack.Children.Add(emptyState);
        bodyStack.Children.Add(cardsPanel);
        listScroll.AttachScrollbarClearance(bodyStack, bottomSpacing: 0);
        listScroll.Content = bodyStack;

        Grid.SetRow(toolbar, 0);
        Grid.SetRow(listScroll, 1);
        root.Children.Add(toolbar);
        root.Children.Add(listScroll);
        Content = root;

        ActualThemeChanged += (_, _) =>
        {
            if (currentInventory != null) ApplyInventory(currentInventory);
        };
    }

    internal void BindFeedbackHost(HostPage host) => feedbackHost = host;

    public void ApplyInventory(HostInventorySnapshot inventory)
    {
        currentInventory = inventory;
        RebuildCards();
    }

    private void RebuildCards()
    {
        if (currentInventory == null) return;
        var focused = XamlRoot == null ? null : FocusManager.GetFocusedElement(XamlRoot) as DependencyObject;
        while (focused != null && focused is not Expander) focused = VisualTreeHelper.GetParent(focused);
        string? focusedId = (focused as Expander)?.Tag as string;
        double savedScroll = listScroll.VerticalOffset;
        cardsPanel.Children.Clear();

        var switches = currentInventory.Network?.Switches ?? [];
        emptyState.Text = currentInventory.Network?.Error ?? L10n.Get("Host_Switches_Empty");
        emptyState.Visibility = switches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var sw in switches)
            cardsPanel.Children.Add(BuildSwitchExpander(sw, currentInventory));

        if (focusedId != null)
            cardsPanel.Children.OfType<Expander>().FirstOrDefault(e => Equals(e.Tag, focusedId))?.Focus(FocusState.Keyboard);
        var snapshot = currentInventory;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (ReferenceEquals(currentInventory, snapshot)) listScroll.ChangeView(null, savedScroll, null, disableAnimation: true);
        });
    }

    private Expander BuildSwitchExpander(SwitchInfo sw, HostInventorySnapshot inv)
    {
        var net = inv.Network!;
        Guid.TryParse(sw.Id, out var id);
        string engine = HostUiHelpers.FormatEngine(sw);
        var headerGrid = new WrapPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        headerGrid.Children.Add(new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE774", FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
        headerGrid.Children.Add(new TextBlock { Text = sw.SwitchName, VerticalAlignment = VerticalAlignment.Center, FontSize = 14, FontWeight = FontWeights.SemiBold });
        headerGrid.Children.Add(HostUiHelpers.BuildMiniBadge(ActualTheme, HostUiHelpers.FormatSwitchMode(sw)));
        if (engine.Length > 0) headerGrid.Children.Add(HostUiHelpers.BuildMiniBadge(ActualTheme, engine));
        headerGrid.Children.Add(new TextBlock { Text = HostUiHelpers.EndpointCount(net, id, sw.HostPorts.Count), FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
        var form = new StackPanel { Spacing = 10 };
        var info = !string.IsNullOrWhiteSpace(sw.StateError) ? sw.StateError :
            sw.NatEngine is SwitchNatEngine.HcnManaged or SwitchNatEngine.WinNat ? L10n.Format("Host_Net_Managed", engine) :
            SwitchConfigurationRules.IsDefaultSwitch(sw.Id) ? L10n.Get("Host_Switches_DefaultProtected") : L10n.Get("Host_Net_ReadOnly");
        form.Children.Add(new TextBlock { Text = info, TextWrapping = TextWrapping.Wrap });
        form.Children.Add(HostUiHelpers.BuildTitleFirstKvGrid(ActualTheme, (HostUiHelpers.KvTileSpec[])[
            new(L10n.Get("Host_Sw_Mode"), HostUiHelpers.FormatSwitchMode(sw)),
            new(L10n.Get("Host_Switches_UpstreamLabel"), HostUiHelpers.UpstreamText(sw)),
            new(L10n.Get("Host_Net_HostPorts"), string.Join(", ", sw.HostPorts.Select(n => n.Name).DefaultIfEmpty("---"))),
            new(L10n.Get("Host_Net_Prefix"), sw.SubnetPrefix ?? "---"),
            new(L10n.Get("Host_Sw_HostAttach"), HostUiHelpers.HasSwitchError(sw) && sw.HostPorts.Count == 0 ? "---" :
                L10n.Get(sw.AllowManagementOS ? "Host_Sw_HostAttached" : "Host_Sw_HostDetached")),
            new(L10n.Get("Host_Switches_EndpointsLabel"), net.EndpointsKnown ? L10n.Get("Host_Switches_NoEndpoints") :
                net.VmError ?? L10n.Get("Common_Unavailable"), Badges: net.EndpointsKnown ?
                net.ConnectedPorts(id).Select(p => $"{p.Vm.Name} / {p.Port.Name}").ToArray() : null)
        ]));

        var expander = new Expander
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(8),
            Background = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewCardBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStrokeBrush"),
            Padding = new Thickness(16, 12, 16, 14),
            Tag = sw.Id,
            Header = headerGrid,
            Content = form,
            IsExpanded = expandedIds.Contains(sw.Id)
        };
        expander.Resources["ExpanderHeaderBackground"] = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewTileBrush");
        expander.Resources["ExpanderHeaderBorderBrush"] = expander.BorderBrush;
        expander.Resources["ExpanderHeaderBorderPointerOverBrush"] = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewHoverStrokeBrush");
        expander.Resources["ExpanderHeaderBorderPressedBrush"] = expander.Resources["ExpanderHeaderBorderPointerOverBrush"];
        expander.Expanding += (_, _) => expandedIds.Add(sw.Id);
        expander.Collapsed += (_, _) => expandedIds.Remove(sw.Id);
        return expander;
    }

#if DEBUG
    internal void ExpandFirstForSnapshot()
    {
        var first = currentInventory?.Network?.Switches.FirstOrDefault();
        if (first == null) return;
        expandedIds.Clear();
        expandedIds.Add(first.Id);
        RebuildCards();
    }
#endif

    private async Task RunBusyAsync(Func<Task> action)
    {
        if (busy || feedbackHost == null) return;
        await feedbackHost.RunHostOperationAsync(() => RunActionAsync(action));
    }

    private async Task RunActionAsync(Func<Task> action)
    {
        busy = true;
        refreshBtn.IsEnabled = false;
        busyRing.IsActive = true;
        busyRing.Visibility = Visibility.Visible;
        try { await action(); }
        finally
        {
            busy = false;
            refreshBtn.IsEnabled = true;
            busyRing.IsActive = false;
            busyRing.Visibility = Visibility.Collapsed;
            if (IsLoaded) RebuildCards();
        }
    }
}
