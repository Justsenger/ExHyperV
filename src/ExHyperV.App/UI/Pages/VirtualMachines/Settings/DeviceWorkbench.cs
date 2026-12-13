
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

/// <summary>构建与显卡页及 WebUI 设计系统对齐的设备卡片、KV 信息块、危险确认条与子页签。</summary>
internal static class DeviceWorkbench
{

    internal static Button AddDeviceCard(FrameworkElement scope, string label, bool empty)
    {
        var identity = DeviceIdentity(scope, label, new FontIcon { FontFamily = AppFonts.SegoeFluent, FontSize = 16, Glyph = "\uE710" }, 13.5);
        if (identity.Children.Count > 1 && identity.Children[1] is TextBlock title)
            title.FontWeight = FontWeights.Medium;
        var button = new Button
        {
            Content = identity,
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = ThemeHelper.ThemeBrush(scope, empty ? "CardBackgroundFillColorDefaultBrush" : "SubtleFillColorTertiaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "CardStrokeColorDefaultBrush"), BorderThickness = new(1),
            Padding = new(16, 12, 16, 12), CornerRadius = new(8), MinHeight = 64
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    internal static Grid DeviceIdentity(FrameworkElement scope, string name, string glyph)
        => DeviceIdentity(scope, name, new FontIcon { FontFamily = AppFonts.SegoeFluent, FontSize = 17, Glyph = glyph }, 14);

    internal static Grid DeviceIdentity(FrameworkElement scope, string name, FontIcon icon, double titleSize)
    {
        var badge = new Border
        {
            Width = 38, Height = 38, CornerRadius = new(7), BorderThickness = new(1),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "DividerStrokeColorDefaultBrush"), Background = ThemeHelper.ThemeBrush(scope, "SubtleFillColorSecondaryBrush"),
            Child = icon
        };
        var title = new TextBlock { Text = name, FontSize = titleSize, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTipService.SetToolTip(title, name);
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        grid.Children.Add(badge);
        Grid.SetColumn(title, 1);
        grid.Children.Add(title);
        return grid;
    }

    internal static FrameworkElement BuildStepIcon(bool isSkipped, bool isDone, bool isFailed, bool isActive, ElementTheme? explicitTheme = null)
    {
        var theme = explicitTheme is ElementTheme.Light or ElementTheme.Dark
            ? explicitTheme.Value
            : (Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark);
        if (isSkipped)
        {
            return new FontIcon
            {
                Glyph = "\uE738",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 15,
                Foreground = ThemeHelper.ThemeBrush(theme, "TextFillColorTertiaryBrush")
            };
        }
        if (isDone)
        {
            return FloatingNoticeBanner.CreateNoticeBadge(theme, InfoBarSeverity.Success, size: 18);
        }
        if (isFailed)
        {
            return FloatingNoticeBanner.CreateNoticeBadge(theme, InfoBarSeverity.Error, size: 18);
        }
        if (isActive)
        {
            return new ProgressRing
            {
                Width = 17,
                Height = 17,
                IsActive = true
            };
        }
        var icon = new FontIcon
        {
            Glyph = "\uEA3A",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 17
        };
        icon.Foreground = ThemeHelper.ThemeBrush(icon, "TextFillColorTertiaryBrush");
        icon.ActualThemeChanged += (_, _) => icon.Foreground = ThemeHelper.ThemeBrush(icon, "TextFillColorTertiaryBrush");
        return icon;
    }

    internal static Grid AttachedDeviceHeader(FrameworkElement identity, FrameworkElement actions, Action? toggle)
    {
        FrameworkElement title = identity;
        if (toggle != null)
        {
            var button = new Button
            {
                Content = identity,
                Style = (Style)Application.Current.Resources["DeviceTitleButtonStyle"]
            };
            button.Click += (_, _) => toggle();
            title = button;
        }
        var row = Split(title, actions);
        row.Padding = new(16, 12, 16, 12);
        row.MinHeight = 62;
        return row;
    }

    internal static Grid PickerHeader(CheckBox check, FrameworkElement identity, FrameworkElement actions, Action? toggle)
    {
        check.MinWidth = 0;
        check.Padding = new(0);
        FrameworkElement title = identity;
        if (toggle != null)
        {
            var hitArea = new Border { Background = new SolidColorBrush(Colors.Transparent), Child = identity };
            hitArea.Tapped += (_, e) =>
            {
                e.Handled = true;
                toggle();
            };
            title = hitArea;
        }
        var row = Split(title, actions);
        row.ColumnDefinitions.Insert(0, new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(title, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(check);
        row.Padding = new(16, 12, 16, 12);
        row.MinHeight = 62;
        return row;
    }

    internal static Grid Split(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(left);
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    internal static StackPanel Actions(params UIElement[] items) => Actions(spacing: 8, items);

    internal static StackPanel Actions(double spacing, params UIElement[] items)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = spacing,
            VerticalAlignment = VerticalAlignment.Center
        };
        foreach (var item in items) panel.Children.Add(item);
        return panel;
    }

    internal static Button IconButton(
        FrameworkElement scope,
        string glyph,
        string label,
        Action click,
        bool useFluentFont = false)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                Glyph = glyph,
                FontFamily = useFluentFont ? AppFonts.FluentSystem : AppFonts.SegoeFluent,
                FontSize = 15,
                Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush")
            },
            Style = (Style)Application.Current.Resources["RoundIconButtonStyle"]
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += (_, _) => click();
        return button;
    }

    internal static Button DangerButton(string label, Action click, bool enabled = true)
    {
        var button = new Button
        {
            Content = label,
            IsEnabled = enabled,
            Background = new SolidColorBrush(Color.FromArgb(255, 196, 43, 28)),
            Foreground = new SolidColorBrush(Colors.White),
            BorderBrush = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            MinHeight = 32,
            Padding = new Thickness(12, 5, 12, 5)
        };
        button.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(255, 209, 52, 56));
        button.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(255, 164, 38, 44));
        button.Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Colors.White);
        button.Resources["ButtonForegroundPressed"] = new SolidColorBrush(Colors.White);
        button.Click += (_, _) => click();
        return button;
    }

    internal static Border Badge(FrameworkElement scope, string text) => new()
    {
        Background = ThemeHelper.ThemeBrush(scope, "VmBadgeBrush"),
        BorderBrush = ThemeHelper.ThemeBrush(scope, "VmKvWellBorderBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = new Thickness(7, 1, 7, 1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock
        {
            Text = text,
            FontSize = 11,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorSecondaryBrush")
        }
    };

    internal static Grid Header(
        FrameworkElement scope,
        string fluentGlyph,
        string title,
        string? subtitle,
        bool active,
        string? badge,
        ToggleSwitch toggle,
        Action configure,
        string configureTooltip,
        bool subtitleCaution = false)
    {
        var iconBox = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(7),
            Opacity = active ? 1.0 : 0.62,
            Background = ThemeHelper.ThemeBrush(scope, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            Child = new FontIcon
            {
                Glyph = fluentGlyph,
                FontFamily = AppFonts.FluentSystem,
                FontSize = 17,
                Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var heading = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        heading.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 15,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(badge))
            heading.Children.Add(Badge(scope, badge));

        var identity = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Spacing = 2
        };
        identity.Children.Add(heading);
        if (!string.IsNullOrEmpty(subtitle))
        {
            var subText = new TextBlock
            {
                Text = subtitle,
                FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(scope, subtitleCaution ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            };
            ToolTipService.SetToolTip(subText, subtitle);
            identity.Children.Add(subText);
        }

        FrameworkElement toggleControl = toggle;
        if (!toggle.IsEnabled && ToolTipService.GetToolTip(toggle) is { } toggleTip)
        {
            ToolTipService.SetToolTip(toggle, null);
            var toggleHost = new Border
            {
                Background = new SolidColorBrush(Colors.Transparent),
                VerticalAlignment = toggle.VerticalAlignment,
                Child = toggle
            };
            ToolTipService.SetToolTip(toggleHost, toggleTip);
            toggleControl = toggleHost;
        }
        var actions = Actions(spacing: 6, IconButton(scope, "\uE713", configureTooltip, configure), toggleControl);
        var header = new Grid
        {
            Padding = new Thickness(16, 12, 16, 12),
            MinHeight = 62,
            ColumnSpacing = 12
        };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(iconBox);
        Grid.SetColumn(identity, 1);
        header.Children.Add(identity);
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);
        return header;
    }

    internal static Button ExpandButton(FrameworkElement scope, bool open, Action? click = null)
    {
        var button = new Button
        {
            Content = new FontIcon
            {
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorSecondaryBrush")
            },
            Width = 26,
            Height = 26,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(13),
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        SetExpandState(button, open);
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    private static void SetExpandState(Button button, bool open)
    {
        ((FontIcon)button.Content).Glyph = open ? "\uE70E" : "\uE70D";
        string label = L10n.Get(open ? "Pcie_Collapse" : "Pcie_Expand");
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
    }

    internal sealed class AttachedDeviceList
    {
        private readonly ScrollViewer scroll;
        private readonly StackPanel panel;
        private readonly Dictionary<string, bool> manual = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<(string Key, Action<bool> ShowDetails)> rows = [];

        internal AttachedDeviceList(ScrollViewer scroll, StackPanel panel)
        {
            this.scroll = scroll;
            this.panel = panel;
            scroll.Loaded += (_, _) => Fit();
            scroll.SizeChanged += (_, _) => Fit();
        }

        internal void Clear() => rows.Clear();

        internal Action Register(string key, FrameworkElement content, Action<bool> showDetails, bool autoExpand = true)
        {
            if (autoExpand) rows.Add((key, showDetails));
            else showDetails(manual.GetValueOrDefault(key));
            return () =>
            {
                bool open = content.Visibility != Visibility.Visible;
                manual[key] = open;
                showDetails(open);
            };
        }

        internal void Add(string key, StackPanel actions, FrameworkElement? details, Func<Action?, Grid> makeHeader)
        {
            if (details == null)
            {
                panel.Children.Add(CardShell(panel, makeHeader(null)));
                return;
            }

            var content = CardDetails(details);
            var button = ExpandButton(panel, true);
            actions.Children.Add(button);
            Grid? header = null;
            var toggle = Register(key, content, ShowDetails);
            header = makeHeader(toggle);
            header.BorderBrush = ThemeHelper.ThemeBrush(panel, "DividerStrokeColorDefaultBrush");
            header.BorderThickness = new Thickness(0, 0, 0, 1);
            void ShowDetails(bool open)
            {
                if (open == (content.Visibility == Visibility.Visible)) return;
                header!.BorderThickness = new Thickness(0, 0, 0, open ? 1 : 0);
                content.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                SetExpandState(button, open);
            }
            button.Click += (_, _) => toggle();
            panel.Children.Add(CardFrame(panel, new StackPanel { Children = { header, content } }));
        }

        internal void Fit()
        {
            double width = scroll.ActualWidth - scroll.Padding.Left - scroll.Padding.Right;
            double height = scroll.ActualHeight - scroll.Padding.Top - scroll.Padding.Bottom;
            if (rows.Count == 0 || width <= 0 || height <= 0) return;

            // Measure the full stack, including the add row, spacing, wrapped fields and bottom margin.
            // Only the viewport drives resizing, so folding the content cannot trigger a feedback loop.
            foreach (var row in rows) row.ShowDetails(true);
            panel.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            bool fits = panel.DesiredSize.Height <= height;
            foreach (var row in rows)
                row.ShowDetails(manual.GetValueOrDefault(row.Key, fits));
        }
    }

    private static Border CardDetails(UIElement body) => new()
    {
        Padding = new Thickness(16, 12, 16, 14),
        Child = body
    };

    internal static Border CardShell(
        FrameworkElement scope,
        UIElement header,
        UIElement? body = null,
        UIElement? dangerStrip = null)
    {
        var stack = new StackPanel();
        stack.Children.Add(header);
        if (dangerStrip != null)
            stack.Children.Add(dangerStrip);
        if (body != null)
        {
            stack.Children.Add(new Border
            {
                Height = 1,
                Background = ThemeHelper.ThemeBrush(scope, "DividerStrokeColorDefaultBrush")
            });
            stack.Children.Add(CardDetails(body));
        }

        return CardFrame(scope, stack);
    }

    private static Border CardFrame(FrameworkElement scope, StackPanel stack) =>
        new()
        {
            Background = ThemeHelper.ThemeBrush(scope, "CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = stack
        };

    internal static Border KvTile(
        FrameworkElement scope,
        string title,
        string value,
        Action? onReveal = null,
        string? revealLabel = null,
        bool caution = false)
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
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        });

        if (onReveal != null)
        {
            var revealIcon = new FontIcon
            {
                Glyph = "\uF42F",
                FontFamily = AppFonts.FluentSystem,
                FontSize = 14,
                Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorSecondaryBrush")
            };
            var revealBtn = InlineMiniButton(revealIcon, revealLabel ?? L10n.Get("Dev_OpenFolder"));
            revealBtn.Click += (_, _) => onReveal();
            headRow.Children.Add(revealBtn);
        }

        var valueText = new TextBlock
        {
            Text = value,
            FontSize = 12,
            FontWeight = FontWeights.Normal,
            Foreground = ThemeHelper.ThemeBrush(scope, caution ? "SystemFillColorCautionBrush" : "TextFillColorSecondaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            IsTextSelectionEnabled = true
        };
        if (!string.IsNullOrWhiteSpace(value))
            ToolTipService.SetToolTip(valueText, value);

        return new Border
        {
            Background = ThemeHelper.ThemeBrush(scope, "VmKvWellBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "VmKvWellBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 14, 10),
            Child = new StackPanel
            {
                Spacing = 2,
                Children = { headRow, valueText }
            }
        };
    }

    internal static Grid KvGrid(params (FrameworkElement Cell, bool Wide)[] items)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int row = 0;
        int col = 0;
        foreach (var (cell, wide) in items)
        {
            if (wide && col > 0)
            {
                row++;
                col = 0;
            }
            while (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, wide ? 0 : col);
            if (wide) Grid.SetColumnSpan(cell, 2);
            grid.Children.Add(cell);

            if (wide)
            {
                row++;
                col = 0;
            }
            else if (col == 1)
            {
                row++;
                col = 0;
            }
            else
            {
                col = 1;
            }
        }
        return grid;
    }

    internal static Border DangerStrip(
        FrameworkElement scope,
        string title,
        string message,
        Button cancelButton,
        Button confirmButton)
    {
        bool light = scope.ActualTheme == ElementTheme.Light;
        var badge = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            Margin = new Thickness(0, 2, 0, 0),
            VerticalAlignment = VerticalAlignment.Top,
            Background = ThemeHelper.ThemeBrush(scope, "SystemFillColorCautionBrush", Color.FromArgb(255, 252, 225, 0)),
            Child = new TextBlock
            {
                Text = "!",
                FontSize = 11.5,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Colors.Black),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };

        var textStack = new StackPanel { Spacing = 2 };
        textStack.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush")
        });
        textStack.Children.Add(new TextBlock
        {
            Text = message,
            FontSize = 12,
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        var info = new Grid { ColumnSpacing = 10 };
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        info.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        info.Children.Add(badge);
        Grid.SetColumn(textStack, 1);
        info.Children.Add(textStack);

        var row = Split(info, Actions(cancelButton, confirmButton));
        return new Border
        {
            BorderBrush = ThemeHelper.ThemeBrush(scope, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Background = new SolidColorBrush(light ? Color.FromArgb(15, 196, 43, 28) : Color.FromArgb(26, 196, 43, 28)),
            Padding = new Thickness(16, 12, 16, 12),
            Child = row
        };
    }

    internal static Border SettingCard(
        FrameworkElement scope,
        string title,
        string? description,
        FrameworkElement control,
        UIElement? below = null,
        bool enabled = true,
        string? disabledTooltip = null,
        bool isHardUnsupported = false) =>
        SettingCard(scope, title, description, control, out _, below, enabled, disabledTooltip, isHardUnsupported);

    internal static Border SettingCard(
        FrameworkElement scope,
        string title,
        string? description,
        FrameworkElement control,
        out SettingInfoButton infoBtn,
        UIElement? below = null,
        bool enabled = true,
        string? disabledTooltip = null,
        bool isHardUnsupported = false)
    {
        var labelGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            ColumnSpacing = 4,
            Opacity = enabled ? 1.0 : 0.55
        };
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labelGrid.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 14,
            Foreground = ThemeHelper.ThemeBrush(scope, "TextFillColorPrimaryBrush"),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        });
        infoBtn = new SettingInfoButton(title, description);
        if (!enabled && !string.IsNullOrWhiteSpace(disabledTooltip))
            infoBtn.SetDescription(description, disabledTooltip, isHardUnsupported);
        Grid.SetColumn(infoBtn, 1);
        labelGrid.Children.Add(infoBtn);

        control.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(control, title);

        var topRow = Split(labelGrid, control);
        topRow.MinHeight = 32;

        UIElement content = topRow;
        if (below != null)
        {
            var stack = new StackPanel { Spacing = 10 };
            stack.Children.Add(topRow);
            stack.Children.Add(below);
            content = stack;
        }

        var card = new Border
        {
            Background = ThemeHelper.ThemeBrush(scope, "CardBackgroundFillColorDefaultBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(17, 14, 17, 14),
            MinHeight = 68,
            Child = content
        };
        if (!enabled && !string.IsNullOrWhiteSpace(disabledTooltip))
            ToolTipService.SetToolTip(card, disabledTooltip);
        return card;
    }

    internal sealed record PivotTabSpec(
        string Glyph,
        string Label,
        bool Active,
        Action OnSelect,
        bool Enabled = true,
        string? DisabledTooltip = null);

    internal static Border PivotHeader(
        FrameworkElement scope,
        IReadOnlyList<(string Glyph, string Label, bool Active, Action OnSelect)> tabs,
        Action? onBack = null,
        Button? trailingButton = null) => PivotHeader(scope, tabs, onBack, trailingButton, actionBottomMargin: 0);

    internal static Border PivotHeader(
        FrameworkElement scope,
        IReadOnlyList<(string Glyph, string Label, bool Active, Action OnSelect)> tabs,
        Action? onBack,
        Button? trailingButton,
        double actionBottomMargin) => PivotHeader(
            scope,
            tabs.Select(t => new PivotTabSpec(t.Glyph, t.Label, t.Active, t.OnSelect)).ToArray(),
            onBack,
            trailingButton,
            actionBottomMargin);

    internal static Border PivotHeader(
        FrameworkElement scope,
        IReadOnlyList<PivotTabSpec> tabs,
        Action? onBack = null,
        Button? trailingButton = null,
        double actionBottomMargin = 0)
    {
        var tabRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };

        foreach (var tab in tabs)
        {
            bool active = tab.Active && tab.Enabled;
            var fg = ThemeHelper.ThemeBrush(scope, active ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
            var button = new Button
            {
                Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
                Height = 40,
                Padding = new Thickness(12, 0, 12, 2),
                CornerRadius = new CornerRadius(6),
                IsEnabled = tab.Enabled,
                Opacity = tab.Enabled ? 1.0 : 0.45,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children =
                    {
                        new FontIcon { Glyph = tab.Glyph, FontFamily = AppFonts.SegoeFluent, FontSize = 15, Foreground = fg },
                        new TextBlock
                        {
                            Text = tab.Label,
                            FontSize = 13.5,
                            FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium,
                            Foreground = fg,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            button.Click += (_, _) => tab.OnSelect();

            var slot = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
            slot.Children.Add(button);
            if (!tab.Enabled && !string.IsNullOrWhiteSpace(tab.DisabledTooltip))
                ToolTipService.SetToolTip(slot, tab.DisabledTooltip);
            if (active)
            {
                slot.Children.Add(new Border
                {
                    Height = 3,
                    Margin = new Thickness(10, 0, 10, 0),
                    CornerRadius = new CornerRadius(2),
                    Background = ThemeHelper.ThemeBrush(scope, "VmAccentBrush"),
                    VerticalAlignment = VerticalAlignment.Bottom,
                    IsHitTestVisible = false
                });
            }
            tabRow.Children.Add(slot);
        }

        static void StyleCompactHeaderButton(Button btn)
        {
            btn.Height = 32;
            btn.MinHeight = 32;
            btn.Padding = new Thickness(14, 0, 14, 0);
            btn.FontSize = 13;
        }

        FrameworkElement? right = null;
        if (onBack is not null)
        {
            var backBtn = new Button { Content = L10n.Get("Pcie_Back") };
            StyleCompactHeaderButton(backBtn);
            backBtn.Click += (_, _) => onBack();
            if (trailingButton is null)
            {
                right = backBtn;
            }
            else
            {
                StyleCompactHeaderButton(trailingButton);
                right = Actions(backBtn, trailingButton);
            }
        }
        else if (trailingButton is not null)
        {
            StyleCompactHeaderButton(trailingButton);
            right = trailingButton;
        }

        FrameworkElement headerChild = tabRow;
        if (right is not null)
        {
            right.Margin = new Thickness(0, 0, 0, actionBottomMargin);
            right.VerticalAlignment = VerticalAlignment.Center;
            headerChild = Split(tabRow, right);
        }

        return new Border
        {
            Child = headerChild
        };
    }

    internal static Border InlineBanner(FrameworkElement scope, string message, InfoBarSeverity severity)
    {
        var (background, _, _, _) = FloatingNoticeBanner.ResolveBannerAppearance(severity);
        var badge = FloatingNoticeBanner.CreateNoticeBadge(scope.ActualTheme, severity);
        var text = new TextBlock
        {
            Text = message,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(text, 1);
        row.Children.Add(badge);
        row.Children.Add(text);
        var banner = new Border
        {
            MinHeight = 36,
            Margin = new Thickness(0, 2, 0, 0),
            Padding = new Thickness(12, 7, 12, 7),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            BorderBrush = ThemeHelper.ThemeBrush(scope, "CardStrokeColorDefaultBrush"),
            Background = ThemeHelper.ThemeBrush(scope, background),
            Child = row
        };
        AutomationProperties.SetName(banner, message);
        AutomationProperties.SetLiveSetting(banner, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        return banner;
    }

    internal static Button InlineMiniButton(FontIcon icon, string label)
    {
        var button = new Button
        {
            Content = icon,
            Width = 22,
            Height = 20,
            MinWidth = 22,
            MinHeight = 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        return button;
    }
}
