using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
#if DEBUG
using ExHyperV.Services;
#endif
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostNetworkOverviewView : UserControl
{
    private const double MinZoom = 0.18;
    private const double MaxZoom = 1.85;

    private readonly Border stageBorder = new()
    {
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1)
    };
    private readonly Grid stageGrid = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Canvas panCanvas = new()
    {
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        RenderTransformOrigin = new Point(0, 0)
    };
    private readonly CompositeTransform panTransform = new();
    private readonly Border controlsBar = new()
    {
        Height = 36,
        Padding = new Thickness(3, 0, 3, 0),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 14, 14)
    };
    private readonly Button zoomOutBtn = CreateCtrlButton("\uE738", L10n.Get("Host_Net_ZoomOut"), width: 24, fontSize: 11.5);
    private readonly Button zoomResetBtn = new()
    {
        Height = 28,
        MinWidth = 36,
        Padding = new Thickness(3, 0, 3, 0),
        CornerRadius = new CornerRadius(4),
        BorderThickness = new Thickness(0),
        FontSize = 11.5,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button zoomInBtn = CreateCtrlButton("\uE710", L10n.Get("Host_Net_ZoomIn"), width: 24, fontSize: 11.5);
    private readonly Border ctrlSep = new() { Width = 1, Height = 16, Margin = new Thickness(2, 0, 2, 0) };
    private readonly Button fullscreenBtn = CreateCtrlButton("\uE740", L10n.Get("Host_Net_FullscreenEnter"), width: 28, fontSize: 14);
    private readonly FontIcon fullscreenIcon = new()
    {
        FontFamily = AppFonts.SegoeFluent,
        Glyph = "\uE740",
        FontSize = 14
    };

    private HostInventorySnapshot? inventory;
    private HostLiveSample? lastSample;
    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private int nextColorSlot;

    private HostNetworkDiagram? diagram;
    private readonly Dictionary<string, Button> cards = [];
    private readonly Dictionary<NetworkWire, (Canvas Layer, ShapePath Path)> links = [];
    private readonly Dictionary<string, TextBlock> rates = [];
    private readonly Dictionary<Color, SolidColorBrush> brushes = [];
    private SolidColorBrush Ink(Color c)
    {
        if (!brushes.TryGetValue(c, out var brush)) brushes[c] = brush = new(c);
        return brush;
    }

    private string? hoveredNodeId;
    private string? hoverSuppressedNodeId;
    private string? selectedNodeId;
    private bool autoFit = true;
    private bool isFullscreen;
    private double contentMinX = 20;
    private double contentMaxX = 1132;
    private double contentMinY = 24;
    private double contentMaxY = 380;
    private double lastStageW;
    private double lastStageH;
    private double zoom = 1.0;
    private double panX;
    private double panY;
    private uint? dragPointerId;
    private Point dragStart;
    private Point panStart;
    private bool dragged;
    private string? keyboardNode;

    internal event Action<bool>? FullscreenChanged;

    public HostNetworkOverviewView()
    {
        panCanvas.RenderTransform = panTransform;
        stageGrid.Children.Add(panCanvas);

        fullscreenBtn.Content = fullscreenIcon;
        ToolTipService.SetToolTip(zoomResetBtn, L10n.Get("Host_Net_ZoomReset"));
        AutomationProperties.SetName(zoomResetBtn, L10n.Get("Host_Net_ZoomReset"));
        Typography.SetNumeralAlignment(zoomResetBtn, FontNumeralAlignment.Tabular);

        var ctrlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        ctrlRow.Children.Add(zoomOutBtn);
        ctrlRow.Children.Add(zoomResetBtn);
        ctrlRow.Children.Add(zoomInBtn);
        ctrlRow.Children.Add(ctrlSep);
        ctrlRow.Children.Add(fullscreenBtn);
        controlsBar.Child = ctrlRow;
        stageGrid.Children.Add(controlsBar);

        stageBorder.Child = stageGrid;
        Content = stageBorder;

        zoomOutBtn.Click += (_, _) => ZoomStep(-0.15);
        zoomInBtn.Click += (_, _) => ZoomStep(0.15);
        zoomResetBtn.Click += (_, _) => { autoFit = true; ApplyAutoFit(); };
        fullscreenBtn.Click += (_, _) => SetFullscreen(!isFullscreen);

        stageGrid.SizeChanged += (_, args) =>
        {
            double newW = args.NewSize.Width;
            double newH = args.NewSize.Height;
            if (newW > 0 && newH > 0)
                stageGrid.Clip = new RectangleGeometry { Rect = new Rect(0, 0, newW, newH) };
            if (autoFit)
            {
                ApplyAutoFit();
            }
            else if (lastStageW > 0 && lastStageH > 0 && newW > 0 && newH > 0)
            {
                panX += (newW - lastStageW) / 2.0;
                panY += (newH - lastStageH) / 2.0;
                SyncViewportTransform();
            }
            lastStageW = newW;
            lastStageH = newH;
        };
        stageGrid.PointerPressed += OnStagePointerPressed;
        stageGrid.PointerMoved += OnStagePointerMoved;
        stageGrid.PointerReleased += OnStagePointerReleased;
        stageGrid.PointerCanceled += OnStagePointerReleased;
        stageGrid.PointerWheelChanged += OnStagePointerWheelChanged;
        PreviewKeyDown += OnPreviewKeyDown;
        ActualThemeChanged += (_, _) => RefreshTheme();

        UpdateControlsTheme();
        UpdateFullscreenVisual();
    }

    public bool IsFullscreen => isFullscreen;

    public void SetFullscreen(bool value)
    {
        if (isFullscreen == value) return;
        isFullscreen = value;
        autoFit = true;
        stageBorder.CornerRadius = new CornerRadius(value ? 0 : 8);
        stageBorder.BorderThickness = new Thickness(value ? 0 : 1);
        UpdateFullscreenVisual();
        FullscreenChanged?.Invoke(value);
        ApplyAutoFit();
    }

    public void UpdateTelemetry(HostInventorySnapshot? snapshot, HostLiveSample? sample)
    {
        var previous = inventory?.Network;
        inventory = snapshot;
        lastSample = sample;
        var net = snapshot?.Network;
        if (net == null) return;
        if (diagram == null || !ReferenceEquals(previous, net) && !net.SameStructure(previous)) Rebuild(net);
        else UpdateRates(net);
    }

    public void RefreshTheme()
    {
        UpdateControlsTheme();
        if (inventory?.Network is { } net) Rebuild(net);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && isFullscreen)
        {
            SetFullscreen(false);
            args.Handled = true;
        }
    }

    private void UpdateFullscreenVisual()
    {
        fullscreenIcon.Glyph = isFullscreen ? "\uE73F" : "\uE740";
        string tip = L10n.Get(isFullscreen ? "Host_Net_FullscreenExit" : "Host_Net_FullscreenEnter");
        ToolTipService.SetToolTip(fullscreenBtn, tip);
        AutomationProperties.SetName(fullscreenBtn, tip);
    }

    private void OnStagePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(stageGrid);
        if (!pt.Properties.IsLeftButtonPressed) return;
        dragPointerId = pt.PointerId;
        dragStart = pt.Position;
        panStart = new Point(panX, panY);
        dragged = false;
        stageGrid.CapturePointer(e.Pointer);
    }

    private void OnStagePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (dragPointerId is not uint id || e.Pointer.PointerId != id) return;
        Point cur = e.GetCurrentPoint(stageGrid).Position;
        double dx = cur.X - dragStart.X;
        double dy = cur.Y - dragStart.Y;
        if (dx * dx + dy * dy > 16.0) dragged = true;
        if (!dragged) return;
        autoFit = false;
        panX = panStart.X + dx;
        panY = panStart.Y + dy;
        SyncViewportTransform();
    }

    private void OnStagePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (dragPointerId is not uint id || e.Pointer.PointerId != id) return;
        dragPointerId = null;
        stageGrid.ReleasePointerCapture(e.Pointer);
        if (!dragged && (selectedNodeId != null || hoverSuppressedNodeId != null))
        {
            selectedNodeId = null;
            hoverSuppressedNodeId = null;
            ApplyFocusVisuals();
        }
    }

    private void OnStagePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var pt = e.GetCurrentPoint(stageGrid);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0) return;
        double step = delta > 0 ? 0.1 : -0.1;
        ZoomAt(pt.Position, step);
        e.Handled = true;
    }

    private void ZoomStep(double step) =>
        ZoomAt(new Point(stageGrid.ActualWidth / 2.0, stageGrid.ActualHeight / 2.0), step);

    private void ZoomAt(Point center, double step)
    {
        double nextZoom = Math.Round(Math.Clamp(zoom + step, MinZoom, MaxZoom), 2);
        if (Math.Abs(nextZoom - zoom) < 0.001) return;
        double ratio = nextZoom / zoom;
        autoFit = false;
        panX = center.X - (center.X - panX) * ratio;
        panY = center.Y - (center.Y - panY) * ratio;
        zoom = nextZoom;
        SyncViewportTransform();
    }

    private void ApplyAutoFit()
    {
        double sw = stageGrid.ActualWidth;
        double sh = stageGrid.ActualHeight;
        if (sw <= 60 || sh <= 60) return;
        double boundsW = Math.Max(1, contentMaxX - contentMinX);
        double boundsH = Math.Max(1, contentMaxY - contentMinY);
        double fit = Math.Min((sw - 48) / boundsW, (sh - 48) / boundsH);
        zoom = boundsW <= sw - 48 && boundsH <= sh - 48
            ? 1.0
            : Math.Floor(Math.Clamp(fit, MinZoom, 1.0) * 100.0) / 100.0;
        double centerX = (contentMinX + contentMaxX) / 2.0;
        double centerY = (contentMinY + contentMaxY) / 2.0;
        panX = Math.Round(sw / 2.0 - centerX * zoom);
        panY = Math.Round(sh / 2.0 - centerY * zoom);
        lastStageW = sw;
        lastStageH = sh;
        SyncViewportTransform();
    }

    private void SyncViewportTransform()
    {
        panTransform.ScaleX = zoom;
        panTransform.ScaleY = zoom;
        panTransform.TranslateX = panX;
        panTransform.TranslateY = panY;
        zoomResetBtn.Content = $"{Math.Round(zoom * 100):0}%";
    }

    private Color Accent(NetworkBox box)
    {
        if (box.Vm is { } vm)
        {
            if (!vmColorSlots.TryGetValue(vm.VmId, out int slot)) vmColorSlots[vm.VmId] = slot = nextColorSlot++;
            return HostUiHelpers.GetVmPaletteColor(slot, ActualTheme);
        }
        if (box.Kind == NetworkBoxKind.Switch && box.Switch is { } sw)
            return sw.SwitchKind switch
            {
                HyperVSwitchKind.External => Color.FromArgb(255, 56, 152, 236),
                HyperVSwitchKind.Internal when sw.NatEngine != SwitchNatEngine.None => Color.FromArgb(255, 0, 183, 195),
                HyperVSwitchKind.Internal => Color.FromArgb(255, 124, 140, 255),
                _ => Color.FromArgb(255, 157, 92, 230)
            };
        return HostUiHelpers.GetHostConsumerColor(ActualTheme);
    }

    private void Rebuild(HostNetworkInventory net)
    {
        foreach (var vm in net.Vms.Values.OrderBy(v => v.Name).ThenBy(v => v.VmId))
            if (!vmColorSlots.ContainsKey(vm.VmId)) vmColorSlots.Add(vm.VmId, nextColorSlot++);
        string? restore = cards.FirstOrDefault(pair => pair.Value.FocusState == FocusState.Keyboard).Key;
        diagram = HostNetworkDiagram.Build(net);
        hoveredNodeId = keyboardNode = hoverSuppressedNodeId = null;
        panCanvas.Children.Clear(); cards.Clear(); rates.Clear(); links.Clear();
        contentMinX = diagram.Boxes.Min(b => b.X);
        contentMaxX = diagram.Boxes.Max(b => b.Right);
        contentMinY = diagram.Boxes.Min(b => b.Y);
        contentMaxY = diagram.Boxes.Max(b => b.Bottom);
        panCanvas.Width = contentMaxX + 20;
        panCanvas.Height = contentMaxY + 24;
        foreach (var box in diagram.Boxes) AddBox(box, net);
        foreach (var wire in diagram.Wires) AddWire(wire);
        if (selectedNodeId != null && !cards.ContainsKey(selectedNodeId)) selectedNodeId = null;
        if (restore != null && cards.TryGetValue(restore, out var button)) button.Focus(FocusState.Keyboard);
        UpdateRates(net);
        ApplyFocusVisuals();
        if (autoFit) ApplyAutoFit();
    }

    private static TextBlock Label(string text, double size = 12, bool semibold = false) => new()
    {
        Text = text, FontSize = size, FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
        VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        TextWrapping = TextWrapping.NoWrap, MaxLines = 1
    };

    private static Grid Row(FrameworkElement lead, FrameworkElement? trailing = null, FrameworkElement? icon = null)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        if (icon != null)
        {
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.Children.Add(icon);
        }
        Grid.SetColumn(lead, grid.ColumnDefinitions.Count);
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(lead);
        if (trailing != null)
        {
            Grid.SetColumn(trailing, grid.ColumnDefinitions.Count);
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.Children.Add(trailing);
        }
        return grid;
    }

    private Brush Material(string key) => ThemeHelper.ThemeBrush(ActualTheme, key);

    private Border Badge(string text) => new()
    {
        Background = Material("HostTopologyBadgeBrush"), BorderBrush = Material("HostTopologyStrokeBrush"),
        BorderThickness = new(1), CornerRadius = new(4), Padding = new(7, 1, 7, 1),
        MinHeight = 20, VerticalAlignment = VerticalAlignment.Center, Child = Label(text, 11)
    };

    private void AddBox(NetworkBox box, HostNetworkInventory net)
    {
        bool container = box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm;
        var sw = box.Switch;
        var nic = box.Interface;
        var vm = box.Vm;
        var port = box.Port;
        var color = Accent(box);
        Brush muted = ActualTheme == ElementTheme.Light ? Ink(Color.FromArgb(255, 72, 85, 102)) : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        var body = new Grid();
        var card = new Button
        {
            Style = (Style)Application.Current.Resources["HostTopologyNodeStyle"],
            Width = box.Width, Height = box.Height, MinWidth = 0, MinHeight = 0,
            CornerRadius = new(container ? 10 : 7), BorderThickness = new(1),
            Padding = container ? new(10, 8, 10, 10) : new(10, 8, 10, 8), Content = body
        };
        string title = box.Kind switch
        {
            NetworkBoxKind.Host => L10n.Get("Host_Net_Host"),
            NetworkBoxKind.Vm => vm!.Name,
            NetworkBoxKind.Switch => sw!.SwitchName,
            NetworkBoxKind.GuestPort => port!.Name,
            NetworkBoxKind.EmptySwitches => net.Error ?? L10n.Get("Host_Switches_Empty"),
            NetworkBoxKind.EmptyVms => net.VmError ?? L10n.Get("Host_Net_EmptyGuests"),
            _ => nic!.Name
        };
        if (container)
        {
            body.RowDefinitions.Add(new() { Height = new(26) });
            body.RowDefinitions.Add(new());
            string? state = vm?.State switch
            {
                VmState.Running => L10n.Get("Host_Net_VmRunning"), VmState.PoweredOff => L10n.Get("Host_Net_VmStopped"),
                { } other => L10n.Get($"VmState_{other}"), null when vm != null => L10n.Get("Host_Net_Unknown"), _ => null
            };
            var stripe = new Border { Width = 3, Height = 14, CornerRadius = new(2), Background = Ink(color) };
            body.Children.Add(Row(Label(title, 14, true), state != null ? Badge(state) : null, stripe));
            if (!diagram!.Boxes.Any(b => b.Owner == box.Id))
            {
                var empty = Label(vm?.PortError ?? (vm == null ? net.Error ?? L10n.Get("Host_Net_EmptyHost") : L10n.Get("Host_Net_EmptyVm")));
                Grid.SetRow(empty, 1); body.Children.Add(empty);
            }
        }
        else if (box.Kind is NetworkBoxKind.EmptySwitches or NetworkBoxKind.EmptyVms) body.Children.Add(Label(title));
        else
        {
            bool compact = box.Kind == NetworkBoxKind.Switch;
            bool virtualPort = port != null || box.Kind == NetworkBoxKind.HostPort && sw != null;
            string badge = compact ? HostUiHelpers.FormatSwitchMode(sw!) : virtualPort ? L10n.Get("Host_Net_VirtualNic")
                : nic!.LinkUp ? HostUiHelpers.FormatMediaTitle(nic.MediaKind) : L10n.Get("Host_Net_Disconnected");
            var icon = new Border { Width = 26, Height = 26, CornerRadius = new(6),
                Background = Material("HostTopologyIconPlateBrush"), BorderBrush = Material("HostTopologyIconStrokeBrush"), BorderThickness = new(1),
                Child = new FontIcon { FontFamily = AppFonts.SegoeFluent, FontSize = 13, Foreground = Material("HostTopologyIconBrush"),
                    Glyph = compact ? "\uE774" : virtualPort ? "\uE839" : HostUiHelpers.MediaGlyph(nic!.MediaKind) } };
            body.RowDefinitions.Add(new() { Height = new(26) });
            if (!compact) body.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            body.Children.Add(Row(Label(title, 12.5, true), Badge(badge), icon));
            if (!compact)
            {
                string sub = nic?.Description ?? (port?.IsConnected == false
                    ? port.SwitchId.HasValue ? L10n.Format("Host_Net_DisconnectedTarget", port.SwitchName ?? port.SwitchId.ToString()) : L10n.Get("Host_Net_Disconnected")
                    : port?.IsLegacy is bool legacy ? L10n.Get(legacy ? "Host_Net_Legacy" : "Host_Net_Synthetic") : "---");
                string extra = box.Kind == NetworkBoxKind.HostPort && nic?.InterfaceMetric is { } metric
                    ? L10n.Format(nic.IsPrimaryExit ? "Host_Net_PrimaryMetric" : "Host_Net_Metric", metric) : VlanLabel(port);
                var meta = Label(extra, 10.5);
                meta.Foreground = nic?.IsPrimaryExit == true ? Material("HostTopologyIconBrush") : muted;
                if (nic?.IsPrimaryExit == true) meta.FontWeight = FontWeights.SemiBold;
                var description = Label(sub, 11.5);
                description.Foreground = muted;
                var subRow = Row(description, extra.Length > 0 ? meta : null);
                Grid.SetRow(subRow, 1); body.Children.Add(subRow);
            }
            string foot = box.Kind switch
            {
                NetworkBoxKind.Switch when HostUiHelpers.HasSwitchError(sw!) => L10n.Get("Host_Net_Error"),
                NetworkBoxKind.Switch => HostUiHelpers.FormatEngine(sw!),
                NetworkBoxKind.HostPort => HostUiHelpers.AddressText(nic!),
                NetworkBoxKind.GuestPort when port!.IsConnected == true && vm!.State == VmState.Running =>
                    port.IpAddresses.FirstOrDefault(ip => System.Net.IPAddress.TryParse(ip, out var addr) &&
                        addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? "---",
                NetworkBoxKind.GuestPort => "---", _ => ""
            };
            var rate = Label("---", 11.5);
            Typography.SetNumeralAlignment(rate, FontNumeralAlignment.Tabular);
            rates[box.Id] = rate;
            var footText = Label(foot, 11.5);
            footText.Foreground = compact && HostUiHelpers.HasSwitchError(sw!) ? ThemeHelper.ThemeBrush(this, "SystemFillColorCriticalBrush",
                ActualTheme == ElementTheme.Light ? Color.FromArgb(255, 159, 34, 40) : Color.FromArgb(255, 255, 128, 128)) : muted;
            var bottom = Row(footText, rate);
            Grid.SetRow(bottom, compact ? 1 : 2); body.Children.Add(bottom);
        }
        string tip = title;
        if (box.Kind == NetworkBoxKind.Switch && sw != null)
        {
            if (!string.IsNullOrEmpty(sw.StateError)) tip += "\n" + sw.StateError;
            else if (sw.NatEngine != SwitchNatEngine.None && !diagram!.Wires.Any(w => w.Kind == NetworkWireKind.Route && w.To.Switch == sw))
                tip += "\n" + L10n.Get("Host_Net_NoExit");
        }
        if (port != null)
        {
            tip += "\n" + (port.SwitchName ?? "---") + "\n" + string.Join(", ", port.IpAddresses);
            if (!string.IsNullOrEmpty(port.IpAddressSource)) tip += "\n" + L10n.Get("Host_Net_IpSource") + " / " + port.IpAddressSource;
        }
        if (box.Kind == NetworkBoxKind.Switch && sw is { SwitchKind: HyperVSwitchKind.External, AllowManagementOS: false } && sw.HostPorts.Count == 0)
            tip += "\n" + L10n.Get("Host_Net_Dedicated");
        if (nic != null)
        {
            tip += "\n" + nic.Description + "\n" + HostUiHelpers.AddressText(nic, true);
            if (box.Kind == NetworkBoxKind.HostPort && nic.InterfaceMetric is { } metric)
                tip += $"\n{L10n.Get("Host_Net_IfMetric")}: {metric}";
            if (box.Kind == NetworkBoxKind.HostPort && nic.HasDefaultRoute == true && nic.EffectiveRouteMetric is { } effective)
                tip += $"\n{L10n.Get("Host_Net_EffMetric")}: {effective}";
        }
        ToolTipService.SetToolTip(card, tip);
        AutomationProperties.SetName(card, tip);
        cards.Add(box.Id, card);
        Canvas.SetLeft(card, box.X); Canvas.SetTop(card, box.Y); Canvas.SetZIndex(card, container ? 0 : 3);
        panCanvas.Children.Add(card);
        card.Click += (_, _) =>
        {
            selectedNodeId = selectedNodeId == box.Id ? null : box.Id;
            hoverSuppressedNodeId = selectedNodeId == null ? box.Id : null;
            ApplyFocusVisuals();
        };
        card.PointerEntered += (_, _) => { hoveredNodeId = box.Id; ApplyFocusVisuals(); };
        card.PointerExited += (_, _) => { if (hoveredNodeId == box.Id) hoveredNodeId = null; hoverSuppressedNodeId = null; ApplyFocusVisuals(); };
        card.GotFocus += (_, _) => { keyboardNode = card.FocusState == FocusState.Keyboard ? box.Id : null; ApplyFocusVisuals(); };
        card.LostFocus += (_, _) => { if (keyboardNode == box.Id) keyboardNode = null; ApplyFocusVisuals(); };
    }

    private static string VlanLabel(VmNetworkAdapterUsage? port) => port?.VlanMode switch
    {
        VlanOperationMode.Access when port.AccessVlanId > 0 => L10n.Format("Host_Net_Vlan", port.AccessVlanId),
        VlanOperationMode.Trunk => L10n.Get("Host_Net_Trunk"),
        VlanOperationMode.Private => L10n.Format("Host_Net_Pvlan", port.PvlanPrimaryId?.ToString() ?? "---"), _ => ""
    };

    private void AddWire(NetworkWire wire)
    {
        var from = wire.From; var to = wire.To;
        var a = new Point(from.Right, from.Mid); var b = new Point(to.X, to.Mid);
        if (wire.Kind == NetworkWireKind.ManagementReturn)
        {
            a.Y = from.Y + from.Height * .78;
            b.X = diagram!.Boxes.First(n => n.Kind == NetworkBoxKind.Host).Right;
        }
        else if (wire.Kind == NetworkWireKind.HostAttachment) a.X = diagram!.Boxes.First(n => n.Kind == NetworkBoxKind.Host).Right;
        else if (wire.Kind == NetworkWireKind.Route) a.X = from.X;
        else if (wire.Kind == NetworkWireKind.GuestAttachment)
        {
            var targets = diagram!.Wires.Where(w => w.From.Id == from.Id && w.Kind == NetworkWireKind.GuestAttachment).ToList();
            if (targets.Count > 1) a.Y += (targets.IndexOf(wire) / (double)(targets.Count - 1) - .5) * 28;
            b.X = diagram.Boxes.First(box => box.Id == to.Owner).X;
        }
        var figure = new PathFigure { StartPoint = a, IsFilled = false };
        void Curve(Point c1, Point c2, Point end) => figure.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = end });
        void Line(double x, double y) => figure.Segments.Add(new LineSegment { Point = new(x, y) });
        if (wire.Kind == NetworkWireKind.Route)
        {
            double busX = from.X - 16;
            Line(busX, a.Y); Line(busX, b.Y); Line(b.X, b.Y);
        }
        else if (wire.Kind == NetworkWireKind.ManagementReturn)
        {
            int count = diagram!.Wires.Count(w => w.Kind == NetworkWireKind.ManagementReturn);
            double laneX = a.X + Math.Min(64, 32 + (count - 1 - wire.Lane) * 16);
            double underY = diagram.BridgeBottom + 24 + wire.Lane * 16;
            double turn = Math.Max(b.X + 56, from.X + 12 + wire.Lane * 16);
            Curve(new(laneX, a.Y), new(laneX, underY), new(a.X - 18, underY));
            Line(turn, underY);
            double span = Math.Max(36, (turn - b.X) * .52);
            Curve(new(turn - span, underY), new(b.X + span, b.Y), b);
        }
        else
        {
            double dx = Math.Max(40, Math.Abs(b.X - a.X) * .48);
            Curve(new(a.X + dx, a.Y), new(b.X - dx, b.Y), b);
        }
        var geom = new PathGeometry(); geom.Figures.Add(figure);
        var color = wire.Kind switch
        {
            NetworkWireKind.Route => wire.Backup ? Color.FromArgb(255, 56, 189, 248) : Color.FromArgb(255, 0, 183, 195),
            NetworkWireKind.Bridge => HostUiHelpers.GetGuestConsumerColor(ActualTheme),
            _ => Accent(to)
        };
        var layer = new Canvas { Width = panCanvas.Width, Height = panCanvas.Height, IsHitTestVisible = false };
        var path = new ShapePath { Data = geom, Stroke = Ink(color), StrokeThickness = 1.8 };
        if (wire.Backup || !wire.Online) path.StrokeDashArray = [4, 3];
        layer.Children.Add(path);
        foreach (var p in new[] { a, b })
        {
            var dot = new Ellipse { Width = 6, Height = 6, Fill = Ink(color) };
            Canvas.SetLeft(dot, p.X - 3); Canvas.SetTop(dot, p.Y - 3); layer.Children.Add(dot);
        }
        Canvas.SetZIndex(layer, 2);
        panCanvas.Children.Add(layer); links.Add(wire, (layer, path));
    }

    private void UpdateRates(HostNetworkInventory net)
    {
        if (diagram == null) return;
        foreach (var box in diagram.Boxes)
        {
            if (!rates.TryGetValue(box.Id, out var label)) continue;
            string text = "---";
            if (box.Interface is { } nic) text = !nic.LinkUp ? "---" : HostUiHelpers.DisplayRate(lastSample?.Network?.Adapters.GetValueOrDefault(nic.ConnectionId));
            else if (box.Kind == NetworkBoxKind.Switch && Guid.TryParse(box.Switch?.Id, out var id))
                text = HostUiHelpers.DisplayRate(lastSample?.Network?.Switches.GetValueOrDefault(id));
            else if (box.Port is { } port && net.Vms.TryGetValue(box.Vm!.VmId, out var vm) && vm.State == VmState.Running &&
                vm.Adapters.TryGetValue(port.DeviceId, out var live) && live is { IsConnected: true, SendBytesPerSec: { } tx, ReceiveBytesPerSec: { } rx })
                text = HostUiHelpers.FormatCompactNetRate(tx, rx);
            if (label.Text != text) label.Text = text;
        }
    }

    private void ApplyFocusVisuals()
    {
        if (diagram == null) return;
        var id = selectedNodeId ?? keyboardNode ?? (hoveredNodeId != hoverSuppressedNodeId ? hoveredNodeId : null);
        var focus = id == null ? default : diagram.Focus(id);
        var stroke = Material("HostTopologyStrokeBrush");
        foreach (var box in diagram.Boxes)
        {
            if (!cards.TryGetValue(box.Id, out var card)) continue;
            bool selected = id != null && focus.Nodes.Contains(box.Id);
            bool secondary = id != null && focus.SecondaryNodes.Contains(box.Id);
            card.Background = selected ? Material("HostOverviewHoverBrush") : Material(box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm
                ? "HostTopologyContainerBrush" : box.Owner != null ? "HostTopologyPortBrush" : "HostTopologyCardBrush");
            Color accent = Accent(box);
            card.BorderBrush = selected || secondary ? Ink(accent) : box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm
                ? Ink(Color.FromArgb(box.Vm?.State == VmState.PoweredOff ? (byte)0x58 : (byte)0x88, accent.R, accent.G, accent.B)) : stroke;
            bool disconnected = box.Interface?.LinkUp == false || box.Port?.IsConnected == false;
            bool poweredOff = box.Vm?.State == VmState.PoweredOff;
            card.Opacity = id == null ? poweredOff ? .72 : disconnected ? .9 : 1
                : selected ? 1 : secondary ? .66 : .22;
        }
        foreach (var (wire, visual) in links)
        {
            bool primary = id != null && focus.Edges.Contains(wire);
            visual.Path.StrokeThickness = primary ? 2.7 : 1.8;
            visual.Layer.Opacity = id == null ? wire.Online ? .82 : .48 : primary ? 1 : focus.SecondaryEdges.Contains(wire) ? .68 : .14;
        }
    }

#if DEBUG
    internal void SetSnapshotFocus(bool focused)
    {
        var switches = diagram!.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch);
        selectedNodeId = focused ? (switches.FirstOrDefault(b => SwitchConfigurationRules.IsDefaultSwitch(b.Switch!.Id)) ?? switches.First()).Id : null;
        keyboardNode = hoveredNodeId = hoverSuppressedNodeId = null;
        ApplyFocusVisuals();
        UpdateLayout();
        ApplyAutoFit();
    }
#endif

    private void UpdateControlsTheme()
    {
        bool light = ActualTheme == ElementTheme.Light;
        stageBorder.Background = Material("HostTopologyStageBrush");
        stageBorder.BorderBrush = Material("HostTopologyStageStrokeBrush");
        stageGrid.Background = new SolidColorBrush(Colors.Transparent);

        controlsBar.Background = Material("HostTopologyCardBrush");
        controlsBar.BorderBrush = Material("HostTopologyStrokeBrush");
        ctrlSep.Background = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush",
            Color.FromArgb(0x28, 0x80, 0x80, 0x80));
        var fg = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush",
            light ? Color.FromArgb(0xE4, 0, 0, 0) : Colors.White);
        zoomResetBtn.Background = new SolidColorBrush(Colors.Transparent);
        zoomResetBtn.Foreground = fg;
        zoomOutBtn.Foreground = fg;
        zoomInBtn.Foreground = fg;
        fullscreenBtn.Foreground = fg;
    }

    private static Button CreateCtrlButton(string glyph, string tooltip, double width = 26, double fontSize = 12)
    {
        var btn = new Button
        {
            Width = width,
            Height = 28,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            Content = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = glyph, FontSize = fontSize },
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(btn, tooltip);
        AutomationProperties.SetName(btn, tooltip);
        return btn;
    }
}
