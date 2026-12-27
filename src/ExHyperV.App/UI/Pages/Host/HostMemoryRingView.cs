using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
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

internal sealed partial class HostMemoryRingView : UserControl
{
    private sealed record MemConsumer(
        string Key,
        string Name,
        double Gb,
        Color Color,
        string ModeText,
        bool IsHost,
        int PreferredNode,
        long RemotePages,
        int? PressurePct,
        long SmartPagingMiB);

    private sealed record NumaNodeCardModel(
        int NodeIdx,
        string Title,
        bool HasRemote,
        double TotalGb,
        double InUseGb,
        double FreeGb,
        IReadOnlyList<MemConsumer> Consumers);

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
    private readonly Grid legendGrid = new() { ColumnSpacing = 6, RowSpacing = 6, VerticalAlignment = VerticalAlignment.Top };
    private readonly List<LegendChipHandle> legendChips = [];

    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private readonly Dictionary<string, int> nameColorSlots = new(StringComparer.OrdinalIgnoreCase);
    private int nextColorSlot;
    private bool isNarrowStacked;
    private int lastLegendColumns = -1;

    private string memoryDisplaySpec = string.Empty;
    private HostMemoryUsage? memory;
    private IReadOnlyList<HostSystemInfoService.HostMemoryNodeUsage>? memoryNodes;
    private IReadOnlyList<VmMemoryAllocationEntry>? allocations;

    private string? hoveredKey;
    private string? selectedKey;
    private string lastStructSignature = string.Empty;
    private string lastLegendSignature = string.Empty;
    private ElementTheme? renderedTheme;

    private readonly Dictionary<int, (Border Card, TextBlock Reading, PooledSegmentedBar Bar)> nodeVisuals = new();
    private IReadOnlyList<NumaNodeCardModel> currentCards = [];
    private IReadOnlyList<(string Key, string Name, Color Color, double Gb, List<int> NodeIndices, bool IsHost, string ExtraTip)> currentLegend = [];

    public HostMemoryRingView()
    {
        stageScroll.Content = stageStack;
        stageScroll.AttachScrollbarClearance(stageStack, bottomSpacing: 0);
        stageStack.PointerPressed += (_, e) =>
        {
            if (selectedKey == null) return;
            if (!e.GetCurrentPoint(stageStack).Properties.IsLeftButtonPressed) return;
            selectedKey = null;
            UpdateLegendVisuals();
            UpdateLiveValues();
        };

        hostPinBox.Child = hostPinStack;
        legendScroll.Content = legendGrid;
        legendScroll.AttachScrollbarClearance(legendGrid, bottomSpacing: 0);

        legendContainer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        legendContainer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(hostPinBox, 0);
        Grid.SetRow(legendScroll, 1);
        legendContainer.Children.Add(hostPinBox);
        legendContainer.Children.Add(legendScroll);
        legendBox.Child = legendContainer;

        root.Children.Add(stageScroll);
        root.Children.Add(legendBox);
        ApplyOuterPlacement(force: true);

        Content = root;
        root.SizeChanged += (_, _) => ApplyOuterPlacement(force: false);
        stageScroll.SizeChanged += (_, args) =>
        {
            double height = HeroBarHeight(args.NewSize.Height, nodeVisuals.Count);
            foreach (var node in nodeVisuals.Values) node.Bar.SetHeight(height);
        };
        legendScroll.SizeChanged += (_, _) => ArrangeLegendColumns();
        Loaded += (_, _) => { if (renderedTheme != ActualTheme) RefreshTheme(); };
        ActualThemeChanged += (_, _) => RefreshTheme();
    }

    public void UpdateTelemetry(HostInventorySnapshot? inventory, HostLiveSample? sample)
    {
        if (inventory != null)
        {
            if (!string.IsNullOrWhiteSpace(inventory.MemoryDisplaySpec))
                memoryDisplaySpec = inventory.MemoryDisplaySpec;
            if (memory == null && inventory.InitialMemory != null)
                memory = inventory.InitialMemory;
            if (memoryNodes is not { Count: > 0 } && inventory.InitialMemoryNodes is { Count: > 0 })
                memoryNodes = inventory.InitialMemoryNodes;
        }
        if (sample?.Memory != null) memory = sample.Memory;
        if (sample?.MemoryNodes is { Count: > 0 }) memoryNodes = sample.MemoryNodes;
        if (sample?.VmSummary?.Allocations != null) allocations = sample.VmSummary.Allocations;
        else if (sample == null && inventory?.VmSummary?.Allocations != null) allocations = inventory.VmSummary.Allocations;
        Render(forceTree: false);
    }

    public void RefreshTheme()
    {
        lastStructSignature = string.Empty;
        lastLegendSignature = string.Empty;
        Render(forceTree: true);
    }

    private Color GetVmColor(Guid vmId, string name)
    {
        int slot;
        if (vmId != Guid.Empty)
        {
            if (!vmColorSlots.TryGetValue(vmId, out slot))
                vmColorSlots[vmId] = slot = nextColorSlot++;
        }
        else if (!nameColorSlots.TryGetValue(name, out slot))
        {
            nameColorSlots[name] = slot = nextColorSlot++;
        }
        return HostUiHelpers.GetVmPaletteColor(slot, ActualTheme);
    }

    private void ApplyOuterPlacement(bool force)
    {
        bool narrow = root.ActualWidth > 0 && root.ActualWidth < 560;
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
        // A cached view can receive telemetry before it rejoins the themed visual tree.
        forceTree |= renderedTheme != ActualTheme;
        renderedTheme = ActualTheme;
        Color hostColor = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        var rawNodes = memoryNodes is { Count: > 0 }
            ? memoryNodes
            : memory is { TotalGiB: > 0 } m
                ? [new HostSystemInfoService.HostMemoryNodeUsage(0, (long)Math.Round(m.AvailableGiB * 1024), (long)Math.Round(m.TotalGiB * 1024))]
                : Array.Empty<HostSystemInfoService.HostMemoryNodeUsage>();

        if (rawNodes.Count == 0)
        {
            stageStack.Children.Clear();
            nodeVisuals.Clear();
            currentCards = [];
            currentLegend = [];
            lastStructSignature = string.Empty;
            lastLegendSignature = string.Empty;
            legendBox.Visibility = Visibility.Collapsed;
            RebuildLegendSidebar();
            return;
        }
        legendBox.Visibility = Visibility.Visible;

        var vmAllocs = allocations ?? [];
        var validNodeIndices = rawNodes.Select(n => n.NodeIndex).ToHashSet();
        int defaultNodeIdx = rawNodes[0].NodeIndex;
        bool isMultiNode = rawNodes.Count > 1;

        var cards = new List<NumaNodeCardModel>(rawNodes.Count);
        var vmLegendMap = new Dictionary<string, (string Name, Color Color, double Gb, List<int> Nodes, string ExtraTip)>(StringComparer.Ordinal);
        double hostTotalGb = 0;

        foreach (var node in rawNodes)
        {
            double totalGb = Math.Max(0.1, node.TotalMiB / 1024.0);
            double availGb = Math.Clamp(node.AvailableMiB / 1024.0, 0, totalGb);
            double inUseGb = Math.Max(0, totalGb - availGb);

            var nodeVms = new List<MemConsumer>();
            foreach (var vm in vmAllocs)
            {
                if (vm.AllocatedGiB <= 0) continue;
                int targetNode = vm.PreferredNumaNode is { } pn && validNodeIndices.Contains(pn) ? pn : defaultNodeIdx;
                if (targetNode != node.NodeIndex) continue;

                string key = vm.VmId != Guid.Empty ? $"vm:{vm.VmId:N}" : $"vm:{vm.Name}";
                Color col = GetVmColor(vm.VmId, vm.Name);
                string mode = L10n.Get(vm.IsDynamic switch
                {
                    true => "Host_Mem_ModeDynamic",
                    false => "Host_Mem_ModeFixed",
                    null => "Host_Mem_ModeAllocated"
                });
                nodeVms.Add(new MemConsumer(key, vm.Name, vm.AllocatedGiB, col, mode, false, targetNode, vm.RemotePhysicalPages, vm.PressurePercent, vm.SmartPagingMiB));

                if (!vmLegendMap.TryGetValue(key, out var prev))
                {
                    var extraParts = new List<string>();
                    if (vm.SmartPagingMiB > 0) extraParts.Add(L10n.Format("Host_Mem_PagingFmt", vm.SmartPagingMiB));
                    vmLegendMap[key] = (vm.Name, col, vm.AllocatedGiB, [node.NodeIndex], string.Join(" / ", extraParts));
                }
                else
                {
                    if (!prev.Nodes.Contains(node.NodeIndex)) prev.Nodes.Add(node.NodeIndex);
                    vmLegendMap[key] = (prev.Name, prev.Color, prev.Gb + vm.AllocatedGiB, prev.Nodes, prev.ExtraTip);
                }
            }

            nodeVms.Sort((a, b) => b.Gb.CompareTo(a.Gb));
            double vmSumGb = nodeVms.Sum(x => x.Gb);
            double hostGb = Math.Max(0, inUseGb - vmSumGb);
            hostTotalGb += hostGb;

            var consumers = new List<MemConsumer>();
            if (hostGb > 0.01)
                consumers.Add(new MemConsumer(HostKey, L10n.Get("Host_Cpu_HostOwner"), hostGb, hostColor, L10n.Get("Host_Mem_SystemTag"), true, node.NodeIndex, 0, null, 0));
            consumers.AddRange(nodeVms);

            string title = isMultiNode
                ? L10n.Format("Host_Cpu_NumaLabel", node.NodeIndex)
                : (!string.IsNullOrWhiteSpace(memoryDisplaySpec) ? memoryDisplaySpec : L10n.Get("Host_Mem_SingleNodeFallback"));
            bool hasRemote = nodeVms.Any(v => v.RemotePages > 0);
            cards.Add(new NumaNodeCardModel(node.NodeIndex, title, hasRemote, totalGb, inUseGb, availGb, consumers));
        }

        currentCards = cards;
        var allNodeList = rawNodes.Select(n => n.NodeIndex).ToList();
        var nextLegend = new List<(string Key, string Name, Color Color, double Gb, List<int> NodeIndices, bool IsHost, string ExtraTip)>
        {
            (HostKey, L10n.Get("Host_Cpu_HostOwner"), hostColor, hostTotalGb, allNodeList, true, L10n.Get("Host_Mem_SystemTag"))
        };
        foreach (var kv in vmLegendMap.OrderByDescending(k => k.Value.Gb))
            nextLegend.Add((kv.Key, kv.Value.Name, kv.Value.Color, kv.Value.Gb, kv.Value.Nodes, false, kv.Value.ExtraTip));
        currentLegend = nextLegend;

        var validKeys = nextLegend.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (selectedKey != null && !validKeys.Contains(selectedKey)) selectedKey = null;
        if (hoveredKey != null && !validKeys.Contains(hoveredKey)) hoveredKey = null;

        string sig = string.Join("|", cards.Select(c => $"{c.NodeIdx}:{c.Title}:{c.HasRemote}"));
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

    private void BuildCardTree(IReadOnlyList<NumaNodeCardModel> cards)
    {
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush");

        stageStack.Children.Clear();
        nodeVisuals.Clear();

        foreach (var card in cards)
        {
            var body = new StackPanel { Spacing = 10 };
            var head = new Grid { ColumnSpacing = 10 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = CreateIconBox(ActualTheme, AppFonts.MemoryGlyph);
            Grid.SetColumn(iconBox, 0);
            head.Children.Add(iconBox);

            var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            titleWrap.Children.Add(new TextBlock
            {
                Text = card.Title,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (card.HasRemote)
                titleWrap.Children.Add(HostUiHelpers.BuildMiniBadge(ActualTheme, L10n.Get("Host_Mem_RemoteBadge")));

            Grid.SetColumn(titleWrap, 1);
            head.Children.Add(titleWrap);

            var reading = new TextBlock
            {
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(reading, FontNumeralAlignment.Tabular);
            Grid.SetColumn(reading, 2);
            head.Children.Add(reading);
            body.Children.Add(head);

            var pooledBar = CreateHeroBar(stageScroll.ActualHeight, cards.Count);
            body.Children.Add(pooledBar.Root);

            var sectionCard = CreateSectionCard(ActualTheme, body);
            nodeVisuals[card.NodeIdx] = (sectionCard, reading, pooledBar);
            stageStack.Children.Add(sectionCard);
        }
    }

    private void RebuildLegendSidebar()
    {
        double savedOffset = legendScroll.VerticalOffset;
        Brush divider = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStageStrokeBrush");
        legendBox.BorderBrush = divider;
        hostPinBox.BorderBrush = divider;

        hostPinStack.Children.Clear();
        legendGrid.Children.Clear();
        legendChips.Clear();

        foreach (var it in currentLegend)
        {
            var handle = CreateLegendChipHandle(
                ActualTheme,
                new LegendItemData(it.Key, it.Name, it.Color, null, it.Name, it.IsHost),
                hover =>
                {
                    if (hoveredKey == hover) return;
                    hoveredKey = hover;
                    UpdateLegendVisuals();
                    UpdateLiveValues();
                },
                sel =>
                {
                    selectedKey = selectedKey == sel ? null : sel;
                    UpdateLegendVisuals();
                    UpdateLiveValues();
                });

            legendChips.Add(handle);
            if (handle.IsPinned)
                hostPinStack.Children.Add(handle.Root);
            else
                legendGrid.Children.Add(handle.Root);
        }

        legendScroll.Visibility = legendChips.Any(c => !c.IsPinned) ? Visibility.Visible : Visibility.Collapsed;
        lastLegendColumns = -1;
        ArrangeLegendColumns();
        legendScroll.ChangeView(null, savedOffset, null, disableAnimation: true);
    }

    private void UpdateLegendVisuals()
    {
        bool multiNode = currentCards.Count > 1;
        for (int i = 0; i < currentLegend.Count && i < legendChips.Count; i++)
        {
            var it = currentLegend[i];
            var chip = legendChips[i];
            string tip = $"{it.Name} ({ByteSizeFormatter.FormatFromGiB(it.Gb)})";
            if (!string.IsNullOrWhiteSpace(it.ExtraTip))
                tip = $"{tip} / {it.ExtraTip}";
            if (multiNode && !it.IsHost && it.NodeIndices.Count > 0)
                tip = $"{tip} / {string.Join(", ", it.NodeIndices.Select(n => L10n.Format("Host_Cpu_NumaLabel", n)))}";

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
        string? focus = hoveredKey ?? selectedKey;
        bool hasFocus = !string.IsNullOrEmpty(focus);

        foreach (var card in currentCards)
        {
            if (!nodeVisuals.TryGetValue(card.NodeIdx, out var vis)) continue;

            var matched = hasFocus
                ? card.Consumers.Where(c => string.Equals(c.Key, focus, StringComparison.Ordinal)).ToList()
                : [];
            bool nodeHasFocus = !hasFocus || matched.Count > 0;
            double headGb = hasFocus ? matched.Sum(c => c.Gb) : card.InUseGb;

            vis.Card.Opacity = nodeHasFocus ? 1.0 : 0.34;
            vis.Reading.Text = ByteSizeFormatter.FormatPairFromGiB(headGb, card.TotalGb);

            var segments = new List<SegmentData>(card.Consumers.Count + 1);
            foreach (var c in card.Consumers)
                segments.Add(new SegmentData(c.Key, c.Name, c.Gb, c.Color));
            if (card.FreeGb > 0.01)
                segments.Add(new SegmentData(FreeKey, L10n.Get("Host_Mem_FreeTitle"), card.FreeGb, Colors.Transparent, IsFree: true));

            vis.Bar.Update(
                ActualTheme,
                segments,
                card.TotalGb,
                focus,
                hover =>
                {
                    if (hoveredKey == hover) return;
                    hoveredKey = hover;
                    UpdateLegendVisuals();
                    UpdateLiveValues();
                },
                sel =>
                {
                    selectedKey = selectedKey == sel ? null : sel;
                    UpdateLegendVisuals();
                    UpdateLiveValues();
                });

            var tipRows = new List<TooltipRowData>(card.Consumers.Count + 1);
            foreach (var c in card.Consumers)
            {
                tipRows.Add(new TooltipRowData(c.Key, c.Name, ByteSizeFormatter.FormatFromGiB(c.Gb), c.Color));
            }
            tipRows.Add(new TooltipRowData(FreeKey, L10n.Get("Host_Mem_FreeTitle"), ByteSizeFormatter.FormatFromGiB(card.FreeGb), Color.FromArgb(140, 0x80, 0x88, 0x94), HasDividerAbove: true));

            vis.Bar.UpdateToolTip(
                ActualTheme,
                card.Title,
                ByteSizeFormatter.FormatPairFromGiB(card.InUseGb, card.TotalGb),
                tipRows,
                focus);
        }
    }
}
