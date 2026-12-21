using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Windows.Foundation;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmBootSettingsView : VmSettingsView
{
    private readonly Border rowsHost = new() { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    private readonly StackPanel rowsPanel = new() { Spacing = 10, Margin = new Thickness(0, 4, 0, 24) };
    private readonly List<BootEntry> entries = [];
    private readonly List<RowVisual> rows = [];
    private bool canEdit;
    private string? selectedKey;
    private Border? hoveredCard;

    private Border? dragCard;
    private int dragIndex = -1;
    private int currentTarget = -1;
    private double dragStartY;
    private double dragStride = 62;
    private bool isDragging;

    protected override bool HasPendingEdits => isDragging || dragCard != null;
    protected override bool CanRevalidateOnFocus => !HasPendingEdits;

    public VmBootSettingsView(Guid vmId) : base(vmId)
    {
        rowsHost.Child = rowsPanel;
        SetBody(rowsHost);
        Loaded += (_, _) =>
        {
            if (entries.Count > 0 && selectedKey is null)
            {
                EnsureSelectedKey();
                ApplySelectionVisuals();
            }
        };
        Unloaded += (_, _) =>
        {
            if (dragCard != null) AbortDrag(dragCard);
            selectedKey = null;
            hoveredCard = null;
        };
    }

    private void EnsureSelectedKey()
    {
        if (entries.Count == 0)
        {
            selectedKey = null;
            return;
        }
        if (selectedKey != null && entries.Any(e => string.Equals(e.Key, selectedKey, StringComparison.Ordinal)))
            return;
        selectedKey = entries[0].Key;
    }

    private bool IsSelected(BootEntry entry) =>
        string.Equals(entry.Key, selectedKey, StringComparison.Ordinal);

    private void SelectEntry(BootEntry entry)
    {
        if (string.Equals(selectedKey, entry.Key, StringComparison.Ordinal)) return;
        selectedKey = entry.Key;
        ApplySelectionVisuals();
    }

    private void ApplySelectionVisuals()
    {
        var defaultBg = Brush("ControlFillColorDefaultBrush");
        var primaryBg = Brush("ControlFillColorSecondaryBrush");
        var primaryHoverBg = Brush("ControlFillColorTertiaryBrush");
        foreach (var row in rows)
        {
            bool isSelected = IsSelected(row.Entry);
            row.Indicator.Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed;
            row.NameRun.FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium;
            if (dragCard == row.Card && isDragging) continue;
            bool isHovered = canEdit && (dragCard == null || dragCard == row.Card) && ReferenceEquals(hoveredCard, row.Card);
            row.Card.Background = isSelected
                ? (isHovered ? primaryHoverBg : primaryBg)
                : (isHovered ? primaryBg : defaultBg);
        }
    }

    private void RenderRows()
    {
        EnsureSelectedKey();
        dragCard = null;
        isDragging = false;
        hoveredCard = null;
        rowsPanel.Children.Clear();
        rows.Clear();

        var defaultBg = Brush("ControlFillColorDefaultBrush");
        var primaryBg = Brush("ControlFillColorSecondaryBrush");
        var borderDefault = Brush("CardStrokeColorDefaultBrush");
        var accentBrush = Brush("VmAccentBrush");
        var secondaryText = Brush("TextFillColorSecondaryBrush");
        var iconFont = AppFonts.SegoeFluent;

        for (int i = 0; i < entries.Count; i++)
        {
            int index = i;
            var entry = entries[i];
            bool isSelected = IsSelected(entry);

            var innerGrid = new Grid
            {
                Padding = new Thickness(18, 15, 18, 15),
                ColumnSpacing = 14
            };
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            innerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var leadingIcon = new FontIcon
            {
                Glyph = entry.Glyph,
                FontFamily = iconFont,
                FontSize = 18,
                VerticalAlignment = VerticalAlignment.Center
            };
            innerGrid.Children.Add(leadingIcon);

            var textBlock = new TextBlock
            {
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            var nameRun = new Run
            {
                Text = entry.Name,
                FontSize = 14.5,
                FontWeight = isSelected ? FontWeights.SemiBold : FontWeights.Medium
            };
            textBlock.Inlines.Add(nameRun);
            if (!string.IsNullOrWhiteSpace(entry.Description))
            {
                textBlock.Inlines.Add(new Run { Text = "   ", FontSize = 14.5 });
                textBlock.Inlines.Add(new Run
                {
                    Text = entry.Description,
                    FontSize = 13.5,
                    Foreground = secondaryText
                });
            }
            Grid.SetColumn(textBlock, 1);
            innerGrid.Children.Add(textBlock);

            var handleIcon = new FontIcon
            {
                Glyph = "\uE700",
                FontFamily = iconFont,
                FontSize = 18,
                Foreground = secondaryText,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(handleIcon, 2);
            innerGrid.Children.Add(handleIcon);

            var indicator = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(1.5),
                Margin = new Thickness(0, 12, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = accentBrush,
                Visibility = isSelected ? Visibility.Visible : Visibility.Collapsed
            };
            var rootGrid = new Grid();
            rootGrid.Children.Add(indicator);
            rootGrid.Children.Add(innerGrid);

            var card = new Border
            {
                Background = isSelected ? primaryBg : defaultBg,
                BorderBrush = borderDefault,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                RenderTransform = new CompositeTransform(),
                RenderTransformOrigin = new Point(0.5, 0.5),
                Child = rootGrid
            };

            card.PointerEntered += (_, _) =>
            {
                hoveredCard = card;
                if (!canEdit || dragCard != null) return;
                card.Background = IsSelected(entry)
                    ? Brush("ControlFillColorTertiaryBrush")
                    : Brush("ControlFillColorSecondaryBrush");
            };
            card.PointerExited += (_, _) =>
            {
                if (ReferenceEquals(hoveredCard, card)) hoveredCard = null;
                if (dragCard == card) return;
                card.Background = IsSelected(entry)
                    ? Brush("ControlFillColorSecondaryBrush")
                    : Brush("ControlFillColorDefaultBrush");
            };
            card.PointerPressed += (_, e) =>
            {
                if (!canEdit || Updating || IsBusy || IsStopped || dragCard != null) return;
                if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
                hoveredCard = card;
                dragCard = card;
                dragIndex = index;
                currentTarget = index;
                isDragging = false;
                SelectEntry(entry);
                dragStartY = e.GetCurrentPoint(rowsPanel).Position.Y;
                dragStride = rows.Count > 1 && rows[1].Card.ActualOffset.Y > rows[0].Card.ActualOffset.Y
                    ? rows[1].Card.ActualOffset.Y - rows[0].Card.ActualOffset.Y
                    : (card.ActualHeight > 0 ? card.ActualHeight + 10 : 62);
                card.CapturePointer(e.Pointer);
                e.Handled = true;
            };
            card.PointerMoved += (_, e) =>
            {
                if (dragCard != card) return;
                double dy = e.GetCurrentPoint(rowsPanel).Position.Y - dragStartY;
                if (!isDragging)
                {
                    if (Math.Abs(dy) < 5) return;
                    isDragging = true;
                    Canvas.SetZIndex(card, 30);
                    card.Background = Brush("ControlFillColorTertiaryBrush");
                    card.BorderBrush = Brush("VmAccentBrush");
                    if (card.RenderTransform is CompositeTransform dt)
                    {
                        dt.ScaleX = 1.012;
                        dt.ScaleY = 1.012;
                    }
                }

                double minDy = -dragIndex * dragStride - 10;
                double maxDy = (rows.Count - 1 - dragIndex) * dragStride + 10;
                double clampedDy = Math.Clamp(dy, minDy, maxDy);
                if (card.RenderTransform is CompositeTransform dragTransform)
                    dragTransform.TranslateY = clampedDy;

                int target = Math.Clamp(dragIndex + (int)Math.Round(clampedDy / dragStride), 0, rows.Count - 1);
                if (target != currentTarget)
                {
                    currentTarget = target;
                    UpdateSiblingOffsets();
                }
                e.Handled = true;
            };
            card.PointerReleased += async (_, e) => await UiEvent.RunAsync(async () =>
            {
                if (dragCard != card) return;
                int from = dragIndex;
                int to = currentTarget;
                bool movedByDrag = isDragging;
                var pos = e.GetCurrentPoint(card).Position;
                hoveredCard = pos.X >= 0 && pos.Y >= 0 && pos.X <= card.ActualWidth && pos.Y <= card.ActualHeight ? card : null;
                dragCard = null;
                isDragging = false;
                ResetRowTransforms();
                card.ReleasePointerCapture(e.Pointer);
                e.Handled = true;

                if (!movedByDrag || to == from || from < 0 || from >= entries.Count || to < 0 || to >= entries.Count)
                    return;

                var previous = entries.ToList();
                var moved = entries[from];
                entries.RemoveAt(from);
                entries.Insert(to, moved);
                selectedKey = moved.Key;
                RenderRows();
                await SubmitOrderAsync(previous);
            });
            card.PointerCanceled += (_, _) => AbortDrag(card);
            card.PointerCaptureLost += (_, _) => AbortDrag(card);

            rows.Add(new RowVisual(entry, card, indicator, nameRun));
            rowsPanel.Children.Add(card);
        }

        rowsPanel.Opacity = canEdit ? 1.0 : 0.6;
        rowsPanel.IsHitTestVisible = canEdit;
    }

    private void UpdateSiblingOffsets()
    {
        for (int i = 0; i < rows.Count; i++)
        {
            if (i == dragIndex) continue;
            double shift = 0;
            if (dragIndex < currentTarget && i > dragIndex && i <= currentTarget)
                shift = -dragStride;
            else if (dragIndex > currentTarget && i >= currentTarget && i < dragIndex)
                shift = dragStride;
            if (rows[i].Card.RenderTransform is CompositeTransform transform)
                transform.TranslateY = shift;
        }
    }

    private void ResetRowTransforms()
    {
        var borderDefault = Brush("CardStrokeColorDefaultBrush");
        for (int i = 0; i < rows.Count; i++)
        {
            var card = rows[i].Card;
            Canvas.SetZIndex(card, 0);
            card.BorderBrush = borderDefault;
            if (card.RenderTransform is CompositeTransform transform)
            {
                transform.TranslateY = 0;
                transform.ScaleX = 1;
                transform.ScaleY = 1;
            }
        }
        ApplySelectionVisuals();
    }

    private void AbortDrag(Border card)
    {
        if (dragCard != card) return;
        dragCard = null;
        isDragging = false;
        ResetRowTransforms();
    }

    private Task SubmitOrderAsync(List<BootEntry> previous)
    {
        var order = entries.Select(e => e.Item).ToList();
        return RunAsync(async () =>
        {
            BackendResult result;
            try
            {
                result = await AppBackend.Current.Settings.SetBootOrderAsync(VmId, order);
            }
            catch
            {
                RestoreEntries(previous);
                throw;
            }
            if (!result.Success) RestoreEntries(previous);
            else NotifyChanged();
            await ReloadAfterWriteAsync(result);
        });
    }

    private void RestoreEntries(List<BootEntry> previous)
    {
        if (IsStopped) return;
        entries.Clear();
        entries.AddRange(previous);
        RenderRows();
    }

    protected override async Task LoadAsync()
    {
        var contextTask = ReadContextAsync();
        var orderTask = AppBackend.Current.Settings.GetBootOrderAsync(VmId);
        await Task.WhenAll(contextTask, orderTask).WaitAsync(CancellationToken);
        var context = await contextTask;
        var result = await orderTask;
        if (!result.HasData) throw new BackendOperationException(BackendResult.FromFailure(result));
        if (IsStopped) return;
        Updating = true;
        try
        {
            entries.Clear();
            var seen = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var item in result.Data!)
                entries.Add(new BootEntry(item, BuildEntryKey(item, seen)));
            EnsureSelectedKey();
            var condition = AppBackend.Current.Settings.GetBootOrderModificationCondition(context.Generation, context.State);
            canEdit = condition.CanModify;
            RenderRows();
            ToolTipService.SetToolTip(rowsPanel, null);
            ToolTipService.SetToolTip(rowsHost, canEdit ? null : CoreMessageResolver.ResolveConditionReason(condition));
        }
        finally { Updating = false; }
    }

    private static string BuildEntryKey(BootOrderItem item, Dictionary<string, int> seen)
    {
        string raw = !string.IsNullOrEmpty(item.FwPath)
            ? $"fw:{item.FwPath}"
            : item.Reference != null
                ? $"ref:{item.Reference}"
                : $"meta:{(int)item.Kind}|{item.Name}|{item.Description}";
        int occ = seen.GetValueOrDefault(raw);
        seen[raw] = occ + 1;
        return $"{raw}#{occ}";
    }

    private sealed class RowVisual(BootEntry entry, Border card, Border indicator, Run nameRun)
    {
        public BootEntry Entry { get; } = entry;
        public Border Card { get; } = card;
        public Border Indicator { get; } = indicator;
        public Run NameRun { get; } = nameRun;
    }

    private sealed class BootEntry(BootOrderItem item, string key)
    {
        public BootOrderItem Item { get; } = item;
        public string Key { get; } = key;
        public string Name => Item.Name;
        public string Description => Item.Description;
        public string Glyph => Item.Kind switch
        {
            BootDeviceKind.Floppy => "\uE74E",
            BootDeviceKind.OpticalDrive => "\uE958",
            BootDeviceKind.HardDisk => "\uEDA2",
            BootDeviceKind.Network => "\uE774",
            BootDeviceKind.FirmwareFile => "\uE74C",
            BootDeviceKind.Firmware => "\uE713",
            _ => "\uE9CE"
        };
    }
}
