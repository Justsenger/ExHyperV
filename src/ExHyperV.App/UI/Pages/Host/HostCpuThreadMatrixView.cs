using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using static ExHyperV.App.UI.Pages.Host.HostTelemetryBarHelpers;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostCpuThreadMatrixView : UserControl
{
    private const string PerfBoltGeometry = "M9.5 1.5L3.8 8.8h3.7L6.5 14.5l5.7-7.3H8.5l1-5.7z";
    private const string EffLeafGeometry = "M17 8C8 10 5.9 16.17 3.82 21.34l1.89.66.95-2.3c.48.17.98.3 1.34.3C19 20 22 3 22 3c-1 2-8 2.25-13 3.25S2 11.5 2 13.5s1.75 3.75 1.75 3.75C7 8 17 8 17 8z";

    private sealed record LpRenderModel(
        int Lp,
        int SocketIdx,
        int NumaIdx,
        CpuCoreType CoreType,
        int TotalPct,
        IReadOnlyList<SegmentData> Slices);

    private sealed class CpuTileVisual
    {
        public required int Lp { get; init; }
        public required Border Root { get; init; }
        public required TextBlock PctText { get; init; }
        public required PooledSegmentedBar Bar { get; init; }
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
    private readonly Grid legendGrid = new() { ColumnSpacing = 6, RowSpacing = 6, VerticalAlignment = VerticalAlignment.Top };
    private readonly List<LegendChipHandle> legendChips = [];

    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private readonly Dictionary<int, HostCpuThreadSnapshot> lastValidThreads = new();
    private readonly Dictionary<int, CpuTileVisual> tileVisuals = new();
    private readonly Dictionary<int, TextBlock> socketReadoutBlocks = new();
    private readonly Dictionary<int, Border> socketCards = new();
    private readonly Dictionary<int, TextBlock> numaReadoutBlocks = new();
    private readonly Dictionary<int, FrameworkElement> numaContainers = new();
    private readonly List<Grid> subGrids = [];

    private HostCpuThreadReport? lastReport;
    private int fallbackLogicalCount = Math.Max(1, Environment.ProcessorCount);
    private string cpuModelName = string.Empty;
    private int nextColorSlot;
    private bool isNarrowStacked;
    private int lastLegendColumns = -1;
    private string lastTopologySignature = string.Empty;
    private string lastLegendSignature = string.Empty;
    private ElementTheme? renderedTheme;

    private string? hoveredConsumerKey;
    private string? selectedConsumerKey;
    private int? selectedLp;

    private IReadOnlyList<LpRenderModel> currentLpModels = [];
    private IReadOnlyList<LegendItemData> currentLegendItems = [];
    private IReadOnlyList<HostRunningVmEntry> knownRunningVms = [];

    public HostCpuThreadMatrixView()
    {
        stageScroll.Content = stageStack;
        stageScroll.AttachScrollbarClearance(stageStack, bottomSpacing: 12);
        stageStack.PointerPressed += (_, e) =>
        {
            if (selectedConsumerKey == null && selectedLp == null) return;
            if (!e.GetCurrentPoint(stageStack).Properties.IsLeftButtonPressed) return;
            selectedConsumerKey = null;
            selectedLp = null;
            UpdateLegendChips();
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
        stageScroll.SizeChanged += (_, _) => ArrangeSubGridColumns();
        legendScroll.SizeChanged += (_, _) => ArrangeLegendColumns();
        Loaded += (_, _) => { if (renderedTheme != ActualTheme) RefreshTheme(); };
        ActualThemeChanged += (_, _) => RefreshTheme();
    }

    public void InitializeTopology(int logicalProcessorCount, string? model = null)
    {
        int nextCount = Math.Max(1, logicalProcessorCount);
        string nextModel = model?.Trim() ?? cpuModelName;
        bool changed = fallbackLogicalCount != nextCount || !string.Equals(cpuModelName, nextModel, StringComparison.Ordinal);
        fallbackLogicalCount = nextCount;
        if (!string.IsNullOrWhiteSpace(model))
            cpuModelName = model.Trim();
        if (changed)
            Render(forceTree: true);
    }

    public void UpdateRunningVms(IReadOnlyList<HostRunningVmEntry>? runningVms)
    {
        var next = runningVms ?? [];
        if (knownRunningVms.Select(v => (v.VmId, v.Name)).SequenceEqual(next.Select(v => (v.VmId, v.Name))))
            return;
        knownRunningVms = next;
        Render(forceTree: false);
    }

    public void UpdateReport(HostCpuThreadReport? report, int logicalProcessorCount, string? model = null)
    {
        fallbackLogicalCount = Math.Max(1, logicalProcessorCount);
        if (!string.IsNullOrWhiteSpace(model))
            cpuModelName = model.Trim();
        if (report != null)
        {
            lastReport = report;
            if (report.Sample.IsValid)
            {
                var active = report.Threads.Select(t => t.LogicalProcessorIndex).ToHashSet();
                foreach (int lp in lastValidThreads.Keys.Where(lp => !active.Contains(lp)).ToArray())
                    lastValidThreads.Remove(lp);
                foreach (var t in report.Threads)
                {
                    if (t.Sample.IsValid)
                        lastValidThreads[t.LogicalProcessorIndex] = t;
                }
            }
        }
        Render(forceTree: false);
    }

    public void RefreshTheme()
    {
        lastTopologySignature = string.Empty;
        lastLegendSignature = string.Empty;
        Render(forceTree: true);
    }

    private Color GetVmColor(Guid vmId)
    {
        if (!vmColorSlots.TryGetValue(vmId, out int slot))
            vmColorSlots[vmId] = slot = nextColorSlot++;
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
        Color guestColor = HostUiHelpers.GetGuestConsumerColor(ActualTheme);
        Color otherColor = HostUiHelpers.OtherConsumerColor;

        IReadOnlyList<HostCpuThreadSnapshot>? threadList = lastReport?.Threads is { Count: > 0 } threads
            ? threads
            : null;
        int lpCount = threadList?.Count ?? Math.Max(1, fallbackLogicalCount);

        var vmConsumers = new Dictionary<Guid, string>();
        var vmUsageTotals = new Dictionary<Guid, double>();
        if (threadList != null)
        {
            foreach (var t in threadList)
            {
                var snap = lastValidThreads.TryGetValue(t.LogicalProcessorIndex, out var cached) ? cached : t;
                foreach (var c in snap.Consumers)
                {
                    if (!c.IsHost && c.VmId is { } id && id != Guid.Empty)
                    {
                        if (!vmConsumers.ContainsKey(id))
                            vmConsumers[id] = string.IsNullOrWhiteSpace(c.Name) ? id.ToString("D") : c.Name;
                        vmUsageTotals[id] = vmUsageTotals.GetValueOrDefault(id) + Math.Max(0, c.UsagePercent);
                    }
                }
            }
        }
        foreach (var kv in vmConsumers.OrderByDescending(x => vmUsageTotals.GetValueOrDefault(x.Key)))
            _ = GetVmColor(kv.Key);

        var lpModels = new List<LpRenderModel>(lpCount);
        bool hasUnattributedGuest = false;
        for (int i = 0; i < lpCount; i++)
        {
            int lp = threadList != null ? threadList[i].LogicalProcessorIndex : i;
            HostCpuThreadSnapshot? snap = lastValidThreads.TryGetValue(lp, out var validSnap)
                ? validSnap
                : (threadList != null ? threadList[i] : null);

            int socketIdx = snap?.SocketIndex ?? 0;
            int numaIdx = snap?.NumaNode ?? 0;
            CpuCoreType coreType = snap?.CoreType ?? AppBackend.Current.Host.GetCoreType(lp);

            var slices = new List<SegmentData>();
            if (snap is { Sample.IsValid: true })
            {
                int hostPct = (int)Math.Round(snap.HostUsagePercent ?? snap.UnattributedUsagePercent);
                if (hostPct > 0 || snap.Consumers.Count == 0)
                    slices.Add(new SegmentData(HostKey, L10n.Get("Host_Cpu_HostOwner"), Math.Max(0, hostPct), hostColor));

                foreach (var c in snap.Consumers.Where(c => !c.IsHost && c.VmId is { } id && id != Guid.Empty)
                    .OrderByDescending(c => c.UsagePercent)
                    .ThenBy(c => vmColorSlots.TryGetValue(c.VmId!.Value, out int slot) ? slot : int.MaxValue))
                {
                    int vmPct = Math.Max(0, (int)Math.Round(c.UsagePercent));
                    if (vmPct <= 0) continue;
                    Guid id = c.VmId!.Value;
                    slices.Add(new SegmentData($"vm:{id:N}", c.Name, vmPct, GetVmColor(id)));
                }

                int unattrGuest = (int)Math.Round(snap.UnattributedGuestUsagePercent);
                if (unattrGuest > 0)
                {
                    hasUnattributedGuest = true;
                    slices.Add(new SegmentData(GuestKey, L10n.Get("Host_Cpu_UnattributedGuest"), unattrGuest, guestColor));
                }

                if (snap.HostUsagePercent.HasValue && snap.UnattributedUsagePercent > 0.5f)
                    slices.Add(new SegmentData(OtherKey, L10n.Get("Host_Cpu_Unattributed"), Math.Round(snap.UnattributedUsagePercent), otherColor, IsOther: true));
            }
            else
            {
                slices.Add(new SegmentData(HostKey, L10n.Get("Host_Cpu_HostOwner"), 0, hostColor));
            }

            int totalPct = snap is { Sample.IsValid: true }
                ? Math.Clamp((int)Math.Round(snap.TotalUsagePercent), 0, 100)
                : 0;
            lpModels.Add(new LpRenderModel(lp, socketIdx, numaIdx, coreType, totalPct, slices));
        }

        currentLpModels = lpModels;

        var legendItems = new List<LegendItemData>
        {
            new(HostKey, L10n.Get("Host_Cpu_HostOwner"), hostColor, null, L10n.Get("Host_Cpu_HostOwner"), IsPinned: true)
        };
        var attributedVmIds = vmConsumers.Keys.ToHashSet();
        var sharedVmNames = knownRunningVms
            .Where(vm => !attributedVmIds.Contains(vm.VmId) && !string.IsNullOrWhiteSpace(vm.Name))
            .Select(vm => vm.Name.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        bool showSharedGuestGroup = hasUnattributedGuest || (sharedVmNames.Length >= 2 && lastReport?.SchedulerType != HyperVSchedulerType.Root);
        if (showSharedGuestGroup)
            legendItems.Add(new LegendItemData(
                GuestKey,
                L10n.Get("Host_Cpu_UnattributedGuest"),
                guestColor,
                null,
                null,
                IsPinned: true,
                GroupTags: sharedVmNames,
                InfoTooltipText: L10n.Get("Host_Cpu_GuestLimitationTip")));
        foreach (var vm in vmConsumers.OrderByDescending(kv => vmUsageTotals.GetValueOrDefault(kv.Key)).ThenBy(kv => vmColorSlots[kv.Key]))
            legendItems.Add(new LegendItemData($"vm:{vm.Key:N}", vm.Value, GetVmColor(vm.Key), null, vm.Value, IsPinned: false));
        currentLegendItems = legendItems;

        var validKeys = legendItems.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (selectedConsumerKey != null && !validKeys.Contains(selectedConsumerKey)) selectedConsumerKey = null;
        if (hoveredConsumerKey != null && !validKeys.Contains(hoveredConsumerKey)) hoveredConsumerKey = null;
        if (selectedLp != null && !lpModels.Any(r => r.Lp == selectedLp)) selectedLp = null;

        string topoSig = $"{cpuModelName}|{string.Join(",", lpModels.Select(r => $"{r.Lp}:{r.SocketIdx}:{r.NumaIdx}:{(int)r.CoreType}"))}";
        if (forceTree || !string.Equals(topoSig, lastTopologySignature, StringComparison.Ordinal))
        {
            RebuildTopologyTree(lpModels);
            lastTopologySignature = topoSig;
        }

        string legendSig = string.Join("|", legendItems.Select(x => $"{x.Key}:{x.Name}:{x.IsPinned}:{(x.GroupTags != null ? string.Join(",", x.GroupTags) : string.Empty)}"));
        if (forceTree || !string.Equals(legendSig, lastLegendSignature, StringComparison.Ordinal))
        {
            RebuildLegendSidebar();
            lastLegendSignature = legendSig;
        }

        UpdateLegendChips();
        UpdateLiveValues();
    }

    private void RebuildTopologyTree(IReadOnlyList<LpRenderModel> lpModels)
    {
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush");
        Brush secondary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush");
        Brush tileBg = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewTileBrush");
        Brush tileStroke = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStrokeBrush");

        stageStack.Children.Clear();
        tileVisuals.Clear();
        socketReadoutBlocks.Clear();
        socketCards.Clear();
        numaReadoutBlocks.Clear();
        numaContainers.Clear();
        subGrids.Clear();

        var sockets = lpModels.GroupBy(r => r.SocketIdx).OrderBy(g => g.Key).ToList();
        bool isMultiSocket = sockets.Count > 1;
        string baseModel = string.IsNullOrWhiteSpace(cpuModelName) ? L10n.Get("Overview_Cpu") : cpuModelName;

        foreach (var sockGroup in sockets)
        {
            int sockIdx = sockGroup.Key;
            var numaGroups = sockGroup.GroupBy(r => r.NumaIdx).OrderBy(g => g.Key).ToList();
            bool hasMultiNumaInSocket = numaGroups.Count > 1;

            var sockBody = new StackPanel { Spacing = 10 };
            var headGrid = new Grid { ColumnSpacing = 10 };
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconBox = CreateIconBox(ActualTheme, "\uF58E", rotateAngle: 90);
            Grid.SetColumn(iconBox, 0);
            headGrid.Children.Add(iconBox);

            var titleWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            if (isMultiSocket)
            {
                titleWrap.Children.Add(new TextBlock
                {
                    Text = L10n.Format("Host_Cpu_SocketLabel", sockIdx),
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    VerticalAlignment = VerticalAlignment.Center
                });
                var modelBlock = new TextBlock
                {
                    Text = baseModel,
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(modelBlock, baseModel);
                titleWrap.Children.Add(modelBlock);
                if (!hasMultiNumaInSocket && numaGroups.Count == 1)
                    titleWrap.Children.Add(HostUiHelpers.BuildMiniBadge(ActualTheme, L10n.Format("Host_Cpu_NumaLabel", numaGroups[0].Key)));
            }
            else
            {
                var singleTitle = new TextBlock
                {
                    Text = baseModel,
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(singleTitle, baseModel);
                titleWrap.Children.Add(singleTitle);
            }
            Grid.SetColumn(titleWrap, 1);
            headGrid.Children.Add(titleWrap);

            var sockPctText = new TextBlock
            {
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary,
                VerticalAlignment = VerticalAlignment.Center
            };
            Typography.SetNumeralAlignment(sockPctText, FontNumeralAlignment.Tabular);
            Grid.SetColumn(sockPctText, 2);
            headGrid.Children.Add(sockPctText);
            socketReadoutBlocks[sockIdx] = sockPctText;
            sockBody.Children.Add(headGrid);

            if (hasMultiNumaInSocket)
            {
                var numaList = new StackPanel { Spacing = 8 };
                foreach (var ng in numaGroups)
                {
                    var rows = ng.OrderBy(r => r.Lp).ToList();
                    var numaBox = new Border
                    {
                        Background = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewTileBrush"),
                        BorderBrush = tileStroke,
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6),
                        Padding = new Thickness(10, 8, 10, 10)
                    };
                    var numaStack = new StackPanel { Spacing = 8 };
                    var nHead = new Grid();
                    nHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    nHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    nHead.Children.Add(new TextBlock
                    {
                        Text = L10n.Format("Host_Cpu_NumaLabel", ng.Key),
                        FontSize = 12,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = secondary
                    });
                    var nPct = new TextBlock { FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = primary };
                    Typography.SetNumeralAlignment(nPct, FontNumeralAlignment.Tabular);
                    Grid.SetColumn(nPct, 1);
                    nHead.Children.Add(nPct);
                    numaReadoutBlocks[ng.Key] = nPct;
                    numaStack.Children.Add(nHead);

                    numaStack.Children.Add(BuildSubGrid(rows, dense: true, primary, tileBg, tileStroke));
                    numaBox.Child = numaStack;
                    numaContainers[ng.Key] = numaBox;
                    numaList.Children.Add(numaBox);
                }
                sockBody.Children.Add(numaList);
            }
            else
            {
                var rows = sockGroup.OrderBy(r => r.Lp).ToList();
                sockBody.Children.Add(BuildSubGrid(rows, dense: rows.Count > 16, primary, tileBg, tileStroke));
            }

            var sockCard = CreateSectionCard(ActualTheme, sockBody);
            socketCards[sockIdx] = sockCard;
            stageStack.Children.Add(sockCard);
        }

        ArrangeSubGridColumns();
    }

    private Grid BuildSubGrid(IReadOnlyList<LpRenderModel> rows, bool dense, Brush primary, Brush tileBg, Brush tileStroke)
    {
        var grid = new Grid { ColumnSpacing = dense ? 6 : 8, RowSpacing = dense ? 6 : 8 };
        foreach (var lp in rows)
        {
            var visual = BuildLpTile(lp, dense, primary, tileBg, tileStroke);
            tileVisuals[lp.Lp] = visual;
            grid.Children.Add(visual.Root);
        }
        subGrids.Add(grid);
        return grid;
    }

    private CpuTileVisual BuildLpTile(LpRenderModel lp, bool dense, Brush primary, Brush tileBg, Brush tileStroke)
    {
        var tileStack = new StackPanel { Spacing = dense ? 8 : 10 };

        var head = new Grid { ColumnSpacing = 6 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var leftWrap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        leftWrap.Children.Add(new TextBlock
        {
            Text = L10n.Format("Host_Cpu_Thread", lp.Lp),
            FontSize = dense ? 11.5 : 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary,
            VerticalAlignment = VerticalAlignment.Center
        });
        if (BuildCoreTypeBadge(lp.CoreType) is { } badge)
            leftWrap.Children.Add(badge);

        Grid.SetColumn(leftWrap, 0);
        head.Children.Add(leftWrap);

        var pctText = new TextBlock
        {
            Text = "0%",
            FontSize = dense ? 13.5 : 14.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(pctText, FontNumeralAlignment.Tabular);
        Grid.SetColumn(pctText, 1);
        head.Children.Add(pctText);
        tileStack.Children.Add(head);

        var pooledBar = new PooledSegmentedBar(dense ? 20 : 24, new CornerRadius(5), new Thickness(2), 1, 2.5);
        tileStack.Children.Add(pooledBar.Root);

        var rootBorder = new Border
        {
            Background = tileBg,
            BorderBrush = tileStroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = dense ? new Thickness(12, 10, 12, 10) : new Thickness(14, 12, 14, 12),
            Child = tileStack
        };

        int capturedLp = lp.Lp;
        rootBorder.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(rootBorder).Properties.IsLeftButtonPressed) return;
            e.Handled = true;
            selectedLp = selectedLp == capturedLp ? null : capturedLp;
            UpdateLiveValues();
        };

        return new CpuTileVisual
        {
            Lp = lp.Lp,
            Root = rootBorder,
            PctText = pctText,
            Bar = pooledBar
        };
    }

    private UIElement? BuildCoreTypeBadge(CpuCoreType coreType)
    {
        if (coreType == CpuCoreType.Unknown) return null;
        bool isPerf = coreType == CpuCoreType.Performance;
        Color badgeColor = isPerf ? Color.FromArgb(255, 0xFA, 0xA1, 0x46) : Color.FromArgb(255, 0x6C, 0xCB, 0x5F);
        double viewBox = isPerf ? 16.0 : 24.0;
        const double badgeSize = 11.0;
        var geometry = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(
            typeof(Geometry),
            isPerf ? PerfBoltGeometry : EffLeafGeometry);
        double scale = badgeSize / viewBox;
        geometry.Transform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        var pathIcon = new PathIcon
        {
            Width = badgeSize,
            Height = badgeSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(badgeColor),
            Data = geometry
        };
        var host = new Grid
        {
            Width = badgeSize,
            Height = badgeSize,
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center
        };
        host.Children.Add(pathIcon);
        ToolTipService.SetToolTip(host, L10n.Get(isPerf ? "Host_Cpu_PerfCore" : "Host_Cpu_EffCore"));
        return host;
    }

    private void ArrangeSubGridColumns()
    {
        double w = stageScroll.ViewportWidth > 0 ? stageScroll.ViewportWidth : stageScroll.ActualWidth;
        int cols = w > 0 && w < 500 ? 2 : w > 0 && w < 660 ? 3 : 4;
        foreach (var grid in subGrids)
        {
            int count = grid.Children.Count;
            int rows = Math.Max(1, (int)Math.Ceiling(count / (double)cols));
            if (grid.ColumnDefinitions.Count != cols || grid.RowDefinitions.Count != rows)
            {
                grid.ColumnDefinitions.Clear();
                for (int c = 0; c < cols; c++)
                    grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.RowDefinitions.Clear();
                for (int r = 0; r < rows; r++)
                    grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            }
            for (int i = 0; i < count; i++)
            {
                if (grid.Children[i] is FrameworkElement fe)
                {
                    Grid.SetRow(fe, i / cols);
                    Grid.SetColumn(fe, i % cols);
                }
            }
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

        foreach (var item in currentLegendItems)
        {
            var handle = CreateLegendChipHandle(
                ActualTheme,
                item,
                hover =>
                {
                    if (hoveredConsumerKey == hover) return;
                    hoveredConsumerKey = hover;
                    UpdateLegendChips();
                    UpdateLiveValues();
                },
                sel =>
                {
                    selectedConsumerKey = selectedConsumerKey == sel ? null : sel;
                    UpdateLegendChips();
                    UpdateLiveValues();
                });

            legendChips.Add(handle);
            if (handle.IsPinned)
                hostPinStack.Children.Add(handle.Root);
            else
                legendGrid.Children.Add(handle.Root);
        }

        bool hasUnpinnedVms = legendChips.Any(c => !c.IsPinned);
        hostPinBox.BorderThickness = hasUnpinnedVms ? new Thickness(0, 0, 0, 1) : new Thickness(0);
        hostPinBox.Padding = hasUnpinnedVms ? new Thickness(0, 0, 0, 8) : new Thickness(0);
        legendScroll.Visibility = hasUnpinnedVms ? Visibility.Visible : Visibility.Collapsed;
        lastLegendColumns = -1;
        ArrangeLegendColumns();
        legendScroll.ChangeView(null, savedOffset, null, disableAnimation: true);
    }

    private void UpdateLegendChips()
    {
        foreach (var chip in legendChips)
            UpdateLegendChipVisual(ActualTheme, chip, selectedConsumerKey, hoveredConsumerKey);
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
        string? focusConsumer = hoveredConsumerKey ?? selectedConsumerKey;
        bool hasConsumerFocus = !string.IsNullOrEmpty(focusConsumer);
        bool coreFocused = selectedLp.HasValue;
        Brush tileBg = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewTileBrush");
        Brush hiBg = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewHoverBrush");
        Brush tileStroke = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStrokeBrush");
        Color accent = HostUiHelpers.GetHostConsumerColor(ActualTheme);
        Brush selectedBorder = new SolidColorBrush(Color.FromArgb(195, accent.R, accent.G, accent.B));
        Brush hiBorder = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewHoverStrokeBrush");

        foreach (var lpModel in currentLpModels)
        {
            if (!tileVisuals.TryGetValue(lpModel.Lp, out var visual)) continue;

            var matched = hasConsumerFocus
                ? lpModel.Slices.Where(s => string.Equals(s.Key, focusConsumer, StringComparison.Ordinal) && s.PrimaryValue > 0).ToList()
                : [];
            bool isHighlighted = coreFocused ? selectedLp == lpModel.Lp : (hasConsumerFocus && matched.Count > 0);
            bool isDimmed = coreFocused ? selectedLp != lpModel.Lp : (hasConsumerFocus && matched.Count == 0);

            int displayPct = hasConsumerFocus
                ? Math.Clamp((int)Math.Round(matched.Sum(s => s.PrimaryValue)), 0, 100)
                : lpModel.TotalPct;
            visual.PctText.Text = $"{displayPct}%";
            visual.Root.Opacity = isDimmed ? 0.34 : 1.0;
            visual.Root.Background = isHighlighted || selectedLp == lpModel.Lp ? hiBg : tileBg;
            visual.Root.BorderBrush = selectedLp == lpModel.Lp ? selectedBorder : isHighlighted ? hiBorder : tileStroke;

            visual.Bar.Update(
                ActualTheme,
                lpModel.Slices,
                100.0,
                focusConsumer,
                hover =>
                {
                    if (hoveredConsumerKey == hover) return;
                    hoveredConsumerKey = hover;
                    UpdateLegendChips();
                    UpdateLiveValues();
                },
                sel =>
                {
                    selectedConsumerKey = selectedConsumerKey == sel ? null : sel;
                    UpdateLegendChips();
                    UpdateLiveValues();
                });

            var tipRows = lpModel.Slices
                .Where(s => s.PrimaryValue > 0)
                .Select(s => new TooltipRowData(s.Key ?? string.Empty, s.Label, $"{s.PrimaryValue:0}%", s.Color))
                .ToList();
            string? coreLabel = lpModel.CoreType switch
            {
                CpuCoreType.Performance => L10n.Get("Host_Cpu_PerfCore"),
                CpuCoreType.Efficient => L10n.Get("Host_Cpu_EffCore"),
                _ => null
            };
            visual.Bar.UpdateToolTip(
                ActualTheme,
                L10n.Format("Host_Cpu_Thread", lpModel.Lp),
                coreLabel ?? $"{lpModel.TotalPct}%",
                tipRows,
                focusConsumer,
                emptyFallbackText: L10n.Get("Host_Cpu_IdleLabel"));
        }

        int ComputeAggregatePct(IEnumerable<LpRenderModel> group)
        {
            var rows = group.ToList();
            if (rows.Count == 0) return 0;
            if (!hasConsumerFocus)
                return Math.Clamp((int)Math.Round(rows.Average(r => r.TotalPct)), 0, 100);
            double sum = rows.Sum(r => r.Slices.Where(s => string.Equals(s.Key, focusConsumer, StringComparison.Ordinal)).Sum(s => s.PrimaryValue));
            return Math.Clamp((int)Math.Round(sum / rows.Count), 0, 100);
        }

        foreach (var sock in currentLpModels.GroupBy(r => r.SocketIdx))
        {
            if (socketReadoutBlocks.TryGetValue(sock.Key, out var tb))
                tb.Text = $"{ComputeAggregatePct(sock)}%";
            if (socketCards.TryGetValue(sock.Key, out var card))
            {
                bool active = !hasConsumerFocus || sock.Any(r => r.Slices.Any(s => string.Equals(s.Key, focusConsumer, StringComparison.Ordinal) && s.PrimaryValue > 0));
                card.Opacity = active ? 1.0 : 0.34;
            }
        }

        foreach (var node in currentLpModels.GroupBy(r => r.NumaIdx))
        {
            if (numaReadoutBlocks.TryGetValue(node.Key, out var tb))
                tb.Text = $"{ComputeAggregatePct(node)}%";
            if (numaContainers.TryGetValue(node.Key, out var box))
            {
                bool active = !hasConsumerFocus || node.Any(r => r.Slices.Any(s => string.Equals(s.Key, focusConsumer, StringComparison.Ordinal) && s.PrimaryValue > 0));
                box.Opacity = active ? 1.0 : 0.34;
            }
        }
    }
}
