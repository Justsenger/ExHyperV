using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal static class HostTelemetryBarHelpers
{
    internal const string HostKey = "__host__";
    internal const string GuestKey = "__guest__";
    internal const string FreeKey = "__free__";
    internal const string OtherKey = "__other__";

    internal sealed record SegmentData(
        string? Key,
        string Label,
        double PrimaryValue,
        Color Color,
        bool IsFree = false,
        bool IsOther = false);

    internal sealed record TooltipRowData(
        string Key,
        string Name,
        string ValueText,
        Color Color,
        bool HasDividerAbove = false);

    internal sealed record LegendItemData(
        string Key,
        string Name,
        Color Color,
        string? ReadoutText,
        string? TooltipText,
        bool IsPinned,
        IReadOnlyList<string>? GroupTags = null,
        string? InfoTooltipText = null);

    internal sealed class LegendChipHandle
    {
        public required string Key { get; init; }
        public required Color Color { get; init; }
        public required bool IsPinned { get; init; }
        public required Border Root { get; init; }
        public required TextBlock NameText { get; init; }
        public TextBlock? ReadoutText { get; init; }
        public Border? WellBorder { get; init; }
        public Border? InfoBadge { get; init; }
        public FontIcon? InfoIcon { get; init; }
        public IReadOnlyList<Border> GroupTagBorders { get; init; } = [];
        public IReadOnlyList<TextBlock> GroupTagTexts { get; init; } = [];
    }

    internal sealed class PooledSegmentedBar
    {
        private sealed class SegVisual
        {
            public required string? Key { get; init; }
            public required bool Interactive { get; init; }
            public required ColumnDefinition OuterCol { get; init; }
            public required FrameworkElement Element { get; init; }
        }

        private readonly Grid rootGrid = new();
        private readonly Grid segGrid = new();
        private readonly CornerRadius segmentRadius;
        private readonly StackPanel tipStack = new() { Spacing = 4, MinWidth = 176 };
        private readonly ToolTip toolTip = new();

        private readonly List<SegVisual> segVisuals = [];
        private ColumnDefinition? freeRemainderCol;

        private string? lastStructureKey;
        private ElementTheme lastTheme;
        private Action<string?>? onHover;
        private Action<string>? onSelect;

        public Border Root { get; }

        public ToolTip ToolTip => toolTip;

        public PooledSegmentedBar(double height, CornerRadius cornerRadius, Thickness padding, double columnSpacing, double segmentCornerRadius)
        {
            segGrid.ColumnSpacing = columnSpacing;
            segmentRadius = new CornerRadius(segmentCornerRadius);
            toolTip.Content = tipStack;
            rootGrid.Children.Add(segGrid);
            Root = new Border
            {
                Height = height,
                CornerRadius = cornerRadius,
                BorderThickness = new Thickness(1),
                Padding = padding,
                Child = rootGrid
            };
            ToolTipService.SetToolTip(Root, toolTip);
        }

        public void SetHeight(double height)
        {
            if (Math.Abs(Root.Height - height) > 0.1)
                Root.Height = height;
        }

        public void Update(
            ElementTheme theme,
            IReadOnlyList<SegmentData> segments,
            double scaleTotal,
            string? focusedKey,
            Action<string?> onHoverChanged,
            Action<string> onSelected)
        {
            onHover = onHoverChanged;
            onSelect = onSelected;

            var active = new List<SegmentData>(segments.Count);
            foreach (var s in segments)
            {
                if (s.PrimaryValue > 0) active.Add(s);
            }

            string structKey = string.Join("|", active.Select(s => $"{s.Key}:{s.IsFree}:{s.IsOther}:{s.Color}"));

            double remainder = Math.Max(0, scaleTotal - active.Sum(s => s.PrimaryValue));
            bool needsRemainder = remainder > 0.0001;
            if (lastTheme != theme || !string.Equals(structKey, lastStructureKey, StringComparison.Ordinal) ||
                needsRemainder != (freeRemainderCol != null))
            {
                Root.Background = ThemeHelper.ThemeBrush(theme, "HostOverviewWellBrush");
                Root.BorderBrush = ThemeHelper.ThemeBrush(theme, "HostOverviewWellStrokeBrush");
                RebuildStructure(theme, active, needsRemainder);
                lastTheme = theme;
                lastStructureKey = structKey;
            }

            bool hasFocus = !string.IsNullOrEmpty(focusedKey);

            for (int i = 0; i < active.Count && i < segVisuals.Count; i++)
            {
                var data = active[i];
                var vis = segVisuals[i];
                double w = Math.Max(0.0001, data.PrimaryValue);

                vis.OuterCol.Width = new GridLength(w, GridUnitType.Star);

                bool isFocused = vis.Interactive && string.Equals(focusedKey, vis.Key, StringComparison.Ordinal);
                vis.Element.Opacity = !hasFocus || isFocused
                    ? 1.0
                    : data.IsFree
                        ? 0.28
                        : 0.38;
            }

            if (freeRemainderCol != null)
                freeRemainderCol.Width = new GridLength(remainder, GridUnitType.Star);
        }

        public void UpdateToolTip(
            ElementTheme theme,
            string title,
            string? rightSub,
            IReadOnlyList<TooltipRowData> rows,
            string? focusedKey = null,
            Color? subColorOverride = null,
            string? emptyFallbackText = null)
        {
            PopulateBreakdownStack(tipStack, theme, title, rightSub, rows, focusedKey, subColorOverride, emptyFallbackText);
        }

        private void RebuildStructure(ElementTheme theme, IReadOnlyList<SegmentData> active, bool needsRemainder)
        {
            segGrid.Children.Clear();
            segGrid.ColumnDefinitions.Clear();
            segVisuals.Clear();
            freeRemainderCol = null;

            for (int i = 0; i < active.Count; i++)
            {
                var s = active[i];
                var colDef = new ColumnDefinition { Width = new GridLength(Math.Max(0.0001, s.PrimaryValue), GridUnitType.Star) };
                segGrid.ColumnDefinitions.Add(colDef);

                bool isInteractive = !s.IsFree && !s.IsOther && !string.IsNullOrEmpty(s.Key);
                var segEl = new Border
                {
                    CornerRadius = segmentRadius,
                    Background = s.IsFree ? ThemeHelper.ThemeBrush(theme, "HostOverviewFreeSegmentBrush") : new SolidColorBrush(s.Color)
                };

                if (isInteractive)
                {
                    string capturedKey = s.Key!;
                    segEl.PointerEntered += (_, _) => onHover?.Invoke(capturedKey);
                    segEl.PointerExited += (_, _) => onHover?.Invoke(null);
                    segEl.PointerPressed += (_, e) =>
                    {
                        if (!e.GetCurrentPoint(segEl).Properties.IsLeftButtonPressed) return;
                        e.Handled = true;
                        onSelect?.Invoke(capturedKey);
                    };
                }

                Grid.SetColumn(segEl, i);
                segGrid.Children.Add(segEl);
                segVisuals.Add(new SegVisual
                {
                    Key = s.Key,
                    Interactive = isInteractive,
                    OuterCol = colDef,
                    Element = segEl
                });
            }

            if (needsRemainder)
            {
                freeRemainderCol = new ColumnDefinition();
                segGrid.ColumnDefinitions.Add(freeRemainderCol);
            }
        }
    }

    internal static void PopulateBreakdownStack(
        StackPanel stack,
        ElementTheme theme,
        string title,
        string? rightSub,
        IReadOnlyList<TooltipRowData> rows,
        string? focusedKey = null,
        Color? subColorOverride = null,
        string? emptyFallbackText = null)
    {
        stack.Children.Clear();

        Brush primary = ThemeHelper.ThemeBrush(theme, "HostOverviewPrimaryBrush");
        Brush secondary = ThemeHelper.ThemeBrush(theme, "HostOverviewSecondaryBrush");
        Brush divider = ThemeHelper.TryResourceBrush(theme, "DividerStrokeColorDefaultBrush",
            Color.FromArgb(0x28, 0x80, 0x80, 0x80));

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (!string.IsNullOrWhiteSpace(rightSub))
        {
            var subBlock = new TextBlock
            {
                Text = rightSub,
                FontSize = 11.5,
                Foreground = subColorOverride is { } sc ? new SolidColorBrush(sc) : secondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(subBlock, FontNumeralAlignment.Tabular);
            Grid.SetColumn(subBlock, 1);
            head.Children.Add(subBlock);
        }
        stack.Children.Add(head);

        stack.Children.Add(new Border
        {
            Height = 1,
            Background = divider,
            Margin = new Thickness(0, 2, 0, 2)
        });

        if (rows.Count == 0 && !string.IsNullOrWhiteSpace(emptyFallbackText))
        {
            stack.Children.Add(new TextBlock
            {
                Text = emptyFallbackText,
                FontSize = 11.5,
                Foreground = secondary
            });
            return;
        }

        foreach (var r in rows)
        {
            if (r.HasDividerAbove)
            {
                stack.Children.Add(new Border
                {
                    Height = 1,
                    Background = divider,
                    Margin = new Thickness(0, 2, 0, 2)
                });
            }

            bool active = !string.IsNullOrEmpty(focusedKey) && string.Equals(focusedKey, r.Key, StringComparison.Ordinal);
            var rowGrid = new Grid { ColumnSpacing = 10, Padding = new Thickness(4, 1.5, 4, 1.5) };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var swatch = new Border
            {
                Width = 8,
                Height = 8,
                CornerRadius = new CornerRadius(4),
                Background = new SolidColorBrush(r.Color),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(swatch, 0);
            rowGrid.Children.Add(swatch);

            var nameText = new TextBlock
            {
                Text = r.Name,
                FontSize = 11.5,
                FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(nameText, 1);
            rowGrid.Children.Add(nameText);

            var valText = new TextBlock
            {
                Text = r.ValueText,
                FontSize = 11.5,
                FontWeight = FontWeights.Medium,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(valText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(valText, 2);
            rowGrid.Children.Add(valText);

            if (active)
            {
                Color accent = HostUiHelpers.GetHostConsumerColor(theme);
                stack.Children.Add(new Border
                {
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(Color.FromArgb(36, accent.R, accent.G, accent.B)),
                    Child = rowGrid
                });
            }
            else
            {
                stack.Children.Add(rowGrid);
            }
        }
    }

    internal static LegendChipHandle CreateLegendChipHandle(
        ElementTheme theme,
        LegendItemData item,
        Action<string?> onHoverChanged,
        Action<string> onSelected)
    {
        Brush primary = ThemeHelper.ThemeBrush(theme, "HostOverviewPrimaryBrush");
        Brush secondary = ThemeHelper.ThemeBrush(theme, "HostOverviewSecondaryBrush");

        bool hasReadout = item.ReadoutText != null;
        bool hasInfoBadge = !string.IsNullOrWhiteSpace(item.InfoTooltipText);

        var row = new Grid { ColumnSpacing = 7 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        if (hasReadout)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        if (hasInfoBadge)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var swatch = new Border
        {
            Width = 3,
            Height = 14,
            CornerRadius = new CornerRadius(1.5),
            Background = new SolidColorBrush(item.Color),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(swatch, 0);
        row.Children.Add(swatch);

        var nameText = new TextBlock
        {
            Text = item.Name,
            FontSize = 12,
            Foreground = primary,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(nameText, 1);
        row.Children.Add(nameText);

        TextBlock? readoutText = null;
        if (hasReadout)
        {
            readoutText = new TextBlock
            {
                Text = item.ReadoutText,
                FontSize = 11.5,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(readoutText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(readoutText, 2);
            row.Children.Add(readoutText);
        }

        Border? infoBadge = null;
        FontIcon? infoIcon = null;
        if (hasInfoBadge)
        {
            infoIcon = new FontIcon
            {
                Glyph = "\uE946",
                FontSize = 11,
                Foreground = secondary
            };
            infoBadge = new Border
            {
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 3, 4, 3),
                Margin = new Thickness(0, -3, -3, -3),
                Background = new SolidColorBrush(Colors.Transparent),
                VerticalAlignment = VerticalAlignment.Center,
                Child = infoIcon
            };
            infoBadge.PointerEntered += (_, _) =>
            {
                bool isLight = infoBadge.ActualTheme == ElementTheme.Light;
                infoBadge.Background = new SolidColorBrush(isLight
                    ? Color.FromArgb(0x14, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
                if (infoIcon != null)
                    infoIcon.Foreground = ThemeHelper.ThemeBrush(infoBadge.ActualTheme, "HostOverviewPrimaryBrush");
            };
            infoBadge.PointerExited += (_, _) =>
            {
                infoBadge.Background = new SolidColorBrush(Colors.Transparent);
                if (infoIcon != null)
                    infoIcon.Foreground = ThemeHelper.ThemeBrush(infoBadge.ActualTheme, "HostOverviewSecondaryBrush");
            };
            ToolTipService.SetToolTip(infoBadge, new TextBlock
            {
                Text = item.InfoTooltipText,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 360,
                FontSize = 12
            });
            Grid.SetColumn(infoBadge, hasReadout ? 3 : 2);
            row.Children.Add(infoBadge);
        }

        UIElement chipContent = row;
        Border? wellBorder = null;
        var tagBorders = new List<Border>();
        var tagTexts = new List<TextBlock>();
        bool hasGroupTags = item.GroupTags is { Count: > 0 };
        if (hasGroupTags)
        {
            var wellStack = new StackPanel { Spacing = 3.5 };
            foreach (string tag in item.GroupTags!)
            {
                var tagText = new TextBlock
                {
                    Text = tag,
                    FontSize = 11.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = secondary,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                var tagBorder = new Border
                {
                    CornerRadius = new CornerRadius(4),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(7, 3.5, 7, 3.5),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    IsHitTestVisible = false,
                    Child = tagText
                };
                wellStack.Children.Add(tagBorder);
                tagBorders.Add(tagBorder);
                tagTexts.Add(tagText);
            }
            wellBorder = new Border
            {
                CornerRadius = new CornerRadius(0, 0, 6, 6),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(8, 6, 8, 8),
                Child = wellStack
            };
            var headerWrap = new Border
            {
                Padding = new Thickness(10, 8, 10, 8),
                Child = row
            };
            var grouped = new StackPanel { Spacing = 0 };
            grouped.Children.Add(headerWrap);
            grouped.Children.Add(wellBorder);
            chipContent = grouped;
        }

        var borderBtn = new Border
        {
            CornerRadius = new CornerRadius(hasGroupTags ? 6 : 4),
            BorderThickness = new Thickness(1),
            MinHeight = 32,
            Padding = hasGroupTags ? new Thickness(0) : new Thickness(10, 5, 10, 5),
            Child = chipContent
        };
        if (!string.IsNullOrWhiteSpace(item.TooltipText))
            ToolTipService.SetToolTip(borderBtn, new TextBlock
            {
                Text = item.TooltipText,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 240,
                FontSize = 12
            });

        string capturedKey = item.Key;
        borderBtn.PointerEntered += (_, _) => onHoverChanged(capturedKey);
        borderBtn.PointerExited += (_, _) => onHoverChanged(null);
        borderBtn.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(borderBtn).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            onSelected(capturedKey);
        };

        return new LegendChipHandle
        {
            Key = item.Key,
            Color = item.Color,
            IsPinned = item.IsPinned,
            Root = borderBtn,
            NameText = nameText,
            ReadoutText = readoutText,
            WellBorder = wellBorder,
            InfoBadge = infoBadge,
            InfoIcon = infoIcon,
            GroupTagBorders = tagBorders,
            GroupTagTexts = tagTexts
        };
    }

    internal static void UpdateLegendChipVisual(
        ElementTheme theme,
        LegendChipHandle chip,
        string? selectedKey,
        string? hoveredKey,
        string? readoutOverride = null,
        string? tooltipOverride = null)
    {
        string? activeKey = hoveredKey ?? selectedKey;
        bool hasAnyFocus = !string.IsNullOrEmpty(activeKey);
        bool isSelected = string.Equals(selectedKey, chip.Key, StringComparison.Ordinal);
        bool isHovered = string.Equals(hoveredKey, chip.Key, StringComparison.Ordinal);
        bool isFocused = isSelected || isHovered;
        bool isDimmed = hasAnyFocus && !string.Equals(activeKey, chip.Key, StringComparison.Ordinal) && !isSelected;
        bool isLight = theme == ElementTheme.Light;

        chip.Root.Background = isSelected
            ? new SolidColorBrush(Color.FromArgb(0x28, chip.Color.R, chip.Color.G, chip.Color.B))
            : ThemeHelper.ThemeBrush(theme, isHovered ? "HostOverviewHoverBrush" : "HostOverviewChipBrush");
        chip.Root.BorderBrush = isSelected ? new SolidColorBrush(chip.Color)
            : ThemeHelper.ThemeBrush(theme, isHovered ? "HostOverviewHoverStrokeBrush" : "HostOverviewStrokeBrush");
        chip.Root.Opacity = isDimmed ? 0.44 : 1;
        chip.NameText.FontWeight = isFocused ? FontWeights.SemiBold : FontWeights.Normal;
        if (chip.WellBorder != null)
        {
            chip.WellBorder.Background = new SolidColorBrush(isLight
                ? Color.FromArgb(isFocused ? (byte)0x12 : (byte)0x0C, 0x00, 0x00, 0x00)
                : Color.FromArgb(isFocused ? (byte)0x30 : (byte)0x3D, 0x00, 0x00, 0x00));
            chip.WellBorder.BorderBrush = new SolidColorBrush(isSelected
                ? Color.FromArgb(0x55, chip.Color.R, chip.Color.G, chip.Color.B)
                : isLight
                    ? Color.FromArgb(0x12, 0x00, 0x00, 0x00)
                    : Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
        }
        if (chip.GroupTagBorders.Count > 0)
        {
            Brush tagBg = new SolidColorBrush(isLight
                ? Color.FromArgb(isFocused ? (byte)0xDC : (byte)0xB8, 0xFF, 0xFF, 0xFF)
                : Color.FromArgb(isFocused ? (byte)0x16 : (byte)0x0D, 0xFF, 0xFF, 0xFF));
            Brush tagBorder = new SolidColorBrush(isLight
                ? Color.FromArgb(isFocused ? (byte)0x1C : (byte)0x12, 0x00, 0x00, 0x00)
                : Color.FromArgb(isFocused ? (byte)0x20 : (byte)0x10, 0xFF, 0xFF, 0xFF));
            Brush tagFg = ThemeHelper.ThemeBrush(theme, isFocused ? "HostOverviewPrimaryBrush" : "HostOverviewSecondaryBrush");
            for (int i = 0; i < chip.GroupTagBorders.Count; i++)
            {
                chip.GroupTagBorders[i].Background = tagBg;
                chip.GroupTagBorders[i].BorderBrush = tagBorder;
                chip.GroupTagTexts[i].Foreground = tagFg;
            }
        }
        if (chip.InfoIcon != null)
        {
            chip.InfoIcon.Foreground = ThemeHelper.ThemeBrush(
                theme,
                isFocused ? "HostOverviewPrimaryBrush" : "HostOverviewSecondaryBrush");
        }

        if (chip.ReadoutText != null && readoutOverride != null)
            chip.ReadoutText.Text = readoutOverride;
        if (!string.IsNullOrWhiteSpace(tooltipOverride))
            ToolTipService.SetToolTip(chip.Root, new TextBlock
            {
                Text = tooltipOverride,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 240,
                FontSize = 12
            });
    }

    internal static double HeroBarHeight(double viewport, int count)
    {
        bool compact = count >= 3;
        if (!double.IsFinite(viewport) || viewport <= 0) return compact ? 88 : 124;
        // Leave room for the icon header, card padding and inter-card gaps.
        return Math.Clamp(Math.Round(viewport / (compact ? 4 : 3) - 64), compact ? 68 : 96, compact ? 104 : 152);
    }

    internal static PooledSegmentedBar CreateHeroBar(double viewport, int count) =>
        new(HeroBarHeight(viewport, count), new CornerRadius(7), new Thickness(3), 2, 4);

    internal static Border CreateSectionCard(ElementTheme theme, UIElement content)
    {
        return new Border
        {
            Background = ThemeHelper.ThemeBrush(theme, "HostOverviewCardBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(theme, "HostOverviewStrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 14, 18, 14),
            Child = content
        };
    }

    internal static Border CreateIconBox(ElementTheme theme, string glyph, double rotateAngle = 0)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 15,
            Foreground = ThemeHelper.ThemeBrush(theme, "HostTopologyIconBrush")
        };
        if (Math.Abs(rotateAngle) > 0.1)
        {
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = new RotateTransform { Angle = rotateAngle };
        }
        return CreateIconBox(theme, icon);
    }

    internal static Border CreateNpuIconBox(ElementTheme theme)
        => CreateIconBox(theme, AppVectorIcons.CreateNpuIcon(16, ThemeHelper.ThemeBrush(theme, "HostTopologyIconBrush")));

    internal static Border CreateIconBox(ElementTheme theme, UIElement icon) => new()
    {
        Width = 30,
        Height = 30,
        CornerRadius = new CornerRadius(6),
        Background = ThemeHelper.ThemeBrush(theme, "HostTopologyIconPlateBrush"),
        BorderBrush = ThemeHelper.ThemeBrush(theme, "HostTopologyIconStrokeBrush"),
        BorderThickness = new Thickness(1),
        VerticalAlignment = VerticalAlignment.Center,
        Child = icon
    };

    internal static string FormatStorageSizeGb(double gb)
    {
        if (gb >= 1000)
        {
            double tb = gb / 1024.0;
            return $"{tb:0.#} TB";
        }
        return $"{Math.Max(0, gb):0.0} GB";
    }

    internal static string FormatStoragePairReading(double leftGb, double rightGb)
    {
        bool bothTb = leftGb >= 1000 && rightGb >= 1000;
        if (bothTb)
            return $"{leftGb / 1024.0:0.#} / {rightGb / 1024.0:0.#} TB";
        if (rightGb >= 1000)
            return $"{leftGb:0.0} GB / {rightGb / 1024.0:0.#} TB";
        return $"{leftGb:0.0} / {rightGb:0.0} GB";
    }
}
