using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed partial class CapsuleGripHost : Grid
{
    public CapsuleGripHost() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
}

// Fullscreen bar placement, opacity and auto-hide. All distances are in DIP.
public sealed partial class ConsoleWindow
{
    private const double CapsuleRevealHeight = 2;
    private const double CapsuleKeepMargin = 8;
    private const double CapsuleHeight = 36;
    private const double CapsuleDragThreshold = 4;
    private const int CapsuleHideTicks = 2;
    private static readonly int[] CapsuleOpacities = [100, 80, 60, 40, 20];
    private readonly TranslateTransform capsuleShift = new();
    private double capsuleWidth = 180;
    private double capsuleDragOrigin, capsuleDragShift;
    private int capsuleOpenMenus, capsuleOutsideTicks;
    private bool capsuleHovered, capsuleGripPressed, capsuleDragging;

    private double CapsuleRange => Math.Max(0, (Viewport.ActualWidth - capsuleWidth) / 2);

    private void InitializeCapsule()
    {
        pinned = Appearance.Settings.ConsoleFullscreenBarPinned;
        Capsule.RenderTransform = capsuleShift;
        Capsule.SizeChanged += (_, e) =>
        {
            // A collapsed bar reports no width, but the reveal area still needs the last one.
            if (e.NewSize.Width <= 0) return;
            capsuleWidth = e.NewSize.Width;
            ApplyCapsulePosition();
        };
        Viewport.SizeChanged += (_, _) => ApplyCapsulePosition();
        Capsule.PointerEntered += (_, _) => { capsuleHovered = true; capsuleOutsideTicks = 0; ApplyCapsuleOpacity(); };
        Capsule.PointerExited += (_, _) => { capsuleHovered = false; ApplyCapsuleOpacity(); };
        CapsuleGrip.PointerPressed += OnGripPressed;
        CapsuleGrip.PointerMoved += OnGripMoved;
        CapsuleGrip.PointerReleased += (_, e) => { EndCapsuleDrag(); CapsuleGrip.ReleasePointerCapture(e.Pointer); };
        CapsuleGrip.PointerCaptureLost += (_, _) => EndCapsuleDrag();
        CapsuleGrip.DoubleTapped += (_, e) =>
        {
            e.Handled = true;
            capsuleGripPressed = false;
            capsuleDragging = false;
            SaveCapsulePosition(0);
            ApplyCapsuleOpacity();
        };
        capsuleTimer.Tick += (_, _) =>
        {
            if (KeepCapsuleOpen())
            {
                capsuleOutsideTicks = 0;
                return;
            }
            if (++capsuleOutsideTicks < CapsuleHideTicks) return;
            capsuleTimer.Stop();
            capsuleOutsideTicks = 0;
            capsuleHovered = false;
            Capsule.Visibility = Visibility.Collapsed;
            ApplyCapsuleOpacity();
        };
    }

    private void SyncCapsulePin()
    {
        bool desired = Appearance.Settings.ConsoleFullscreenBarPinned;
        if (pinned == desired) return;
        pinned = desired;
        capsuleTimer.Stop();
        capsuleOutsideTicks = 0;
        if (fullscreen)
        {
            if (pinned) Capsule.Visibility = Visibility.Visible;
            else if (capsuleOpenMenus == 0 && Capsule.Visibility == Visibility.Visible) capsuleTimer.Start();
        }
    }

    private void ResetCapsuleTransientState()
    {
        capsuleTimer.Stop();
        capsuleOutsideTicks = 0;
        capsuleHovered = false;
        capsuleGripPressed = false;
        capsuleDragging = false;
        ApplyCapsuleOpacity();
    }

    private bool IsCapsuleElement(DependencyObject? element)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, Capsule)) return true;
        }
        return false;
    }

    private void TrackCapsuleFlyout(FlyoutBase flyout, FrameworkElement anchor)
    {
        if (!IsCapsuleElement(anchor)) return;
        bool counted = false;
        flyout.Opened += (_, _) =>
        {
            if (counted) return;
            counted = true;
            capsuleOpenMenus++;
            capsuleOutsideTicks = 0;
            capsuleTimer.Stop();
            ApplyCapsuleOpacity();
        };
        flyout.Closed += (_, _) =>
        {
            if (counted)
            {
                counted = false;
                capsuleOpenMenus = Math.Max(0, capsuleOpenMenus - 1);
            }
            ApplyCapsuleOpacity();
            if (fullscreen && !pinned && capsuleOpenMenus == 0 && Capsule.Visibility == Visibility.Visible && !capsuleTimer.IsEnabled)
            {
                capsuleOutsideTicks = 0;
                capsuleTimer.Start();
            }
        };
    }

    private bool IsInCapsuleZone(Point point)
    {
        bool visible = Capsule.Visibility == Visibility.Visible;
        double reach = capsuleWidth / 2 + (visible ? CapsuleKeepMargin : 0);
        double bottom = visible ? CapsuleHeight + CapsuleKeepMargin : CapsuleRevealHeight;
        return point.Y >= 0 && point.Y <= bottom &&
            Math.Abs(point.X - Viewport.ActualWidth / 2 - capsuleShift.X) <= reach;
    }

    private bool KeepCapsuleOpen()
    {
        if (capsuleDragging || capsuleOpenMenus > 0) return true;
        if (Root.XamlRoot is not { } xamlRoot) return false;
        if (VisualTreeHelper.GetOpenPopupsForXamlRoot(xamlRoot).Any(popup => popup.IsOpen)) return true;
        if (!ConsoleRelativeMouseHost.TryGetCursorScreenPos(out int sx, out int sy) ||
            !ConsoleRelativeMouseHost.TryScreenToClient(windowHwnd, sx, sy, out int cx, out int cy)) return false;
        double scale = HostScaleFactor();
        return IsInCapsuleZone(new Point(cx / scale, cy / scale));
    }

    private void ApplyCapsulePosition()
    {
        if (capsuleDragging) return;
        double position = Appearance.Settings.ConsoleFullscreenBarPosition;
        capsuleShift.X = double.IsFinite(position) ? Math.Round(Math.Clamp(position, -1, 1) * CapsuleRange) : 0;
    }

    private void ApplyCapsuleOpacity() => Capsule.Opacity = capsuleHovered || capsuleDragging || capsuleOpenMenus > 0
        ? 1 : Math.Clamp(Appearance.Settings.ConsoleFullscreenBarOpacity, CapsuleOpacities[^1], 100) / 100.0;

    private void SaveCapsulePosition(double position)
    {
        double normalized = double.IsFinite(position) ? Math.Round(Math.Clamp(position, -1, 1), 4) : 0;
        if (Appearance.Settings.ConsoleFullscreenBarPosition != normalized)
            _ = Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarPosition = normalized });
        ApplyCapsulePosition();
    }

    private void OnGripPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(Viewport);
        if (!point.Properties.IsLeftButtonPressed || !CapsuleGrip.CapturePointer(e.Pointer)) return;
        e.Handled = true;
        capsuleGripPressed = true;
        capsuleDragging = false;
        capsuleDragOrigin = point.Position.X;
        capsuleDragShift = capsuleShift.X;
    }

    private void OnGripMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!capsuleGripPressed) return;
        double delta = e.GetCurrentPoint(Viewport).Position.X - capsuleDragOrigin;
        if (!capsuleDragging)
        {
            if (Math.Abs(delta) < CapsuleDragThreshold) return;
            capsuleDragging = true;
            capsuleOutsideTicks = 0;
            ApplyCapsuleOpacity();
        }
        double range = CapsuleRange;
        capsuleShift.X = Math.Round(Math.Clamp(capsuleDragShift + delta, -range, range));
    }

    private void EndCapsuleDrag()
    {
        if (!capsuleGripPressed) return;
        bool wasDragging = capsuleDragging;
        capsuleGripPressed = false;
        capsuleDragging = false;
        double range = CapsuleRange;
        if (wasDragging && capsuleShift.X != capsuleDragShift)
            SaveCapsulePosition(range > 0 ? capsuleShift.X / range : 0);
        ApplyCapsuleOpacity();
        if (fullscreen && !pinned && capsuleOpenMenus == 0 && !capsuleTimer.IsEnabled)
        {
            capsuleOutsideTicks = 0;
            capsuleTimer.Start();
        }
    }

    private void AddCapsuleLayoutItems(MenuFlyout menu)
    {
        menu.Items.Add(new MenuFlyoutSeparator());
        var opacity = new MenuFlyoutSubItem { Text = L10n.Get("Console_FsBarOpacity") };
        foreach (int value in CapsuleOpacities)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = L10n.Format("Console_Percent", value),
                IsChecked = Appearance.Settings.ConsoleFullscreenBarOpacity == value
            };
            item.Click += (_, _) => _ = Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarOpacity = value });
            opacity.Items.Add(item);
        }
        menu.Items.Add(opacity);
        var center = new MenuFlyoutItem { Text = L10n.Get("Console_FsBarCenter") };
        center.Click += (_, _) => SaveCapsulePosition(0);
        menu.Items.Add(center);
    }
}
