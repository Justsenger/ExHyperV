using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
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
using Windows.UI.Core;
using ShapePath = Microsoft.UI.Xaml.Shapes.Path;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostNetworkOverviewView : UserControl
{
    private const double MinZoom = 0.18;
    private const double MaxZoom = 1.85;

    internal sealed record WireVisual(Canvas Layer, ShapePath Path, Color BaseColor, bool Dashed, Point[] Samples);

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
    private readonly Button addSwitchBtn = new()
    {
        Width = 34,
        Height = 34,
        MinWidth = 34,
        MinHeight = 34,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(6),
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 14, 58)
    };
    private readonly FontIcon addSwitchIcon = new()
    {
        FontFamily = AppFonts.SegoeFluent,
        Glyph = "\uE710",
        FontSize = 13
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

    private HostPage? feedbackHost;
    private HostInventorySnapshot? inventory;
    private HostLiveSample? lastSample;
    private HostNetworkInventory? lastExternalNetwork;
    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private int nextColorSlot;

    private HostNetworkDiagram? diagram;
    private readonly HostNetworkLayoutOrder layoutOrder = new();
    private readonly Dictionary<string, Button> cards = [];
    private readonly Dictionary<NetworkWire, WireVisual> links = [];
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

    // 2-finger touchscreen pinch-zoom & pan state
    private readonly Dictionary<uint, Point> activeTouchPointers = [];
    private double lastPinchDistance;
    private Point lastPinchCenter;

    public event Func<Task>? InventoryRefreshRequested;
    internal event Action<bool>? FullscreenChanged;

    public HostNetworkOverviewView()
    {
        panCanvas.RenderTransform = panTransform;
        stageGrid.Children.Add(panCanvas);

        addSwitchBtn.Content = addSwitchIcon;
        ToolTipService.SetToolTip(addSwitchBtn, L10n.Get("Host_Net_CreateSwitch"));
        AutomationProperties.SetName(addSwitchBtn, L10n.Get("Host_Net_CreateSwitch"));
        AutomationProperties.SetAutomationId(addSwitchBtn, "HostNetAddSwitchBtn");
        stageGrid.Children.Add(addSwitchBtn);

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

        InitializeInteractiveOverlay();

        stageBorder.Child = stageGrid;
        Content = stageBorder;

        addSwitchBtn.Click += (_, _) => ToggleCreateSwitchDrawer();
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
        stageGrid.PointerCanceled += OnStagePointerCaptureLost;
        stageGrid.PointerCaptureLost += OnStagePointerCaptureLost;
        stageGrid.PointerWheelChanged += OnStagePointerWheelChanged;
        stageGrid.RightTapped += (_, args) => args.Handled = true;
        PreviewKeyDown += OnPreviewKeyDown;
        Loaded += (_, _) => ResumeOverlayAnimationIfNeeded();
        Unloaded += (_, _) =>
        {
            CancelActivePointerInteraction();
            StopOverlayAnimations();
        };
        ActualThemeChanged += (_, _) => RefreshTheme();

        UpdateControlsTheme();
        UpdateFullscreenVisual();
    }

    internal void BindFeedbackHost(HostPage host) => feedbackHost = host;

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
        lastSample = sample;
        var net = snapshot?.Network;
        if (net == null)
        {
            if (activeWmiWrites == 0 && queuedWireOps == 0)
            {
                lastExternalNetwork = null;
                inventory = snapshot;
            }
            return;
        }
        if (activeWmiWrites > 0 || queuedWireOps > 0)
        {
            lastExternalNetwork = net;
            if (inventory?.Network is { } activeNet) UpdateRates(activeNet);
            return;
        }
        if (isWiring || isKnifeCutting)
        {
            // Defer structural rebuild while dragging a wire or slashing with scissors;
            // do NOT advance lastExternalNetwork so the next tick applies the snapshot cleanly.
            if (inventory?.Network is { } activeNet) UpdateRates(activeNet);
            return;
        }
        if (diagram != null && ReferenceEquals(net, lastExternalNetwork))
        {
            if (inventory?.Network is { } activeNet) UpdateRates(activeNet);
            return;
        }
        lastExternalNetwork = net;
        var previous = inventory?.Network;
        inventory = snapshot;
        if (diagram == null || !ReferenceEquals(previous, net) && !net.SameStructure(previous)) Rebuild(net);
        else UpdateRates(net);
    }

    public void RefreshTheme()
    {
        brushes.Clear();
        UpdateControlsTheme();
        RefreshDrawerTheme();
        if (inventory?.Network is { } net) Rebuild(net);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (!args.Handled && args.Key == VirtualKey.Escape)
        {
            if (CancelActivePointerInteraction())
            {
                args.Handled = true;
                return;
            }
            if (IsDrawerOpen)
            {
                CloseDrawer(clearSelection: true);
                args.Handled = true;
                return;
            }
            if (isFullscreen)
            {
                SetFullscreen(false);
                args.Handled = true;
            }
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
        if (IsPointerInsideInteractiveChrome(e.OriginalSource as DependencyObject)) return;

        var pt = e.GetCurrentPoint(stageGrid);

        // Multi-touch pinch-zoom & pan
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            activeTouchPointers[pt.PointerId] = pt.Position;
            if (activeTouchPointers.Count == 2)
            {
                dragPointerId = null;
                var pts = activeTouchPointers.Values.ToArray();
                lastPinchDistance = Math.Max(1.0, double.Hypot(pts[1].X - pts[0].X, pts[1].Y - pts[0].Y));
                lastPinchCenter = new Point((pts[0].X + pts[1].X) / 2.0, (pts[0].Y + pts[1].Y) / 2.0);
                stageGrid.CapturePointer(e.Pointer);
                e.Handled = true;
                return;
            }
        }

        // Right-click cancels active wire drag, or starts scissors cut
        if (pt.Properties.IsRightButtonPressed)
        {
            if (isWiring)
            {
                CancelActivePointerInteraction();
                e.Handled = true;
                return;
            }
            BeginKnifeCut(e, pt);
            return;
        }

        if (!pt.Properties.IsLeftButtonPressed || isWiring) return;
        dragPointerId = pt.PointerId;
        dragStart = pt.Position;
        panStart = new Point(panX, panY);
        dragged = false;
        stageGrid.CapturePointer(e.Pointer);
    }

    private void OnStagePointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Touch && activeTouchPointers.ContainsKey(e.Pointer.PointerId))
        {
            var tpt = e.GetCurrentPoint(stageGrid);
            activeTouchPointers[e.Pointer.PointerId] = tpt.Position;
            if (activeTouchPointers.Count == 2)
            {
                var pts = activeTouchPointers.Values.ToArray();
                double dist = Math.Max(1.0, double.Hypot(pts[1].X - pts[0].X, pts[1].Y - pts[0].Y));
                var center = new Point((pts[0].X + pts[1].X) / 2.0, (pts[0].Y + pts[1].Y) / 2.0);
                double scaleFactor = dist / Math.Max(1.0, lastPinchDistance);
                double nextZoom = Math.Clamp(zoom * scaleFactor, MinZoom, MaxZoom);
                double ratio = nextZoom / zoom;
                autoFit = false;
                panX = center.X - (lastPinchCenter.X - panX) * ratio;
                panY = center.Y - (lastPinchCenter.Y - panY) * ratio;
                zoom = nextZoom;
                lastPinchDistance = dist;
                lastPinchCenter = center;
                SyncViewportTransform();
                e.Handled = true;
                return;
            }
        }

        if (isKnifeCutting)
        {
            UpdateKnifeCut(e);
            return;
        }

        if (isWiring)
        {
            UpdateSocketDrag(e);
            return;
        }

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
        if (activeTouchPointers.Remove(e.Pointer.PointerId))
        {
            stageGrid.ReleasePointerCapture(e.Pointer);
            if (activeTouchPointers.Count < 2) lastPinchDistance = 0;
        }

        if (isKnifeCutting && knifePointerId == e.Pointer.PointerId)
        {
            EndKnifeCut(e, canceled: e.Pointer.IsInContact);
            return;
        }

        if (isWiring && wiringPointerId == e.Pointer.PointerId)
        {
            EndSocketDrag(e, canceled: false);
            return;
        }

        if (dragPointerId is not uint id || e.Pointer.PointerId != id) return;
        dragPointerId = null;
        stageGrid.ReleasePointerCapture(e.Pointer);
        if (!dragged && (selectedNodeId != null || hoverSuppressedNodeId != null || IsDrawerOpen))
        {
            CloseDrawer(clearSelection: true);
        }
    }

    private void OnStagePointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        activeTouchPointers.Remove(e.Pointer.PointerId);
        if (isKnifeCutting && knifePointerId == e.Pointer.PointerId)
            EndKnifeCut(e, canceled: true);
        if (isWiring && wiringPointerId == e.Pointer.PointerId)
            EndSocketDrag(e, canceled: true);
        if (dragPointerId == e.Pointer.PointerId)
            dragPointerId = null;
    }

    private void OnStagePointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (IsPointerInsideInteractiveChrome(e.OriginalSource as DependencyObject)) return;
        var pt = e.GetCurrentPoint(stageGrid);
        int delta = pt.Properties.MouseWheelDelta;
        if (delta == 0) return;
        bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (ctrlDown || Math.Abs(delta) < 120)
        {
            double factor = Math.Exp(delta * 0.0022);
            ZoomTo(pt.Position, Math.Clamp(zoom * factor, MinZoom, MaxZoom));
        }
        else
        {
            double step = delta > 0 ? 0.1 : -0.1;
            ZoomAt(pt.Position, step);
        }
        e.Handled = true;
    }

    private void ZoomStep(double step) =>
        ZoomAt(new Point(stageGrid.ActualWidth / 2.0, stageGrid.ActualHeight / 2.0), step);

    private void ZoomAt(Point center, double step) =>
        ZoomTo(center, Math.Round(Math.Clamp(zoom + step, MinZoom, MaxZoom), 2));

    private void ZoomTo(Point center, double nextZoom)
    {
        if (Math.Abs(nextZoom - zoom) < 0.0005) return;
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
        double rightReserve = IsDrawerOpen ? 316.0 : 0.0;
        double availW = Math.Max(120, sw - rightReserve);
        double boundsW = Math.Max(1, contentMaxX - contentMinX);
        double boundsH = Math.Max(1, contentMaxY - contentMinY);
        double fit = Math.Min((availW - 48) / boundsW, (sh - 48) / boundsH);
        zoom = boundsW <= availW - 48 && boundsH <= sh - 48
            ? 1.0
            : Math.Floor(Math.Clamp(fit, MinZoom, 1.0) * 100.0) / 100.0;
        double centerX = (contentMinX + contentMaxX) / 2.0;
        double centerY = (contentMinY + contentMaxY) / 2.0;
        panX = Math.Round(availW / 2.0 - centerX * zoom);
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

    private Point StageToCanvas(Point stagePt) => new((stagePt.X - panX) / zoom, (stagePt.Y - panY) / zoom);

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
        if (isWiring || isKnifeCutting) CancelActivePointerInteraction();
        string? restore = cards.FirstOrDefault(pair => pair.Value.FocusState == FocusState.Keyboard).Key;
        var previousDiagram = diagram;
        diagram = HostNetworkDiagram.Build(net, layoutOrder);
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
        RebuildInteractiveSockets(net);
        if (selectedNodeId != null && !cards.ContainsKey(selectedNodeId)) selectedNodeId = null;
        if (restore != null && cards.TryGetValue(restore, out var button)) button.Focus(FocusState.Keyboard);
        UpdateAddButtonVisual();
        SyncDrawerAfterRebuild(net);
        UpdateRates(net);
        ApplyFocusVisuals();
        if (autoFit) ApplyAutoFit();
        else if (previousDiagram != null) CompensateViewportAnchor(previousDiagram, diagram);
    }

    private void CompensateViewportAnchor(HostNetworkDiagram prev, HostNetworkDiagram next)
    {
        static bool SameZone(NetworkBox a, NetworkBox b) =>
            a.Kind == b.Kind &&
            (a.Kind != NetworkBoxKind.Switch ||
             (a.Switch?.SwitchKind == HyperVSwitchKind.External) == (b.Switch?.SwitchKind == HyperVSwitchKind.External));

        var nextById = next.Boxes.ToDictionary(b => b.Id);
        var candidates = prev.Boxes
            .Where(b => b.Id == selectedNodeId && b.Kind is NetworkBoxKind.Switch or NetworkBoxKind.Vm)
            .Concat(prev.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch && b.Switch?.SwitchKind != HyperVSwitchKind.External))
            .Concat(prev.Boxes.Where(b => b.Kind == NetworkBoxKind.Vm))
            .Concat(prev.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch))
            .Concat(prev.Boxes.Where(b => b.Kind == NetworkBoxKind.Host));

        foreach (var oldBox in candidates)
        {
            if (!nextById.TryGetValue(oldBox.Id, out var newBox) || !SameZone(oldBox, newBox)) continue;
            double dx = (oldBox.X - newBox.X) * zoom;
            double dy = (oldBox.Y - newBox.Y) * zoom;
            if (Math.Abs(dx) > 0.01 || Math.Abs(dy) > 0.01)
            {
                panX += dx;
                panY += dy;
                SyncViewportTransform();
            }
            return;
        }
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

    private Border MiniTag(string text)
    {
        Brush muted = ActualTheme == ElementTheme.Light
            ? Ink(Color.FromArgb(255, 55, 65, 81))
            : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        var lbl = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.Medium,
            Foreground = muted,
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.NoWrap
        };
        return new Border
        {
            Height = 17,
            Padding = new Thickness(5, 0, 5, 0),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = Material("HostTopologyBadgeBrush"),
            BorderBrush = Material("HostTopologyStrokeBrush"),
            VerticalAlignment = VerticalAlignment.Center,
            Child = lbl
        };
    }

    private void AddBox(NetworkBox box, HostNetworkInventory net)
    {
        bool container = box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm;
        var sw = box.Switch;
        var nic = box.Interface;
        var vm = box.Vm;
        var port = box.Port;
        var color = Accent(box);
        Brush muted = ActualTheme == ElementTheme.Light ? Ink(Color.FromArgb(255, 55, 65, 81)) : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        var body = new Grid();
        var card = new Button
        {
            Style = (Style)Application.Current.Resources["HostTopologyNodeStyle"],
            Foreground = Material("HostOverviewPrimaryBrush"),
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
            body.Children.Add(Row(Label(title, 12.5, true), state != null ? Badge(state) : null, stripe));
            if (!diagram!.Boxes.Any(b => b.Owner == box.Id))
            {
                var empty = Label(vm?.PortError ?? (vm == null ? net.Error ?? L10n.Get("Host_Net_EmptyHost") : L10n.Get("Host_Net_EmptyVm")));
                Grid.SetRow(empty, 1); body.Children.Add(empty);
            }
        }
        else if (box.Kind is NetworkBoxKind.EmptySwitches or NetworkBoxKind.EmptyVms)
        {
            var label = Label(title);
            if (box.Kind == NetworkBoxKind.EmptySwitches ? net.Error != null : net.VmError != null)
            {
                label.TextWrapping = TextWrapping.Wrap;
                label.MaxLines = 3;
            }
            body.Children.Add(label);
        }
        else
        {
            bool compact = box.Kind == NetworkBoxKind.Switch;
            bool virtualPort = port != null || box.Kind == NetworkBoxKind.HostPort && sw != null;
            string badge = compact ? HostUiHelpers.FormatSwitchMode(sw!) : virtualPort ? L10n.Get("Host_Net_VirtualNic")
                : nic!.LinkUp ? HostUiHelpers.FormatMediaTitle(nic.MediaKind) : L10n.Get("Host_Net_Disconnected");
            var icon = new Border { Width = 26, Height = 26, CornerRadius = new(6),
                Background = Material("HostTopologyIconPlateBrush"), BorderBrush = Material("HostTopologyIconStrokeBrush"), BorderThickness = new(1),
                Child = new FontIcon { FontFamily = AppFonts.SegoeFluent, FontSize = 13,
                    Foreground = compact ? Ink(color) : Material("HostTopologyIconBrush"),
                    Glyph = compact ? "\uE774" : virtualPort ? "\uE839" : HostUiHelpers.MediaGlyph(nic!.MediaKind) } };
            body.RowDefinitions.Add(new() { Height = new(26) });
            if (!compact) body.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            body.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
            body.Children.Add(Row(Label(title, 12.5, true), Badge(badge), icon));
            if (!compact)
            {
                bool portConnected = port != null && IsGuestPortConnectedToLiveSwitch(port);
                string sub = nic?.Description ?? (port != null && !portConnected
                    ? port.IsConnected == false && port.SwitchId.HasValue
                        ? L10n.Format("Host_Net_DisconnectedTarget", port.SwitchName ?? port.SwitchId.ToString())
                        : L10n.Get("Host_Net_Disconnected")
                    : port?.IsLegacy is bool legacy ? L10n.Get(legacy ? "Host_Net_Legacy" : "Host_Net_Synthetic") : "--");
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
            var rate = Label("--", 11.5);
            Typography.SetNumeralAlignment(rate, FontNumeralAlignment.Tabular);
            rates[box.Id] = rate;

            FrameworkElement footLead;
            if (compact && !HostUiHelpers.HasSwitchError(sw!))
            {
                var tagRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                foreach (string tag in HostUiHelpers.GetSwitchFootTags(sw!))
                    tagRow.Children.Add(MiniTag(tag));
                footLead = tagRow;
            }
            else
            {
                string foot = box.Kind switch
                {
                    NetworkBoxKind.Switch when HostUiHelpers.HasSwitchError(sw!) => L10n.Get("Host_Net_Error"),
                    NetworkBoxKind.HostPort => HostUiHelpers.AddressText(nic!),
                    NetworkBoxKind.GuestPort when port!.IsConnected == true && vm!.State == VmState.Running =>
                        port.IpAddresses.FirstOrDefault(ip => System.Net.IPAddress.TryParse(ip, out var addr) &&
                            addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ?? "--",
                    NetworkBoxKind.GuestPort => "--",
                    _ => ""
                };
                var footText = Label(foot, 11.5);
                footText.Foreground = compact && HostUiHelpers.HasSwitchError(sw!) ? ThemeHelper.ThemeBrush(this, "SystemFillColorCriticalBrush",
                    ActualTheme == ElementTheme.Light ? Color.FromArgb(255, 159, 34, 40) : Color.FromArgb(255, 255, 128, 128)) : muted;
                footLead = footText;
            }
            var bottom = Row(footLead, rate);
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
            tip += "\n" + (port.SwitchName ?? "--") + "\n" + string.Join(", ", port.IpAddresses);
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
        card.Click += (_, _) => OnBoxCardClicked(box);
        card.PointerEntered += (_, _) => { hoveredNodeId = box.Id; ApplyFocusVisuals(); };
        card.PointerExited += (_, _) => { if (hoveredNodeId == box.Id) hoveredNodeId = null; hoverSuppressedNodeId = null; ApplyFocusVisuals(); };
        card.GotFocus += (_, _) => { keyboardNode = card.FocusState == FocusState.Keyboard ? box.Id : null; ApplyFocusVisuals(); };
        card.LostFocus += (_, _) => { if (keyboardNode == box.Id) keyboardNode = null; ApplyFocusVisuals(); };
    }

    private void OnBoxCardClicked(NetworkBox box)
    {
        if (box.Kind == NetworkBoxKind.Switch && box.Switch is { } sw && !HostUiHelpers.IsHcnSwitch(sw))
        {
            if (selectedNodeId == box.Id && IsDrawerOpen && !drawerIsCreate && drawerSwitchId != null && SameSwitchId(drawerSwitchId, sw.Id))
            {
                CloseDrawer(clearSelection: true);
                return;
            }
            selectedNodeId = box.Id;
            hoverSuppressedNodeId = null;
            OpenEditSwitchDrawer(sw);
            ApplyFocusVisuals();
            return;
        }

        // HCN switches, Host OS, physical NICs, VMs, VM ports: highlight chain only, NO drawer.
        CloseDrawer(clearSelection: false);
        selectedNodeId = selectedNodeId == box.Id ? null : box.Id;
        hoverSuppressedNodeId = selectedNodeId == null ? box.Id : null;
        ApplyFocusVisuals();
    }

    private static string VlanLabel(VmNetworkAdapterUsage? port) => port?.VlanMode switch
    {
        VlanOperationMode.Access when port.AccessVlanId > 0 => L10n.Format("Host_Net_Vlan", port.AccessVlanId),
        VlanOperationMode.Trunk => L10n.Get("Host_Net_Trunk"),
        VlanOperationMode.Private => L10n.Format("Host_Net_Pvlan", port.PvlanPrimaryId?.ToString() ?? "--"), _ => ""
    };

    private void AddWire(NetworkWire wire)
    {
        var from = wire.From; var to = wire.To;
        var a = new Point(from.Right, from.Mid); var b = new Point(to.X, to.Mid);
        if (wire.Kind == NetworkWireKind.ManagementReturn)
        {
            a.X = from.X;
            a.Y = from.Y + from.Height * .78;
            // Anchor directly on exact inner HostPort right border (0.00px offset)
            b.X = to.Right;
        }
        else if (wire.Kind == NetworkWireKind.HostAttachment)
        {
            // Anchor directly on exact inner HostPort right border
            a.X = from.Right;
        }
        else if (wire.Kind == NetworkWireKind.Route) a.X = from.X;
        else if (wire.Kind == NetworkWireKind.GuestAttachment)
        {
            var targets = diagram!.Wires.Where(w => w.From.Id == from.Id && w.Kind == NetworkWireKind.GuestAttachment).ToList();
            if (targets.Count > 1) a.Y += (targets.IndexOf(wire) / (double)(targets.Count - 1) - .5) * 28;
            // Anchor directly on exact inner GuestPort left border
            b.X = to.X;
        }
        var figure = new PathFigure { StartPoint = a, IsFilled = false };
        var samples = new List<Point> { a };
        void Curve(Point p0, Point c1, Point c2, Point end)
        {
            figure.Segments.Add(new BezierSegment { Point1 = c1, Point2 = c2, Point3 = end });
            const int steps = 14;
            for (int i = 1; i <= steps; i++)
            {
                double t = i / (double)steps;
                double mt = 1.0 - t;
                double x = mt * mt * mt * p0.X + 3 * mt * mt * t * c1.X + 3 * mt * t * t * c2.X + t * t * t * end.X;
                double y = mt * mt * mt * p0.Y + 3 * mt * mt * t * c1.Y + 3 * mt * t * t * c2.Y + t * t * t * end.Y;
                samples.Add(new Point(x, y));
            }
        }
        void Line(double x, double y)
        {
            var p = new Point(x, y);
            figure.Segments.Add(new LineSegment { Point = p });
            samples.Add(p);
        }
        if (wire.Kind == NetworkWireKind.Route)
        {
            double busX = from.X - 16;
            Line(busX, a.Y); Line(busX, b.Y); Line(b.X, b.Y);
        }
        else if (wire.Kind == NetworkWireKind.ManagementReturn)
        {
            double span = Math.Abs(a.X - b.X);
            double dx = Math.Clamp(span * (0.48 + wire.Lane * 0.08), 40, Math.Max(40, span * 0.78));
            Curve(a, new(a.X - dx, a.Y), new(b.X + dx, b.Y), b);
        }
        else
        {
            double dx = Math.Max(40, Math.Abs(b.X - a.X) * .48);
            Curve(a, new(a.X + dx, a.Y), new(b.X - dx, b.Y), b);
        }
        var geom = new PathGeometry(); geom.Figures.Add(figure);
        var color = wire.Kind switch
        {
            NetworkWireKind.Route => wire.Backup ? Color.FromArgb(255, 56, 189, 248) : Color.FromArgb(255, 0, 183, 195),
            NetworkWireKind.Bridge => HostUiHelpers.GetGuestConsumerColor(ActualTheme),
            _ => Accent(to)
        };
        bool dashed = wire.Backup || !wire.Online;
        var layer = new Canvas { Width = panCanvas.Width, Height = panCanvas.Height, IsHitTestVisible = false };
        var path = new ShapePath { Data = geom, Stroke = Ink(color), StrokeThickness = 1.8 };
        if (dashed) path.StrokeDashArray = [4, 3];
        layer.Children.Add(path);
        foreach (var p in new[] { a, b })
        {
            var dot = new Ellipse { Width = 6, Height = 6, Fill = Ink(color) };
            Canvas.SetLeft(dot, p.X - 3); Canvas.SetTop(dot, p.Y - 3); layer.Children.Add(dot);
        }
        // ZIndex 4 sits cleanly over container (0) and inner card edges (3), below sockets (12)
        Canvas.SetZIndex(layer, 4);
        panCanvas.Children.Add(layer);
        links.Add(wire, new WireVisual(layer, path, color, dashed, samples.ToArray()));
    }

    private void UpdateRates(HostNetworkInventory net)
    {
        if (diagram == null) return;
        foreach (var box in diagram.Boxes)
        {
            if (!rates.TryGetValue(box.Id, out var label)) continue;
            string text = "--";
            if (box.Interface is { } nic) text = !nic.LinkUp ? "--" : HostUiHelpers.DisplayRate(lastSample?.Network?.Adapters.GetValueOrDefault(nic.ConnectionId));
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
            card.Background = selected ? Material("HostTopologyCardSelectedBrush") : Material(box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm
                ? "HostTopologyContainerBrush" : box.Owner != null ? "HostTopologyPortBrush" : "HostTopologyCardBrush");
            Color accent = Accent(box);
            card.BorderBrush = selected || secondary ? Ink(accent) : box.Kind is NetworkBoxKind.Host or NetworkBoxKind.Vm
                ? Ink(Color.FromArgb(box.Vm?.State == VmState.PoweredOff ? (byte)0x58 : (byte)0x88, accent.R, accent.G, accent.B)) : stroke;
            bool disconnected = box.Interface?.LinkUp == false || (box.Port != null && !IsGuestPortConnectedToLiveSwitch(box.Port));
            bool poweredOff = box.Vm?.State == VmState.PoweredOff;
            double poweredOffOpacity = ActualTheme == ElementTheme.Light ? .82 : .72;
            card.Opacity = id == null ? poweredOff ? poweredOffOpacity : disconnected ? .9 : 1
                : selected ? 1 : secondary ? .66 : .22;
        }
        foreach (var (wire, visual) in links)
        {
            if (IsWireOptimisticallyHidden(wire))
            {
                visual.Layer.Visibility = Visibility.Collapsed;
                continue;
            }
            visual.Layer.Visibility = Visibility.Visible;
            if (knifeHitWires.Contains(wire)) continue;
            bool primary = id != null && focus.Edges.Contains(wire);
            bool ghosted = wire == ghostedWire && !(wiringSnapHost && wiringSource?.Role == SocketRole.SwitchIn);
            visual.Path.StrokeThickness = primary ? 2.7 : 1.8;
            visual.Path.Stroke = Ink(visual.BaseColor);
            visual.Layer.Opacity = ghosted ? .18 : id == null ? wire.Online ? .82 : .48 : primary ? 1 : focus.SecondaryEdges.Contains(wire) ? .68 : .14;
        }
    }

#if DEBUG
    internal void SetSnapshotState(bool focused, bool openEditDrawer)
    {
        var switches = diagram!.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch).ToList();
        CloseDrawer(clearSelection: true);
        if (openEditDrawer)
        {
            var wmiBox = switches.FirstOrDefault(b => !HostUiHelpers.IsHcnSwitch(b.Switch!) && b.Switch!.SwitchKind == HyperVSwitchKind.External)
                ?? switches.FirstOrDefault(b => !HostUiHelpers.IsHcnSwitch(b.Switch!));
            if (wmiBox?.Switch != null)
            {
                selectedNodeId = wmiBox.Id;
                OpenEditSwitchDrawer(wmiBox.Switch);
            }
        }
        else if (focused)
        {
            selectedNodeId = (switches.FirstOrDefault(b => AppBackend.Current.Host.IsDefaultSwitch(b.Switch!.Id)) ?? switches.FirstOrDefault())?.Id;
        }
        keyboardNode = hoveredNodeId = hoverSuppressedNodeId = null;
        ApplyFocusVisuals();
        UpdateLayout();
        autoFit = true;
        ApplyAutoFit();
    }
#endif

    private void UpdateControlsTheme()
    {
        bool light = ActualTheme == ElementTheme.Light;
        Foreground = Material("HostOverviewPrimaryBrush");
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

        UpdateAddButtonVisual();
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
