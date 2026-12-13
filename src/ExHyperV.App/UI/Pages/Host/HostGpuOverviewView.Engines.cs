using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Windows.System;
using Windows.Foundation;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostGpuOverviewView
{
    private readonly Dictionary<string, string[]> engineSelections = new(StringComparer.OrdinalIgnoreCase);
    private Flyout? activeEngineFlyout;
    private Action? refreshEngineMenu;

    private void ResetEngineChoices()
    {
        engineSelections.Clear();
        activeEngineFlyout?.Hide();
    }

    private static double? NodeReading(VmGpuAdapterLoad vm, int index) =>
        vm.Nodes != null && vm.Nodes.TryGetValue(index, out var value) ? value : null;

    private static Button EngineButton() => new()
    {
        Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
        MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), BorderThickness = new Thickness(0),
        HorizontalContentAlignment = HorizontalAlignment.Stretch
    };

    private Button CreateEngineTrigger(TextBlock title, int cardIndex, int slot)
    {
        var content = new Grid { ColumnSpacing = 4 };
        content.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        content.Children.Add(title);
        var chevron = new FontIcon { Glyph = "\uE70D", FontSize = 10, Foreground = title.Foreground };
        Grid.SetColumn(chevron, 1);
        content.Children.Add(chevron);

        var button = EngineButton();
        button.Content = content;
        button.Height = 20;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLabeledBy(button, title);
        button.Click += (_, _) => OpenEngineMenu(button, cardIndex, slot);
        return button;
    }

    private void OpenEngineMenu(Button anchor, int cardIndex, int slot)
    {
        var card = currentCards[cardIndex];
        if (card.Menu is not { } menu) return;
        activeEngineFlyout?.Hide();
        var selected = menu.Slots[slot].Id;
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        style.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
        var rows = new StackPanel { Spacing = 2, Width = 228 };
        var scroll = new ScrollViewer { Content = rows, MaxHeight = Math.Min(480, XamlRoot.Size.Height - 60) };
        var flyout = new Flyout
        {
            Content = scroll, FlyoutPresenterStyle = style,
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft
        };
        activeEngineFlyout = flyout;
        var readings = new Dictionary<string, TextBlock>();
        var children = new StackPanel { Spacing = 2, Width = 202 };
        var childScroll = new ScrollViewer { Content = children, MaxHeight = scroll.MaxHeight };
        var childPanel = new FlyoutPresenter { Padding = new Thickness(4), Content = childScroll, RequestedTheme = ActualTheme };
        var branch = new Popup { XamlRoot = XamlRoot, Child = childPanel };
        Button? parent = null;

        void CloseBranch()
        {
            branch.IsOpen = false;
            parent = null;
        }

        void OpenBranch(Button owner, GpuEngineOption group, bool focus)
        {
            if (parent != owner)
            {
                CloseBranch();
                children.Children.Clear();
                foreach (var node in group.Children) children.Children.Add(CreateRow(node));
                childPanel.Measure(new Size(220, scroll.MaxHeight + 10));
                var top = owner.TransformToVisual(null).TransformPoint(new Point());
                double x = top.X + owner.ActualWidth + 3;
                if (x + childPanel.DesiredSize.Width > XamlRoot.Size.Width)
                    x = top.X - childPanel.DesiredSize.Width - 3;
                branch.HorizontalOffset = Math.Max(0, x);
                branch.VerticalOffset = Math.Clamp(top.Y - 5, 0, Math.Max(0, XamlRoot.Size.Height - childPanel.DesiredSize.Height));
                parent = owner;
                branch.IsOpen = true;
            }
            if (focus) children.Children.OfType<Button>().FirstOrDefault(b => b.IsEnabled)?.Focus(FocusState.Keyboard);
        }

        Button CreateRow(GpuEngineOption item)
        {
            bool hasChildren = item.Children.Count != 0;
            bool available = menu.CanSelect(slot, item.Id);
            bool current = item.Id == selected || item.Children.Any(child => child.Id == selected);
            var button = EngineButton();
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Height = 34;
            button.IsEnabled = available || hasChildren;
            AutomationProperties.SetName(button, item.Title);
            var grid = new Grid { ColumnSpacing = 5, Padding = new Thickness(6, 0, 4, 0) };
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new() { Width = new GridLength(16) });
            if (current) grid.Children.Add(new FontIcon { Glyph = "\uE73E", FontSize = 12 });
            var label = new TextBlock { Text = item.Title, FontSize = 13, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(label, 1);
            grid.Children.Add(label);
            var value = new TextBlock { FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
            readings[item.Id] = value;
            Grid.SetColumn(value, 2);
            grid.Children.Add(value);
            // null means keyboard/automation, false means a pointer press on the row body.
            bool? pointerOnArrow = null;
            if (hasChildren)
            {
                if (!available) label.Opacity = value.Opacity = 0.42;
                var arrow = new FontIcon { Glyph = "\uE76C", FontSize = 10 };
                Grid.SetColumn(arrow, 3);
                grid.Children.Add(arrow);
                button.AddHandler(PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, e) =>
                    pointerOnArrow = e.GetCurrentPoint(button).Position.X >= button.ActualWidth - 25), true);
                button.PointerEntered += (_, _) => OpenBranch(button, item, false);
                button.KeyDown += (_, e) =>
                {
                    pointerOnArrow = null;
                    if (e.Key != VirtualKey.Right) return;
                    e.Handled = true;
                    OpenBranch(button, item, true);
                };
            }
            else if (item.Id.StartsWith("g:", StringComparison.Ordinal))
                button.PointerEntered += (_, _) => CloseBranch();
            button.Content = grid;
            button.Click += (_, _) =>
            {
                var pointerHit = pointerOnArrow;
                pointerOnArrow = null;
                if (!available || pointerHit == true)
                {
                    OpenBranch(button, item, focus: pointerHit == null && button.FocusState == FocusState.Keyboard);
                    return;
                }
                var slots = menu.Slots.Select(o => o.Id).ToArray();
                slots[slot] = item.Id;
                engineSelections[card.NormKey] = slots;
                flyout.Hide();
                Render(forceTree: false);
            };
            Refresh(item);
            return button;
        }

        void Refresh(GpuEngineOption option)
        {
            if (readings.TryGetValue(option.Id, out var text))
                text.Text = option.Percent is double value ? $"{value:0.0}%" : "--";
        }

        foreach (var item in menu.Groups) rows.Children.Add(CreateRow(item));
        refreshEngineMenu = () =>
        {
            if (cardIndex >= currentCards.Count || currentCards[cardIndex].Menu is not { } latest) return;
            foreach (var item in latest.Groups)
            {
                Refresh(item);
                foreach (var node in item.Children) Refresh(node);
            }
        };
        childPanel.KeyDown += (_, e) =>
        {
            if (e.Key is not (VirtualKey.Left or VirtualKey.Escape)) return;
            e.Handled = true;
            parent?.Focus(FocusState.Keyboard);
            CloseBranch();
        };
        scroll.ViewChanging += (_, _) => CloseBranch();
        flyout.Closing += (_, _) => CloseBranch();
        flyout.Closed += (_, _) =>
        {
            if (activeEngineFlyout != flyout) return;
            activeEngineFlyout = null;
            refreshEngineMenu = null;
        };
        flyout.ShowAt(anchor);
    }
}
