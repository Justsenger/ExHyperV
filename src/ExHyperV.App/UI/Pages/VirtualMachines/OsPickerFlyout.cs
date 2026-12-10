using ExHyperV.App.UI.Shared;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

/// <summary>Shared 4-column OS icon grid picker flyout reused by VM Dashboard and Add VM Wizard.</summary>
internal sealed class OsPickerFlyout
{
    private readonly Func<string, Brush> brush;
    private readonly Func<string?> selectedProvider;
    private readonly Action<string> onPicked;
    private readonly TextBox searchBox;
    private readonly Grid itemsGrid;

    public OsPickerFlyout(Func<string, Brush> brush, Func<string?> selectedProvider, Action<string> onPicked)
    {
        this.brush = brush;
        this.selectedProvider = selectedProvider;
        this.onPicked = onPicked;

        searchBox = new TextBox
        {
            PlaceholderText = L10n.Get("Dash_SearchOsPlaceholder"),
            Height = 32,
            FontSize = 12.5
        };
        AutomationProperties.SetName(searchBox, searchBox.PlaceholderText);
        searchBox.TextChanged += (_, _) => Rebuild(searchBox.Text);

        itemsGrid = new Grid { ColumnSpacing = 6, RowSpacing = 6 };
        for (int i = 0; i < 4; i++)
            itemsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var scroll = new ScrollViewer
        {
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = itemsGrid
        };

        var root = new StackPanel { Spacing = 10, Width = 420 };
        root.Children.Add(searchBox);
        root.Children.Add(scroll);

        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(12)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 460.0));

        Flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            FlyoutPresenterStyle = presenterStyle,
            Content = root
        };
        Flyout.Opening += (_, _) =>
        {
            searchBox.Text = "";
            Rebuild("");
        };
        Flyout.Opened += (_, _) => searchBox.Focus(FocusState.Programmatic);
    }

    public Flyout Flyout { get; }

    public void ShowAt(FrameworkElement target) => Flyout.ShowAt(target);

    private void Rebuild(string query)
    {
        itemsGrid.Children.Clear();
        itemsGrid.RowDefinitions.Clear();

        string filter = query.Trim();
        var items = string.IsNullOrEmpty(filter)
            ? OsImageCatalog.SupportedTypes
            : OsImageCatalog.SupportedTypes.Where(name => name.Contains(filter, StringComparison.OrdinalIgnoreCase)).ToArray();

        if (items.Count == 0)
        {
            itemsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var empty = new TextBlock
            {
                Text = L10n.Get("Dash_NoMatchingOs"),
                FontSize = 12.5,
                Foreground = brush("TextFillColorSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 20, 0, 20)
            };
            Grid.SetColumnSpan(empty, 4);
            itemsGrid.Children.Add(empty);
            return;
        }

        string selected = selectedProvider() ?? "";
        int rows = (int)Math.Ceiling(items.Count / 4.0);
        for (int r = 0; r < rows; r++)
            itemsGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        for (int i = 0; i < items.Count; i++)
        {
            string osName = items[i];
            bool isSelected = osName.Equals(selected, StringComparison.OrdinalIgnoreCase);

            var content = new StackPanel
            {
                Spacing = 6,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            content.Children.Add(new Image
            {
                Source = OsIconSource.Get(osName),
                Width = 24,
                Height = 24,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center
            });
            content.Children.Add(new TextBlock
            {
                Text = osName,
                FontSize = 11.5,
                TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center
            });

            var button = new Button
            {
                Tag = osName,
                Content = content,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(6, 8, 6, 8),
                CornerRadius = new CornerRadius(6),
                Background = isSelected ? brush("SubtleFillColorSecondaryBrush") : brush("CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = isSelected ? brush("AccentFillColorDefaultBrush") : brush("VmStrokeBrush"),
                BorderThickness = new Thickness(1)
            };
            ToolTipService.SetToolTip(button, osName);
            AutomationProperties.SetName(button, osName);
            button.Click += OnItemClick;

            Grid.SetRow(button, i / 4);
            Grid.SetColumn(button, i % 4);
            itemsGrid.Children.Add(button);
        }
    }

    private void OnItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string osName }) return;
        Flyout.Hide();
        onPicked(osName);
    }
}
