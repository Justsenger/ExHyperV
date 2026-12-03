using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostNetworkOverviewView
{
    private enum SocketRole { NicOut, SwitchIn, SwitchOut, VmIn }

    private sealed class SocketNode
    {
        internal required string Id { get; init; }
        internal required SocketRole Role { get; init; }
        internal required NetworkBox Box { get; init; }
        internal required Point Position { get; init; }
        internal required Color BaseColor { get; init; }
        internal required bool Disconnected { get; init; }
        internal required Grid Host { get; init; }
        internal required Ellipse Ring { get; init; }
        internal required Ellipse Core { get; init; }
    }

    // Interactive canvas layers (inside panCanvas)
    private readonly Canvas socketLayer = new();
    private readonly Canvas dragOverlayLayer = new() { IsHitTestVisible = false };
    private readonly ShapePath liveDragWire = new() { StrokeThickness = 2.4, Visibility = Visibility.Collapsed };
    private readonly Ellipse liveDragDot = new() { Width = 10, Height = 10, Visibility = Visibility.Collapsed };
    private readonly Polyline knifeLine = new()
    {
        StrokeThickness = 2.0,
        StrokeDashArray = [5, 4],
        StrokeLineJoin = PenLineJoin.Round,
        Visibility = Visibility.Collapsed
    };

    // Floating WMI Switch Drawer (top-right inside stageGrid)
    private readonly Border drawerBorder = new()
    {
        Width = 298,
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(0, 14, 14, 0),
        Visibility = Visibility.Collapsed
    };
    private readonly Grid drawerRoot = new();
    private readonly StackPanel drawerTitleWrap = new() { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock drawerTitleText = new()
    {
        FontSize = 13.5,
        FontWeight = FontWeights.SemiBold,
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel drawerTagsWrap = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button drawerCloseBtn = new()
    {
        Width = 26,
        Height = 26,
        MinWidth = 26,
        MinHeight = 26,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(5),
        BorderThickness = new Thickness(0),
        Background = new SolidColorBrush(Colors.Transparent),
        Content = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE711", FontSize = 11 }
    };
    private readonly Border drawerHeadDivider = new() { Height = 1 };
    private readonly StackPanel drawerBody = new() { Padding = new Thickness(12), Spacing = 11 };
    private readonly Border drawerFootDivider = new() { Height = 1 };
    private readonly Grid drawerFooter = new() { Padding = new Thickness(12, 10, 12, 10) };

    // Drawer form fields
    private readonly StackPanel nameField = new() { Spacing = 5 };
    private readonly TextBox nameInput = new() { PlaceholderText = L10n.Get("Host_Net_SwitchNamePlaceholder") };
    private readonly Border segWell = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(3), BorderThickness = new Thickness(1) };
    private readonly Button segBridgeBtn = CreateSegmentButton(L10n.Get("Host_Sw_Mode_Bridge"));
    private readonly Button segNatBtn = CreateSegmentButton(L10n.Get("Host_Sw_Mode_Nat"));
    private readonly Button segIsoBtn = CreateSegmentButton(L10n.Get("Host_Net_ModeIsolatedShort"));
    private readonly StackPanel upstreamField = new() { Spacing = 5 };
    private readonly ComboBox upstreamCombo = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly Grid allowHostRow = new() { ColumnSpacing = 8 };
    private readonly TextBlock allowHostLabel = new() { FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
    private readonly ToggleSwitch allowHostToggle = new()
    {
        OnContent = "",
        OffContent = "",
        MinWidth = 0,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border validationBanner = new()
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(9, 7, 9, 7),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock validationText = new() { FontSize = 11.5, TextWrapping = TextWrapping.Wrap };
    private readonly Border deleteWarnBanner = new()
    {
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(9, 7, 9, 7),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock deleteWarnText = new()
    {
        Text = L10n.Get("Host_Net_DeleteWarn"),
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap
    };
    private readonly Button drawerDeleteBtn = new()
    {
        Height = 30,
        Padding = new Thickness(10, 0, 10, 0),
        CornerRadius = new CornerRadius(5),
        FontSize = 12
    };
    private readonly Button drawerPrimaryBtn = new()
    {
        Height = 30,
        Padding = new Thickness(14, 0, 14, 0),
        CornerRadius = new CornerRadius(5),
        FontSize = 12,
        HorizontalAlignment = HorizontalAlignment.Right
    };

    // Drawer state
    private bool drawerIsCreate;
    private string? drawerSwitchId;
    private SwitchMode draftMode = SwitchMode.Bridge;
    private Guid? draftUpstreamId;
    private bool draftAllowHost = true;
    private bool drawerDeleteArmed;
    private bool drawerBusy;
    private bool suppressFormEvents;
    private List<SwitchUpstreamAdapter> currentUpstreamChoices = [];

    // Socket & drag-to-connect state
    private readonly List<SocketNode> sockets = [];
    private bool isWiring;
    private uint wiringPointerId;
    private SocketNode? wiringSource;
    private SocketNode? wiringSnapTarget;
    private readonly HashSet<SocketNode> wiringValidTargets = [];
    private Point wiringStartCanvas;
    private NetworkWire? ghostedWire;

    // Right-click scissors cut state
    private bool isKnifeCutting;
    private uint knifePointerId;
    private readonly List<Point> knifePoints = [];
    private readonly HashSet<NetworkWire> knifeHitWires = [];

    private bool IsDrawerOpen => drawerBorder.Visibility == Visibility.Visible;

    private void InitializeInteractiveOverlay()
    {
        BuildDrawerUi();
        stageGrid.Children.Add(drawerBorder);
        Canvas.SetZIndex(drawerBorder, 22);
        Canvas.SetZIndex(addSwitchBtn, 19);
        Canvas.SetZIndex(controlsBar, 19);

        dragOverlayLayer.Children.Add(liveDragWire);
        dragOverlayLayer.Children.Add(liveDragDot);
        dragOverlayLayer.Children.Add(knifeLine);

        RefreshDrawerTheme();
    }

    private void BuildDrawerUi()
    {
        drawerRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        drawerRoot.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var headGrid = new Grid { Padding = new Thickness(12, 10, 10, 10), ColumnSpacing = 8 };
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        drawerTitleWrap.Children.Add(drawerTitleText);
        drawerTitleWrap.Children.Add(drawerTagsWrap);
        headGrid.Children.Add(drawerTitleWrap);

        ToolTipService.SetToolTip(drawerCloseBtn, L10n.Get("Host_Net_Close"));
        AutomationProperties.SetName(drawerCloseBtn, L10n.Get("Host_Net_Close"));
        Grid.SetColumn(drawerCloseBtn, 1);
        headGrid.Children.Add(drawerCloseBtn);

        Grid.SetRow(headGrid, 0);
        drawerRoot.Children.Add(headGrid);

        Grid.SetRow(drawerHeadDivider, 1);
        drawerRoot.Children.Add(drawerHeadDivider);

        // Body
        // 1. Name (create mode)
        nameField.Children.Add(FieldCaption(L10n.Get("Host_Net_SwitchName")));
        nameField.Children.Add(nameInput);
        drawerBody.Children.Add(nameField);

        // 2. Mode 3-segment control
        var modeField = new StackPanel { Spacing = 5 };
        modeField.Children.Add(FieldCaption(L10n.Get("Host_Sw_Mode")));
        var segGrid = new Grid { ColumnSpacing = 3 };
        segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(segBridgeBtn, 0);
        Grid.SetColumn(segNatBtn, 1);
        Grid.SetColumn(segIsoBtn, 2);
        segGrid.Children.Add(segBridgeBtn);
        segGrid.Children.Add(segNatBtn);
        segGrid.Children.Add(segIsoBtn);
        segWell.Child = segGrid;
        modeField.Children.Add(segWell);
        drawerBody.Children.Add(modeField);

        // 3. Upstream physical NIC ComboBox (full drawer width, zero speed/metered badges)
        upstreamField.Children.Add(FieldCaption(L10n.Get("Host_Net_UpstreamNic")));
        upstreamField.Children.Add(upstreamCombo);
        drawerBody.Children.Add(upstreamField);

        // 4. Allow Host Share / Attach toggle
        allowHostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        allowHostRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        allowHostRow.Children.Add(allowHostLabel);
        Grid.SetColumn(allowHostToggle, 1);
        allowHostRow.Children.Add(allowHostToggle);
        drawerBody.Children.Add(allowHostRow);

        // 5. Validation & Delete warning banners
        validationBanner.Child = validationText;
        drawerBody.Children.Add(validationBanner);
        deleteWarnBanner.Child = deleteWarnText;
        drawerBody.Children.Add(deleteWarnBanner);

        Grid.SetRow(drawerBody, 2);
        drawerRoot.Children.Add(drawerBody);

        Grid.SetRow(drawerFootDivider, 3);
        drawerRoot.Children.Add(drawerFootDivider);

        // Footer (NO discard button, NO host IPv4)
        drawerFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        drawerFooter.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        drawerDeleteBtn.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetColumn(drawerDeleteBtn, 0);
        Grid.SetColumn(drawerPrimaryBtn, 1);
        drawerFooter.Children.Add(drawerDeleteBtn);
        drawerFooter.Children.Add(drawerPrimaryBtn);

        Grid.SetRow(drawerFooter, 4);
        drawerRoot.Children.Add(drawerFooter);

        drawerBorder.Child = drawerRoot;

        // Wire form events
        drawerCloseBtn.Click += (_, _) => CloseDrawer(clearSelection: true);
        nameInput.TextChanged += (_, _) => { if (!suppressFormEvents) RefreshDrawerState(); };
        segBridgeBtn.Click += (_, _) => SetDraftMode(SwitchMode.Bridge);
        segNatBtn.Click += (_, _) => SetDraftMode(SwitchMode.NAT);
        segIsoBtn.Click += (_, _) => SetDraftMode(SwitchMode.Isolated);
        upstreamCombo.SelectionChanged += (_, _) =>
        {
            if (suppressFormEvents) return;
            if (upstreamCombo.SelectedItem is ComboBoxItem { Tag: Guid id })
                draftUpstreamId = id;
            RefreshDrawerState();
        };
        allowHostToggle.Toggled += (_, _) =>
        {
            if (suppressFormEvents) return;
            draftAllowHost = allowHostToggle.IsOn;
            RefreshDrawerState();
        };
        drawerDeleteBtn.Click += async (_, _) => await OnDrawerDeleteClickedAsync();
        drawerPrimaryBtn.Click += async (_, _) => await OnDrawerPrimaryClickedAsync();
    }

    private static TextBlock FieldCaption(string text) => new()
    {
        Text = text,
        FontSize = 11.5,
        Opacity = 0.78
    };

    private static Button CreateSegmentButton(string text) => new()
    {
        Content = text,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Height = 28,
        MinWidth = 0,
        Padding = new Thickness(4, 0, 4, 0),
        CornerRadius = new CornerRadius(5),
        BorderThickness = new Thickness(0),
        FontSize = 12,
        FontWeight = FontWeights.Medium
    };

    private bool IsPointerInsideInteractiveChrome(DependencyObject? source)
    {
        while (source != null)
        {
            if (ReferenceEquals(source, drawerBorder) || ReferenceEquals(source, controlsBar) || ReferenceEquals(source, addSwitchBtn))
                return true;
            if (source is FrameworkElement fe && fe.Tag is SocketNode)
                return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private void ToggleCreateSwitchDrawer()
    {
        if (IsDrawerOpen && drawerIsCreate)
        {
            CloseDrawer(clearSelection: true);
            return;
        }
        OpenCreateSwitchDrawer();
    }

    private void OpenCreateSwitchDrawer()
    {
        var net = inventory?.Network;
        if (net == null) return;

        drawerIsCreate = true;
        drawerSwitchId = null;
        drawerDeleteArmed = false;
        selectedNodeId = null;
        hoverSuppressedNodeId = null;

        var bridgeChoices = GetUpstreamChoices(net, SwitchMode.Bridge, excludeSwitchId: null);
        if (bridgeChoices.Count > 0)
        {
            draftMode = SwitchMode.Bridge;
            draftUpstreamId = bridgeChoices[0].ConnectionId;
            draftAllowHost = true;
        }
        else
        {
            draftMode = SwitchMode.Isolated;
            draftUpstreamId = null;
            draftAllowHost = true;
        }

        suppressFormEvents = true;
        nameInput.Text = string.Empty;
        suppressFormEvents = false;

        drawerBorder.Visibility = Visibility.Visible;
        UpdateAddButtonVisual();
        RefreshDrawerState();
        ApplyFocusVisuals();
        if (autoFit) ApplyAutoFit();
    }

    private void OpenEditSwitchDrawer(SwitchInfo sw)
    {
        if (HostUiHelpers.IsHcnSwitch(sw)) return;
        var net = inventory?.Network;
        if (net == null) return;

        drawerIsCreate = false;
        drawerSwitchId = sw.Id;
        drawerDeleteArmed = false;

        draftMode = sw.SwitchKind switch
        {
            HyperVSwitchKind.External => SwitchMode.Bridge,
            HyperVSwitchKind.Internal when sw.NatEngine != SwitchNatEngine.None => SwitchMode.NAT,
            _ => SwitchMode.Isolated
        };
        draftUpstreamId = sw.Upstream?.ConnectionId ?? sw.Uplinks.FirstOrDefault()?.ConnectionId;
        draftAllowHost = sw.AllowManagementOS;

        drawerBorder.Visibility = Visibility.Visible;
        UpdateAddButtonVisual();
        RefreshDrawerState();
        if (autoFit) ApplyAutoFit();
    }

    private void CloseDrawer(bool clearSelection)
    {
        bool wasOpen = IsDrawerOpen;
        drawerBorder.Visibility = Visibility.Collapsed;
        drawerIsCreate = false;
        drawerSwitchId = null;
        drawerDeleteArmed = false;
        if (clearSelection)
        {
            selectedNodeId = null;
            hoverSuppressedNodeId = null;
            ApplyFocusVisuals();
        }
        UpdateAddButtonVisual();
        if (wasOpen && autoFit) ApplyAutoFit();
    }

    private void SyncDrawerAfterRebuild(HostNetworkInventory net)
    {
        if (!IsDrawerOpen || drawerIsCreate) return;
        var sw = net.Switches.FirstOrDefault(s => string.Equals(s.Id, drawerSwitchId, StringComparison.OrdinalIgnoreCase));
        if (sw == null || HostUiHelpers.IsHcnSwitch(sw))
        {
            CloseDrawer(clearSelection: false);
            return;
        }
        RefreshDrawerState();
    }

    private void SetDraftMode(SwitchMode mode)
    {
        if (draftMode == mode) return;
        draftMode = mode;
        drawerDeleteArmed = false;
        var net = inventory?.Network;
        if (net != null && mode is SwitchMode.Bridge or SwitchMode.NAT)
        {
            var choices = GetUpstreamChoices(net, mode, drawerIsCreate ? null : drawerSwitchId);
            if (draftUpstreamId == null || !choices.Any(c => c.ConnectionId == draftUpstreamId.Value))
                draftUpstreamId = choices.FirstOrDefault()?.ConnectionId;
        }
        RefreshDrawerState();
    }

    private SwitchInfo? GetEditingSwitch()
    {
        if (drawerIsCreate || string.IsNullOrEmpty(drawerSwitchId)) return null;
        return inventory?.Network?.Switches.FirstOrDefault(s => string.Equals(s.Id, drawerSwitchId, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsBridgeableUiAdapter(SwitchUpstreamAdapter nic, HostNetworkInventory net)
    {
        if (nic.CanBridge) return true;
        // Support DEBUG sample snapshots where internal ExternalPortPath cannot be set from App
        bool anyRealBridgeable = net.Interfaces.Any(a => a.CanBridge) || net.Switches.Any(s => s.Uplinks.Any(u => u.CanBridge));
        return !anyRealBridgeable && !nic.IsManagementPort && nic.MediaKind is AdapterMediaKind.Wired or AdapterMediaKind.WiFi;
    }

    private static List<SwitchUpstreamAdapter> GetAllPhysicalAdapters(HostNetworkInventory net)
    {
        var all = net.Interfaces
            .Concat(net.Switches.SelectMany(s => s.Uplinks))
            .Concat(net.Switches.Where(s => s.Upstream != null).Select(s => s.Upstream!))
            .Where(a => !a.IsManagementPort && a.MediaKind != AdapterMediaKind.Tunnel)
            .DistinctBy(a => a.ConnectionId)
            .OrderBy(a => a.InterfaceIndex)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return all;
    }

    private static List<SwitchUpstreamAdapter> GetUpstreamChoices(HostNetworkInventory net, SwitchMode mode, string? excludeSwitchId)
    {
        var others = net.Switches.Where(s =>
            string.IsNullOrEmpty(excludeSwitchId) ||
            !string.Equals(s.Id.Trim('{', '}'), excludeSwitchId.Trim('{', '}'), StringComparison.OrdinalIgnoreCase));
        var occupied = others
            .SelectMany(s => s.Uplinks.Select(a => a.ConnectionId)
                .Concat(s.Upstream != null ? new[] { s.Upstream.ConnectionId } : Array.Empty<Guid>()))
            .ToHashSet();

        var all = GetAllPhysicalAdapters(net);
        return all.Where(a =>
            !occupied.Contains(a.ConnectionId) &&
            (mode != SwitchMode.Bridge || IsBridgeableUiAdapter(a, net)))
            .ToList();
    }

    private void RefreshDrawerState()
    {
        if (!IsDrawerOpen || inventory?.Network is not { } net) return;

        var sw = GetEditingSwitch();
        if (!drawerIsCreate && sw == null)
        {
            CloseDrawer(clearSelection: false);
            return;
        }

        // Header title & symmetric tags
        drawerTitleText.Text = drawerIsCreate ? L10n.Get("Host_Net_CreateSwitch") : sw!.SwitchName;
        drawerTagsWrap.Children.Clear();
        if (drawerIsCreate)
        {
            drawerTagsWrap.Children.Add(MiniTag("WMI"));
        }
        else
        {
            foreach (string tag in HostUiHelpers.GetSwitchFootTags(sw!))
                drawerTagsWrap.Children.Add(MiniTag(tag));
        }

        // Name field visibility
        nameField.Visibility = drawerIsCreate ? Visibility.Visible : Visibility.Collapsed;

        // Mode segments styling
        ApplySegmentVisual(segBridgeBtn, draftMode == SwitchMode.Bridge);
        ApplySegmentVisual(segNatBtn, draftMode == SwitchMode.NAT);
        ApplySegmentVisual(segIsoBtn, draftMode == SwitchMode.Isolated);

        // Upstream NIC field visibility
        bool keepWinNat = !drawerIsCreate && sw!.NatEngine == SwitchNatEngine.WinNat && draftMode == SwitchMode.NAT;
        bool needUpstream = draftMode == SwitchMode.Bridge || (draftMode == SwitchMode.NAT && !keepWinNat);
        upstreamField.Visibility = needUpstream ? Visibility.Visible : Visibility.Collapsed;

        suppressFormEvents = true;
        if (needUpstream)
        {
            currentUpstreamChoices = GetUpstreamChoices(net, draftMode, drawerIsCreate ? null : sw!.Id);
            upstreamCombo.Items.Clear();
            if (currentUpstreamChoices.Count == 0)
            {
                upstreamCombo.Items.Add(new ComboBoxItem
                {
                    Content = L10n.Get("Host_Net_NoAvailNic"),
                    IsEnabled = false
                });
                upstreamCombo.SelectedIndex = 0;
                upstreamCombo.IsEnabled = false;
                draftUpstreamId = null;
            }
            else
            {
                upstreamCombo.IsEnabled = !drawerBusy;
                int selIdx = -1;
                for (int i = 0; i < currentUpstreamChoices.Count; i++)
                {
                    var nic = currentUpstreamChoices[i];
                    upstreamCombo.Items.Add(BuildNicComboItem(nic));
                    if (draftUpstreamId == nic.ConnectionId) selIdx = i;
                }
                if (selIdx < 0)
                {
                    selIdx = 0;
                    draftUpstreamId = currentUpstreamChoices[0].ConnectionId;
                }
                upstreamCombo.SelectedIndex = selIdx;
            }
        }
        else
        {
            currentUpstreamChoices = [];
        }

        // Allow Host Share / Attach toggle (hidden in NAT)
        bool showAllowHost = draftMode != SwitchMode.NAT;
        allowHostRow.Visibility = showAllowHost ? Visibility.Visible : Visibility.Collapsed;
        allowHostLabel.Text = L10n.Get(draftMode == SwitchMode.Bridge ? "Host_Net_AllowHostShare" : "Host_Net_AllowHostAttach");
        allowHostToggle.IsOn = draftAllowHost;
        allowHostToggle.IsEnabled = !drawerBusy;
        suppressFormEvents = false;

        // Validation
        string? validationError = ComputeDrawerValidationError(net, sw, keepWinNat, needUpstream);
        if (!string.IsNullOrEmpty(validationError))
        {
            validationText.Text = validationError;
            validationBanner.Visibility = Visibility.Visible;
        }
        else
        {
            validationBanner.Visibility = Visibility.Collapsed;
        }

        // Delete banner & buttons
        deleteWarnBanner.Visibility = !drawerIsCreate && drawerDeleteArmed ? Visibility.Visible : Visibility.Collapsed;
        drawerDeleteBtn.Visibility = drawerIsCreate ? Visibility.Collapsed : Visibility.Visible;
        drawerDeleteBtn.IsEnabled = !drawerBusy;
        drawerDeleteBtn.Content = BuildDeleteButtonContent(drawerDeleteArmed);
        ApplyDeleteButtonTheme(drawerDeleteArmed);

        bool dirty = drawerIsCreate || IsDraftDirty(sw!, keepWinNat);
        bool canSubmit = !drawerBusy && string.IsNullOrEmpty(validationError) && (drawerIsCreate || dirty);
        drawerPrimaryBtn.Content = L10n.Get(drawerIsCreate ? "Host_Net_Create" : "Host_Net_Save");
        drawerPrimaryBtn.IsEnabled = canSubmit;
        ApplyPrimaryButtonTheme(canSubmit);
    }

    private ComboBoxItem BuildNicComboItem(SwitchUpstreamAdapter nic)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        Brush muted = light ? Ink(Color.FromArgb(255, 92, 104, 120)) : ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorSecondaryBrush");

        var grid = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var icon = new FontIcon
        {
            FontFamily = AppFonts.SegoeFluent,
            Glyph = HostUiHelpers.MediaGlyph(nic.MediaKind),
            FontSize = 13,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center
        };
        grid.Children.Add(icon);

        var nameText = new TextBlock
        {
            Text = nic.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(nameText, 1);
        grid.Children.Add(nameText);

        if (!string.IsNullOrWhiteSpace(nic.Description))
        {
            var descText = new TextBlock
            {
                Text = nic.Description,
                FontSize = 11.5,
                Foreground = muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(descText, 2);
            grid.Children.Add(descText);
        }

        return new ComboBoxItem
        {
            Tag = nic.ConnectionId,
            Content = grid,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
    }

    private string? ComputeDrawerValidationError(HostNetworkInventory net, SwitchInfo? editing, bool keepWinNat, bool needUpstream)
    {
        if (drawerIsCreate)
        {
            string trimmed = nameInput.Text.Trim();
            if (string.IsNullOrEmpty(trimmed))
                return null; // Keep silent until user enters a name, simply disable Create button
            if (net.Switches.Any(s => string.Equals(s.SwitchName, trimmed, StringComparison.OrdinalIgnoreCase)))
                return L10n.Format("Host_Switches_NameExists", trimmed);
        }

        if (needUpstream)
        {
            if (currentUpstreamChoices.Count == 0 || draftUpstreamId == null)
                return L10n.Get("Host_Net_NoAvailNic");
        }

        if (draftMode == SwitchMode.NAT && !keepWinNat)
        {
            var otherIcs = net.Switches.FirstOrDefault(s =>
                !HostUiHelpers.IsHcnSwitch(s) &&
                s.NatEngine == SwitchNatEngine.IcsShared &&
                (editing == null || !string.Equals(s.Id, editing.Id, StringComparison.OrdinalIgnoreCase)));
            if (otherIcs != null)
                return L10n.Format("Host_Switches_OnlyOneNat", otherIcs.SwitchName);
        }

        return null;
    }

    private bool IsDraftDirty(SwitchInfo sw, bool keepWinNat)
    {
        SwitchMode origMode = sw.SwitchKind switch
        {
            HyperVSwitchKind.External => SwitchMode.Bridge,
            HyperVSwitchKind.Internal when sw.NatEngine != SwitchNatEngine.None => SwitchMode.NAT,
            _ => SwitchMode.Isolated
        };
        if (draftMode != origMode) return true;
        if (draftMode != SwitchMode.NAT && draftAllowHost != sw.AllowManagementOS) return true;
        if (draftMode == SwitchMode.Bridge || (draftMode == SwitchMode.NAT && !keepWinNat))
        {
            Guid? origUp = sw.Upstream?.ConnectionId ?? sw.Uplinks.FirstOrDefault()?.ConnectionId;
            if (draftUpstreamId != origUp) return true;
        }
        return false;
    }

    private async Task OnDrawerPrimaryClickedAsync()
    {
        if (drawerBusy || inventory?.Network is not { } net || feedbackHost == null) return;
        if (drawerIsCreate && string.IsNullOrWhiteSpace(nameInput.Text)) return;

        var selectedNic = draftUpstreamId is Guid uid
            ? currentUpstreamChoices.FirstOrDefault(a => a.ConnectionId == uid)
            : null;

        drawerBusy = true;
        RefreshDrawerState();
        try
        {
            if (drawerIsCreate)
            {
                string swName = nameInput.Text.Trim();
                var mode = draftMode;
                bool allowHost = draftAllowHost;
                await feedbackHost.RunHostOperationAsync(async () =>
                {
                    await HyperVSwitchService.CreateSwitchAsync(swName, mode, selectedNic);
                    bool needsPostAllowAdjust = (mode == SwitchMode.Bridge && !allowHost) || (mode == SwitchMode.Isolated && allowHost);
                    if (needsPostAllowAdjust)
                    {
                        var (switches, _) = await HyperVSwitchService.GetNetworkInfoAsync();
                        var created = switches.FirstOrDefault(s => string.Equals(s.SwitchName, swName, StringComparison.OrdinalIgnoreCase));
                        if (created != null && Guid.TryParse(created.Id, out var createdId))
                            await HyperVSwitchService.UpdateSwitchConfigurationAsync(createdId, mode, selectedNic, allowHost);
                    }
                    feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchCreated", swName));
                    CloseDrawer(clearSelection: true);
                    if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
                });
            }
            else if (GetEditingSwitch() is { } sw && Guid.TryParse(sw.Id, out var swId))
            {
                var mode = draftMode;
                bool allowHost = draftAllowHost;
                string swName = sw.SwitchName;
                await feedbackHost.RunHostOperationAsync(async () =>
                {
                    await HyperVSwitchService.UpdateSwitchConfigurationAsync(swId, mode, selectedNic, allowHost);
                    feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchSaved", swName));
                    drawerDeleteArmed = false;
                    if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
                });
            }
        }
        finally
        {
            drawerBusy = false;
            RefreshDrawerState();
        }
    }

    private async Task OnDrawerDeleteClickedAsync()
    {
        if (drawerBusy || drawerIsCreate || GetEditingSwitch() is not { } sw) return;
        if (!drawerDeleteArmed)
        {
            drawerDeleteArmed = true;
            RefreshDrawerState();
            return;
        }
        if (!Guid.TryParse(sw.Id, out var swId) || feedbackHost == null) return;

        string swName = sw.SwitchName;
        drawerBusy = true;
        RefreshDrawerState();
        try
        {
            await feedbackHost.RunHostOperationAsync(async () =>
            {
                await HyperVSwitchService.DeleteSwitchAsync(swId);
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchDeleted", swName));
                CloseDrawer(clearSelection: true);
                if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
            });
        }
        finally
        {
            drawerBusy = false;
            RefreshDrawerState();
        }
    }

    private static StackPanel BuildDeleteButtonContent(bool armed)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE74D", FontSize = 12 });
        row.Children.Add(new TextBlock { Text = L10n.Get(armed ? "Host_Net_ConfirmDelete" : "Host_Net_Delete"), FontSize = 12 });
        return row;
    }

    private void UpdateAddButtonVisual()
    {
        bool active = IsDrawerOpen && drawerIsCreate;
        bool light = ActualTheme == ElementTheme.Light;
        Color accentColor = light ? Color.FromArgb(255, 0x00, 0x67, 0xC0) : Color.FromArgb(255, 0x4C, 0xC2, 0xFF);
        if (active)
        {
            addSwitchBtn.Background = Ink(accentColor);
            addSwitchBtn.BorderBrush = new SolidColorBrush(Colors.Transparent);
            addSwitchIcon.Foreground = Ink(light ? Colors.White : Colors.Black);
        }
        else
        {
            addSwitchBtn.Background = Material("HostTopologyCardBrush");
            addSwitchBtn.BorderBrush = Material("HostTopologyStrokeBrush");
            addSwitchIcon.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        }
    }

    private void ApplySegmentVisual(Button btn, bool active)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color accentColor = light ? Color.FromArgb(255, 0x00, 0x67, 0xC0) : Color.FromArgb(255, 0x4C, 0xC2, 0xFF);
        if (active)
        {
            btn.Background = Ink(accentColor);
            btn.Foreground = Ink(light ? Colors.White : Colors.Black);
            btn.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            btn.Background = new SolidColorBrush(Colors.Transparent);
            btn.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorSecondaryBrush");
            btn.FontWeight = FontWeights.Normal;
        }
    }

    private void ApplyPrimaryButtonTheme(bool enabled)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color accentColor = light ? Color.FromArgb(255, 0x00, 0x67, 0xC0) : Color.FromArgb(255, 0x4C, 0xC2, 0xFF);
        if (enabled)
        {
            drawerPrimaryBtn.Background = Ink(accentColor);
            drawerPrimaryBtn.BorderBrush = new SolidColorBrush(Colors.Transparent);
            drawerPrimaryBtn.Foreground = Ink(light ? Colors.White : Colors.Black);
            drawerPrimaryBtn.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            drawerPrimaryBtn.Background = Material("HostTopologyBadgeBrush");
            drawerPrimaryBtn.BorderBrush = Material("HostTopologyStrokeBrush");
            drawerPrimaryBtn.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorDisabledBrush");
            drawerPrimaryBtn.FontWeight = FontWeights.Normal;
        }
    }

    private void ApplyDeleteButtonTheme(bool armed)
    {
        bool light = ActualTheme == ElementTheme.Light;
        if (armed)
        {
            Color crit = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xE8, 0x4C, 0x3D);
            drawerDeleteBtn.Background = Ink(crit);
            drawerDeleteBtn.BorderBrush = new SolidColorBrush(Colors.Transparent);
            drawerDeleteBtn.Foreground = Ink(Colors.White);
        }
        else
        {
            drawerDeleteBtn.Background = Material("HostTopologyBadgeBrush");
            drawerDeleteBtn.BorderBrush = Material("HostTopologyStrokeBrush");
            drawerDeleteBtn.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        }
    }

    private void RefreshDrawerTheme()
    {
        bool light = ActualTheme == ElementTheme.Light;
        drawerBorder.Background = Ink(light ? Color.FromArgb(245, 0xFA, 0xFA, 0xFA) : Color.FromArgb(242, 0x24, 0x24, 0x24));
        drawerBorder.BorderBrush = Material("HostTopologyStrokeBrush");
        var divider = ThemeHelper.ThemeBrush(ActualTheme, "DividerStrokeColorDefaultBrush");
        drawerHeadDivider.Background = divider;
        drawerFootDivider.Background = divider;
        segWell.Background = Ink(light ? Color.FromArgb(14, 0, 0, 0) : Color.FromArgb(18, 0, 0, 0));
        segWell.BorderBrush = Material("HostTopologyStrokeBrush");

        Color warnBg = light ? Color.FromArgb(26, 0xC4, 0x2B, 0x1C) : Color.FromArgb(36, 0xF8, 0x71, 0x71);
        Color warnStroke = light ? Color.FromArgb(90, 0xC4, 0x2B, 0x1C) : Color.FromArgb(110, 0xF8, 0x71, 0x71);
        Color warnFg = light ? Color.FromArgb(255, 0x9F, 0x22, 0x28) : Color.FromArgb(255, 0xFF, 0x99, 0xA4);

        validationBanner.Background = Ink(warnBg);
        validationBanner.BorderBrush = Ink(warnStroke);
        validationText.Foreground = Ink(warnFg);

        deleteWarnBanner.Background = Ink(warnBg);
        deleteWarnBanner.BorderBrush = Ink(warnStroke);
        deleteWarnText.Foreground = Ink(warnFg);

        Color knifeColor = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xF8, 0x71, 0x71);
        knifeLine.Stroke = Ink(knifeColor);

        UpdateAddButtonVisual();
        if (IsDrawerOpen) RefreshDrawerState();
    }

    // =========================================================================
    // Blender-Style Interactive Sockets & Live Drag-to-Connect
    // =========================================================================

    private void RebuildInteractiveSockets(HostNetworkInventory net)
    {
        sockets.Clear();
        socketLayer.Children.Clear();
        socketLayer.Width = panCanvas.Width;
        socketLayer.Height = panCanvas.Height;
        dragOverlayLayer.Width = panCanvas.Width;
        dragOverlayLayer.Height = panCanvas.Height;

        if (diagram == null) return;

        foreach (var box in diagram.Boxes)
        {
            if (box.Kind == NetworkBoxKind.Uplink ||
                (box.Kind == NetworkBoxKind.HostPort && box.Switch == null && box.Interface is { } hnic && IsBridgeableUiAdapter(hnic, net)))
            {
                AddSocket($"nic-out:{box.Id}", SocketRole.NicOut, box, new Point(box.Right, box.Mid),
                    HostUiHelpers.GetGuestConsumerColor(ActualTheme), disconnected: box.Interface?.LinkUp == false,
                    L10n.Get("Host_Net_SocketNicTip"));
            }
            else if (box.Kind == NetworkBoxKind.Switch && box.Switch is { } sw)
            {
                Color accent = Accent(box);
                // Left sw-in socket ONLY on WMI Bridge switches (NEVER on Private, Internal, NAT, or HCN!)
                if (!HostUiHelpers.IsHcnSwitch(sw) && sw.SwitchKind == HyperVSwitchKind.External)
                {
                    AddSocket($"sw-in:{box.Id}", SocketRole.SwitchIn, box, new Point(box.X, box.Mid),
                        accent, disconnected: sw.Uplinks.Count == 0,
                        L10n.Get("Host_Net_SocketSwInTip"));
                }
                // Right sw-out socket on ALL switches (WMI & HCN)
                AddSocket($"sw-out:{box.Id}", SocketRole.SwitchOut, box, new Point(box.Right, box.Mid),
                    accent, disconnected: false,
                    L10n.Get("Host_Net_SocketSwOutTip"));
            }
            else if (box.Kind == NetworkBoxKind.GuestPort && box.Port is { } port)
            {
                bool disc = port.IsConnected != true;
                AddSocket($"vm-in:{box.Id}", SocketRole.VmIn, box, new Point(box.X, box.Mid),
                    Accent(box), disconnected: disc,
                    L10n.Get("Host_Net_SocketVmTip"));
            }
        }

        Canvas.SetZIndex(socketLayer, 12);
        Canvas.SetZIndex(dragOverlayLayer, 14);
        panCanvas.Children.Add(socketLayer);
        panCanvas.Children.Add(dragOverlayLayer);
    }

    private void AddSocket(string id, SocketRole role, NetworkBox box, Point pos, Color color, bool disconnected, string tooltip)
    {
        bool light = ActualTheme == ElementTheme.Light;
        var host = new Grid
        {
            Width = 22,
            Height = 22,
            Background = new SolidColorBrush(Colors.Transparent)
        };
        var ring = new Ellipse
        {
            Width = 15,
            Height = 15,
            Stroke = Ink(color),
            StrokeThickness = 1.5,
            Fill = new SolidColorBrush(Colors.Transparent),
            Opacity = 0,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var core = new Ellipse
        {
            Width = 8,
            Height = 8,
            Fill = disconnected ? Material("HostTopologyStageBrush") : Ink(color),
            Stroke = disconnected ? Ink(color) : Ink(light ? Color.FromArgb(225, 255, 255, 255) : Color.FromArgb(190, 18, 18, 18)),
            StrokeThickness = disconnected ? 1.8 : 1.2,
            Opacity = disconnected ? 0.9 : 0.78,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(ring);
        host.Children.Add(core);

        var node = new SocketNode
        {
            Id = id,
            Role = role,
            Box = box,
            Position = pos,
            BaseColor = color,
            Disconnected = disconnected,
            Host = host,
            Ring = ring,
            Core = core
        };
        host.Tag = node;
        ToolTipService.SetToolTip(host, tooltip);

        host.PointerEntered += (_, _) =>
        {
            if (isWiring) return;
            ring.Opacity = 0.7;
            core.Opacity = 1.0;
            core.Width = core.Height = 9.5;
        };
        host.PointerExited += (_, _) =>
        {
            if (isWiring) return;
            ResetSocketVisual(node);
        };
        host.PointerPressed += (s, e) => BeginSocketDrag(node, e);

        Canvas.SetLeft(host, pos.X - 11);
        Canvas.SetTop(host, pos.Y - 11);
        socketLayer.Children.Add(host);
        sockets.Add(node);
    }

    private void ResetSocketVisual(SocketNode node)
    {
        bool light = ActualTheme == ElementTheme.Light;
        node.Host.Opacity = 1.0;
        node.Ring.Opacity = 0;
        node.Ring.Width = node.Ring.Height = 15;
        node.Ring.StrokeThickness = 1.5;
        node.Core.Opacity = node.Disconnected ? 0.9 : 0.78;
        node.Core.Width = node.Core.Height = 8;
        node.Core.Fill = node.Disconnected ? Material("HostTopologyStageBrush") : Ink(node.BaseColor);
        node.Core.Stroke = node.Disconnected ? Ink(node.BaseColor) : Ink(light ? Color.FromArgb(225, 255, 255, 255) : Color.FromArgb(190, 18, 18, 18));
    }

    private void BeginSocketDrag(SocketNode source, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(stageGrid);
        if (!pt.Properties.IsLeftButtonPressed || isKnifeCutting || inventory?.Network is not { } net) return;

        isWiring = true;
        wiringPointerId = pt.PointerId;
        wiringSource = source;
        wiringSnapTarget = null;
        wiringStartCanvas = source.Position;
        wiringValidTargets.Clear();

        // Determine valid targets matching WoW rules
        var occupiedNics = net.Switches
            .Where(s => source.Box.Switch == null || !string.Equals(s.Id, source.Box.Switch.Id, StringComparison.OrdinalIgnoreCase))
            .SelectMany(s => s.Uplinks.Select(u => u.ConnectionId))
            .ToHashSet();

        foreach (var cand in sockets)
        {
            if (cand == source) continue;
            bool valid = (source.Role, cand.Role) switch
            {
                (SocketRole.VmIn, SocketRole.SwitchOut) => true,
                (SocketRole.SwitchOut, SocketRole.VmIn) => true,
                (SocketRole.SwitchIn, SocketRole.NicOut) =>
                    cand.Box.Interface is { } nic && !occupiedNics.Contains(nic.ConnectionId),
                (SocketRole.NicOut, SocketRole.SwitchIn) =>
                    source.Box.Interface is { } nic &&
                    (cand.Box.Switch == null || !net.Switches.Any(s =>
                        !string.Equals(s.Id, cand.Box.Switch.Id, StringComparison.OrdinalIgnoreCase) &&
                        s.Uplinks.Any(u => u.ConnectionId == nic.ConnectionId))),
                _ => false
            };
            if (valid) wiringValidTargets.Add(cand);
        }

        // Ghost old wire when unplugging a connected vm-in or sw-in
        ghostedWire = source.Role switch
        {
            SocketRole.VmIn => diagram?.Wires.FirstOrDefault(w => w.Kind == NetworkWireKind.GuestAttachment && w.To == source.Box),
            SocketRole.SwitchIn => diagram?.Wires.FirstOrDefault(w => w.Kind == NetworkWireKind.Bridge && w.To == source.Box),
            _ => null
        };

        UpdateSocketWiringHighlights();
        ApplyFocusVisuals();

        liveDragWire.Stroke = Ink(source.BaseColor);
        liveDragWire.Visibility = Visibility.Visible;
        liveDragDot.Fill = Ink(source.BaseColor);
        liveDragDot.Visibility = Visibility.Visible;
        UpdateLiveDragGeometry(source.Position, StageToCanvas(pt.Position));

        stageGrid.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void UpdateSocketDrag(PointerRoutedEventArgs e)
    {
        if (wiringSource == null) return;
        Point curCanvas = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);

        SocketNode? nearest = null;
        double bestDist = 28.0;
        foreach (var target in wiringValidTargets)
        {
            double d = double.Hypot(target.Position.X - curCanvas.X, target.Position.Y - curCanvas.Y);
            if (d < bestDist)
            {
                bestDist = d;
                nearest = target;
            }
        }
        if (wiringSnapTarget != nearest)
        {
            wiringSnapTarget = nearest;
            UpdateSocketWiringHighlights();
        }
        Point endPt = wiringSnapTarget?.Position ?? curCanvas;
        UpdateLiveDragGeometry(wiringSource.Position, endPt);
    }

    private void UpdateLiveDragGeometry(Point start, Point end)
    {
        bool reverse = wiringSource?.Role is SocketRole.VmIn or SocketRole.SwitchIn;
        Point a = reverse ? end : start;
        Point b = reverse ? start : end;
        double dx = Math.Max(42, Math.Abs(b.X - a.X) * 0.48);

        var fig = new PathFigure { StartPoint = a, IsFilled = false };
        fig.Segments.Add(new BezierSegment
        {
            Point1 = new Point(a.X + dx, a.Y),
            Point2 = new Point(b.X - dx, b.Y),
            Point3 = b
        });
        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        liveDragWire.Data = geom;

        Canvas.SetLeft(liveDragDot, end.X - 5);
        Canvas.SetTop(liveDragDot, end.Y - 5);
    }

    private void UpdateSocketWiringHighlights()
    {
        foreach (var node in sockets)
        {
            if (node == wiringSource)
            {
                node.Host.Opacity = 1.0;
                node.Ring.Opacity = 0.85;
                node.Ring.Width = node.Ring.Height = 17;
                node.Core.Opacity = 1.0;
                node.Core.Width = node.Core.Height = 9.5;
                node.Core.Fill = Ink(node.BaseColor);
            }
            else if (node == wiringSnapTarget)
            {
                node.Host.Opacity = 1.0;
                node.Ring.Opacity = 1.0;
                node.Ring.Width = node.Ring.Height = 20;
                node.Ring.StrokeThickness = 2.2;
                node.Core.Opacity = 1.0;
                node.Core.Width = node.Core.Height = 11;
                node.Core.Fill = Ink(node.BaseColor);
            }
            else if (wiringValidTargets.Contains(node))
            {
                node.Host.Opacity = 1.0;
                node.Ring.Opacity = 0.8;
                node.Ring.Width = node.Ring.Height = 17;
                node.Ring.StrokeThickness = 1.5;
                node.Core.Opacity = 1.0;
                node.Core.Width = node.Core.Height = 9.2;
                node.Core.Fill = Ink(node.BaseColor);
            }
            else
            {
                node.Host.Opacity = 0.22;
                node.Ring.Opacity = 0;
            }
        }
    }

    private void EndSocketDrag(PointerRoutedEventArgs e, bool canceled)
    {
        var src = wiringSource;
        var dst = wiringSnapTarget;
        Point dropCanvas = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);
        double dragDist = double.Hypot(dropCanvas.X - wiringStartCanvas.X, dropCanvas.Y - wiringStartCanvas.Y);

        isWiring = false;
        wiringSource = null;
        wiringSnapTarget = null;
        wiringValidTargets.Clear();
        ghostedWire = null;
        liveDragWire.Visibility = Visibility.Collapsed;
        liveDragDot.Visibility = Visibility.Collapsed;
        stageGrid.ReleasePointerCapture(e.Pointer);

        foreach (var node in sockets) ResetSocketVisual(node);
        ApplyFocusVisuals();

        if (canceled || src == null) return;

        if (dst != null)
        {
            _ = CommitSocketConnectionAsync(src, dst);
        }
        else if (src.Role == SocketRole.VmIn && !src.Disconnected && dragDist > 14.0)
        {
            _ = DisconnectVmPortAsync(src.Box);
        }
    }

    private async Task CommitSocketConnectionAsync(SocketNode a, SocketNode b)
    {
        if (feedbackHost == null) return;
        // Pair 1: VM port <-> Switch
        if ((a.Role == SocketRole.VmIn && b.Role == SocketRole.SwitchOut) ||
            (a.Role == SocketRole.SwitchOut && b.Role == SocketRole.VmIn))
        {
            var vmBox = a.Role == SocketRole.VmIn ? a.Box : b.Box;
            var swBox = a.Role == SocketRole.SwitchOut ? a.Box : b.Box;
            if (vmBox.Vm is not { } vm || vmBox.Port is not { } port || swBox.Switch is not { } sw || !Guid.TryParse(sw.Id, out var swId))
                return;
            if (port.IsConnected == true && port.SwitchId == swId) return;

            await feedbackHost.RunHostOperationAsync(async () =>
            {
                var adaptersResp = await VmNetworkService.GetNetworkAdaptersAsync(vm.VmId);
                if (!adaptersResp.Success || adaptersResp.Data == null)
                    throw new InvalidOperationException(adaptersResp.Error);
                var adapter = adaptersResp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId)
                    ?? throw new InvalidOperationException(L10n.Get("Host_Net_Unknown"));
                adapter.IsConnected = true;
                var res = await VmNetworkService.UpdateConnectionAsync(vm.VmId, adapter, swId);
                if (!res.Success) throw new InvalidOperationException(res.Error);
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_WireConnected", vm.Name, port.Name, sw.SwitchName));
                if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
            });
            return;
        }

        // Pair 2: WMI Bridge Switch <-> Physical NIC
        if ((a.Role == SocketRole.SwitchIn && b.Role == SocketRole.NicOut) ||
            (a.Role == SocketRole.NicOut && b.Role == SocketRole.SwitchIn))
        {
            var swBox = a.Role == SocketRole.SwitchIn ? a.Box : b.Box;
            var nicBox = a.Role == SocketRole.NicOut ? a.Box : b.Box;
            if (swBox.Switch is not { } sw || nicBox.Interface is not { } nic || !Guid.TryParse(sw.Id, out var swId))
                return;
            if (sw.Uplinks.Any(u => u.ConnectionId == nic.ConnectionId)) return;

            await feedbackHost.RunHostOperationAsync(async () =>
            {
                await HyperVSwitchService.UpdateSwitchConfigurationAsync(swId, SwitchMode.Bridge, nic, sw.AllowManagementOS);
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchBridged", sw.SwitchName, nic.Name));
                if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
            });
        }
    }

    private async Task DisconnectVmPortAsync(NetworkBox vmBox)
    {
        if (feedbackHost == null || vmBox.Vm is not { } vm || vmBox.Port is not { } port) return;
        await feedbackHost.RunHostOperationAsync(async () =>
        {
            var adaptersResp = await VmNetworkService.GetNetworkAdaptersAsync(vm.VmId);
            if (!adaptersResp.Success || adaptersResp.Data == null)
                throw new InvalidOperationException(adaptersResp.Error);
            var adapter = adaptersResp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId)
                ?? throw new InvalidOperationException(L10n.Get("Host_Net_Unknown"));
            adapter.IsConnected = false;
            var res = await VmNetworkService.UpdateConnectionAsync(vm.VmId, adapter, null);
            if (!res.Success) throw new InvalidOperationException(res.Error);
            feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_WireDisconnected", vm.Name, port.Name));
            if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
        });
    }

    // =========================================================================
    // Right-Click Scissors Cut
    // =========================================================================

    private static bool IsWireCuttable(NetworkWire wire) => wire.Kind switch
    {
        NetworkWireKind.GuestAttachment => true,
        NetworkWireKind.Bridge => wire.To.Switch is { } sw && !HostUiHelpers.IsHcnSwitch(sw),
        NetworkWireKind.ManagementReturn => wire.From.Switch is { } sw && !HostUiHelpers.IsHcnSwitch(sw),
        NetworkWireKind.HostAttachment => wire.To.Switch is { } sw && !HostUiHelpers.IsHcnSwitch(sw),
        _ => false
    };

    private void BeginKnifeCut(PointerRoutedEventArgs e, Microsoft.UI.Input.PointerPoint pt)
    {
        isKnifeCutting = true;
        knifePointerId = pt.PointerId;
        knifePoints.Clear();
        knifeHitWires.Clear();

        Point p = StageToCanvas(pt.Position);
        knifePoints.Add(p);
        knifeLine.Points.Clear();
        knifeLine.Points.Add(p);
        knifeLine.Visibility = Visibility.Visible;

        stageGrid.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void UpdateKnifeCut(PointerRoutedEventArgs e)
    {
        Point cur = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);
        if (knifePoints.Count > 0)
        {
            Point prev = knifePoints[^1];
            if (double.Hypot(cur.X - prev.X, cur.Y - prev.Y) < 3.0) return;
            knifePoints.Add(cur);
            knifeLine.Points.Add(cur);

            bool changed = false;
            foreach (var (wire, visual) in links)
            {
                if (!IsWireCuttable(wire) || knifeHitWires.Contains(wire)) continue;
                if (SegmentIntersectsPolyline(prev, cur, visual.Samples))
                {
                    knifeHitWires.Add(wire);
                    changed = true;
                }
            }
            if (changed) ApplyKnifeHitHighlights();
        }
    }

    private void ApplyKnifeHitHighlights()
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color red = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xF8, 0x71, 0x71);
        foreach (var wire in knifeHitWires)
        {
            if (!links.TryGetValue(wire, out var visual)) continue;
            visual.Path.Stroke = Ink(red);
            visual.Path.StrokeThickness = 2.8;
            visual.Path.StrokeDashArray = [5, 3];
            visual.Layer.Opacity = 1.0;
        }
    }

    private void EndKnifeCut(PointerRoutedEventArgs e, bool canceled)
    {
        var cutList = knifeHitWires.ToList();
        if (!canceled && cutList.Count == 0 && knifePoints.Count <= 2 && knifePoints.Count > 0)
        {
            // Quick right-click directly on a cuttable wire also snips it
            Point clickPt = knifePoints[0];
            NetworkWire? hit = null;
            double best = 10.0;
            foreach (var (wire, visual) in links)
            {
                if (!IsWireCuttable(wire)) continue;
                double d = PointToPolylineDistance(clickPt, visual.Samples);
                if (d < best) { best = d; hit = wire; }
            }
            if (hit != null) cutList.Add(hit);
        }

        isKnifeCutting = false;
        knifePoints.Clear();
        knifeLine.Points.Clear();
        knifeLine.Visibility = Visibility.Collapsed;
        stageGrid.ReleasePointerCapture(e.Pointer);

        foreach (var wire in knifeHitWires)
        {
            if (!links.TryGetValue(wire, out var visual)) continue;
            visual.Path.Stroke = Ink(visual.BaseColor);
            visual.Path.StrokeDashArray = visual.Dashed ? [4, 3] : null;
        }
        knifeHitWires.Clear();
        ApplyFocusVisuals();

        if (!canceled && cutList.Count > 0)
            _ = ExecuteCutWiresAsync(cutList);
    }

    private async Task ExecuteCutWiresAsync(List<NetworkWire> wiresToCut)
    {
        if (feedbackHost == null) return;
        await feedbackHost.RunHostOperationAsync(async () =>
        {
            int cutCount = 0;
            foreach (var wire in wiresToCut)
            {
                switch (wire.Kind)
                {
                    case NetworkWireKind.GuestAttachment when wire.To.Vm is { } vm && wire.To.Port is { } port:
                    {
                        var resp = await VmNetworkService.GetNetworkAdaptersAsync(vm.VmId);
                        if (!resp.Success || resp.Data == null) throw new InvalidOperationException(resp.Error);
                        var adapter = resp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId);
                        if (adapter == null) continue;
                        adapter.IsConnected = false;
                        var upd = await VmNetworkService.UpdateConnectionAsync(vm.VmId, adapter, null);
                        if (!upd.Success) throw new InvalidOperationException(upd.Error);
                        cutCount++;
                        break;
                    }
                    case NetworkWireKind.ManagementReturn when wire.From.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                    {
                        var upstream = sw.Upstream ?? sw.Uplinks.FirstOrDefault();
                        if (upstream == null) continue;
                        await HyperVSwitchService.UpdateSwitchConfigurationAsync(swId, SwitchMode.Bridge, upstream, allowManagementOS: false);
                        cutCount++;
                        break;
                    }
                    case NetworkWireKind.HostAttachment when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                    {
                        await HyperVSwitchService.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: false);
                        cutCount++;
                        break;
                    }
                    case NetworkWireKind.Bridge when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                    {
                        await HyperVSwitchService.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: sw.AllowManagementOS);
                        cutCount++;
                        break;
                    }
                }
            }
            if (cutCount > 0)
            {
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_CutLines", cutCount));
                if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
            }
        });
    }

    private static bool SegmentIntersectsPolyline(Point a1, Point a2, Point[] polyline)
    {
        for (int i = 1; i < polyline.Length; i++)
        {
            if (SegmentsIntersect(a1, a2, polyline[i - 1], polyline[i]))
                return true;
        }
        return false;
    }

    private static bool SegmentsIntersect(Point p1, Point p2, Point p3, Point p4)
    {
        static double Cross(Point a, Point b, Point c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
        double d1 = Cross(p3, p4, p1);
        double d2 = Cross(p3, p4, p2);
        double d3 = Cross(p1, p2, p3);
        double d4 = Cross(p1, p2, p4);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) &&
               ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static double PointToPolylineDistance(Point p, Point[] polyline)
    {
        double best = double.MaxValue;
        for (int i = 1; i < polyline.Length; i++)
        {
            double d = PointToSegmentDistance(p, polyline[i - 1], polyline[i]);
            if (d < best) best = d;
        }
        return best;
    }

    private static double PointToSegmentDistance(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-6) return double.Hypot(p.X - a.X, p.Y - a.Y);
        double t = Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0.0, 1.0);
        return double.Hypot(p.X - (a.X + t * dx), p.Y - (a.Y + t * dy));
    }
}
