
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal static class HostUiHelpers
{
    internal static bool IsAccentEnabled =>
        ((App)Application.Current).Appearance?.Settings.AccentEnabled ?? true;

    internal static string FormatSchedulerLabel(HyperVSchedulerType type, bool full = false) => type switch
    {
        HyperVSchedulerType.Classic => L10n.Get(full ? "Host_Sched_ClassicFull" : "Host_Sched_Classic"),
        HyperVSchedulerType.Core => L10n.Get(full ? "Host_Sched_CoreFull" : "Host_Sched_Core"),
        HyperVSchedulerType.Root => L10n.Get(full ? "Host_Sched_RootFull" : "Host_Sched_Root"),
        _ => L10n.Get("Host_Sched_Unknown")
    };

    internal static bool HasSwitchError(SwitchInfo sw) => !string.IsNullOrWhiteSpace(sw.StateError) ||
        sw.SwitchKind == HyperVSwitchKind.Unknown || sw.SwitchType == SwitchMode.Unknown;

    internal static string FormatSwitchMode(SwitchInfo sw) => L10n.Get(!string.IsNullOrEmpty(sw.StateError) ? "Host_Net_Error" : HasSwitchError(sw) ? "Host_Net_Unknown" :
        sw.SwitchKind switch
        {
            HyperVSwitchKind.External => "Host_Sw_Mode_Bridge",
            HyperVSwitchKind.Internal when sw.NatEngine != SwitchNatEngine.None => "Host_Sw_Mode_Nat",
            HyperVSwitchKind.Internal => "Host_Net_Internal",
            HyperVSwitchKind.Private => "Host_Net_Private",
            _ => "Host_Net_Unknown"
        });

    internal static string FormatEngine(SwitchInfo sw) => sw.NatEngine switch
    {
        SwitchNatEngine.HcnManaged => "HCN", SwitchNatEngine.WinNat => "WinNAT",
        SwitchNatEngine.IcsShared => "ICS", _ => ""
    };

    internal static bool IsHcnSwitch(SwitchInfo sw) =>
        sw.NatEngine == SwitchNatEngine.HcnManaged || SwitchConfigurationRules.IsDefaultSwitch(sw.Id);

    internal static IReadOnlyList<string> GetSwitchFootTags(SwitchInfo sw)
    {
        if (IsHcnSwitch(sw))
        {
            string hcnType = string.Equals(sw.SwitchName, "nat", StringComparison.OrdinalIgnoreCase) ? "NAT" : "ICS";
            return new[] { "HCN", hcnType };
        }
        return sw.NatEngine switch
        {
            SwitchNatEngine.WinNat => new[] { "WMI", "WinNAT" },
            SwitchNatEngine.IcsShared => new[] { "WMI", "ICS" },
            _ => new[] { "WMI" }
        };
    }

    internal static string DisplayRate(NetworkThroughputReading? reading) =>
        reading is { Sample.IsValid: true, Throughput: { } rate } ? FormatCompactNetRate(rate.BytesSentPerSec, rate.BytesReceivedPerSec) : "---";

    internal static string AddressText(SwitchUpstreamAdapter nic, bool all = false)
    {
        var addresses = nic.Ipv4Addresses.OrderBy(ip => ip.StartsWith("169.254.", StringComparison.Ordinal))
            .Select(ip => nic.MediaKind != AdapterMediaKind.Tunnel && ip.StartsWith("169.254.", StringComparison.Ordinal) ? $"{ip} (APIPA)" : ip);
        return all ? string.Join(", ", addresses.DefaultIfEmpty("---")) : addresses.Concat(nic.Ipv6Addresses).FirstOrDefault() ?? "---";
    }

    internal static string EndpointCount(HostNetworkInventory network, Guid id, int hosts)
    {
        var ports = network.ConnectedPorts(id).ToList();
        return L10n.Format("Host_Net_EndpointCounts", network.EndpointsKnown ? ports.Select(p => p.Vm.VmId).Distinct().Count().ToString() : "---",
            network.EndpointsKnown ? ports.Count.ToString() : "---", hosts);
    }

    internal static string UpstreamText(SwitchInfo sw) => sw.Uplinks.Count > 0
        ? string.Join(", ", sw.Uplinks.Select(a => a.Name)) : sw.Upstream?.Name ?? "---";

    internal static string FormatMediaTitle(AdapterMediaKind kind) => kind switch
    {
        AdapterMediaKind.Wired => L10n.Get("Host_Nic_Media_Wired"),
        AdapterMediaKind.WiFi => L10n.Get("Host_Nic_Media_WiFi"),
        AdapterMediaKind.Cellular => L10n.Get("Host_Nic_Media_Cellular"),
        AdapterMediaKind.Tunnel => L10n.Get("Host_Nic_Media_Tunnel"),
        _ => L10n.Get("Host_Nic_Media_Other")
    };

    internal static string MediaGlyph(AdapterMediaKind kind) => kind switch
    {
        AdapterMediaKind.Wired => "\uE839",
        AdapterMediaKind.WiFi => "\uE701",
        AdapterMediaKind.Cellular => "\uEC3B",
        AdapterMediaKind.Tunnel => "\uE705",
        _ => "\uE774"
    };

    internal static Color MediaColor(AdapterMediaKind kind) => kind switch
    {
        AdapterMediaKind.Wired => Color.FromArgb(255, 0x46, 0xB3, 0xE6),
        AdapterMediaKind.WiFi => Color.FromArgb(255, 0x38, 0xBD, 0xF8),
        AdapterMediaKind.Cellular => Color.FromArgb(255, 0xF5, 0x9E, 0x0B),
        AdapterMediaKind.Tunnel => Color.FromArgb(255, 0x10, 0xB9, 0x81),
        _ => Color.FromArgb(255, 0x46, 0xB3, 0xE6)
    };

    internal static string FormatBitsPerSecond(double bytesPerSec)
    {
        double bps = Math.Max(0, bytesPerSec) * 8.0;
        if (bps >= 1_000_000_000) return $"{bps / 1_000_000_000:0.##} Gbps";
        if (bps >= 1_000_000) return $"{bps / 1_000_000:0.#} Mbps";
        if (bps >= 1_000) return $"{bps / 1_000:0.#} Kbps";
        return bps > 0 ? $"{bps:0.#} bps" : "0 Kbps";
    }

    internal static string FormatCompactNetRate(double txBytesPerSec, double rxBytesPerSec) =>
        txBytesPerSec == 0 && rxBytesPerSec == 0 ? "0 Kbps" : $"↑ {FormatBitsPerSecond(txBytesPerSec)} ↓ {FormatBitsPerSecond(rxBytesPerSec)}";

    internal static string FormatBytesPerSec(double bytesPerSec)
    {
        double b = Math.Max(0, bytesPerSec);
        if (b >= 1024d * 1024d * 1024d) return $"{b / (1024d * 1024d * 1024d):0.##} GB/s";
        if (b >= 1024d * 1024d) return $"{b / (1024d * 1024d):0.#} MB/s";
        return $"{Math.Round(b / 1024d):0} KB/s";
    }

    internal static string FormatLinkSpeed(ulong? bitsPerSec)
    {
        if (bitsPerSec is not > 0) return L10n.Get("Host_Nic_ConnectedSimple");
        double bps = bitsPerSec.Value;
        if (bps >= 1_000_000_000) return $"{bps / 1_000_000_000:0.##} Gbps";
        if (bps >= 1_000_000) return $"{bps / 1_000_000:0.##} Mbps";
        return $"{bps / 1_000:0} Kbps";
    }

    internal static string FormatMacWithDashes(string? rawMac)
    {
        if (string.IsNullOrWhiteSpace(rawMac)) return string.Empty;
        string clean = rawMac.Trim().Replace(":", "").Replace("-", "").ToUpperInvariant();
        if (clean.Length != 12) return rawMac.Trim().ToUpperInvariant();
        return $"{clean[0..2]}-{clean[2..4]}-{clean[4..6]}-{clean[6..8]}-{clean[8..10]}-{clean[10..12]}";
    }

    internal static string MiddleTrim(string text, int maxLength = 22)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength) return text;
        int tail = Math.Max(4, maxLength / 2 - 1);
        int head = Math.Max(4, maxLength - tail - 1);
        return $"{text[..head]}…{text[^tail..]}";
    }

    internal static Grid BuildScaleBar(ElementTheme actualTheme, string leftText, string rightText)
    {
        bool light = actualTheme == ElementTheme.Light;
        Brush secondary = ThemeHelper.TryResourceBrush(actualTheme, "TextFillColorSecondaryBrush",
            light ? Color.FromArgb(0x9E, 0, 0, 0) : Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));

        var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var left = new TextBlock { Text = leftText, FontSize = 11.5, Foreground = secondary };
        var right = new TextBlock { Text = rightText, FontSize = 11.5, Foreground = secondary };
        Typography.SetNumeralAlignment(right, FontNumeralAlignment.Tabular);
        Grid.SetColumn(right, 1);
        row.Children.Add(left);
        row.Children.Add(right);
        return row;
    }

    internal sealed record KvTileSpec(
        string Title,
        string StateText = "",
        string? Tooltip = null,
        bool Caution = false,
        bool Wide = false,
        string? CopyValue = null, IReadOnlyList<string>? Badges = null);

    internal static Grid BuildTitleFirstKvGrid(
        ElementTheme actualTheme,
        IReadOnlyList<KvTileSpec> items,
        Action<string>? onCopied = null,
        Action<string>? onCopyFailed = null)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        bool light = actualTheme == ElementTheme.Light;
        Brush primaryBrush = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewPrimaryBrush");
        Brush secondaryBrush = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewSecondaryBrush");
        Brush cautionBrush = ThemeHelper.TryResourceBrush(actualTheme, "SystemFillColorCautionBrush",
            light ? Color.FromArgb(255, 0x9D, 0x5D, 0x00) : Color.FromArgb(255, 0xFC, 0xE1, 0x00));
        Brush wellBg = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewTileBrush");
        Brush wellBorder = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewStrokeBrush");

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
            var headRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            headRow.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.Medium,
                Foreground = secondaryBrush,
                VerticalAlignment = VerticalAlignment.Center
            });

            if (!string.IsNullOrWhiteSpace(item.CopyValue))
                headRow.Children.Add(CreateInlineCopyButton(item.CopyValue, item.Title, secondaryBrush, onCopied, onCopyFailed));

            cell.Children.Add(headRow);

            string displayVal = string.IsNullOrWhiteSpace(item.StateText) ? "---" : item.StateText;
            var stateBlock = new TextBlock
            {
                Text = item.Wide && displayVal.Length > 54 ? MiddleTrim(displayVal, 54) : displayVal,
                FontSize = 12,
                FontWeight = item.Caution ? FontWeights.Medium : FontWeights.Normal,
                Foreground = item.Caution ? cautionBrush : primaryBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (item.Wide || displayVal.Length > 32)
                ToolTipService.SetToolTip(stateBlock, displayVal);
            Typography.SetNumeralAlignment(stateBlock, FontNumeralAlignment.Tabular);
            if (item.Badges is { Count: > 0 } badges)
            {
                var wrap = new WrapPanel { Spacing = 6 };
                foreach (string badge in badges) wrap.Children.Add(BuildMiniBadge(actualTheme, badge));
                cell.Children.Add(wrap);
            }
            else cell.Children.Add(stateBlock);

            var card = new Border
            {
                Background = wellBg,
                BorderBrush = wellBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Child = cell
            };
            if (!string.IsNullOrWhiteSpace(item.Tooltip))
                ToolTipService.SetToolTip(card, item.Tooltip);

            Grid.SetRow(card, row);
            Grid.SetColumn(card, item.Wide ? 0 : col);
            if (item.Wide) Grid.SetColumnSpan(card, 2);
            grid.Children.Add(card);

            if (item.Wide || col == 1)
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

    internal static Button CreateInlineCopyButton(
        string copyValue,
        string label,
        Brush iconBrush,
        Action<string>? onCopied = null,
        Action<string>? onCopyFailed = null)
    {
        var icon = new FontIcon
        {
            Glyph = "\uE8C8",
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
        ToolTipService.SetToolTip(button, L10n.Format("Dev_CopyValueTooltip", copyValue));
        AutomationProperties.SetName(button, L10n.Format("Dev_CopyValueAria", label, copyValue));
        button.Click += async (_, _) =>
        {
            try
            {
                var data = new DataPackage();
                data.SetText(copyValue);
                Clipboard.SetContent(data);
                onCopied?.Invoke(copyValue);
                icon.Glyph = "\uE73E";
                ToolTipService.SetToolTip(button, L10n.Get("Dev_Copied"));
                await Task.Delay(1600);
                icon.Glyph = "\uE8C8";
                ToolTipService.SetToolTip(button, L10n.Format("Dev_CopyValueTooltip", copyValue));
            }
            catch (Exception error)
            {
                onCopyFailed?.Invoke(L10n.Format("Dev_CopyFailed", error.Message));
            }
        };
        return button;
    }

    internal static readonly Color OtherConsumerColor = Color.FromArgb(255, 0x4B, 0x55, 0x63);

    // Finalized 12-color Fluent discrete high-contrast palettes matching WoW fluent-distinct.
    private static readonly Color[] DarkVmConsumerPalette =
    [
        Color.FromArgb(255, 0x6C, 0xCB, 0x5F),
        Color.FromArgb(255, 0xF2, 0xB6, 0x49),
        Color.FromArgb(255, 0xA8, 0x8B, 0xF8),
        Color.FromArgb(255, 0x2D, 0xD4, 0xBF),
        Color.FromArgb(255, 0xEC, 0x79, 0x92),
        Color.FromArgb(255, 0xA3, 0xD6, 0x4A),
        Color.FromArgb(255, 0xF0, 0x92, 0x60),
        Color.FromArgb(255, 0xD6, 0x86, 0xDC),
        Color.FromArgb(255, 0xD8, 0xCB, 0x4E),
        Color.FromArgb(255, 0x67, 0xDF, 0x96),
        Color.FromArgb(255, 0xC6, 0x9B, 0xFF),
        Color.FromArgb(255, 0xF4, 0xA2, 0xB8)
    ];

    private static readonly Color[] LightVmConsumerPalette =
    [
        Color.FromArgb(255, 0x1E, 0x8E, 0x3E),
        Color.FromArgb(255, 0xC5, 0x7B, 0x00),
        Color.FromArgb(255, 0x74, 0x4C, 0xE0),
        Color.FromArgb(255, 0x0F, 0x8C, 0x7E),
        Color.FromArgb(255, 0xC8, 0x3E, 0x5D),
        Color.FromArgb(255, 0x5C, 0x8D, 0x14),
        Color.FromArgb(255, 0xC7, 0x58, 0x22),
        Color.FromArgb(255, 0xA2, 0x40, 0xAD),
        Color.FromArgb(255, 0x9B, 0x87, 0x0C),
        Color.FromArgb(255, 0x18, 0x86, 0x4B),
        Color.FromArgb(255, 0x6A, 0x44, 0xC4),
        Color.FromArgb(255, 0xB5, 0x44, 0x6E)
    ];

    internal static readonly Color[] VmConsumerPalette = DarkVmConsumerPalette;

    internal static Color GetHostConsumerColor(ElementTheme actualTheme) =>
        actualTheme == ElementTheme.Light
            ? Color.FromArgb(255, 0x00, 0x67, 0xC0)
            : Color.FromArgb(255, 0x4C, 0xC2, 0xFF);

    internal static Color GetGuestConsumerColor(ElementTheme actualTheme) =>
        actualTheme == ElementTheme.Light
            ? Color.FromArgb(255, 0x64, 0x74, 0x8B)
            : Color.FromArgb(255, 0x7E, 0x90, 0xA8);

    internal static Color GetVmPaletteColor(int slot, ElementTheme actualTheme = ElementTheme.Dark)
    {
        if (slot < 0) return OtherConsumerColor;
        Color[] palette = actualTheme == ElementTheme.Light ? LightVmConsumerPalette : DarkVmConsumerPalette;
        return palette[slot % palette.Length];
    }

    internal static Border BuildMiniBadge(ElementTheme actualTheme, string text, Color? foregroundOverride = null)
    {
        Brush bg = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewChipBrush");
        Brush border = ThemeHelper.ThemeBrush(actualTheme, "HostOverviewStrokeBrush");
        Brush fg = foregroundOverride is { } color ? new SolidColorBrush(color)
            : ThemeHelper.ThemeBrush(actualTheme, "HostOverviewSecondaryBrush");
        var label = new TextBlock
        {
            Text = text,
            FontSize = 11,
            Foreground = fg,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(label, FontNumeralAlignment.Tabular);
        return new Border
        {
            MinHeight = 20,
            Padding = new Thickness(7, 1, 7, 1),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = bg,
            BorderBrush = border,
            VerticalAlignment = VerticalAlignment.Center,
            Child = label
        };
    }

    internal static Border BuildPillTag(ElementTheme actualTheme, string label, string value, Color? accentValue = null)
    {
        bool light = actualTheme == ElementTheme.Light;
        Brush bg = ThemeHelper.TryResourceBrush(actualTheme, "ControlFillColorTertiaryBrush",
            light ? Color.FromArgb(0x08, 0, 0, 0) : Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
        Brush border = ThemeHelper.TryResourceBrush(actualTheme, "DividerStrokeColorDefaultBrush",
            Color.FromArgb(0x22, 0x80, 0x80, 0x80));
        Brush secondary = ThemeHelper.TryResourceBrush(actualTheme, "TextFillColorSecondaryBrush",
            light ? Color.FromArgb(0x9E, 0, 0, 0) : Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));
        Brush primary = accentValue is { } col
            ? new SolidColorBrush(col)
            : ThemeHelper.TryResourceBrush(actualTheme, "TextFillColorPrimaryBrush",
                light ? Color.FromArgb(0xE4, 0, 0, 0) : Colors.White);

        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock { Text = label, FontSize = 11, Foreground = secondary, VerticalAlignment = VerticalAlignment.Center });
        var valBlock = new TextBlock
        {
            Text = value,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            Foreground = primary,
            VerticalAlignment = VerticalAlignment.Center
        };
        Typography.SetNumeralAlignment(valBlock, FontNumeralAlignment.Tabular);
        row.Children.Add(valBlock);

        return new Border
        {
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = bg,
            BorderBrush = border,
            VerticalAlignment = VerticalAlignment.Center,
            Child = row
        };
    }

    internal static string FormatVramSize(ulong? memoryBytes)
    {
        if (memoryBytes is not { } bytes) return "---";
        return bytes >= 1024UL * 1024 * 1024 ? $"{bytes / 1073741824.0:0.#} GB" : $"{bytes / 1048576.0:0} MB";
    }
}
