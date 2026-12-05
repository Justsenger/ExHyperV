
using System.IO;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private void UpdateOverviewDetailHeader()
    {
        OverviewDetailPill.Visibility = Visibility.Collapsed;
        OverviewDetailIcon.Visibility = Visibility.Visible;
        OverviewDetailCustomIconHost.Visibility = Visibility.Collapsed;
        OverviewDetailIconRotation.Angle = 0;
        OverviewDetailTitle.TextWrapping = TextWrapping.Wrap;
        OverviewDetailTitle.TextTrimming = TextTrimming.None;
        ToolTipService.SetToolTip(OverviewDetailTitle, null);
        OverviewDetailDiskCapHost.Content = null;
        OverviewDetailDiskCapHost.Visibility = Visibility.Collapsed;
        OverviewDetailHeaderBorder.BorderThickness = new Thickness(0, 0, 0, 1);
        OverviewDetailHeaderBorder.Padding = new Thickness(0, 0, 0, 10);

        if (selectedOverviewKey == "cpu")
        {
            OverviewDetailIcon.Glyph = "\uF58E";
            OverviewDetailIconRotation.Angle = 90;
            OverviewDetailTitle.FontSize = 16;
            OverviewDetailTitle.Text = cachedHostCpuTitle;
            OverviewDetailSubtitle.Text = "";
            OverviewDetailSubtitle.Visibility = Visibility.Collapsed;
            OverviewDetailIconBox.VerticalAlignment = VerticalAlignment.Center;
            OverviewDetailIconBox.Margin = new Thickness(0);
            OverviewDetailReading.Text = cpuReadingText;
            ToolTipService.SetToolTip(OverviewDetailGear, L10n.Get("Dash_Gear_Processor"));
        }
        else if (selectedOverviewKey == "mem")
        {
            OverviewDetailIcon.Glyph = "\uEEA0";
            OverviewDetailTitle.FontSize = 18;
            OverviewDetailTitle.Text = L10n.Get("Overview_Memory");
            OverviewDetailSubtitle.Text = "";
            OverviewDetailSubtitle.Visibility = Visibility.Collapsed;
            OverviewDetailIconBox.VerticalAlignment = VerticalAlignment.Center;
            OverviewDetailIconBox.Margin = new Thickness(0);
            OverviewDetailReading.Text = memReadingText;
            ToolTipService.SetToolTip(OverviewDetailGear, L10n.Get("Dash_Gear_Memory"));
        }
        else if (selectedOverviewKey.StartsWith("disk:", StringComparison.Ordinal))
        {
            string diskKey = selectedOverviewKey["disk:".Length..];
            var entry = diskEntries.FirstOrDefault(d => string.Equals(d.Key, diskKey, StringComparison.OrdinalIgnoreCase));
            OverviewDetailIcon.Glyph = entry?.IsOptical == true ? "\uE958" : "\uEDA2";
            OverviewDetailTitle.FontSize = 18;
            OverviewDetailTitle.TextWrapping = TextWrapping.NoWrap;
            OverviewDetailTitle.TextTrimming = TextTrimming.CharacterEllipsis;
            OverviewDetailTitle.Text = entry?.Title ?? L10n.Get("Overview_Disk");
            if (!string.IsNullOrWhiteSpace(entry?.Tooltip))
                ToolTipService.SetToolTip(OverviewDetailTitle, entry.Tooltip);
            OverviewDetailSubtitle.Text = "";
            OverviewDetailSubtitle.Visibility = Visibility.Collapsed;
            OverviewDetailIconBox.VerticalAlignment = VerticalAlignment.Center;
            OverviewDetailIconBox.Margin = new Thickness(0);
            OverviewDetailReading.Text = entry?.HeaderReadingText ?? "";
            ToolTipService.SetToolTip(OverviewDetailGear, L10n.Get("Dash_Gear_Storage"));
            if (entry?.HeaderCapacityMeter != null)
            {
                OverviewDetailHeaderBorder.BorderThickness = new Thickness(0);
                OverviewDetailHeaderBorder.Padding = new Thickness(0);
                OverviewDetailDiskCapHost.Content = entry.HeaderCapacityMeter;
                OverviewDetailDiskCapHost.Visibility = Visibility.Visible;
            }
        }
        else if (selectedOverviewKey.StartsWith("net:", StringComparison.Ordinal))
        {
            string netKey = selectedOverviewKey["net:".Length..];
            var entry = networkEntries.FirstOrDefault(n => string.Equals(n.Key, netKey, StringComparison.OrdinalIgnoreCase));
            OverviewDetailIcon.Glyph = "\uE839";
            OverviewDetailTitle.FontSize = 18;
            OverviewDetailTitle.Text = entry?.SwitchDisplay ?? L10n.Get("Overview_Disconnected");
            OverviewDetailSubtitle.Text = "";
            OverviewDetailSubtitle.Visibility = Visibility.Collapsed;
            OverviewDetailIconBox.VerticalAlignment = VerticalAlignment.Center;
            OverviewDetailIconBox.Margin = new Thickness(0);
            OverviewDetailReading.Text = "";
            ToolTipService.SetToolTip(OverviewDetailGear, L10n.Get("Dash_Gear_Network"));
        }
        else if (selectedOverviewKey.StartsWith("gpu:", StringComparison.Ordinal))
        {
            string gpuKey = selectedOverviewKey["gpu:".Length..];
            var entry = gpuEntries.FirstOrDefault(g => string.Equals(g.Key, gpuKey, StringComparison.OrdinalIgnoreCase));
            bool isNpu = entry?.DeviceKind == GpuDeviceKind.Npu;
            if (isNpu)
            {
                OverviewDetailIcon.Visibility = Visibility.Collapsed;
                OverviewDetailCustomIconHost.Content = AppVectorIcons.CreateNpuIcon(18, ThemeHelper.ThemeBrush(ActualTheme, "VmAccentBrush"));
                OverviewDetailCustomIconHost.Visibility = Visibility.Visible;
            }
            else
            {
                OverviewDetailIcon.Glyph = "\uF211";
            }
            OverviewDetailTitle.FontSize = 18;
            OverviewDetailTitle.Text = entry?.Title ?? L10n.Get("Overview_NoGpu");
            OverviewDetailSubtitle.Text = "";
            OverviewDetailSubtitle.Visibility = Visibility.Collapsed;
            OverviewDetailIconBox.VerticalAlignment = VerticalAlignment.Center;
            OverviewDetailIconBox.Margin = new Thickness(0);
            OverviewDetailReading.Text = entry?.ReadingText ?? "";
            ToolTipService.SetToolTip(OverviewDetailGear, L10n.Get(isNpu ? "Dash_Gear_Npu" : "Dash_Gear_Gpu"));
        }
    }

    private void UpdateOverviewResponsiveLayout()
    {
        double width = OverviewPane.ActualWidth;
        if (width <= 0) return;

        if (width < 560)
        {
            OverviewRailColumn.Width = new GridLength(1, GridUnitType.Star);
            OverviewDetailColumn.Width = new GridLength(0);
            OverviewTopRow.Height = GridLength.Auto;
            OverviewBottomRow.Height = new GridLength(1, GridUnitType.Star);
            OverviewRailScroll.MaxHeight = 176;
            Grid.SetRow(OverviewRailScroll, 0);
            Grid.SetColumn(OverviewRailScroll, 0);
            Grid.SetRow(OverviewDetailCard, 1);
            Grid.SetColumn(OverviewDetailCard, 0);
        }
        else
        {
            OverviewRailColumn.Width = new GridLength(width < 680 ? 196 : 224);
            OverviewDetailColumn.Width = new GridLength(1, GridUnitType.Star);
            OverviewTopRow.Height = new GridLength(1, GridUnitType.Star);
            OverviewBottomRow.Height = new GridLength(0);
            OverviewRailScroll.MaxHeight = double.PositiveInfinity;
            Grid.SetRow(OverviewRailScroll, 0);
            Grid.SetColumn(OverviewRailScroll, 0);
            Grid.SetRow(OverviewDetailCard, 0);
            Grid.SetColumn(OverviewDetailCard, 1);
        }
    }

    private void RenderCpuKvCard()
    {
        string nestedText = cpuNestedVirt switch { true => L10n.Get("Common_On"), false => L10n.Get("Common_Off"), _ => "—" };
        string htText = cpuSmtMode switch
        {
            SmtMode.MultiThread => L10n.Get("Common_On"),
            SmtMode.SingleThread => L10n.Get("Common_Off"),
            SmtMode.Inherit => L10n.Get("Common_Auto"),
            _ => "—"
        };
        string? htTip = cpuSmtMode switch
        {
            SmtMode.MultiThread => L10n.Get("Overview_SmtMulti"),
            SmtMode.SingleThread => L10n.Get("Overview_SmtSingle"),
            SmtMode.Inherit => L10n.Get("Overview_SmtInherit"),
            _ => null
        };

        CpuKvCard.Child = BuildTitleFirstKvGrid(
        ((string, string, string?, bool)[])[
            (L10n.Get("Overview_NestedVirt"), nestedText, null, false),
            (L10n.Get("Overview_Hyperthreading"), htText, htTip, false)
        ]);
    }

    private (ElementTheme Theme, bool? DynamicEnabled, long? MinMiB, long? MaxMiB, bool Running, int? Pressure, long? Demand, long? SmartPaging)? lastMemoryKvState;

    private void RenderMemoryKvCard()
    {
        bool running = stateVerified && state == VmState.Running;
        bool dynamicOn = memDynamicEnabled == true;
        var nextState = (
            ActualTheme,
            memDynamicEnabled,
            dynamicOn ? memMinMiB : null,
            dynamicOn ? memMaxMiB : null,
            running,
            running ? memPressurePercent : null,
            running ? memDemandMiB : null,
            running && memSmartPagingMiB is > 0 ? memSmartPagingMiB : null);
        if (lastMemoryKvState == nextState && MemoryKvCard.Child != null) return;
        lastMemoryKvState = nextState;

        string dynText = memDynamicEnabled switch { true => L10n.Get("Common_On"), false => L10n.Get("Common_Off"), _ => "—" };

        var items = new List<KvTileSpec>
        {
            new(L10n.Get("Overview_DynamicMemory"), dynText, L10n.Get("Overview_DynamicMemoryTip"), Wide: !dynamicOn)
        };

        if (dynamicOn)
        {
            string rangeText = memMinMiB.HasValue && memMaxMiB.HasValue
                ? $"{FormatMemoryCapacity(memMinMiB.Value)} ~ {FormatMemoryCapacity(memMaxMiB.Value)}"
                : "—";
            items.Add(new(L10n.Get("Overview_MemoryRange"), rangeText, L10n.Get("Overview_MemoryRangeTip")));
        }

        bool pressureHigh = running && memPressurePercent is > 100;
        items.Add(new(L10n.Get("Overview_MemoryPressure"), running && memPressurePercent.HasValue ? $"{memPressurePercent.Value}%" : "—", L10n.Get("Overview_MemoryPressureTip"), Caution: pressureHigh));
        items.Add(new(L10n.Get("Overview_MemoryDemand"), running && memDemandMiB.HasValue ? FormatMemoryCapacity(memDemandMiB.Value) : "—", L10n.Get("Overview_MemoryDemandTip")));

        if (running && memSmartPagingMiB is > 0)
        {
            items.Add(new(L10n.Get("Overview_SmartPaging"), L10n.Format("Overview_SmartPagingActive", FormatMemoryCapacity(memSmartPagingMiB.Value)), L10n.Get("Overview_SmartPagingTip"), Caution: true, Wide: true));
        }

        MemoryKvCard.Child = BuildTitleFirstKvGrid(items);
    }

    private sealed record KvTileSpec(
        string Title,
        string StateText = "",
        string? Tooltip = null,
        bool Caution = false,
        bool Wide = false,
        string? CopyValue = null,
        IReadOnlyList<string>? MultiValues = null,
        string? RevealValue = null);

    private Grid BuildTitleFirstKvGrid(IReadOnlyList<(string Title, string StateText, string? Tooltip, bool Caution)> items)
        => BuildTitleFirstKvGrid(items.Select(it => new KvTileSpec(it.Title, it.StateText, it.Tooltip, it.Caution)).ToArray());

    private Grid BuildTitleFirstKvGrid(IReadOnlyList<KvTileSpec> items)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        bool light = ActualTheme == ElementTheme.Light;
        Brush primaryBrush = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush",
            light ? Color.FromArgb(0xE4, 0, 0, 0) : Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        Brush secondaryBrush = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush",
            light ? Color.FromArgb(0x9E, 0, 0, 0) : Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));
        Brush cautionBrush = ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush",
            light ? Color.FromArgb(255, 0x9D, 0x5D, 0x00) : Color.FromArgb(255, 0xFC, 0xE1, 0x00));
        var wellStyle = (Style)Resources["OverviewKvWellStyle"];

        int row = 0, col = 0;
        foreach (var item in items)
        {
            if (item.Wide && col != 0)
            {
                row++;
                col = 0;
            }
            while (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var cell = new StackPanel { Spacing = 2 };

            var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            headRow.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = primaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            bool hasReveal = !string.IsNullOrWhiteSpace(item.RevealValue);
            if (hasReveal)
            {
                var headActions = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 2,
                    VerticalAlignment = VerticalAlignment.Center
                };
                headActions.Children.Add(CreateInlineRevealButton(item.RevealValue!, item.Title, secondaryBrush));
                headRow.Children.Add(headActions);
            }

            cell.Children.Add(headRow);

            if (item.MultiValues is { Count: > 1 } multi)
            {
                var list = new StackPanel { Spacing = 3, Margin = new Thickness(0, 2, 0, 0) };
                foreach (string val in multi)
                {
                    var valBlock = new TextBlock
                    {
                        Text = val,
                        FontSize = 12,
                        Foreground = secondaryBrush,
                        TextTrimming = TextTrimming.CharacterEllipsis,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsTextSelectionEnabled = true
                    };
                    Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(valBlock, FontNumeralAlignment.Tabular);
                    ToolTipService.SetToolTip(valBlock, val);
                    list.Children.Add(valBlock);
                }
                cell.Children.Add(list);
            }
            else
            {
                string displayVal = string.IsNullOrWhiteSpace(item.StateText) ? "—" : item.StateText;
                var stateBlock = new TextBlock
                {
                    Text = displayVal,
                    FontSize = 12,
                    FontWeight = item.Caution ? FontWeights.Medium : FontWeights.Normal,
                    Foreground = item.Caution ? cautionBrush : secondaryBrush,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    IsTextSelectionEnabled = true
                };
                if (item.Wide || displayVal.Length > 32)
                    ToolTipService.SetToolTip(stateBlock, displayVal);
                Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(stateBlock, FontNumeralAlignment.Tabular);
                cell.Children.Add(stateBlock);
            }

            var card = new Border
            {
                Style = wellStyle,
                Child = cell
            };
            if (!string.IsNullOrWhiteSpace(item.Tooltip))
                ToolTipService.SetToolTip(card, item.Tooltip);

            Grid.SetRow(card, row);
            Grid.SetColumn(card, item.Wide ? 0 : col);
            if (item.Wide) Grid.SetColumnSpan(card, 2);
            grid.Children.Add(card);

            if (item.Wide)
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

    private static (Button Button, FontIcon Icon) CreateInlineActionButton(
        string glyph,
        Brush iconBrush,
        string tooltip,
        string ariaName)
    {
        var icon = new FontIcon
        {
            Glyph = glyph,
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 11.5,
            Foreground = iconBrush
        };
        var button = new Button
        {
            Content = icon,
            Width = 22,
            Height = 20,
            MinWidth = 22,
            MinHeight = 20,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ToolTipService.SetToolTip(button, tooltip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, ariaName);
        return (button, icon);
    }

    private Button CreateInlineCopyButton(string copyValue, string label, Brush iconBrush)
    {
        var (button, icon) = CreateInlineActionButton(
            "\uE8C8",
            iconBrush,
            L10n.Format("Dev_CopyValueTooltip", copyValue),
            L10n.Format("Dev_CopyValueAria", label, copyValue));
        button.Click += async (_, _) =>
        {
            try
            {
                var data = new Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(copyValue);
                Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                icon.Glyph = "\uE73E";
                ToolTipService.SetToolTip(button, L10n.Get("Dev_Copied"));
                await Task.Delay(1600);
                icon.Glyph = "\uE8C8";
                ToolTipService.SetToolTip(button, L10n.Format("Dev_CopyValueTooltip", copyValue));
            }
            catch (Exception error)
            {
                ShowError(L10n.Format("Dev_CopyFailed", error.Message));
            }
        };
        return button;
    }

    private Button CreateInlineRevealButton(string revealPath, string label, Brush iconBrush)
    {
        var (button, _) = CreateInlineActionButton(
            "\uE838",
            iconBrush,
            L10n.Format("Dev_OpenFolderTooltip", revealPath),
            L10n.Format("Dev_OpenFolderAria", label, revealPath));
        button.Click += async (_, _) =>
        {
            try
            {
                await FileShell.RevealInExplorerAsync(revealPath, L10n.Format("Dev_OpenFolderFailed", revealPath));
            }
            catch (Exception error)
            {
                ShowError(error is IOException ? error.Message : L10n.Format("Dev_OpenFolderFailed", error.Message));
            }
        };
        return button;
    }

    private string FormatCpuRailStat()
    {
        string usage = (state ?? current?.PowerState) switch
        {
            VmState.Running when cpuUsagePercent.HasValue => $"{cpuUsagePercent.Value:N1}%",
            VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.FastSaved or VmState.Hibernated => "0%",
            _ => "—"
        };
        return cpuCoreCount.HasValue ? L10n.Format("Overview_CpuUsageWithCores", usage, cpuCoreCount.Value) : usage;
    }

    private string FormatMemoryHeaderReading()
    {
        long? capacityMiB = memAssignedMiB ?? memStartupMiB;
        if (!capacityMiB.HasValue || capacityMiB.Value <= 0) return "—";
        bool running = (state ?? current?.PowerState) == VmState.Running;
        if (running && !memUsedPercent.HasValue) return FormatMemoryCapacity(capacityMiB.Value);
        double usedMiB = running && memUsedPercent.HasValue
            ? capacityMiB.Value * memUsedPercent.Value / 100d
            : 0;
        return FormatMemoryPairText(usedMiB, capacityMiB.Value, slashSpaced: true);
    }

    private string FormatMemoryRailStat()
    {
        long? capacityMiB = memAssignedMiB ?? memStartupMiB;
        if (!capacityMiB.HasValue || capacityMiB.Value <= 0) return "—";
        bool running = (state ?? current?.PowerState) == VmState.Running;
        if (running && !memUsedPercent.HasValue) return FormatMemoryCapacity(capacityMiB.Value);
        double usedPct = running && memUsedPercent.HasValue ? memUsedPercent.Value : 0;
        double usedMiB = running && memUsedPercent.HasValue
            ? capacityMiB.Value * usedPct / 100d
            : 0;
        return $"{Math.Round(usedPct):0}% {FormatMemoryPairText(usedMiB, capacityMiB.Value, slashSpaced: false)}";
    }

    private static string FormatMemoryPairText(double usedMiB, long capacityMiB, bool slashSpaced)
    {
        string sep = slashSpaced ? " / " : "/";
        if (capacityMiB >= 1024)
            return $"{usedMiB / 1024d:0.0}{sep}{capacityMiB / 1024d:0.0} GB";
        return $"{Math.Round(usedMiB):0}{sep}{capacityMiB} MB";
    }

    private static string FormatMemoryCapacity(long mib)
    {
        if (mib >= 1024L * 1024L)
        {
            long tb = 1024L * 1024L;
            return mib % tb == 0 ? $"{mib / tb} TB" : $"{mib / (double)tb:0.##} TB";
        }
        if (mib >= 1024)
            return mib % 1024 == 0 ? $"{mib / 1024} GB" : $"{mib / 1024d:0.0} GB";
        return $"{mib} MB";
    }

    private void ClearGpuMemoryMetrics()
    {
        bool changed = false;
        foreach (var gpu in gpuEntries)
        {
            if (gpu.DedicatedUsedBytes.HasValue || gpu.SharedUsedBytes.HasValue || gpu.LocalUsedBytes.HasValue)
            {
                gpu.DedicatedUsedBytes = gpu.SharedUsedBytes = gpu.LocalUsedBytes = null;
                changed = true;
            }
        }
        if (changed) RefreshSelectedGpuKvCard();
    }

    private void RefreshSelectedGpuKvCard()
    {
        if (!selectedOverviewKey.StartsWith("gpu:", StringComparison.Ordinal)) return;
        string gpuKey = selectedOverviewKey["gpu:".Length..];
        var entry = gpuEntries.FirstOrDefault(g => string.Equals(g.Key, gpuKey, StringComparison.OrdinalIgnoreCase));
        RenderGpuKvCard(entry);
    }

    private void RenderGpuKvCard(GpuEntry? gpu)
    {
        if (gpu == null)
        {
            GpuKvCard.Child = BuildTitleFirstKvGrid((KvTileSpec[])[new KvTileSpec(L10n.Get("Overview_GpuCardTitle"), L10n.Get("Overview_NoGpu"), Wide: true)]);
            return;
        }

        string manu = string.IsNullOrWhiteSpace(gpu.Manu) ? "—" : gpu.Manu;
        string vendor = string.IsNullOrWhiteSpace(gpu.Vendor) ? "—" : gpu.Vendor;
        string driver = IsMissingText(gpu.DriverVersion) ? "—" : gpu.DriverVersion;
        string inst = IsMissingText(gpu.InstanceId) ? "—" : gpu.InstanceId;

        string memoryLabel;
        string memoryDisplay;
        if (gpu.DeviceKind == GpuDeviceKind.Npu)
        {
            memoryLabel = L10n.Get("Overview_NpuSharedMemory");
            ulong? npuTotalBytes = gpu.SharedSystemMemoryBytes is > 0 ? gpu.SharedSystemMemoryBytes : null;
            ulong? npuUsedBytes = gpu.SharedUsedBytes ?? gpu.LocalUsedBytes ?? gpu.DedicatedUsedBytes;
            memoryDisplay = (npuUsedBytes, npuTotalBytes) switch
            {
                ({ } u, { } t) when t > 0 => $"{FormatRate(u, false)} / {FormatRate(t, false)}",
                (_, { } t) when t > 0 => FormatRate(t, false),
                ({ } u, _) => FormatRate(u, false),
                _ => "—"
            };
        }
        else
        {
            memoryLabel = L10n.Get("Overview_GpuMemory");
            bool isUma = gpu.MemoryBytes is <= 512UL * 1024 * 1024;
            ulong? totalBytes = isUma
                ? (gpu.SharedSystemMemoryBytes is > 0 ? gpu.SharedSystemMemoryBytes : gpu.MemoryBytes)
                : (gpu.MemoryBytes is > 0 ? gpu.MemoryBytes : gpu.SharedSystemMemoryBytes);
            ulong? usedBytes = isUma
                ? (gpu.SharedUsedBytes ?? gpu.DedicatedUsedBytes ?? gpu.LocalUsedBytes)
                : (gpu.DedicatedUsedBytes ?? gpu.LocalUsedBytes ?? gpu.SharedUsedBytes);
            memoryDisplay = (usedBytes, totalBytes) switch
            {
                ({ } u, { } t) when t > 0 => $"{FormatRate(u, false)} / {FormatRate(t, false)}",
                (_, { } t) when t > 0 => FormatRate(t, false),
                ({ } u, _) => FormatRate(u, false),
                _ => IsMissingText(gpu.MemoryText) ? "—" : gpu.MemoryText
            };
        }

        var tiles = new List<KvTileSpec>
        {
            new KvTileSpec(L10n.Get("Overview_GpuChipVendor"), manu),
            new KvTileSpec(L10n.Get("Overview_GpuBoardVendor"), vendor),
            new KvTileSpec(L10n.Get("Overview_GpuDriverVersion"), driver),
            new KvTileSpec(memoryLabel, memoryDisplay),
            new KvTileSpec(L10n.Get("Overview_GpuDevicePath"), inst, Wide: true)
        };

        GpuKvCard.Child = BuildTitleFirstKvGrid(tiles.ToArray());
    }

    private static Grid BuildKvGrid(IReadOnlyList<(string Label, UIElement Value, bool SpanFull)> items)
    {
        var grid = new Grid { ColumnSpacing = 24, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int row = 0, col = 0;
        foreach (var (label, value, spanFull) in items)
        {
            if (spanFull && col != 0)
            {
                row++;
                col = 0;
            }
            while (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var cell = new StackPanel { Spacing = 3 };
            cell.Children.Add(new TextBlock
            {
                Text = label,
                FontSize = 11.5,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            });
            cell.Children.Add(value);

            Grid.SetRow(cell, row);
            Grid.SetColumn(cell, spanFull ? 0 : col);
            if (spanFull) Grid.SetColumnSpan(cell, 2);
            grid.Children.Add(cell);

            if (spanFull)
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

    private static TextBlock KvValue(string text, bool monospace = false)
    {
        var tb = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(text) ? "—" : text,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = true
        };
        if (monospace) tb.FontFamily = AppFonts.Monospace;
        Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(tb, FontNumeralAlignment.Tabular);
        return tb;
    }

    private static string FormatMiB(double mib)
    {
        if (mib <= 0) return "0.0 GB";
        return mib >= 1024 ? $"{mib / 1024d:0.##} GB" : $"{mib:0} MB";
    }

    private static string MiddleTrim(string text, int maxLength = 22)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength) return text;
        int tail = Math.Max(4, maxLength / 2 - 1);
        int head = Math.Max(4, maxLength - tail - 1);
        return $"{text[..head]}…{text[^tail..]}";
    }

    private async void OnOverviewGearClick(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (selectedOverviewKey == "cpu") await JumpToSettingsAsync("processor", "0");
        else if (selectedOverviewKey == "mem") await JumpToSettingsAsync("memory", "0");
        else if (selectedOverviewKey.StartsWith("disk:", StringComparison.Ordinal)) await JumpToSettingsAsync("devices", "storage");
        else if (selectedOverviewKey.StartsWith("net:", StringComparison.Ordinal)) await JumpToSettingsAsync("devices", "network");
        else if (selectedOverviewKey.StartsWith("gpu:", StringComparison.Ordinal))
        {
            string gpuKey = selectedOverviewKey["gpu:".Length..];
            var entry = gpuEntries.FirstOrDefault(g => string.Equals(g.Key, gpuKey, StringComparison.OrdinalIgnoreCase));
            await JumpToSettingsAsync("devices", entry?.DeviceKind == GpuDeviceKind.Npu ? "npu" : "gpu");
        }
    }, message => ShowError(message));
}
