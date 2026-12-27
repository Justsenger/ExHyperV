using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using static ExHyperV.App.UI.Pages.Host.HostTelemetryBarHelpers;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostStorageOverviewView : UserControl
{
    private const double BytesPerGiB = 1073741824.0;

    private sealed record VmDiskUsageModel(
        string Key,
        string Name,
        Color Color,
        double ActualGb,
        double ReadBps,
        double WriteBps,
        bool IsPassthrough);

    private sealed record DiskCardModel(
        int DiskNumber,
        string Title,
        string FriendlyName,
        bool IsOfflineEmpty,
        bool IsPassthrough,
        double SizeGb,
        double HostGb,
        double ActualUsedGb,
        double FreeGb,
        double ReadBps,
        double WriteBps,
        IReadOnlyList<VmDiskUsageModel> Vms);

    private sealed record StorageLegendEntry(
        string Key,
        string Name,
        Color Color,
        double ActualGb,
        double ReadBps,
        double WriteBps,
        bool IsHost);

    private sealed class DiskCardVisual
    {
        public required int DiskNumber { get; init; }
        public required Border SectionCard { get; init; }
        public required TextBlock ReadingText { get; init; }
        public required TextBlock SubText { get; init; }
        public PooledSegmentedBar? Bar { get; init; }
    }

    private readonly Grid root = new() { ColumnSpacing = 14, RowSpacing = 12 };
    private readonly ScrollViewer stageScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly StackPanel stageStack = new() { Spacing = 12, Background = new SolidColorBrush(Colors.Transparent) };
    private readonly Border legendBox = new()
    {
        Width = 186,
        BorderThickness = new Thickness(1, 0, 0, 0),
        Padding = new Thickness(12, 0, 0, 0)
    };
    private readonly Grid legendContainer = new() { RowSpacing = 8 };
    private readonly Border hostPinBox = new()
    {
        BorderThickness = new Thickness(0, 0, 0, 1),
        Padding = new Thickness(0, 0, 0, 8)
    };
    private readonly StackPanel hostPinStack = new() { Spacing = 6 };
    private readonly ScrollViewer legendScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly StackPanel legendVmStack = new() { Spacing = 8 };
    private readonly Grid legendGrid = new() { ColumnSpacing = 6, RowSpacing = 6, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock emptyVmNote = new()
    {
        FontSize = 11.5,
        TextWrapping = TextWrapping.Wrap,
        Visibility = Visibility.Collapsed
    };
    private readonly List<LegendChipHandle> legendChips = [];
    private readonly List<DiskCardVisual> cardVisuals = [];

    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private readonly Dictionary<string, int> nameColorSlots = new(StringComparer.OrdinalIgnoreCase);
    private int nextColorSlot;

    private HostInventorySnapshot? inventory;
    private HostLiveSample? lastSample;
    private IReadOnlyList<DiskCardModel> currentCards = [];
    private IReadOnlyList<StorageLegendEntry> currentLegend = [];

    private bool isNarrowStacked;
    private int lastLegendColumns = -1;
    private string lastStructSignature = string.Empty;
    private string lastLegendSignature = string.Empty;
    private string? hoveredKey;
    private string? selectedKey;

    public HostStorageOverviewView()
    {
        stageScroll.Content = stageStack;
        stageScroll.AttachScrollbarClearance(stageStack, bottomSpacing: 0);

        hostPinBox.Child = hostPinStack;
        legendVmStack.Children.Add(legendGrid);
        legendVmStack.Children.Add(emptyVmNote);
        legendScroll.Content = legendVmStack;
        legendScroll.AttachScrollbarClearance(legendVmStack, bottomSpacing: 0);

        legendContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        legendContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(hostPinBox, 0);
        Grid.SetRow(legendScroll, 1);
        legendContainer.Children.Add(hostPinBox);
        legendContainer.Children.Add(legendScroll);
        legendBox.Child = legendContainer;

        root.Children.Add(stageScroll);
        root.Children.Add(legendBox);

        stageStack.PointerPressed += (_, e) =>
        {
            if (selectedKey == null) return;
            if (!e.GetCurrentPoint(stageStack).Properties.IsLeftButtonPressed) return;
            selectedKey = null;
            UpdateLegendVisuals();
            UpdateLiveValues();
        };

        ApplyOuterPlacement(force: true);
        Content = root;
        stageScroll.SizeChanged += (_, args) =>
        {
            double height = HeroBarHeight(args.NewSize.Height, cardVisuals.Count(v => v.Bar != null));
            foreach (var disk in cardVisuals) disk.Bar?.SetHeight(height);
        };
        root.SizeChanged += (_, _) => ApplyOuterPlacement(force: false);
        ActualThemeChanged += (_, _) => Render(forceTree: true);
    }

    public void UpdateTelemetry(HostInventorySnapshot? snapshot, HostLiveSample? sample)
    {
        bool invChanged = snapshot != null && !ReferenceEquals(inventory, snapshot);
        if (snapshot != null) inventory = snapshot;
        if (sample != null) lastSample = sample;
        Render(forceTree: invChanged);
    }

    public void RefreshTheme() => Render(forceTree: true);

    private void ApplyOuterPlacement(bool force)
    {
        double w = root.ActualWidth;
        bool narrow = w > 0 && w < 700;
        if (!force && narrow == isNarrowStacked && root.ColumnDefinitions.Count > 0) return;
        isNarrowStacked = narrow;

        root.ColumnDefinitions.Clear();
        root.RowDefinitions.Clear();

        if (narrow)
        {
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(stageScroll, 0);
            Grid.SetColumn(stageScroll, 0);
            legendBox.Width = double.NaN;
            legendBox.MaxHeight = 160;
            legendBox.BorderThickness = new Thickness(0, 1, 0, 0);
            legendBox.Padding = new Thickness(0, 10, 0, 0);
            legendScroll.MaxHeight = 112;
            Grid.SetRow(legendBox, 1);
            Grid.SetColumn(legendBox, 0);
        }
        else
        {
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(stageScroll, 0);
            Grid.SetColumn(stageScroll, 0);
            legendBox.Width = 186;
            legendBox.MaxHeight = double.PositiveInfinity;
            legendBox.BorderThickness = new Thickness(1, 0, 0, 0);
            legendBox.Padding = new Thickness(12, 0, 0, 0);
            legendScroll.MaxHeight = double.PositiveInfinity;
            Grid.SetRow(legendBox, 0);
            Grid.SetColumn(legendBox, 1);
        }

        lastLegendColumns = -1;
        ArrangeLegendColumns();
    }

    private void Render(bool forceTree)
    {
        Color hostColor = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        var disks = inventory?.Disks is { Count: > 0 } rawDisks
            ? rawDisks.OrderBy(d => d.Number).ToList()
            : [];

        if (disks.Count == 0)
        {
            stageStack.Children.Clear();
            cardVisuals.Clear();
            currentCards = [];
            currentLegend = [];
            lastStructSignature = string.Empty;
            lastLegendSignature = string.Empty;
            stageStack.Children.Add(CreateSectionCard(ActualTheme, new TextBlock
            {
                Text = L10n.Get("Host_Storage_NoPhysical"),
                FontSize = 13,
                Foreground = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush")
            }));
            RebuildLegendSidebar();
            return;
        }

        var vmDiskEntries = lastSample?.VmStorageDisks ?? [];
        var diskActs = lastSample?.Disks;

        var cards = new List<DiskCardModel>(disks.Count);
        var vmLegendMap = new Dictionary<string, (string Name, Color Color, double ActualGb, double ReadBps, double WriteBps)>(StringComparer.Ordinal);
        double hostActualTotal = 0;
        double hostReadTotal = 0;
        double hostWriteTotal = 0;

        foreach (var d in disks)
        {
            double sizeGb = d.SizeBytes > 0 ? d.SizeBytes / BytesPerGiB : Math.Max(0.1, d.SizeGiB);
            var perVm = new Dictionary<string, (string Name, Color Color, double ActualGb, double ReadBps, double WriteBps, bool IsPassthrough)>(StringComparer.Ordinal);
            double vmVirtualActualGb = 0;

            foreach (var entry in vmDiskEntries)
            {
                if (entry.DiskNumber != d.Number) continue;
                double actual = entry.IsPhysical
                    ? (entry.ActualSizeBytes is { } pa && pa > 0 ? pa / BytesPerGiB : sizeGb)
                    : (entry.ActualSizeBytes is { } a && a > 0 ? a / BytesPerGiB : 0);
                if (!entry.IsPhysical) vmVirtualActualGb += actual;

                string vmKey = entry.VmId != Guid.Empty ? $"vm:{entry.VmId:N}" : $"vm:{entry.Name}";
                Color col = GetVmColor(entry.VmId, entry.Name);
                double rBps = entry.ReadBytesPerSec ?? 0;
                double wBps = entry.WriteBytesPerSec ?? 0;

                if (!perVm.TryGetValue(vmKey, out var cur))
                {
                    perVm[vmKey] = (entry.Name, col, actual, rBps, wBps, entry.IsPhysical);
                }
                else
                {
                    perVm[vmKey] = (cur.Name, cur.Color, cur.ActualGb + actual, cur.ReadBps + rBps, cur.WriteBps + wBps, cur.IsPassthrough || entry.IsPhysical);
                }

                if (!vmLegendMap.TryGetValue(vmKey, out var leg))
                {
                    vmLegendMap[vmKey] = (entry.Name, col, actual, rBps, wBps);
                }
                else
                {
                    vmLegendMap[vmKey] = (leg.Name, leg.Color, leg.ActualGb + actual, leg.ReadBps + rBps, leg.WriteBps + wBps);
                }
            }

            var vmList = perVm
                .Select(kv => new VmDiskUsageModel(kv.Key, kv.Value.Name, kv.Value.Color, kv.Value.ActualGb, kv.Value.ReadBps, kv.Value.WriteBps, kv.Value.IsPassthrough))
                .OrderByDescending(v => v.ActualGb)
                .ToList();

            bool isOfflineEmpty = d.IsOffline == true && vmList.Count == 0;
            HostDiskActivity? dAct = null;
            diskActs?.TryGetValue(d.Number, out dAct);

            double totalReadBps = Math.Max(dAct?.ReadBytesPerSec ?? 0, vmList.Sum(v => v.ReadBps));
            double totalWriteBps = Math.Max(dAct?.WriteBytesPerSec ?? 0, vmList.Sum(v => v.WriteBps));

            if (isOfflineEmpty)
            {
                cards.Add(new DiskCardModel(
                    d.Number,
                    L10n.Format("Host_Disk_Title", d.Number),
                    d.FriendlyName,
                    true,
                    false,
                    sizeGb,
                    0, 0, sizeGb,
                    0, 0,
                    vmList));
                continue;
            }

            bool isPassthrough = vmList.Any(v => v.IsPassthrough) || (d.IsOffline == true && vmList.Count > 0);
            double reportedUsedGb = d.UsedBytes is { } ub ? ub / BytesPerGiB : vmList.Sum(v => v.ActualGb);
            double hostGb = (d.IsOffline == true && !d.UsedBytes.HasValue) ? 0 : Math.Max(0, reportedUsedGb - vmVirtualActualGb);
            double actualUsedGb = Math.Min(sizeGb, hostGb + vmList.Sum(v => v.ActualGb));
            double freeGb = Math.Max(0, sizeGb - actualUsedGb);

            hostActualTotal += hostGb;
            hostReadTotal += Math.Max(0, totalReadBps - vmList.Sum(v => v.ReadBps));
            hostWriteTotal += Math.Max(0, totalWriteBps - vmList.Sum(v => v.WriteBps));

            cards.Add(new DiskCardModel(
                d.Number,
                L10n.Format("Host_Disk_Title", d.Number),
                d.FriendlyName,
                false,
                isPassthrough,
                sizeGb,
                hostGb,
                actualUsedGb,
                freeGb,
                totalReadBps,
                totalWriteBps,
                vmList));
        }

        currentCards = cards;
        var nextLegend = new List<StorageLegendEntry>
        {
            new(HostKey, L10n.Get("Host_Cpu_HostOwner"), hostColor, hostActualTotal, hostReadTotal, hostWriteTotal, true)
        };
        foreach (var kv in vmLegendMap.OrderByDescending(k => k.Value.ActualGb))
            nextLegend.Add(new StorageLegendEntry(kv.Key, kv.Value.Name, kv.Value.Color, kv.Value.ActualGb, kv.Value.ReadBps, kv.Value.WriteBps, false));
        currentLegend = nextLegend;

        var validKeys = nextLegend.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (selectedKey != null && !validKeys.Contains(selectedKey)) selectedKey = null;
        if (hoveredKey != null && !validKeys.Contains(hoveredKey)) hoveredKey = null;

        string sig = string.Join("|", cards.Select(c => $"{c.DiskNumber}:{c.FriendlyName}:{c.IsOfflineEmpty}"));
        if (forceTree || !string.Equals(sig, lastStructSignature, StringComparison.Ordinal))
        {
            BuildCardTree(cards);
            lastStructSignature = sig;
        }

        string legendSig = string.Join("|", nextLegend.Select(x => $"{x.Key}:{x.Name}:{x.IsHost}"));
        if (forceTree || !string.Equals(legendSig, lastLegendSignature, StringComparison.Ordinal))
        {
            RebuildLegendSidebar();
            lastLegendSignature = legendSig;
        }

        UpdateLegendVisuals();
        UpdateLiveValues();
    }

    private void BuildCardTree(IReadOnlyList<DiskCardModel> cards)
    {
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush");
        Brush secondary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush");

        stageStack.Children.Clear();
        cardVisuals.Clear();

        int onlineCount = cards.Count(c => !c.IsOfflineEmpty);
        foreach (var card in cards)
        {
            var body = new StackPanel { Spacing = 10 };

            var head = new Grid { ColumnSpacing = 10 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = CreateIconBox(ActualTheme, "\uEDA2");
            Grid.SetColumn(iconBox, 0);
            head.Children.Add(iconBox);

            var titleTop = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
            titleTop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleTop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var diskLabel = new TextBlock
            {
                Text = card.Title,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(diskLabel, 0);
            titleTop.Children.Add(diskLabel);
            if (!string.IsNullOrWhiteSpace(card.FriendlyName))
            {
                var diskModel = new TextBlock
                {
                    Text = card.FriendlyName,
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(diskModel, card.FriendlyName);
                Grid.SetColumn(diskModel, 1);
                titleTop.Children.Add(diskModel);
            }
            Grid.SetColumn(titleTop, 1);
            head.Children.Add(titleTop);

            var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            var readingText = new TextBlock
            {
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(readingText, FontNumeralAlignment.Tabular);

            var subText = new TextBlock
            {
                FontSize = 11.5,
                Foreground = secondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(subText, FontNumeralAlignment.Tabular);

            rightStack.Children.Add(subText);
            rightStack.Children.Add(readingText);
            Grid.SetColumn(rightStack, 2);
            head.Children.Add(rightStack);
            body.Children.Add(head);

            PooledSegmentedBar? pooledBar = null;
            if (!card.IsOfflineEmpty)
            {
                pooledBar = CreateHeroBar(stageScroll.ActualHeight, onlineCount);
                body.Children.Add(pooledBar.Root);
            }

            var sectionCard = CreateSectionCard(ActualTheme, body);
            cardVisuals.Add(new DiskCardVisual
            {
                DiskNumber = card.DiskNumber,
                SectionCard = sectionCard,
                ReadingText = readingText,
                SubText = subText,
                Bar = pooledBar
            });
            stageStack.Children.Add(sectionCard);
        }
    }

    private void RebuildLegendSidebar()
    {
        double savedOffset = legendScroll.VerticalOffset;
        Brush divider = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStageStrokeBrush");
        Brush secondary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush");

        legendBox.BorderBrush = divider;
        hostPinBox.BorderBrush = divider;
        emptyVmNote.Foreground = secondary;

        hostPinStack.Children.Clear();
        legendGrid.Children.Clear();
        legendChips.Clear();

        foreach (var it in currentLegend)
        {
            var handle = CreateLegendChipHandle(
                ActualTheme,
                new LegendItemData(it.Key, it.Name, it.Color, null, it.Name, it.IsHost),
                OnLegendHoverChanged,
                OnConsumerSelected);

            legendChips.Add(handle);
            if (handle.IsPinned)
                hostPinStack.Children.Add(handle.Root);
            else
                legendGrid.Children.Add(handle.Root);
        }

        bool hasVmChips = legendChips.Any(c => !c.IsPinned);
        hostPinBox.BorderThickness = hasVmChips ? new Thickness(0, 0, 0, 1) : new Thickness(0);
        legendGrid.Visibility = hasVmChips ? Visibility.Visible : Visibility.Collapsed;
        emptyVmNote.Visibility = Visibility.Collapsed;

        lastLegendColumns = -1;
        ArrangeLegendColumns();
        legendScroll.ChangeView(null, savedOffset, null, disableAnimation: true);
    }

    private void UpdateLegendVisuals()
    {
        for (int i = 0; i < currentLegend.Count && i < legendChips.Count; i++)
        {
            var it = currentLegend[i];
            var chip = legendChips[i];
            string readout = FormatStorageSizeGb(it.ActualGb);
            string rateText = $"{HostUiHelpers.FormatBytesPerSec(it.ReadBps)} / {HostUiHelpers.FormatBytesPerSec(it.WriteBps)}";
            string tip = L10n.Format("Host_Storage_TipActualFmt", it.Name, readout, rateText);

            UpdateLegendChipVisual(ActualTheme, chip, selectedKey, hoveredKey, tooltipOverride: tip);
        }
    }

    private void ArrangeLegendColumns()
    {
        var vmChips = legendChips.Where(c => !c.IsPinned).Select(c => c.Root).ToList();
        int cols = isNarrowStacked ? 2 : 1;
        int rows = Math.Max(1, (int)Math.Ceiling(vmChips.Count / (double)cols));
        if (lastLegendColumns != cols || legendGrid.ColumnDefinitions.Count != cols || legendGrid.RowDefinitions.Count != rows)
        {
            legendGrid.ColumnDefinitions.Clear();
            for (int c = 0; c < cols; c++)
                legendGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            legendGrid.RowDefinitions.Clear();
            for (int r = 0; r < rows; r++)
                legendGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            lastLegendColumns = cols;
        }
        for (int i = 0; i < vmChips.Count; i++)
        {
            Grid.SetRow(vmChips[i], i / cols);
            Grid.SetColumn(vmChips[i], i % cols);
        }
    }

    private void UpdateLiveValues()
    {
        Color hostColor = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        string hostLabel = L10n.Get("Host_Cpu_HostOwner");
        string idleLabel = L10n.Get("Host_Cpu_IdleLabel");
        string? focus = hoveredKey ?? selectedKey;
        bool hasFocus = !string.IsNullOrEmpty(focus);

        for (int i = 0; i < currentCards.Count && i < cardVisuals.Count; i++)
        {
            var card = currentCards[i];
            var vis = cardVisuals[i];

            if (card.IsOfflineEmpty)
            {
                bool keepDimFocus = !hasFocus || string.Equals(focus, HostKey, StringComparison.Ordinal);
                vis.SectionCard.Opacity = keepDimFocus ? 1.0 : 0.44;
                vis.ReadingText.Text = FormatStorageSizeGb(card.SizeGb);
                vis.SubText.Text = L10n.Get("Host_Storage_OfflineSub");
                vis.SubText.Visibility = Visibility.Visible;
                continue;
            }

            var matchedVm = hasFocus && !string.Equals(focus, HostKey, StringComparison.Ordinal)
                ? card.Vms.FirstOrDefault(v => string.Equals(v.Key, focus, StringComparison.Ordinal))
                : null;
            bool matchesHost = hasFocus && string.Equals(focus, HostKey, StringComparison.Ordinal);
            bool cardHasFocus = !hasFocus || (matchesHost && card.HostGb > 0.01) || matchedVm != null;
            vis.SectionCard.Opacity = cardHasFocus ? 1.0 : 0.34;

            if (matchedVm != null)
            {
                vis.ReadingText.Text = FormatStorageSizeGb(matchedVm.ActualGb);
            }
            else if (matchesHost)
            {
                vis.ReadingText.Text = FormatStorageSizeGb(card.HostGb);
            }
            else
            {
                vis.ReadingText.Text = FormatStoragePairReading(card.ActualUsedGb, card.SizeGb);
            }

            vis.SubText.Text = string.Empty;
            vis.SubText.Visibility = Visibility.Collapsed;

            if (vis.Bar == null) continue;

            var segments = new List<SegmentData>(card.Vms.Count + 2);
            if (card.HostGb > 0.01)
                segments.Add(new SegmentData(HostKey, hostLabel, card.HostGb, hostColor));
            foreach (var vm in card.Vms)
            {
                if (vm.ActualGb <= 0.01) continue;
                segments.Add(new SegmentData(vm.Key, vm.Name, vm.ActualGb, vm.Color));
            }
            if (card.FreeGb > 0.01)
                segments.Add(new SegmentData(FreeKey, idleLabel, card.FreeGb, Colors.Transparent, IsFree: true));

            vis.Bar.Update(
                ActualTheme,
                segments,
                card.SizeGb,
                focus,
                OnLegendHoverChanged,
                OnConsumerSelected);

            var tipRows = new List<TooltipRowData>();
            if (card.HostGb > 0.01)
                tipRows.Add(new TooltipRowData(HostKey, hostLabel, FormatStorageSizeGb(card.HostGb), hostColor));
            foreach (var vm in card.Vms)
            {
                if (vm.ActualGb <= 0.01) continue;
                tipRows.Add(new TooltipRowData(vm.Key, vm.Name, FormatStorageSizeGb(vm.ActualGb), vm.Color));
            }
            tipRows.Add(new TooltipRowData(FreeKey, idleLabel, FormatStorageSizeGb(card.FreeGb), Color.FromArgb(140, 0x80, 0x88, 0x94), HasDividerAbove: true));

            vis.Bar.UpdateToolTip(
                ActualTheme,
                card.Title,
                FormatStoragePairReading(card.ActualUsedGb, card.SizeGb),
                tipRows,
                focus);
        }
    }

    private void OnLegendHoverChanged(string? key)
    {
        if (hoveredKey == key) return;
        hoveredKey = key;
        UpdateLegendVisuals();
        UpdateLiveValues();
    }

    private void OnConsumerSelected(string key)
    {
        selectedKey = string.Equals(selectedKey, key, StringComparison.Ordinal) ? null : key;
        UpdateLegendVisuals();
        UpdateLiveValues();
    }

    private Color GetVmColor(Guid vmId, string name)
    {
        if (vmId != Guid.Empty && vmColorSlots.TryGetValue(vmId, out int slot))
            return HostUiHelpers.GetVmPaletteColor(slot, ActualTheme);
        string safe = string.IsNullOrWhiteSpace(name) ? vmId.ToString("N") : name;
        if (nameColorSlots.TryGetValue(safe, out int byName))
            return HostUiHelpers.GetVmPaletteColor(byName, ActualTheme);
        slot = nextColorSlot++;
        if (vmId != Guid.Empty) vmColorSlots[vmId] = slot;
        nameColorSlots[safe] = slot;
        return HostUiHelpers.GetVmPaletteColor(slot, ActualTheme);
    }
}
