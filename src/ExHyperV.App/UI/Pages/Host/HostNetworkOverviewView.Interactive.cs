using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using System.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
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

    private sealed class PendingWireVisual
    {
        internal required ShapePath Path { get; init; }
        internal required Ellipse StartDot { get; init; }
        internal required Ellipse EndDot { get; init; }
        internal required Point[] Samples { get; init; }
        internal required Color BaseColor { get; init; }
        internal double Phase { get; set; }
        internal string? SwitchHostAttachId { get; init; }
    }

    private sealed class DissolvingStroke
    {
        internal required ShapePath Path { get; init; }
        internal double Age { get; set; }
        internal double Duration { get; init; }
    }

    private sealed class PowderParticle
    {
        internal required Ellipse Visual { get; init; }
        internal double X { get; set; }
        internal double Y { get; set; }
        internal double Vx { get; set; }
        internal double Vy { get; set; }
        internal double Age { get; set; }
        internal double Delay { get; init; }
        internal double Lifetime { get; init; }
        internal double Size { get; init; }
        internal double WobblePhase { get; init; }
        internal double WobbleAmp { get; init; }
    }

    // Interactive canvas layers (inside panCanvas)
    private readonly Canvas pendingWireLayer = new() { IsHitTestVisible = false };
    private readonly Canvas socketLayer = new();
    private readonly Canvas dragOverlayLayer = new() { IsHitTestVisible = false };
    private readonly Canvas particleLayer = new() { IsHitTestVisible = false };
    private readonly Border hostDropHighlight = new()
    {
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(2),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    private readonly Border hostDropBadge = new()
    {
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        Padding = new Thickness(8, 2, 8, 2),
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock hostDropBadgeText = new()
    {
        Text = L10n.Get("Host_Net_DropAttachHost"),
        FontSize = 11,
        FontWeight = FontWeights.SemiBold
    };
    private readonly ShapePath liveDragWire = new()
    {
        StrokeThickness = 2.4,
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        Visibility = Visibility.Collapsed
    };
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
    private readonly TextBox nameInput = new() { MaxLength = 100, PlaceholderText = L10n.Get("Host_Net_SwitchNamePlaceholder") };
    private readonly Border segWell = new() { CornerRadius = new CornerRadius(6), Padding = new Thickness(3), BorderThickness = new Thickness(1) };
    private readonly Button segBridgeBtn = CreateSegmentButton(L10n.Get("Host_Sw_Mode_Bridge"));
    private readonly Button segNatBtn = CreateSegmentButton(L10n.Get("Host_Sw_Mode_Nat"));
    private readonly Button segIsoBtn = CreateSegmentButton(L10n.Get("Host_Net_ModeIsolatedShort"));
    private readonly StackPanel upstreamField = new() { Spacing = 5 };
    private readonly ComboBox upstreamCombo = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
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
    private string drawerOrigName = string.Empty;
    private SwitchMode drawerOrigMode = SwitchMode.Isolated;
    private Guid? drawerOrigUpstreamId;
    private SwitchMode draftMode = SwitchMode.Bridge;
    private Guid? draftUpstreamId;
    private bool drawerDeleteArmed;
    private bool drawerBusy;
    private bool suppressFormEvents;
    private List<SwitchUpstreamAdapter> currentUpstreamChoices = [];

    // Optimistic wire mutation & powder disintegration animation state
    private readonly SemaphoreSlim wireQueue = new(1, 1);
    private readonly Dictionary<string, int> hiddenWireCounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> deferredHiddenWireKeys = [];
    private readonly List<PendingWireVisual> pendingWires = [];
    private readonly List<PendingWireVisual> deferredPendingWires = [];
    private readonly List<DissolvingStroke> dissolvingStrokes = [];
    private readonly List<PowderParticle> activeParticles = [];
    private readonly Random particleRng = new();
    private int activeWmiWrites;
    private int queuedWireOps;
    private bool pendingInventoryRefresh;
    private int refreshFlushGeneration;
    private bool overlayAnimating;
    private long lastAnimTick;

    // Socket & drag-to-connect state
    private readonly List<SocketNode> sockets = [];
    private bool isWiring;
    private UIElement? wiringKeyRoot;
    private uint wiringPointerId;
    private SocketNode? wiringSource;
    private SocketNode? wiringSnapTarget;
    private NetworkBox? wiringHostTarget;
    private bool wiringSnapHost;
    private Point wiringSnapHostPoint;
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

        hostDropBadge.Child = hostDropBadgeText;
        dragOverlayLayer.Children.Add(hostDropHighlight);
        dragOverlayLayer.Children.Add(hostDropBadge);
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

        // 4. Validation & Delete warning banners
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
        if (net == null || net.Error != null) return;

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
        }
        else
        {
            draftMode = SwitchMode.Isolated;
            draftUpstreamId = null;
        }

        suppressFormEvents = true;
        nameInput.Text = GenerateDefaultSwitchName(net);
        suppressFormEvents = false;

        drawerBorder.Visibility = Visibility.Visible;
        UpdateAddButtonVisual();
        RefreshDrawerState();
        ApplyFocusVisuals();
        if (autoFit) ApplyAutoFit();
        nameInput.Focus(FocusState.Programmatic);
        nameInput.SelectAll();
    }

    private static string GenerateDefaultSwitchName(HostNetworkInventory net)
    {
        const string baseName = "NewSwitch";
        if (!net.Switches.Any(s => string.Equals(s.SwitchName, baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;
        for (int i = 2; ; i++)
        {
            string candidate = $"{baseName} ({i})";
            if (!net.Switches.Any(s => string.Equals(s.SwitchName, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
    }

    private void OpenEditSwitchDrawer(SwitchInfo sw)
    {
        if (HostUiHelpers.IsHcnSwitch(sw)) return;
        var net = inventory?.Network;
        if (net == null) return;

        drawerIsCreate = false;
        drawerSwitchId = sw.Id;
        drawerDeleteArmed = false;

        draftMode = ResolveSwitchMode(sw);
        draftUpstreamId = sw.Upstream?.ConnectionId ?? sw.Uplinks.FirstOrDefault()?.ConnectionId;
        drawerOrigName = sw.SwitchName;
        drawerOrigMode = draftMode;
        drawerOrigUpstreamId = draftUpstreamId;

        suppressFormEvents = true;
        nameInput.Text = sw.SwitchName;
        suppressFormEvents = false;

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

    private static SwitchMode ResolveSwitchMode(SwitchInfo sw) => sw.SwitchKind switch
    {
        HyperVSwitchKind.External => SwitchMode.Bridge,
        HyperVSwitchKind.Internal when sw.NatEngine != SwitchNatEngine.None => SwitchMode.NAT,
        HyperVSwitchKind.Private when !sw.AllowManagementOS => SwitchMode.Isolated,
        _ => SwitchMode.Unknown // Plain Internal has no matching segment. A rename alone must keep its host port.
    };

    private void SyncDrawerAfterRebuild(HostNetworkInventory net)
    {
        if (!IsDrawerOpen) return;
        if (drawerIsCreate) { RefreshDrawerState(); return; }
        if (string.IsNullOrEmpty(drawerSwitchId)) return;
        var sw = net.Switches.FirstOrDefault(s => SameSwitchId(s.Id, drawerSwitchId));
        if (sw == null || HostUiHelpers.IsHcnSwitch(sw))
        {
            CloseDrawer(clearSelection: false);
            return;
        }
        var liveMode = ResolveSwitchMode(sw);
        var liveUp = sw.Upstream?.ConnectionId ?? sw.Uplinks.FirstOrDefault()?.ConnectionId;
        if (string.Equals(nameInput.Text.Trim(), drawerOrigName, StringComparison.Ordinal) &&
            !string.Equals(sw.SwitchName, drawerOrigName, StringComparison.Ordinal))
        {
            suppressFormEvents = true;
            nameInput.Text = sw.SwitchName;
            suppressFormEvents = false;
        }
        if (draftMode == drawerOrigMode && draftUpstreamId == drawerOrigUpstreamId &&
            (liveMode != drawerOrigMode || liveUp != drawerOrigUpstreamId))
        {
            draftMode = liveMode;
            draftUpstreamId = liveUp;
            drawerDeleteArmed = false;
        }
        drawerOrigName = sw.SwitchName;
        drawerOrigMode = liveMode;
        drawerOrigUpstreamId = liveUp;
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
        return inventory?.Network?.Switches.FirstOrDefault(s => SameSwitchId(s.Id, drawerSwitchId));
    }

    private bool IsGuestPortConnectedToLiveSwitch(VmNetworkAdapterUsage port)
    {
        if (port.IsConnected != true || port.SwitchId is not Guid sid) return false;
        if (diagram != null)
            return diagram.Boxes.Any(b => b.Kind == NetworkBoxKind.Switch && b.Switch != null &&
                Guid.TryParse(b.Switch.Id, out var g) && g == sid);
        return inventory?.Network?.Switches.Any(s => Guid.TryParse(s.Id, out var g) && g == sid) == true;
    }

    private bool IsBridgeableUiAdapter(SwitchUpstreamAdapter nic, HostNetworkInventory net)
    {
        if (nic.CanBridge) return true;
#if DEBUG
        // Support DEBUG sample snapshots where internal ExternalPortPath cannot be set from App
        if (feedbackHost?.IsNetworkSnapshotPage == true)
        {
            bool anyRealBridgeable = net.Interfaces.Any(a => a.CanBridge) || net.Switches.Any(s => s.Uplinks.Any(u => u.CanBridge));
            return !anyRealBridgeable && !nic.IsManagementPort && nic.MediaKind is AdapterMediaKind.Wired or AdapterMediaKind.WiFi;
        }
#endif
        return false;
    }

    private static List<SwitchUpstreamAdapter> GetAllPhysicalAdapters(HostNetworkInventory net)
    {
        var all = net.Interfaces
            .Concat(net.Switches.SelectMany(s => s.Uplinks))
            .Concat(net.Switches.Where(s => s.Upstream != null).Select(s => s.Upstream!))
            .Where(a => !a.IsManagementPort && a.MediaKind != AdapterMediaKind.Tunnel)
            .DistinctBy(a => a.ConnectionId)
            .OrderByDescending(a => a.IsPrimaryExit)
            .ThenByDescending(a => a.LinkUp)
            .ThenBy(a => a.InterfaceIndex)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return all;
    }

    private List<SwitchUpstreamAdapter> GetUpstreamChoices(HostNetworkInventory net, SwitchMode mode, string? excludeSwitchId)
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

    private bool RefreshDrawerState()
    {
        if (!IsDrawerOpen || inventory?.Network is not { } net) return false;

        var sw = GetEditingSwitch();
        if (!drawerIsCreate && sw == null)
        {
            CloseDrawer(clearSelection: false);
            return false;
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

        // Name field (editable in both create and edit modes)
        nameField.Visibility = Visibility.Visible;
        nameInput.IsEnabled = !drawerBusy;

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
                if (net.Error == null) draftUpstreamId = null;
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
        drawerDeleteBtn.IsEnabled = !drawerBusy && net.Error == null;
        drawerDeleteBtn.Content = BuildDeleteButtonContent(drawerDeleteArmed);
        ApplyDeleteButtonTheme(drawerDeleteArmed);

        bool canSubmit = !drawerBusy && validationError == null && (drawerIsCreate || IsDraftDirty(sw!, keepWinNat));
        drawerPrimaryBtn.Content = L10n.Get(drawerIsCreate ? "Host_Net_Create" : "Host_Net_Save");
        drawerPrimaryBtn.IsEnabled = canSubmit;
        ApplyPrimaryButtonTheme(canSubmit);
        return canSubmit;
    }

    private ComboBoxItem BuildNicComboItem(SwitchUpstreamAdapter nic)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        Brush muted = light ? Ink(Color.FromArgb(255, 55, 65, 81)) : ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorSecondaryBrush");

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

    private static string NormalizeSwitchId(string id) => id.Trim('{', '}');

    private static bool SameSwitchId(string a, string b) =>
        string.Equals(NormalizeSwitchId(a), NormalizeSwitchId(b), StringComparison.OrdinalIgnoreCase);

    private string? ComputeDrawerValidationError(HostNetworkInventory net, SwitchInfo? editing, bool keepWinNat, bool needUpstream)
    {
        if (net.Error != null) return net.Error;
        string trimmed = nameInput.Text.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return L10n.Get("Host_Switches_NameRequired");
        if (trimmed.Length > nameInput.MaxLength) return L10n.Get("Err_InvalidParameter");
        if (net.Switches.Any(s =>
            (editing == null || !SameSwitchId(s.Id, editing.Id)) &&
            string.Equals(s.SwitchName, trimmed, StringComparison.OrdinalIgnoreCase)))
            return L10n.Format("Host_Switches_NameExists", trimmed);

        if (draftMode == SwitchMode.NAT && !keepWinNat)
        {
            var otherIcs = net.Switches.FirstOrDefault(s =>
                !HostUiHelpers.IsHcnSwitch(s) &&
                s.NatEngine == SwitchNatEngine.IcsShared &&
                (editing == null || !SameSwitchId(s.Id, editing.Id)));
            if (otherIcs != null)
                return L10n.Format("Host_Switches_OnlyOneNat", otherIcs.SwitchName);
        }

        if (needUpstream)
        {
            if (currentUpstreamChoices.Count == 0 || draftUpstreamId == null)
                return L10n.Get("Host_Net_NoAvailNic");
        }

        return null;
    }

    private bool IsConfigDirty(SwitchInfo sw, bool keepWinNat)
    {
        if (draftMode == SwitchMode.Unknown) return false;
        if (draftMode != ResolveSwitchMode(sw)) return true;
        if (draftMode == SwitchMode.Bridge || (draftMode == SwitchMode.NAT && !keepWinNat))
        {
            Guid? origUp = sw.Upstream?.ConnectionId ?? sw.Uplinks.FirstOrDefault()?.ConnectionId;
            if (draftUpstreamId != origUp) return true;
        }
        return false;
    }

    private bool IsDraftDirty(SwitchInfo sw, bool keepWinNat)
    {
        if (!string.Equals(nameInput.Text.Trim(), sw.SwitchName, StringComparison.Ordinal)) return true;
        return IsConfigDirty(sw, keepWinNat);
    }

    private async Task OnDrawerPrimaryClickedAsync()
    {
        Guid? requestedUpstream = draftUpstreamId;
        if (drawerBusy || feedbackHost == null || !RefreshDrawerState() || requestedUpstream != draftUpstreamId) return;
        string trimmedName = nameInput.Text.Trim();

        var selectedNic = draftUpstreamId is Guid uid
            ? currentUpstreamChoices.FirstOrDefault(a => a.ConnectionId == uid)
            : null;

        drawerBusy = true;
        RefreshDrawerState();
        try
        {
            if (drawerIsCreate)
            {
                var mode = draftMode;
                await feedbackHost.RunHostOperationAsync(async () =>
                {
                    activeWmiWrites++;
                    try
                    {
                        await AppBackend.Current.Host.CreateSwitchAsync(trimmedName, mode, selectedNic);
                    }
                    finally
                    {
                        activeWmiWrites--;
                    }
                    feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchCreated", trimmedName));
                    CloseDrawer(clearSelection: true);
                    if (InventoryRefreshRequested != null) await InventoryRefreshRequested.Invoke();
                });
            }
            else if (GetEditingSwitch() is { } sw && Guid.TryParse(sw.Id, out var swId))
            {
                var mode = draftMode;
                bool keepWinNat = sw.NatEngine == SwitchNatEngine.WinNat && mode == SwitchMode.NAT;
                bool nameDirty = !string.Equals(trimmedName, sw.SwitchName, StringComparison.Ordinal);
                bool configDirty = IsConfigDirty(sw, keepWinNat);
                if (!nameDirty && !configDirty) return;

                bool targetAllowHost = mode == SwitchMode.NAT ||
                    (mode == SwitchMode.Bridge && (sw.SwitchKind != HyperVSwitchKind.External || sw.AllowManagementOS));
                await feedbackHost.RunHostOperationAsync(async () =>
                {
                    bool renamed = false;
                    string previousName = sw.SwitchName;
                    Exception? writeFailure = null;
                    bool rolledBack = false;
                    activeWmiWrites++;
                    try
                    {
                        if (nameDirty)
                        {
                            await AppBackend.Current.Host.RenameSwitchAsync(swId, trimmedName);
                            renamed = true;
                            PatchLocalSwitchName(sw.Id, trimmedName);
                        }
                        if (configDirty)
                            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, mode, selectedNic, targetAllowHost);
                    }
                    catch (Exception ex)
                    {
                        writeFailure = ex;
                        if (renamed)
                        {
                            try
                            {
                                await AppBackend.Current.Host.RenameSwitchAsync(swId, previousName);
                                PatchLocalSwitchName(sw.Id, previousName);
                                rolledBack = true;
                            }
                            catch (Exception rollbackError)
                            {
                                if (rollbackError is not OperationCanceledException) AppDiagnostics.Failure("Network", "SwitchRenameRollbackFailed", rollbackError, TraceEventType.Warning);
                                // Keep patched local name until inventory refresh reconciles actual host state.
                            }
                        }
                    }
                    finally
                    {
                        activeWmiWrites--;
                    }
                    if (writeFailure != null)
                    {
                        if (InventoryRefreshRequested != null)
                        {
                            try { await InventoryRefreshRequested.Invoke(); }
                            catch (Exception ex)
                            {
                                if (ex is not OperationCanceledException) AppDiagnostics.Failure("Network", "InventoryRefreshFailed", ex, TraceEventType.Warning);
                            }
                        }
                        if (renamed && !rolledBack)
                        {
                            var presented = CoreMessageResolver.PresentException(writeFailure);
                            string partialSummary = L10n.Format("Host_Net_SwitchPartialFailed", trimmedName, presented.Summary);
                            string partialMessage = string.Equals(presented.Detail, presented.Summary, StringComparison.Ordinal)
                                ? partialSummary
                                : $"{partialSummary}\n{presented.Detail}";
                            throw new BackendOperationException(BackendResult.Fail(partialMessage, kind: BackendErrorKind.OperationFailed));
                        }
                        System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(writeFailure).Throw();
                    }
                    feedbackHost.ShowSuccessToast(L10n.Get("Host_Net_SwitchSaved"));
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
        if (drawerBusy || drawerIsCreate || inventory?.Network?.Error != null || GetEditingSwitch() is not { } sw) return;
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
                activeWmiWrites++;
                try
                {
                    await AppBackend.Current.Host.DeleteSwitchAsync(swId);
                }
                finally
                {
                    activeWmiWrites--;
                }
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
        addSwitchBtn.IsEnabled = inventory?.Network is { Error: null };
        bool active = IsDrawerOpen && drawerIsCreate;
        if (active)
        {
            addSwitchBtn.Background = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderCheckedBrush");
            addSwitchBtn.BorderBrush = new SolidColorBrush(Colors.Transparent);
            addSwitchIcon.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderForegroundBrush");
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
        if (active)
        {
            btn.Background = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderCheckedBrush");
            btn.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderForegroundBrush");
            btn.FontWeight = FontWeights.SemiBold;
        }
        else
        {
            btn.Background = new SolidColorBrush(Colors.Transparent);
            btn.Foreground = light
                ? Ink(Color.FromArgb(255, 51, 65, 85))
                : ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorSecondaryBrush");
            btn.FontWeight = FontWeights.Normal;
        }
    }

    private void ApplyPrimaryButtonTheme(bool enabled)
    {
        if (enabled)
        {
            drawerPrimaryBtn.Background = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderCheckedBrush");
            drawerPrimaryBtn.BorderBrush = new SolidColorBrush(Colors.Transparent);
            drawerPrimaryBtn.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "VmHeaderForegroundBrush");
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
        drawerBorder.Background = Ink(light ? Color.FromArgb(245, 0xFA, 0xFA, 0xFA) : Color.FromArgb(245, 0x2E, 0x2E, 0x2E));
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

        Color hostAccent = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        hostDropBadge.Background = Ink(light ? Color.FromArgb(242, 0xFF, 0xFF, 0xFF) : Color.FromArgb(238, 0x1E, 0x29, 0x3B));
        hostDropBadge.BorderBrush = Ink(hostAccent);
        hostDropBadgeText.Foreground = Ink(hostAccent);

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
        pendingWireLayer.Width = panCanvas.Width;
        pendingWireLayer.Height = panCanvas.Height;
        socketLayer.Width = panCanvas.Width;
        socketLayer.Height = panCanvas.Height;
        dragOverlayLayer.Width = panCanvas.Width;
        dragOverlayLayer.Height = panCanvas.Height;
        particleLayer.Width = panCanvas.Width;
        particleLayer.Height = panCanvas.Height;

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
                bool disc = !IsGuestPortConnectedToLiveSwitch(port);
                AddSocket($"vm-in:{box.Id}", SocketRole.VmIn, box, new Point(box.X, box.Mid),
                    Accent(box), disconnected: disc,
                    L10n.Get("Host_Net_SocketVmTip"));
            }
        }

        Canvas.SetZIndex(pendingWireLayer, 11);
        Canvas.SetZIndex(socketLayer, 12);
        Canvas.SetZIndex(dragOverlayLayer, 14);
        Canvas.SetZIndex(particleLayer, 16);
        panCanvas.Children.Add(pendingWireLayer);
        panCanvas.Children.Add(socketLayer);
        panCanvas.Children.Add(dragOverlayLayer);
        panCanvas.Children.Add(particleLayer);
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
        if (!pt.Properties.IsLeftButtonPressed || isWiring || isKnifeCutting || inventory?.Network is not { Error: null } net) return;

        isWiring = true;
        wiringKeyRoot = XamlRoot?.Content;
        if (wiringKeyRoot != null) wiringKeyRoot.PreviewKeyDown += OnPreviewKeyDown;
        wiringPointerId = pt.PointerId;
        wiringSource = source;
        wiringSnapTarget = null;
        wiringSnapHost = false;
        wiringHostTarget = null;
        wiringStartCanvas = source.Position;
        wiringValidTargets.Clear();

        if (source.Role is SocketRole.SwitchOut or SocketRole.SwitchIn &&
            source.Box.Switch is { } srcSw &&
            CanSwitchAttachToHost(srcSw))
        {
            wiringHostTarget = diagram?.Boxes.FirstOrDefault(b => b.Kind == NetworkBoxKind.Host);
        }

        // Determine valid targets matching WoW rules
        var occupiedNics = net.Switches
            .Where(s => source.Box.Switch == null || !SameSwitchId(s.Id, source.Box.Switch.Id))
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
                        !SameSwitchId(s.Id, cand.Box.Switch.Id) &&
                        s.Uplinks.Any(u => u.ConnectionId == nic.ConnectionId))),
                _ => false
            };
            if (valid) wiringValidTargets.Add(cand);
        }

        // Ghost old wire when unplugging a connected vm-in or sw-in
        ghostedWire = source.Role switch
        {
            SocketRole.VmIn => diagram?.Wires.FirstOrDefault(w => w.Kind == NetworkWireKind.GuestAttachment && w.To == source.Box && !IsWireOptimisticallyHidden(w)),
            SocketRole.SwitchIn => diagram?.Wires.FirstOrDefault(w => w.Kind == NetworkWireKind.Bridge && w.To == source.Box && !IsWireOptimisticallyHidden(w)),
            _ => null
        };

        UpdateSocketWiringHighlights();
        UpdateHostDropVisual();
        ApplyFocusVisuals();

        liveDragWire.Stroke = Ink(source.BaseColor);
        liveDragWire.StrokeDashArray = [6, 4];
        liveDragWire.StrokeThickness = 2.5;
        liveDragWire.Visibility = Visibility.Visible;
        liveDragDot.Fill = Ink(source.BaseColor);
        liveDragDot.Visibility = Visibility.Visible;
        UpdateLiveDragGeometry(source.Position, StageToCanvas(pt.Position));

        if (!stageGrid.CapturePointer(e.Pointer)) CancelActivePointerInteraction();
        e.Handled = true;
    }

    private void UpdateSocketDrag(PointerRoutedEventArgs e)
    {
        if (wiringSource == null) return;
        Point curCanvas = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);

        SocketNode? nearest = null;
        double bestDist = Math.Max(24.0, 28.0 / Math.Max(0.25, zoom));
        foreach (var target in wiringValidTargets)
        {
            double d = double.Hypot(target.Position.X - curCanvas.X, target.Position.Y - curCanvas.Y);
            if (d < bestDist)
            {
                bestDist = d;
                nearest = target;
            }
        }

        // Blender-style direct node-body snapping when not already snapped to a socket
        if (nearest == null && diagram != null)
        {
            if (wiringSource.Role == SocketRole.VmIn)
            {
                var swBox = diagram.Boxes.FirstOrDefault(b => b.Kind == NetworkBoxKind.Switch && PointInBox(curCanvas, b, 4));
                if (swBox != null) nearest = wiringValidTargets.FirstOrDefault(t => t.Box == swBox);
            }
            else if (wiringSource.Role == SocketRole.NicOut)
            {
                var swBox = diagram.Boxes.FirstOrDefault(b =>
                    b.Kind == NetworkBoxKind.Switch && b.Switch is { SwitchKind: HyperVSwitchKind.External } s &&
                    !HostUiHelpers.IsHcnSwitch(s) && PointInBox(curCanvas, b, 4));
                if (swBox != null) nearest = wiringValidTargets.FirstOrDefault(t => t.Box == swBox);
            }
            else if (wiringSource.Role == SocketRole.SwitchOut)
            {
                var portBox = diagram.Boxes.FirstOrDefault(b => b.Kind == NetworkBoxKind.GuestPort && PointInBox(curCanvas, b, 4));
                if (portBox != null) nearest = wiringValidTargets.FirstOrDefault(t => t.Box == portBox);
            }
        }

        bool snapHost = false;
        Point snapHostPt = default;
        if (nearest == null && wiringHostTarget is { } hostBox && PointInBox(curCanvas, hostBox, 14))
        {
            snapHost = true;
            double clampedY = Math.Clamp(curCanvas.Y, hostBox.Y + 46, Math.Max(hostBox.Y + 46, hostBox.Bottom - 16));
            snapHostPt = new Point(hostBox.Right, clampedY);
        }

        bool changed = wiringSnapTarget != nearest || wiringSnapHost != snapHost;
        wiringSnapTarget = nearest;
        wiringSnapHost = snapHost;
        wiringSnapHostPoint = snapHostPt;
        if (changed)
        {
            UpdateSocketWiringHighlights();
            UpdateHostDropVisual();
            if (wiringSource.Role == SocketRole.SwitchIn) ApplyFocusVisuals();
        }

        bool snapped = wiringSnapTarget != null || wiringSnapHost;
        liveDragWire.StrokeDashArray = snapped ? null : [6, 4];
        liveDragWire.StrokeThickness = snapped ? 3.0 : 2.5;
        Color wireColor = wiringSnapHost
            ? HostUiHelpers.GetHostConsumerColor(ActualTheme)
            : (wiringSnapTarget?.BaseColor ?? wiringSource.BaseColor);
        liveDragWire.Stroke = Ink(wireColor);
        liveDragDot.Fill = Ink(wireColor);

        if (wiringSnapHost && wiringSource.Box.Switch is { } sw)
        {
            var (geom, _) = BuildHostAttachCurve(wiringSource.Box, wiringSnapHostPoint, sw.SwitchKind == HyperVSwitchKind.External);
            liveDragWire.Data = geom;
            Canvas.SetLeft(liveDragDot, wiringSnapHostPoint.X - 5);
            Canvas.SetTop(liveDragDot, wiringSnapHostPoint.Y - 5);
        }
        else if (wiringSnapTarget == null && wiringSource.Role == SocketRole.SwitchOut && wiringHostTarget != null &&
                 curCanvas.X < wiringSource.Box.X && wiringSource.Box.Switch is { } dragSw)
        {
            var (geom, _) = BuildHostAttachCurve(wiringSource.Box, curCanvas, dragSw.SwitchKind == HyperVSwitchKind.External);
            liveDragWire.Data = geom;
            Canvas.SetLeft(liveDragDot, curCanvas.X - 5);
            Canvas.SetTop(liveDragDot, curCanvas.Y - 5);
        }
        else
        {
            Point endPt = wiringSnapTarget?.Position ?? curCanvas;
            UpdateLiveDragGeometry(wiringSource.Position, endPt);
        }
    }

    private static bool PointInBox(Point p, NetworkBox box, double pad) =>
        p.X >= box.X - pad && p.X <= box.Right + pad && p.Y >= box.Y - pad && p.Y <= box.Bottom + pad;

    private bool CanSwitchAttachToHost(SwitchInfo sw) =>
        !HostUiHelpers.IsHcnSwitch(sw) &&
        !sw.AllowManagementOS &&
        sw.NatEngine == SwitchNatEngine.None &&
        !pendingWires.Any(p => p.SwitchHostAttachId != null && SameSwitchId(p.SwitchHostAttachId, sw.Id));

    private void UpdateHostDropVisual()
    {
        if (!isWiring || wiringHostTarget is not { } hostBox)
        {
            hostDropHighlight.Visibility = Visibility.Collapsed;
            hostDropBadge.Visibility = Visibility.Collapsed;
            return;
        }
        Color accent = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        hostDropHighlight.Width = hostBox.Width + 6;
        hostDropHighlight.Height = hostBox.Height + 6;
        hostDropHighlight.BorderBrush = Ink(Color.FromArgb(wiringSnapHost ? (byte)245 : (byte)135, accent.R, accent.G, accent.B));
        hostDropHighlight.Background = Ink(Color.FromArgb(wiringSnapHost ? (byte)26 : (byte)8, accent.R, accent.G, accent.B));
        Canvas.SetLeft(hostDropHighlight, hostBox.X - 3);
        Canvas.SetTop(hostDropHighlight, hostBox.Y - 3);
        hostDropHighlight.Visibility = Visibility.Visible;

        if (wiringSnapHost)
        {
            hostDropBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double bw = Math.Max(90, hostDropBadge.DesiredSize.Width);
            Canvas.SetLeft(hostDropBadge, hostBox.Right - bw - 10);
            Canvas.SetTop(hostDropBadge, hostBox.Y + 9);
            hostDropBadge.Visibility = Visibility.Visible;
        }
        else
        {
            hostDropBadge.Visibility = Visibility.Collapsed;
        }
    }

    private (PathGeometry Geometry, Point[] Samples) BuildHostAttachCurve(NetworkBox swBox, Point hostEdgePt, bool isExternal)
    {
        var fig = new PathFigure { IsFilled = false };
        var samples = new List<Point>();

        void AddCubic(Point p0, Point c1, Point c2, Point end)
        {
            fig.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = end });
            const int steps = 18;
            for (int i = 1; i <= steps; i++)
            {
                double t = i / (double)steps;
                double mt = 1.0 - t;
                samples.Add(new Point(
                    mt * mt * mt * p0.X + 3 * mt * mt * t * c1.X + 3 * mt * t * t * c2.X + t * t * t * end.X,
                    mt * mt * mt * p0.Y + 3 * mt * mt * t * c1.Y + 3 * mt * t * t * c2.Y + t * t * t * end.Y));
            }
        }

        var start = new Point(swBox.X, isExternal ? swBox.Y + swBox.Height * 0.78 : swBox.Mid);
        fig.StartPoint = hostEdgePt;
        samples.Add(hostEdgePt);
        double dx = Math.Max(40, Math.Abs(start.X - hostEdgePt.X) * 0.48);
        AddCubic(hostEdgePt, new Point(hostEdgePt.X + dx, hostEdgePt.Y), new Point(start.X - dx, start.Y), start);

        var geom = new PathGeometry();
        geom.Figures.Add(fig);
        return (geom, samples.ToArray());
    }

    private static (PathGeometry Geometry, Point[] Samples) BuildCubicCurve(Point a, Point b)
    {
        double dx = Math.Max(42, Math.Abs(b.X - a.X) * 0.48);
        var c1 = new Point(a.X + dx, a.Y);
        var c2 = new Point(b.X - dx, b.Y);
        var fig = new PathFigure { StartPoint = a, IsFilled = false };
        fig.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = b });
        var geom = new PathGeometry();
        geom.Figures.Add(fig);

        const int steps = 28;
        var samples = new Point[steps + 1];
        samples[0] = a;
        for (int i = 1; i <= steps; i++)
        {
            double t = i / (double)steps;
            double mt = 1.0 - t;
            samples[i] = new Point(
                mt * mt * mt * a.X + 3 * mt * mt * t * c1.X + 3 * mt * t * t * c2.X + t * t * t * b.X,
                mt * mt * mt * a.Y + 3 * mt * mt * t * c1.Y + 3 * mt * t * t * c2.Y + t * t * t * b.Y);
        }
        return (geom, samples);
    }

    private void UpdateLiveDragGeometry(Point start, Point end)
    {
        bool reverse = wiringSource?.Role is SocketRole.VmIn or SocketRole.SwitchIn;
        if (!reverse && wiringSource?.Role == SocketRole.SwitchOut && wiringHostTarget != null && end.X < wiringSource.Box.X)
        {
            var anchor = new Point(wiringSource.Box.X, wiringSource.Box.Mid);
            var (geomLeft, _) = BuildCubicCurve(end, anchor);
            liveDragWire.Data = geomLeft;
            Canvas.SetLeft(liveDragDot, end.X - 5);
            Canvas.SetTop(liveDragDot, end.Y - 5);
            return;
        }
        Point a = reverse ? end : start;
        Point b = reverse ? start : end;
        var (geom, _) = BuildCubicCurve(a, b);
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

    private void ResetSocketDrag()
    {
        isWiring = false;
        if (wiringKeyRoot != null) wiringKeyRoot.PreviewKeyDown -= OnPreviewKeyDown;
        wiringKeyRoot = null;
        wiringSource = null;
        wiringSnapTarget = null;
        wiringHostTarget = null;
        wiringSnapHost = false;
        wiringValidTargets.Clear();
        ghostedWire = null;
        liveDragWire.Visibility = Visibility.Collapsed;
        liveDragDot.Visibility = Visibility.Collapsed;
        hostDropHighlight.Visibility = Visibility.Collapsed;
        hostDropBadge.Visibility = Visibility.Collapsed;
        foreach (var node in sockets) ResetSocketVisual(node);
    }

    private void EndSocketDrag(PointerRoutedEventArgs e, bool canceled)
    {
        if (!isWiring || wiringPointerId != e.Pointer.PointerId) return;
        var src = wiringSource;
        var dst = wiringSnapTarget;
        bool dropHost = wiringSnapHost;
        var hostEdgePt = wiringSnapHostPoint;
        Point dropCanvas = StageToCanvas(e.GetCurrentPoint(stageGrid).Position);
        double dragDist = double.Hypot(dropCanvas.X - wiringStartCanvas.X, dropCanvas.Y - wiringStartCanvas.Y);

        ResetSocketDrag();
        stageGrid.ReleasePointerCapture(e.Pointer);

        if (!canceled && src != null)
        {
            if (dropHost && src.Role is SocketRole.SwitchOut or SocketRole.SwitchIn)
            {
                StartTrackedHostOperation(() => AttachSwitchToHostAsync(src.Box, hostEdgePt));
            }
            else if (dst != null)
            {
                StartTrackedHostOperation(() => CommitSocketConnectionAsync(src, dst));
            }
            else if (src.Role == SocketRole.VmIn && !src.Disconnected && dragDist > 14.0)
            {
                StartTrackedHostOperation(() => DisconnectVmPortAsync(src.Box));
            }
        }

        ApplyFocusVisuals();
    }

    private void StartTrackedHostOperation(Func<Task> operation)
    {
        if (feedbackHost == null) return;
        _ = feedbackHost.RunHostOperationAsync(operation);
    }

    private static string? GetWireKey(NetworkWire wire) => wire.Kind switch
    {
        NetworkWireKind.GuestAttachment when wire.To.Vm is { } vm && wire.To.Port is { } port =>
            $"guest:{vm.VmId:N}:{port.DeviceId:N}",
        NetworkWireKind.Bridge when wire.To.Switch is { } sw =>
            $"bridge:{NormalizeSwitchId(sw.Id)}",
        NetworkWireKind.ManagementReturn when wire.From.Switch is { } sw =>
            $"mgmt:{NormalizeSwitchId(sw.Id)}",
        NetworkWireKind.HostAttachment when wire.To.Switch is { } sw =>
            $"hostatt:{NormalizeSwitchId(sw.Id)}",
        _ => null
    };

    private bool IsWireOptimisticallyHidden(NetworkWire wire) =>
        GetWireKey(wire) is { } key && hiddenWireCounts.TryGetValue(key, out int count) && count > 0;

    private void PushHiddenWireKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        hiddenWireCounts[key] = hiddenWireCounts.GetValueOrDefault(key) + 1;
        ApplyFocusVisuals();
    }

    private void PopHiddenWireKey(string? key)
    {
        if (string.IsNullOrEmpty(key)) return;
        if (!hiddenWireCounts.TryGetValue(key, out int count)) return;
        if (count <= 1) hiddenWireCounts.Remove(key);
        else hiddenWireCounts[key] = count - 1;
        ApplyFocusVisuals();
    }

    private PendingWireVisual AddPendingWire(PathGeometry geom, Point[] samples, Color color, string? switchHostAttachId = null)
    {
        var path = new ShapePath
        {
            Data = geom,
            Stroke = new SolidColorBrush(color),
            StrokeThickness = 2.4,
            StrokeDashArray = [6, 4],
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeDashCap = PenLineCap.Round,
            Opacity = 0.88
        };
        var startPt = samples.Length > 0 ? samples[0] : default;
        var endPt = samples.Length > 0 ? samples[^1] : default;
        var startDot = new Ellipse { Width = 7, Height = 7, Fill = Ink(color), Opacity = 0.92 };
        var endDot = new Ellipse { Width = 7, Height = 7, Fill = Ink(color), Opacity = 0.92 };
        Canvas.SetLeft(startDot, startPt.X - 3.5);
        Canvas.SetTop(startDot, startPt.Y - 3.5);
        Canvas.SetLeft(endDot, endPt.X - 3.5);
        Canvas.SetTop(endDot, endPt.Y - 3.5);

        pendingWireLayer.Children.Add(path);
        pendingWireLayer.Children.Add(startDot);
        pendingWireLayer.Children.Add(endDot);

        var visual = new PendingWireVisual
        {
            Path = path,
            StartDot = startDot,
            EndDot = endDot,
            Samples = samples,
            BaseColor = color,
            SwitchHostAttachId = switchHostAttachId
        };
        pendingWires.Add(visual);
        EnsureOverlayAnimationRunning();
        return visual;
    }

    private void RemovePendingWire(PendingWireVisual visual, bool dissolveOnFailure)
    {
        if (!pendingWires.Remove(visual)) return;
        pendingWireLayer.Children.Remove(visual.Path);
        pendingWireLayer.Children.Remove(visual.StartDot);
        pendingWireLayer.Children.Remove(visual.EndDot);
        if (dissolveOnFailure && visual.Samples.Length >= 2)
            SpawnWirePowderDissolve(visual.Samples, visual.BaseColor);
        CheckStopOverlayAnimation();
    }

    private void SpawnWirePowderDissolve(Point[] samples, Color baseColor)
    {
        if (samples.Length < 2 || !IsLoaded) return;
        bool light = ActualTheme == ElementTheme.Light;
        Color crit = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xF8, 0x71, 0x71);
        Color ember = light ? Color.FromArgb(255, 0xE0, 0x52, 0x52) : Color.FromArgb(255, 0xFC, 0xA5, 0xA5);

        // Quick critical-red flash stroke that vanishes as dust erupts
        var flashFig = new PathFigure { StartPoint = samples[0], IsFilled = false };
        for (int i = 1; i < samples.Length; i++)
            flashFig.Segments.Add(new LineSegment { Point = samples[i] });
        var flashGeom = new PathGeometry();
        flashGeom.Figures.Add(flashFig);
        var flashPath = new ShapePath
        {
            Data = flashGeom,
            Stroke = new SolidColorBrush(crit),
            StrokeThickness = 2.6,
            StrokeDashArray = [4, 3],
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Opacity = 0.95
        };
        particleLayer.Children.Add(flashPath);
        dissolvingStrokes.Add(new DissolvingStroke { Path = flashPath, Duration = 0.16 });

        // Precompute arc-length table for even dust density along the wire
        var cumLen = new double[samples.Length];
        for (int i = 1; i < samples.Length; i++)
            cumLen[i] = cumLen[i - 1] + double.Hypot(samples[i].X - samples[i - 1].X, samples[i].Y - samples[i - 1].Y);
        double totalLen = Math.Max(1.0, cumLen[^1]);
        int count = Math.Clamp((int)Math.Round(totalLen / 3.8), 48, 110);

        for (int i = 0; i < count; i++)
        {
            double u = count == 1 ? 0.5 : i / (double)(count - 1);
            double target = u * totalLen;
            int seg = 1;
            while (seg < samples.Length - 1 && cumLen[seg] < target) seg++;
            double segLen = Math.Max(0.001, cumLen[seg] - cumLen[seg - 1]);
            double localT = (target - cumLen[seg - 1]) / segLen;
            Point p0 = samples[seg - 1];
            Point p1 = samples[seg];
            double x = p0.X + (p1.X - p0.X) * localT + (particleRng.NextDouble() - 0.5) * 3.6;
            double y = p0.Y + (p1.Y - p0.Y) * localT + (particleRng.NextDouble() - 0.5) * 3.6;

            double tx = (p1.X - p0.X) / segLen;
            double ty = (p1.Y - p0.Y) / segLen;
            double nx = -ty;
            double ny = tx;
            double side = (particleRng.NextDouble() - 0.5) * 2.0;
            double burst = 22.0 + particleRng.NextDouble() * 68.0;
            double vx = nx * side * burst + tx * (particleRng.NextDouble() - 0.5) * 26.0 + (particleRng.NextDouble() - 0.5) * 14.0;
            double vy = ny * side * burst + ty * (particleRng.NextDouble() - 0.5) * 26.0 - (6.0 + particleRng.NextDouble() * 24.0);

            double roll = particleRng.NextDouble();
            Color col = roll < 0.48 ? crit : roll < 0.78 ? baseColor : ember;
            double size = 1.6 + particleRng.NextDouble() * 2.4;
            var dot = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = Ink(col),
                Opacity = 0.0
            };
            Canvas.SetLeft(dot, x - size / 2.0);
            Canvas.SetTop(dot, y - size / 2.0);
            particleLayer.Children.Add(dot);

            // Disintegrate outward from midpoint with subtle randomness
            double wave = Math.Abs(u - 0.5) * 2.0;
            double delay = wave * 0.14 + particleRng.NextDouble() * 0.06;
            activeParticles.Add(new PowderParticle
            {
                Visual = dot,
                X = x,
                Y = y,
                Vx = vx,
                Vy = vy,
                Delay = delay,
                Lifetime = 0.48 + particleRng.NextDouble() * 0.34,
                Size = size,
                WobblePhase = particleRng.NextDouble() * Math.PI * 2.0,
                WobbleAmp = 6.0 + particleRng.NextDouble() * 14.0
            });
        }

        EnsureOverlayAnimationRunning();
    }

    private void EnsureOverlayAnimationRunning()
    {
        if (overlayAnimating || !IsLoaded) return;
        overlayAnimating = true;
        lastAnimTick = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnOverlayRendering;
    }

    private void ResumeOverlayAnimationIfNeeded()
    {
        if (pendingWires.Count > 0 || dissolvingStrokes.Count > 0 || activeParticles.Count > 0)
            EnsureOverlayAnimationRunning();
    }

    private void CheckStopOverlayAnimation()
    {
        if (pendingWires.Count == 0 && dissolvingStrokes.Count == 0 && activeParticles.Count == 0)
            StopOverlayAnimations();
    }

    private void StopOverlayAnimations()
    {
        if (!overlayAnimating) return;
        overlayAnimating = false;
        CompositionTarget.Rendering -= OnOverlayRendering;
    }

    private void OnOverlayRendering(object? sender, object e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt = Math.Clamp((now - lastAnimTick) / (double)Stopwatch.Frequency, 0.0, 0.05);
        lastAnimTick = now;

        for (int i = 0; i < pendingWires.Count; i++)
        {
            var pw = pendingWires[i];
            pw.Phase += dt;
            pw.Path.StrokeDashOffset = -(pw.Phase * 18.0);
            double pulse = 0.66 + 0.28 * (0.5 + 0.5 * Math.Sin(pw.Phase * 5.2));
            pw.Path.Opacity = pulse;
            pw.StartDot.Opacity = Math.Min(1.0, pulse + 0.12);
            pw.EndDot.Opacity = Math.Min(1.0, pulse + 0.12);
        }

        for (int i = dissolvingStrokes.Count - 1; i >= 0; i--)
        {
            var ds = dissolvingStrokes[i];
            ds.Age += dt;
            double progress = ds.Age / ds.Duration;
            if (progress >= 1.0)
            {
                particleLayer.Children.Remove(ds.Path);
                dissolvingStrokes.RemoveAt(i);
            }
            else
            {
                ds.Path.Opacity = (1.0 - progress) * 0.9;
                ds.Path.StrokeThickness = 2.6 * (1.0 - progress * 0.65);
            }
        }

        double drag = Math.Exp(-2.4 * dt);
        for (int i = activeParticles.Count - 1; i >= 0; i--)
        {
            var pt = activeParticles[i];
            pt.Age += dt;
            if (pt.Age < pt.Delay) continue;
            double liveAge = pt.Age - pt.Delay;
            double progress = liveAge / pt.Lifetime;
            if (progress >= 1.0)
            {
                particleLayer.Children.Remove(pt.Visual);
                activeParticles.RemoveAt(i);
                continue;
            }
            pt.Vx *= drag;
            pt.Vy = pt.Vy * drag + 18.0 * dt;
            double wobble = Math.Sin(pt.WobblePhase + liveAge * 9.0) * pt.WobbleAmp * dt;
            pt.X += pt.Vx * dt + wobble;
            pt.Y += pt.Vy * dt;
            double easeOut = 1.0 - progress;
            double size = Math.Max(0.7, pt.Size * (0.35 + 0.65 * easeOut));
            pt.Visual.Width = size;
            pt.Visual.Height = size;
            pt.Visual.Opacity = easeOut * easeOut * 0.94;
            Canvas.SetLeft(pt.Visual, pt.X - size / 2.0);
            Canvas.SetTop(pt.Visual, pt.Y - size / 2.0);
        }

        CheckStopOverlayAnimation();
    }

    private bool CancelActivePointerInteraction()
    {
        bool hadAny = false;
        if (isWiring)
        {
            hadAny = true;
            ResetSocketDrag();
        }
        if (isKnifeCutting)
        {
            hadAny = true;
            isKnifeCutting = false;
            knifePoints.Clear();
            knifeLine.Points.Clear();
            knifeLine.Visibility = Visibility.Collapsed;
            foreach (var wire in knifeHitWires)
            {
                if (!links.TryGetValue(wire, out var visual)) continue;
                visual.Path.Stroke = Ink(visual.BaseColor);
                visual.Path.StrokeDashArray = visual.Dashed ? [4, 3] : null;
            }
            knifeHitWires.Clear();
        }
        if (hadAny)
        {
            stageGrid.ReleasePointerCaptures();
            ApplyFocusVisuals();
        }
        return hadAny;
    }

    private void PatchLocalVmAdapter(Guid vmId, Guid deviceId, bool connected, Guid? switchId, string? switchName)
    {
        if (inventory?.Network is not { } net) return;
        if (!net.Vms.TryGetValue(vmId, out var vm) || !vm.Adapters.TryGetValue(deviceId, out var adapter)) return;
        var updatedAdapters = new Dictionary<Guid, VmNetworkAdapterUsage>(vm.Adapters)
        {
            [deviceId] = adapter with
            {
                IsConnected = connected,
                SwitchId = connected ? switchId : adapter.SwitchId,
                SwitchName = connected ? switchName : adapter.SwitchName
            }
        };
        var updatedVms = new Dictionary<Guid, VmNetworkUsageEntry>(net.Vms)
        {
            [vmId] = vm with { Adapters = updatedAdapters }
        };
        var patched = new HostNetworkInventory(net.Switches, net.Interfaces, updatedVms, net.Error, net.VmError);
        inventory = inventory with { Network = patched };
        Rebuild(patched);
    }

    private void PatchLocalSwitchName(string switchId, string newName)
    {
        if (inventory?.Network is not { } net) return;
        var updatedSwitches = net.Switches.Select(s => SameSwitchId(s.Id, switchId)
            ? new SwitchInfo
            {
                SwitchName = newName,
                SwitchType = s.SwitchType,
                SwitchKind = s.SwitchKind,
                NatEngine = s.NatEngine,
                SubnetPrefix = s.SubnetPrefix,
                AllowManagementOS = s.AllowManagementOS,
                Id = s.Id,
                Uplinks = s.Uplinks,
                HostPorts = s.HostPorts,
                NatHostPortIds = s.NatHostPortIds,
                Upstream = s.Upstream,
                StateError = s.StateError
            }
            : s).ToArray();
        var updatedVms = net.Vms.ToDictionary(
            kv => kv.Key,
            kv => kv.Value with
            {
                Adapters = kv.Value.Adapters.ToDictionary(
                    ak => ak.Key,
                    ak => ak.Value.SwitchId is Guid sid && SameSwitchId(sid.ToString("D"), switchId)
                        ? ak.Value with { SwitchName = newName }
                        : ak.Value)
            });
        var patched = new HostNetworkInventory(updatedSwitches, net.Interfaces, updatedVms, net.Error, net.VmError);
        inventory = inventory with { Network = patched };
        Rebuild(patched);
    }

    private bool HasDeferredRefreshWork =>
        pendingInventoryRefresh || deferredHiddenWireKeys.Count > 0 || deferredPendingWires.Count > 0;

    private void ScheduleOrSettleDeferredRefresh()
    {
        if (queuedWireOps > 0 || !HasDeferredRefreshWork) return;
        if (feedbackHost is { IsPageActive: true })
        {
            StartTrackedHostOperation(FlushDeferredPostMutationRefreshAsync);
            return;
        }
        pendingInventoryRefresh = false;
        ReleaseDeferredWireOverlays();
        feedbackHost?.InvalidateNetworkInventory();
    }

    private async Task FlushDeferredPostMutationRefreshAsync()
    {
        if (queuedWireOps > 0 || !HasDeferredRefreshWork) return;
        pendingInventoryRefresh = false;
        int gen = ++refreshFlushGeneration;

        if (feedbackHost is not { IsPageActive: true })
        {
            ReleaseDeferredWireOverlays();
            feedbackHost?.InvalidateNetworkInventory();
            return;
        }

        if (InventoryRefreshRequested != null)
        {
            try
            {
                await InventoryRefreshRequested.Invoke();
            }
            catch
            {
                if (gen == refreshFlushGeneration && queuedWireOps == 0 && !pendingInventoryRefresh)
                    ReleaseDeferredWireOverlays();
                throw;
            }
        }

        if (feedbackHost is not { IsPageActive: true })
            feedbackHost?.InvalidateNetworkInventory();
        if (gen == refreshFlushGeneration && queuedWireOps == 0 && !pendingInventoryRefresh)
            ReleaseDeferredWireOverlays();
    }

    private void ReleaseDeferredWireOverlays()
    {
        if (deferredPendingWires.Count > 0)
        {
            var toRemove = deferredPendingWires.ToArray();
            deferredPendingWires.Clear();
            foreach (var pw in toRemove)
                RemovePendingWire(pw, dissolveOnFailure: false);
        }
        if (deferredHiddenWireKeys.Count > 0)
        {
            var keys = deferredHiddenWireKeys.ToArray();
            deferredHiddenWireKeys.Clear();
            foreach (var key in keys)
                PopHiddenWireKey(key);
        }
    }

    private async Task AttachSwitchToHostAsync(NetworkBox swBox, Point hostEdgePt)
    {
        if (feedbackHost == null || swBox.Switch is not { } sw || !Guid.TryParse(sw.Id, out var swId)) return;
        if (!CanSwitchAttachToHost(sw)) return;

        bool isExternal = sw.SwitchKind == HyperVSwitchKind.External;
        var mode = isExternal ? SwitchMode.Bridge : SwitchMode.Isolated;
        var upstream = isExternal ? (sw.Upstream ?? sw.Uplinks.FirstOrDefault()) : null;
        if (isExternal && upstream == null) return;

        Color accent = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        var (geom, samples) = BuildHostAttachCurve(swBox, hostEdgePt, isExternal);
        var pending = AddPendingWire(geom, samples, accent, switchHostAttachId: sw.Id);

        queuedWireOps++;
        await wireQueue.WaitAsync();
        activeWmiWrites++;
        try
        {
            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, mode, upstream, allowManagementOS: true);
            deferredPendingWires.Add(pending);
            pendingInventoryRefresh = true;
            feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_HostAttached", sw.SwitchName));
        }
        catch
        {
            RemovePendingWire(pending, dissolveOnFailure: true);
            throw;
        }
        finally
        {
            activeWmiWrites--;
            queuedWireOps--;
            wireQueue.Release();
            if (queuedWireOps == 0 && HasDeferredRefreshWork)
                ScheduleOrSettleDeferredRefresh();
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

            string oldWireKey = $"guest:{vm.VmId:N}:{port.DeviceId:N}";
            PushHiddenWireKey(oldWireKey);
            var (geom, samples) = BuildCubicCurve(new Point(swBox.Right, swBox.Mid), new Point(vmBox.X, vmBox.Mid));
            var pending = AddPendingWire(geom, samples, Accent(vmBox));

            queuedWireOps++;
            await wireQueue.WaitAsync();
            activeWmiWrites++;
            try
            {
                var adaptersResp = await AppBackend.Current.Settings.GetNetworkAdaptersAsync(vm.VmId);
                if (!adaptersResp.Success || adaptersResp.Data == null)
                    throw new BackendOperationException(BackendResult.FromFailure(adaptersResp));
                var adapter = adaptersResp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId)
                    ?? throw new InvalidOperationException(L10n.Get("Host_Net_Unknown"));
                adapter.IsConnected = true;
                var res = await AppBackend.Current.Settings.UpdateConnectionAsync(vm.VmId, adapter, swId);
                if (!res.Success) throw new BackendOperationException(res);
                PatchLocalVmAdapter(vm.VmId, port.DeviceId, connected: true, swId, sw.SwitchName);
                PopHiddenWireKey(oldWireKey);
                RemovePendingWire(pending, dissolveOnFailure: false);
                pendingInventoryRefresh = true;
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_WireConnected", vm.Name, port.Name, sw.SwitchName));
            }
            catch
            {
                RemovePendingWire(pending, dissolveOnFailure: true);
                PopHiddenWireKey(oldWireKey);
                throw;
            }
            finally
            {
                activeWmiWrites--;
                queuedWireOps--;
                wireQueue.Release();
                if (queuedWireOps == 0 && HasDeferredRefreshWork)
                    ScheduleOrSettleDeferredRefresh();
            }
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

            string oldWireKey = $"bridge:{NormalizeSwitchId(sw.Id)}";
            PushHiddenWireKey(oldWireKey);
            var (geom, samples) = BuildCubicCurve(new Point(nicBox.Right, nicBox.Mid), new Point(swBox.X, swBox.Mid));
            var pending = AddPendingWire(geom, samples, HostUiHelpers.GetGuestConsumerColor(ActualTheme));

            queuedWireOps++;
            await wireQueue.WaitAsync();
            activeWmiWrites++;
            try
            {
                await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Bridge, nic, sw.AllowManagementOS);
                deferredHiddenWireKeys.Add(oldWireKey);
                deferredPendingWires.Add(pending);
                pendingInventoryRefresh = true;
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_SwitchBridged", sw.SwitchName, nic.Name));
            }
            catch
            {
                RemovePendingWire(pending, dissolveOnFailure: true);
                PopHiddenWireKey(oldWireKey);
                throw;
            }
            finally
            {
                activeWmiWrites--;
                queuedWireOps--;
                wireQueue.Release();
                if (queuedWireOps == 0 && HasDeferredRefreshWork)
                    ScheduleOrSettleDeferredRefresh();
            }
        }
    }

    private async Task DisconnectVmPortAsync(NetworkBox vmBox)
    {
        if (feedbackHost == null || vmBox.Vm is not { } vm || vmBox.Port is not { } port) return;
        string wireKey = $"guest:{vm.VmId:N}:{port.DeviceId:N}";
        Point[]? oldSamples = links.FirstOrDefault(kv => kv.Key.Kind == NetworkWireKind.GuestAttachment && kv.Key.To == vmBox).Value?.Samples;
        PushHiddenWireKey(wireKey);

        queuedWireOps++;
        await wireQueue.WaitAsync();
        activeWmiWrites++;
        try
        {
            var adaptersResp = await AppBackend.Current.Settings.GetNetworkAdaptersAsync(vm.VmId);
            if (!adaptersResp.Success || adaptersResp.Data == null)
                throw new BackendOperationException(BackendResult.FromFailure(adaptersResp));
            var adapter = adaptersResp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId)
                ?? throw new InvalidOperationException(L10n.Get("Host_Net_Unknown"));
            adapter.IsConnected = false;
            var res = await AppBackend.Current.Settings.UpdateConnectionAsync(vm.VmId, adapter, null);
            if (!res.Success) throw new BackendOperationException(res);
            PatchLocalVmAdapter(vm.VmId, port.DeviceId, connected: false, null, null);
            PopHiddenWireKey(wireKey);
            pendingInventoryRefresh = true;
            feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_WireDisconnected", vm.Name, port.Name));
        }
        catch
        {
            PopHiddenWireKey(wireKey);
            if (oldSamples is { Length: >= 2 })
                SpawnWirePowderDissolve(oldSamples, Accent(vmBox));
            throw;
        }
        finally
        {
            activeWmiWrites--;
            queuedWireOps--;
            wireQueue.Release();
            if (queuedWireOps == 0 && HasDeferredRefreshWork)
                ScheduleOrSettleDeferredRefresh();
        }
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
                if (!IsWireCuttable(wire) || IsWireOptimisticallyHidden(wire) || knifeHitWires.Contains(wire)) continue;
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
                if (!IsWireCuttable(wire) || IsWireOptimisticallyHidden(wire)) continue;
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

        if (!canceled && cutList.Count > 0)
            StartTrackedHostOperation(() => ExecuteCutWiresAsync(cutList));

        ApplyFocusVisuals();
    }

    private async Task ExecuteCutWiresAsync(List<NetworkWire> wiresToCut)
    {
        if (feedbackHost == null) return;
        var entries = wiresToCut.Select(w => (
            Wire: w,
            Key: GetWireKey(w),
            Visual: links.TryGetValue(w, out var v) ? v : null
        )).OrderBy(e => e.Wire.Kind == NetworkWireKind.ManagementReturn ? 1 : 0).ToList();

        var bridgeCutSwitches = entries
            .Where(e => e.Wire.Kind == NetworkWireKind.Bridge && e.Wire.To.Switch is { } s && Guid.TryParse(s.Id, out _))
            .Select(e => Guid.Parse(e.Wire.To.Switch!.Id)).ToHashSet();
        var mgmtCutSwitches = entries
            .Where(e => e.Wire.Kind == NetworkWireKind.ManagementReturn && e.Wire.From.Switch is { } s && Guid.TryParse(s.Id, out _))
            .Select(e => Guid.Parse(e.Wire.From.Switch!.Id)).ToHashSet();

        // Hide cut wires immediately (0 ms optimistic feedback, no snap-back while WMI runs)
        foreach (var entry in entries)
            PushHiddenWireKey(entry.Key);

        var settled = new bool[entries.Count];
        int cutCount = 0;

        queuedWireOps++;
        await wireQueue.WaitAsync();
        activeWmiWrites++;
        try
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                var wire = entry.Wire;
                try
                {
                    switch (wire.Kind)
                    {
                        case NetworkWireKind.GuestAttachment when wire.To.Vm is { } vm && wire.To.Port is { } port:
                        {
                            var resp = await AppBackend.Current.Settings.GetNetworkAdaptersAsync(vm.VmId);
                            if (!resp.Success || resp.Data == null) throw new BackendOperationException(BackendResult.FromFailure(resp));
                            var adapter = resp.Data.FirstOrDefault(ad => ad.DeviceId == port.DeviceId);
                            if (adapter == null)
                            {
                                PopHiddenWireKey(entry.Key);
                                settled[i] = true;
                                continue;
                            }
                            adapter.IsConnected = false;
                            var upd = await AppBackend.Current.Settings.UpdateConnectionAsync(vm.VmId, adapter, null);
                            if (!upd.Success) throw new BackendOperationException(upd);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            PatchLocalVmAdapter(vm.VmId, port.DeviceId, connected: false, null, null);
                            PopHiddenWireKey(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.ManagementReturn when wire.From.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            if (!bridgeCutSwitches.Contains(swId))
                            {
                                var upstream = sw.Upstream ?? sw.Uplinks.FirstOrDefault();
                                if (upstream == null)
                                {
                                    PopHiddenWireKey(entry.Key);
                                    settled[i] = true;
                                    continue;
                                }
                                await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Bridge, upstream, allowManagementOS: false);
                            }
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.HostAttachment when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: false);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        case NetworkWireKind.Bridge when wire.To.Switch is { } sw && Guid.TryParse(sw.Id, out var swId):
                        {
                            await AppBackend.Current.Host.UpdateSwitchConfigurationAsync(swId, SwitchMode.Isolated, null, allowManagementOS: !mgmtCutSwitches.Contains(swId) && sw.AllowManagementOS);
                            cutCount++;
                            pendingInventoryRefresh = true;
                            if (!string.IsNullOrEmpty(entry.Key)) deferredHiddenWireKeys.Add(entry.Key);
                            settled[i] = true;
                            break;
                        }
                        default:
                            PopHiddenWireKey(entry.Key);
                            settled[i] = true;
                            break;
                    }
                }
                catch
                {
                    if (entry.Visual is { Samples.Length: >= 2 } vis)
                        SpawnWirePowderDissolve(vis.Samples, vis.BaseColor);
                    throw;
                }
            }

            if (cutCount > 0)
                feedbackHost.ShowSuccessToast(L10n.Format("Host_Net_CutLines", cutCount));
        }
        catch
        {
            for (int i = 0; i < entries.Count; i++)
                if (!settled[i]) PopHiddenWireKey(entries[i].Key);
            throw;
        }
        finally
        {
            activeWmiWrites--;
            queuedWireOps--;
            wireQueue.Release();
            if (queuedWireOps == 0 && HasDeferredRefreshWork)
                ScheduleOrSettleDeferredRefresh();
        }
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
