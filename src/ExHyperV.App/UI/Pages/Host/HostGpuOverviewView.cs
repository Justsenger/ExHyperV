using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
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

internal sealed partial class HostGpuOverviewView : UserControl
{
    private const ulong UmaDedicatedThresholdBytes = 512UL * 1024 * 1024;

    private sealed record VmGpuAdapterLoad(
        string Key,
        string Name,
        Color Color,
        double? D3,
        double? Copy,
        double? Enc,
        double? Dec,
        double? VramGb,
        bool IsAssigned,
        IReadOnlyDictionary<int, double>? Nodes)
    {
        public double? PeakEngine
        {
            get
            {
                if (Nodes is { Count: > 0 }) return Nodes.Values.Max();
                double max = -1;
                if (D3 is { } a) max = Math.Max(max, a);
                if (Copy is { } b) max = Math.Max(max, b);
                if (Enc is { } c) max = Math.Max(max, c);
                if (Dec is { } d) max = Math.Max(max, d);
                return max >= 0 ? max : null;
            }
        }

        public bool HasAnyReading => PeakEngine.HasValue || (VramGb is > 0.001);
    }

    private sealed record GpuCardModel(
        int Index,
        string NormKey,
        string HeaderTitle,
        bool ShowIndex,
        string IndexText,
        bool IsNpu,
        bool IsUma,
        string VramTitle,
        double TotalVramGb,
        double? CardVramUsedGb,
        double HostVramGb,
        double? Card3D,
        double? CardCopy,
        double? CardEnc,
        double? CardDec,
        bool HasCounters,
        IReadOnlyList<VmGpuAdapterLoad> VmLoads,
        GpuEngineMenu? Menu);

    private sealed record GpuLegendEntry(
        string Key,
        string Name,
        Color Color,
        double? PeakPct,
        double TotalVramGb,
        List<string> GpuLabels,
        bool IsHost);

    private sealed class EngineTileVisual
    {
        public required TextBlock Title { get; init; }
        public required Border Root { get; init; }
        public required TextBlock ValueText { get; init; }
        public required PooledSegmentedBar Bar { get; init; }
    }

    private sealed class GpuCardVisual
    {
        public required int Index { get; init; }
        public required Border SectionCard { get; init; }
        public Border? VramBlock { get; init; }
        public TextBlock? VramReadingText { get; init; }
        public PooledSegmentedBar? VramBar { get; init; }
        public required List<EngineTileVisual> Engines { get; init; }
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
    private readonly List<LegendChipHandle> legendChips = [];
    private readonly List<GpuCardVisual> cardVisuals = [];

    private readonly Dictionary<Guid, int> vmColorSlots = new();
    private readonly Dictionary<string, int> nameColorSlots = new(StringComparer.OrdinalIgnoreCase);
    private int nextColorSlot;

    private HostInventorySnapshot? inventory;
    private HostLiveSample? lastSample;
    private IReadOnlyList<GpuCardModel> currentCards = [];
    private IReadOnlyList<GpuLegendEntry> currentLegend = [];

    private bool isNarrowStacked;
    private int lastLegendColumns = -1;
    private string lastStructSignature = string.Empty;
    private string lastLegendSignature = string.Empty;
    private string? hoveredKey;
    private string? selectedKey;

    private readonly GpuDeviceKind deviceKindFilter;

    public HostGpuOverviewView(GpuDeviceKind deviceKindFilter = GpuDeviceKind.Gpu)
    {
        this.deviceKindFilter = deviceKindFilter;
        stageScroll.Content = stageStack;
        stageScroll.AttachScrollbarClearance(stageStack, bottomSpacing: 12);

        hostPinBox.Child = hostPinStack;
        legendVmStack.Children.Add(legendGrid);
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
        root.SizeChanged += (_, _) => ApplyOuterPlacement(force: false);
        ActualThemeChanged += (_, _) => Render(forceTree: true);
        Unloaded += (_, _) => ResetEngineChoices();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Collapsed) ResetEngineChoices();
        });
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
        var allDevices = inventory?.Gpus ?? [];
        var gpus = allDevices
            .Where(g => deviceKindFilter == GpuDeviceKind.Npu
                ? g.DeviceKind == GpuDeviceKind.Npu
                : g.DeviceKind != GpuDeviceKind.Npu)
            .ToList();
        if (gpus.Count == 0)
        {
            stageStack.Children.Clear();
            cardVisuals.Clear();
            currentCards = [];
            currentLegend = [];
            lastStructSignature = string.Empty;
            lastLegendSignature = string.Empty;
            if (deviceKindFilter == GpuDeviceKind.Npu)
            {
                if (Content == root)
                {
                    Content = new TextBlock
                    {
                        Text = L10n.Get("Host_Npu_NotDetected"),
                        Style = (Style)Application.Current.Resources["DescriptionStyle"],
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextAlignment = TextAlignment.Center,
                        Margin = new Thickness(16)
                    };
                }
                return;
            }

            stageStack.Children.Add(CreateSectionCard(ActualTheme, new TextBlock
            {
                Text = L10n.Get("Host_Gpu_NotDetected"),
                FontSize = 13,
                Foreground = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush")
            }));
            RebuildLegendSidebar();
            return;
        }

        if (Content != root) Content = root;
        var gpuActs = lastSample?.Gpus;
        var vmGpus = lastSample?.VmGpus ?? [];
        bool multiGpu = gpus.Count > 1;
        bool hasMultipleAccelerators = allDevices.Count > 1;

        var cards = new List<GpuCardModel>(gpus.Count);
        var vmLegendMap = new Dictionary<string, (string Name, Color Color, double? Peak, double VramGb, List<string> Labels)>(StringComparer.Ordinal);
        double? hostPeakAll = null;
        double hostVramAll = 0;

        int gpuCount = gpus.Count(g => g.DeviceKind != GpuDeviceKind.Npu);
        int npuCount = gpus.Count(g => g.DeviceKind == GpuDeviceKind.Npu);
        int gpuIdx = 0, npuIdx = 0;
        for (int i = 0; i < gpus.Count; i++)
        {
            var gpu = gpus[i];
            string normKey = NormalizeGpuKey(gpu.InstanceId);
            HostGpuActivity? act = FindGpuActivity(gpuActs, gpu.InstanceId, normKey);

            ulong dedBytes = gpu.MemoryBytes ?? 0UL;
            ulong sharedBytes = gpu.SharedSystemMemoryBytes ?? 0UL;
            bool isUma = dedBytes < UmaDedicatedThresholdBytes || (dedBytes <= UmaDedicatedThresholdBytes && sharedBytes >= 2UL * 1024 * 1024 * 1024);

            double totalVramGb;
            if (isUma)
            {
                ulong capBytes = sharedBytes > 0
                    ? sharedBytes
                    : (inventory?.TotalMemoryGiB is { } ramGiB && ramGiB > 0
                        ? (ulong)(ramGiB * 0.5 * 1073741824.0)
                        : 0UL);
                totalVramGb = capBytes / 1073741824.0;
            }
            else
            {
                totalVramGb = dedBytes / 1073741824.0;
            }

            double? cardVramUsedGb = null;
            if (act != null)
            {
                if (isUma)
                {
                    ulong? b = act.SharedMemoryUsedBytes ?? act.CommittedMemoryBytes;
                    if (b.HasValue) cardVramUsedGb = b.Value / 1073741824.0;
                }
                else
                {
                    ulong? b = act.DedicatedMemoryUsedBytes ?? act.LocalMemoryUsedBytes;
                    if (b.HasValue) cardVramUsedGb = b.Value / 1073741824.0;
                }
            }

            string indexText = gpu.DeviceKind == GpuDeviceKind.Npu
                ? (npuCount > 1 ? L10n.Format("Host_Gpu_NpuPrefix", npuIdx++) : "NPU")
                : (gpuCount > 1 ? L10n.Format("Host_Gpu_GpuPrefix", gpuIdx++) : "GPU");
            string cardDisplayTitle = string.IsNullOrWhiteSpace(gpu.Name) ? indexText : gpu.Name;

            bool isNpu = gpu.DeviceKind == GpuDeviceKind.Npu;
            var vmLoads = new List<VmGpuAdapterLoad>();
            foreach (var vm in vmGpus)
            {
                bool assignedToCard = vm.AssignedDeviceInstanceIds.Any(id => string.Equals(NormalizeGpuKey(id), normKey, StringComparison.OrdinalIgnoreCase));
                var matchedAdapters = vm.Adapters?.Where(a => string.Equals(NormalizeGpuKey(a.HostDeviceInstanceId), normKey, StringComparison.OrdinalIgnoreCase)).ToList()
                    ?? [];

                double? d3 = null, copy = null, enc = null, dec = null, vramGb = null;
                if (matchedAdapters.Count > 0)
                {
                    d3 = isNpu
                        ? SumNullable(matchedAdapters.Select(a => a.GpuComputePct))
                        : SumNullable(matchedAdapters.Select(a => a.Gpu3dPct));
                    copy = isNpu ? null : SumNullable(matchedAdapters.Select(a => a.GpuCopyPct));
                    enc = isNpu ? null : SumNullable(matchedAdapters.Select(a => a.GpuEncPct));
                    dec = isNpu ? null : SumNullable(matchedAdapters.Select(a => a.GpuDecPct));
                    ulong? adVramBytes = SumNullableBytes(matchedAdapters.Select(a => isUma
                        ? (a.SharedMemoryUsedBytes ?? a.CommittedMemoryBytes)
                        : (a.DedicatedMemoryUsedBytes ?? a.LocalMemoryUsedBytes)));
                    if (adVramBytes.HasValue) vramGb = adVramBytes.Value / 1073741824.0;
                }
                else if (!hasMultipleAccelerators && (assignedToCard || (!isNpu && vm.AssignedDeviceInstanceIds.Count == 0 && vm.HasEngineInstance)))
                {
                    d3 = isNpu ? vm.GpuComputePct : vm.Gpu3dPct;
                    copy = isNpu ? null : vm.GpuCopyPct;
                    enc = isNpu ? null : vm.GpuEncPct;
                    dec = isNpu ? null : vm.GpuDecPct;
                    ulong? vmVramBytes = isUma
                        ? (vm.SharedMemoryUsedBytes ?? vm.CommittedMemoryBytes)
                        : (vm.DedicatedMemoryUsedBytes ?? vm.LocalMemoryUsedBytes);
                    if (vmVramBytes.HasValue) vramGb = vmVramBytes.Value / 1073741824.0;
                }

                if (!assignedToCard && matchedAdapters.Count == 0 && (hasMultipleAccelerators || isNpu || !vm.HasEngineInstance))
                    continue;

                string vmKey = vm.VmId != Guid.Empty ? $"vm:{vm.VmId:N}" : $"vm:{vm.Name}";
                Color col = GetVmColor(vm.VmId, vm.Name);
                // Node IDs are adapter-local. Never distribute VM-wide totals across nodes.
                var nodes = isNpu ? null : matchedAdapters.FirstOrDefault()?.NodePercentages;
                var load = new VmGpuAdapterLoad(vmKey, vm.Name, col, d3, copy, enc, dec, vramGb, assignedToCard || matchedAdapters.Count > 0, nodes);
                vmLoads.Add(load);

                if (!vmLegendMap.TryGetValue(vmKey, out var prev))
                {
                    vmLegendMap[vmKey] = (vm.Name, col, load.PeakEngine, vramGb ?? 0, [multiGpu ? indexText : cardDisplayTitle]);
                }
                else
                {
                    if (!prev.Labels.Contains(multiGpu ? indexText : cardDisplayTitle))
                        prev.Labels.Add(multiGpu ? indexText : cardDisplayTitle);
                    double? nextPeak = MaxNullable(prev.Peak, load.PeakEngine);
                    vmLegendMap[vmKey] = (prev.Name, prev.Color, nextPeak, prev.VramGb + (vramGb ?? 0), prev.Labels);
                }
            }

            vmLoads.Sort((a, b) => (b.PeakEngine ?? 0).CompareTo(a.PeakEngine ?? 0));

            double vmVramSum = vmLoads.Sum(v => v.VramGb ?? 0);
            double hostVramGb = cardVramUsedGb is { } cv ? Math.Max(0, cv - vmVramSum) : 0;
            hostVramAll += hostVramGb;

            double? primaryReading = gpu.DeviceKind == GpuDeviceKind.Npu ? (act?.PctCompute ?? act?.Pct3D) : act?.Pct3D;
            double? card3d = MaxCardReading(primaryReading, vmLoads.Sum(v => v.D3 ?? 0), vmLoads.Any(v => v.D3.HasValue));
            double? cardCopy = MaxCardReading(act?.PctCopy, vmLoads.Sum(v => v.Copy ?? 0), vmLoads.Any(v => v.Copy.HasValue));
            double? cardEnc = MaxCardReading(act?.PctEnc, vmLoads.Sum(v => v.Enc ?? 0), vmLoads.Any(v => v.Enc.HasValue));
            double? cardDec = MaxCardReading(act?.PctDec, vmLoads.Sum(v => v.Dec ?? 0), vmLoads.Any(v => v.Dec.HasValue));

            double? hostCardPeak = MaxNullable(
                MaxNullable(SubtractVm(card3d, vmLoads.Sum(v => v.D3 ?? 0)), SubtractVm(cardCopy, vmLoads.Sum(v => v.Copy ?? 0))),
                MaxNullable(SubtractVm(cardEnc, vmLoads.Sum(v => v.Enc ?? 0)), SubtractVm(cardDec, vmLoads.Sum(v => v.Dec ?? 0))));
            GpuEngineMenu? menu = null;
            if (!isNpu && act?.Nodes.Count > 0)
            {
                menu = new GpuEngineMenu(act.Nodes,
                    node => SumNullable(vmLoads.Select(vm => NodeReading(vm, node))),
                    engineSelections.GetValueOrDefault(normKey));
                hostCardPeak = menu.Groups.SelectMany(g => g.Children.Prepend(g)).Max(o => o.HostPercent);
            }
            hostPeakAll = MaxNullable(hostPeakAll, hostCardPeak);

            bool hasCounters = act != null && (act.Pct3D.HasValue || act.PctCopy.HasValue || act.PctEnc.HasValue || act.PctDec.HasValue || act.PctCompute.HasValue || cardVramUsedGb.HasValue);

            cards.Add(new GpuCardModel(
                i,
                normKey,
                cardDisplayTitle,
                true,
                indexText,
                isNpu,
                isUma,
                isNpu ? L10n.Get("Overview_NpuSharedMemory") : (isUma ? L10n.Get("Host_Gpu_SharedVramTitle") : L10n.Get("Host_Gpu_DedicatedVramTitle")),
                totalVramGb,
                cardVramUsedGb,
                hostVramGb,
                card3d,
                cardCopy,
                cardEnc,
                cardDec,
                hasCounters || menu != null || vmLoads.Any(v => v.HasAnyReading),
                vmLoads, menu));
        }

        currentCards = cards;
        var allGpuNames = cards.Select(c => c.ShowIndex ? c.IndexText : c.HeaderTitle).ToList();
        var nextLegend = new List<GpuLegendEntry>
        {
            new(HostKey, L10n.Get("Host_Cpu_HostOwner"), hostColor, hostPeakAll, hostVramAll, allGpuNames, true)
        };
        foreach (var kv in vmLegendMap.OrderByDescending(k => k.Value.Peak ?? -1).ThenByDescending(k => k.Value.VramGb))
            nextLegend.Add(new GpuLegendEntry(kv.Key, kv.Value.Name, kv.Value.Color, kv.Value.Peak, kv.Value.VramGb, kv.Value.Labels, false));
        currentLegend = nextLegend;

        var validKeys = nextLegend.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        if (selectedKey != null && !validKeys.Contains(selectedKey)) selectedKey = null;
        if (hoveredKey != null && !validKeys.Contains(hoveredKey)) hoveredKey = null;

        string sig = string.Join("|", cards.Select(c => $"{c.Index}:{c.NormKey}:{c.HeaderTitle}:{c.ShowIndex}:{c.TotalVramGb > 0.01}:{c.Menu?.Signature}"));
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

    private void BuildCardTree(IReadOnlyList<GpuCardModel> cards)
    {
        activeEngineFlyout?.Hide();
        Brush primary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush");
        Brush secondary = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewSecondaryBrush");
        Brush tileBg = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewTileBrush");
        Brush tileStroke = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStrokeBrush");

        stageStack.Children.Clear();
        cardVisuals.Clear();

        string[] engineTitles =
        [
            L10n.Get("Host_Gpu_Engine3dFull"),
            L10n.Get("Host_Gpu_EngineCopyFull"),
            L10n.Get("Host_Gpu_EngineEncFull"),
            L10n.Get("Host_Gpu_EngineDecFull")
        ];

        foreach (var card in cards)
        {
            var body = new StackPanel { Spacing = 12 };

            var head = new Grid { ColumnSpacing = 10 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(card.IsNpu ? CreateNpuIconBox(ActualTheme) : CreateIconBox(ActualTheme, "\uF211"));
            bool showIndex = card.ShowIndex && card.HeaderTitle != card.IndexText;
            if (showIndex)
            {
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var index = new TextBlock
                {
                    Text = card.IndexText, FontSize = 14.5, FontWeight = FontWeights.SemiBold,
                    Foreground = primary, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(index, 1);
                head.Children.Add(index);
            }
            var model = new TextBlock
            {
                Text = card.HeaderTitle, FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = primary, TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(model, card.HeaderTitle);
            Grid.SetColumn(model, head.ColumnDefinitions.Count);
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.Children.Add(model);
            body.Children.Add(head);

            Border? vramBlock = null;
            TextBlock? vramReadingText = null;
            PooledSegmentedBar? vramBar = null;
            if (card.TotalVramGb > 0.01)
            {
                var vramHeader = new Grid { ColumnSpacing = 8 };
                vramHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                vramHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                vramHeader.Children.Add(new TextBlock
                {
                    Text = card.VramTitle,
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    VerticalAlignment = VerticalAlignment.Center
                });
                vramReadingText = new TextBlock
                {
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(vramReadingText, FontNumeralAlignment.Tabular);
                Grid.SetColumn(vramReadingText, 1);
                vramHeader.Children.Add(vramReadingText);

                vramBar = new PooledSegmentedBar(24, new CornerRadius(5), new Thickness(2), 1, 2.5);
                var vramStack = new StackPanel { Spacing = 9 };
                vramStack.Children.Add(vramHeader);
                vramStack.Children.Add(vramBar.Root);

                vramBlock = new Border
                {
                    Background = tileBg,
                    BorderBrush = tileStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 12, 14, 12),
                    Child = vramStack
                };
                body.Children.Add(vramBlock);
            }

            var engineGrid = new Grid { ColumnSpacing = 8, RowSpacing = 12 };
            int engineCount = card.IsNpu ? 1 : card.Menu?.Slots.Count ?? engineTitles.Length;
            int columns = card.IsNpu ? 1 : 2;
            for (int column = 0; column < columns; column++)
                engineGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int first = 0; first < engineCount; first += columns)
                engineGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var engines = new List<EngineTileVisual>(engineCount);
            for (int e = 0; e < engineCount; e++)
            {
                var tileHead = new Grid { ColumnSpacing = 4 };
                tileHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                tileHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var title = new TextBlock
                {
                    Text = card.IsNpu ? L10n.Get("Overview_GpuCompute") : card.Menu?.Slots[e].Title ?? engineTitles[e],
                    FontSize = 12.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                tileHead.Children.Add(card.Menu == null ? title : CreateEngineTrigger(title, card.Index, e));
                var valText = new TextBlock
                {
                    FontSize = 15,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = primary,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(valText, FontNumeralAlignment.Tabular);
                Grid.SetColumn(valText, 1);
                tileHead.Children.Add(valText);

                var engBar = new PooledSegmentedBar(24, new CornerRadius(5), new Thickness(2), 1, 2.5);
                var tileStack = new StackPanel { Spacing = 9 };
                tileStack.Children.Add(tileHead);
                tileStack.Children.Add(engBar.Root);

                var tileBorder = new Border
                {
                    Background = tileBg,
                    BorderBrush = tileStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(11, 12, 11, 12),
                    Child = tileStack
                };
                Grid.SetRow(tileBorder, e / columns);
                Grid.SetColumn(tileBorder, e % columns);
                engineGrid.Children.Add(tileBorder);
                engines.Add(new EngineTileVisual
                {
                    Title = title,
                    Root = tileBorder,
                    ValueText = valText,
                    Bar = engBar
                });
            }
            body.Children.Add(engineGrid);

            var sectionCard = CreateSectionCard(ActualTheme, body);
            cardVisuals.Add(new GpuCardVisual
            {
                Index = card.Index,
                SectionCard = sectionCard,
                VramBlock = vramBlock,
                VramReadingText = vramReadingText,
                VramBar = vramBar,
                Engines = engines
            });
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

        lastLegendColumns = -1;
        ArrangeLegendColumns();
        legendScroll.ChangeView(null, savedOffset, null, disableAnimation: true);
    }

    private void UpdateLegendVisuals()
    {
        bool awaitingSample = lastSample == null;
        for (int i = 0; i < currentLegend.Count && i < legendChips.Count; i++)
        {
            var it = currentLegend[i];
            var chip = legendChips[i];
            string readout = it.PeakPct is { } p ? $"{p:0.0}%" : (awaitingSample ? string.Empty : "--");
            var parts = new List<string> { string.IsNullOrEmpty(readout) ? it.Name : $"{it.Name} ({readout})" };
            if (it.TotalVramGb > 0.0005)
                parts.Add(ByteSizeFormatter.FormatFromGiB(it.TotalVramGb));
            if (it.GpuLabels.Count > 0 && currentCards.Count > 1)
                parts.Add(string.Join(", ", it.GpuLabels));

            UpdateLegendChipVisual(ActualTheme, chip, selectedKey, hoveredKey, tooltipOverride: string.Join(" / ", parts));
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
        refreshEngineMenu?.Invoke();

        for (int i = 0; i < currentCards.Count && i < cardVisuals.Count; i++)
        {
            var card = currentCards[i];
            var vis = cardVisuals[i];

            bool cardHasFocus = !hasFocus
                || string.Equals(focus, HostKey, StringComparison.Ordinal)
                || card.VmLoads.Any(v => string.Equals(v.Key, focus, StringComparison.Ordinal));
            vis.SectionCard.Opacity = cardHasFocus ? 1.0 : 0.34;

            // Update VRAM Hero Bar
            if (vis.VramBar != null && vis.VramReadingText != null && card.TotalVramGb > 0.01)
            {
                double vmVramSum = card.VmLoads.Sum(v => v.VramGb ?? 0);
                double usedVramTotal = card.HostVramGb + vmVramSum;
                double displayVramUsed = usedVramTotal;
                if (hasFocus)
                {
                    displayVramUsed = string.Equals(focus, HostKey, StringComparison.Ordinal)
                        ? card.HostVramGb
                        : card.VmLoads.FirstOrDefault(v => string.Equals(v.Key, focus, StringComparison.Ordinal))?.VramGb ?? 0;
                }
                vis.VramBlock!.BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, hasFocus && displayVramUsed > 0
                    ? "HostOverviewHoverStrokeBrush" : "HostOverviewStrokeBrush");
                bool vramReady = lastSample != null || card.CardVramUsedGb.HasValue || card.VmLoads.Any(v => v.VramGb.HasValue);
                vis.VramReadingText.Text = vramReady ? ByteSizeFormatter.FormatPairFromGiB(displayVramUsed, card.TotalVramGb) : string.Empty;

                double freeVram = Math.Max(0, card.TotalVramGb - usedVramTotal);
                double scale = Math.Max(card.TotalVramGb, usedVramTotal);

                var vSegments = new List<SegmentData>(card.VmLoads.Count + 2);
                if (card.HostVramGb > 0.01)
                    vSegments.Add(new SegmentData(HostKey, hostLabel, card.HostVramGb, hostColor));
                foreach (var vm in card.VmLoads)
                {
                    if (vm.VramGb is { } vg && vg > 0.01)
                        vSegments.Add(new SegmentData(vm.Key, vm.Name, vg, vm.Color));
                }
                if (freeVram > 0.01)
                    vSegments.Add(new SegmentData(FreeKey, idleLabel, freeVram, Colors.Transparent, IsFree: true));

                vis.VramBar.Update(ActualTheme, vSegments, scale, focus, OnLegendHoverChanged, OnConsumerSelected);

                var vTipRows = new List<TooltipRowData>();
                if (card.HostVramGb > 0.001)
                    vTipRows.Add(new TooltipRowData(HostKey, hostLabel, ByteSizeFormatter.FormatFromGiB(card.HostVramGb), hostColor));
                foreach (var vm in card.VmLoads)
                {
                    if (vm.VramGb is { } vg && vg > 0.001)
                        vTipRows.Add(new TooltipRowData(vm.Key, vm.Name, ByteSizeFormatter.FormatFromGiB(vg), vm.Color));
                }
                vTipRows.Add(new TooltipRowData(FreeKey, idleLabel, ByteSizeFormatter.FormatFromGiB(freeVram), Color.FromArgb(140, 0x80, 0x88, 0x94), HasDividerAbove: true));

                vis.VramBar.UpdateToolTip(
                    ActualTheme,
                    card.VramTitle,
                    ByteSizeFormatter.FormatPairFromGiB(usedVramTotal, card.TotalVramGb),
                    vTipRows,
                    focus);
            }

            // Update Engine Tiles (4 for GPU, 1 Compute tile for NPU)
            for (int e = 0; e < vis.Engines.Count; e++)
            {
                var option = card.Menu?.Slots[e];
                if (option != null) vis.Engines[e].Title.Text = option.Title;
                double? cardVal = option != null ? option.Percent : e switch
                {
                    0 => card.Card3D,
                    1 => card.CardCopy,
                    2 => card.CardEnc,
                    _ => card.CardDec
                };

                var vmEngineEntries = new List<(string Key, string Name, Color Color, double Pct)>(card.VmLoads.Count);
                foreach (var vm in card.VmLoads)
                {
                    double? val = option != null ? NodeReading(vm, option.Node) : e switch
                    {
                        0 => vm.D3,
                        1 => vm.Copy,
                        2 => vm.Enc,
                        _ => vm.Dec
                    };
                    if (val is { } v && v >= 0.05)
                        vmEngineEntries.Add((vm.Key, vm.Name, vm.Color, v));
                }

                double vmSum = vmEngineEntries.Sum(x => x.Pct);
                double hostPct = cardVal is { } cv ? Math.Max(0, cv - vmSum) : 0;
                double displayEngVal = cardVal ?? 0;

                if (hasFocus)
                {
                    displayEngVal = string.Equals(focus, HostKey, StringComparison.Ordinal)
                        ? hostPct
                        : vmEngineEntries.FirstOrDefault(x => string.Equals(x.Key, focus, StringComparison.Ordinal)).Pct;
                }

                vis.Engines[e].Root.BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, hasFocus && displayEngVal > 0
                    ? "HostOverviewHoverStrokeBrush" : "HostOverviewStrokeBrush");
                string missingEngineText = lastSample == null ? string.Empty : "--";
                vis.Engines[e].ValueText.Text = (cardVal.HasValue || vmEngineEntries.Count > 0)
                    ? $"{Math.Clamp(displayEngVal, 0, 100):0.0}%"
                    : missingEngineText;

                double totalOccupied = hostPct + vmSum;
                double scale = Math.Max(100.0, totalOccupied);
                double freePct = Math.Max(0, scale - totalOccupied);

                var engSegs = new List<SegmentData>(vmEngineEntries.Count + 2);
                if (hostPct >= 0.05)
                    engSegs.Add(new SegmentData(HostKey, hostLabel, hostPct, hostColor));
                foreach (var ve in vmEngineEntries)
                    engSegs.Add(new SegmentData(ve.Key, ve.Name, ve.Pct, ve.Color));
                if (freePct >= 0.05)
                    engSegs.Add(new SegmentData(FreeKey, idleLabel, freePct, Colors.Transparent, IsFree: true));

                vis.Engines[e].Bar.Update(ActualTheme, engSegs, scale, focus, OnLegendHoverChanged, OnConsumerSelected);

                var engTipRows = new List<TooltipRowData>();
                if (hostPct >= 0.05)
                    engTipRows.Add(new TooltipRowData(HostKey, hostLabel, $"{hostPct:0.0}%", hostColor));
                foreach (var ve in vmEngineEntries)
                    engTipRows.Add(new TooltipRowData(ve.Key, ve.Name, $"{ve.Pct:0.0}%", ve.Color));
                engTipRows.Add(new TooltipRowData(FreeKey, idleLabel, $"{Math.Max(0, 100.0 - totalOccupied):0.0}%", Color.FromArgb(140, 0x80, 0x88, 0x94), HasDividerAbove: true));

                vis.Engines[e].Bar.UpdateToolTip(
                    ActualTheme,
                    vis.Engines[e].Title.Text,
                    (cardVal.HasValue || vmEngineEntries.Count > 0) ? $"{Math.Clamp(totalOccupied, 0, 100):0.0}%" : missingEngineText,
                    engTipRows,
                    focus);
            }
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

    private static HostGpuActivity? FindGpuActivity(IReadOnlyDictionary<string, HostGpuActivity>? acts, string rawId, string normKey)
    {
        if (acts == null || acts.Count == 0) return null;
        if (!string.IsNullOrEmpty(rawId) && acts.TryGetValue(rawId, out var direct)) return direct;
        foreach (var kv in acts)
        {
            if (string.Equals(NormalizeGpuKey(kv.Key), normKey, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }

    private static string NormalizeGpuKey(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string s = raw.Trim();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal) || s.StartsWith(@"\??\", StringComparison.Ordinal))
            s = s[4..];
        int brace = s.IndexOf("#{", StringComparison.Ordinal);
        if (brace >= 0) s = s[..brace];
        return s.Replace('#', '\\').TrimEnd('\\').ToUpperInvariant();
    }

    private static double? SumNullable(IEnumerable<double?> values)
    {
        double sum = 0;
        bool any = false;
        foreach (var v in values)
        {
            if (v is { } val)
            {
                sum += val;
                any = true;
            }
        }
        return any ? sum : null;
    }

    private static ulong? SumNullableBytes(IEnumerable<ulong?> values)
    {
        ulong sum = 0;
        bool any = false;
        foreach (var v in values)
        {
            if (v is { } val)
            {
                sum += val;
                any = true;
            }
        }
        return any ? sum : null;
    }

    private static double? MaxNullable(double? a, double? b)
    {
        if (!a.HasValue) return b;
        if (!b.HasValue) return a;
        return Math.Max(a.Value, b.Value);
    }

    private static double? MaxCardReading(double? reported, double vmSum, bool hasVmReading)
    {
        if (reported.HasValue) return Math.Max(reported.Value, vmSum);
        return hasVmReading ? vmSum : null;
    }

    private static double? SubtractVm(double? cardVal, double vmSum)
    {
        return cardVal is { } cv ? Math.Max(0, cv - vmSum) : null;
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
