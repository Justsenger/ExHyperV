
using System.Text.RegularExpressions;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private sealed class DiskEntry
    {
        public required string Key { get; init; }
        public required string Title { get; init; }
        public required string RawSubtitle { get; init; }
        public string? Tooltip { get; init; }
        public bool IsOptical { get; init; }
        public string? Pill { get; init; }
        public string ControllerSummary { get; init; } = "";
        public required StackPanel Details { get; init; }
        public FrameworkElement? HeaderCapacityMeter { get; set; }
        public TransferRateView? Rate { get; init; }
        public string HeaderReadingText { get; set; } = "";
        public string RailStatText { get; set; } = "";
    }

    private sealed class NetworkEntry
    {
        public required string Key { get; init; }
        public required string Title { get; init; }
        public required string RawSubtitle { get; init; }
        public required string SwitchDisplay { get; init; }
        public bool Connected { get; init; }
        public required StackPanel Details { get; init; }
        public required Border KvCard { get; init; }
        public required string Mac { get; init; }
        public TransferRateView? Rate { get; init; }
        public string RailStatText { get; set; } = "";
    }

    private sealed class GpuEntry
    {
        public required string Key { get; init; }
        public required string Title { get; init; }
        public GpuDeviceKind DeviceKind { get; init; } = GpuDeviceKind.Gpu;
        public string Manu { get; init; } = "";
        public string Vendor { get; init; } = "";
        public string MemoryText { get; init; } = MissingText;
        public ulong? MemoryBytes { get; init; }
        public ulong? SharedSystemMemoryBytes { get; init; }
        public string DriverVersion { get; init; } = MissingText;
        public string? GuestDriverVersion { get; init; }
        public bool HasDriverUpdate =>
            !IsMissingText(DriverVersion)
            && !string.IsNullOrWhiteSpace(GuestDriverVersion)
            && !string.Equals(DriverVersion.Trim(), GuestDriverVersion.Trim(), StringComparison.OrdinalIgnoreCase);
        public string InstanceId { get; init; } = MissingText;
        public string ReadingText { get; set; } = "—";
        public bool? EngineBound { get; set; }
        public ulong? DedicatedUsedBytes { get; set; }
        public ulong? SharedUsedBytes { get; set; }
        public ulong? LocalUsedBytes { get; set; }
        public required VmUsageChart[] Charts { get; init; }
        public double?[] Values { get; } = new double?[4];
    }

    private readonly List<DiskEntry> diskEntries = [];
    private readonly List<NetworkEntry> networkEntries = [];
    private readonly List<GpuEntry> gpuEntries = [];
    private readonly Dictionary<string, NetworkEntry> networkByKey = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TransferRateView> diskRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TransferRateView> networkRates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IReadOnlyList<string>> networkAddresses = new(StringComparer.OrdinalIgnoreCase);

    private void ResetDeviceSelection()
    {
        diskEntries.Clear();
        networkEntries.Clear();
        gpuEntries.Clear();
        networkByKey.Clear();
        DiskDetailContent.Children.Clear();
        NetworkDetailContent.Children.Clear();
        GpuKvCard.Child = null;
    }

    private void ShowDevices(VmQueryRow vm)
    {
        var storage = vm.GetCollection(VmQueryCollection.Storage);
        var network = vm.GetCollection(VmQueryCollection.NetworkAdapters);
        var gpu = vm.GetCollection(VmQueryCollection.GpuAssignments);

        var previousDiskRates = diskRates.Count == 0 ? null : new Dictionary<string, TransferRateView>(diskRates, StringComparer.OrdinalIgnoreCase);
        var previousNetworkRates = networkRates.Count == 0 ? null : new Dictionary<string, TransferRateView>(networkRates, StringComparer.OrdinalIgnoreCase);
        var previousDisks = diskEntries.Count == 0 ? null : diskEntries.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);
        var previousNetworks = networkEntries.Count == 0 ? null : networkEntries.ToDictionary(n => n.Key, StringComparer.OrdinalIgnoreCase);
        var previousGpus = gpuEntries.Count == 0 ? null : gpuEntries.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);

        ResetDeviceSelection();
        diskRates.Clear();
        networkRates.Clear();
        networkAddresses.Clear();

        foreach (var disk in storage.Rows) AddDisk(disk);
        foreach (var adapter in network.Rows) AddNetwork(adapter);
        var guestDrivers = ReadGuestGpuDriverVersions(vm);
        foreach (var item in gpu.Rows) AddGpu(item, previousGpus, guestDrivers);

        if (previousDiskRates != null)
        {
            foreach (var (key, rate) in diskRates)
                if (previousDiskRates.TryGetValue(key, out var previous))
                    rate.RestoreFrom(previous);
        }
        if (previousDisks != null)
        {
            foreach (var disk in diskEntries)
            {
                if (!previousDisks.TryGetValue(disk.Key, out var previous)) continue;
                if (!string.IsNullOrEmpty(previous.HeaderReadingText)) disk.HeaderReadingText = previous.HeaderReadingText;
                if (!string.IsNullOrEmpty(previous.RailStatText)) disk.RailStatText = previous.RailStatText;
            }
        }
        if (previousNetworkRates != null)
        {
            foreach (var (key, rate) in networkRates)
                if (previousNetworkRates.TryGetValue(key, out var previous))
                    rate.RestoreFrom(previous);
        }
        if (previousNetworks != null)
        {
            foreach (var net in networkEntries)
            {
                if (previousNetworks.TryGetValue(net.Key, out var previous) && !string.IsNullOrEmpty(previous.RailStatText))
                    net.RailStatText = previous.RailStatText;
            }
        }

        hasGpu = gpu.State == VmQueryValueState.Available ? gpuEntries.Count > 0 : null;

        RebuildOverviewRail();
        UpdateGpuVisibility();
    }

    private void AddDisk(VmQueryRow row)
    {
        string path = Text(row, VmStorageFields.Path);
        string kind = Text(row, VmStorageFields.DiskType);
        bool optical = kind.Contains("DVD", StringComparison.OrdinalIgnoreCase)
            || kind == "ISO"
            || Text(row, VmStorageFields.DriveType).Contains("DVD", StringComparison.OrdinalIgnoreCase);

        string ctrlType = row.Get(VmStorageFields.ControllerType) is { HasValue: true } ct ? ct.Value! : "";
        int? ctrlNum = row.Get(VmStorageFields.ControllerNumber) is { HasValue: true } cn ? cn.Value : null;
        int? ctrlLoc = row.Get(VmStorageFields.ControllerLocation) is { HasValue: true } cl ? cl.Value : null;
        string slot = !string.IsNullOrEmpty(ctrlType) && ctrlNum.HasValue && ctrlLoc.HasValue
            ? L10n.Format("Dev_ControllerLocation", ctrlType, ctrlNum, ctrlLoc)
            : L10n.Get("Dev_VirtualStorageController");

        if (kind == "Empty")
        {
            string titleEmpty = L10n.Get(optical ? "Dev_VirtualOpticalDrive" : "Dev_VirtualDisk");
            var emptyDetails = new StackPanel { Spacing = 10 };
            emptyDetails.Children.Add(BuildTitleFirstKvGrid((KvTileSpec[])[
                new KvTileSpec(L10n.Get("Dev_Source"), titleEmpty),
                new KvTileSpec(L10n.Get("Dev_Path"), L10n.Get("Dev_NoMedia"), Wide: true)
            ]));
            diskEntries.Add(new DiskEntry
            {
                Key = row.Key,
                Title = titleEmpty,
                RawSubtitle = L10n.Get("Dev_NoMedia"),
                IsOptical = optical,
                Pill = optical ? L10n.Get("Dev_Empty") : null,
                ControllerSummary = slot,
                Details = emptyDetails,
                HeaderReadingText = "",
                RailStatText = ""
            });
            return;
        }

        string mediaType = row.Get(VmStorageFields.VirtualDiskType) is { HasValue: true } format ? format.Value! : "";
        string parentPath = row.Get(VmStorageFields.ParentPath) is { HasValue: true } parent ? parent.Value ?? "" : "";
        string basePath = row.Get(VmStorageFields.BasePath) is { HasValue: true } baseVal ? baseVal.Value ?? "" : "";
        int? diffDepth = row.Get(VmStorageFields.DiffDepth) is { HasValue: true } depthVal ? depthVal.Value : null;
        bool isPhysical = kind == "Physical";
        string sourceText = isPhysical
            ? L10n.Get(optical ? "Dev_PhysicalOpticalDrive" : "Dev_PhysicalDisk")
            : L10n.Get(optical ? "Dev_VirtualOpticalDrive" : "Dev_VirtualDisk");
        bool isCheckpointDiff = !isPhysical && !optical && !IsMissingText(path) && IsCheckpointDiffPath(path);
        bool isDifferencing = !isPhysical && !optical && (
            string.Equals(mediaType, "Differencing", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrWhiteSpace(parentPath)
            || isCheckpointDiff);
        string diffLabel = diffDepth is > 0
            ? L10n.Format("Dev_VhdDifferencingDepth", diffDepth.Value)
            : L10n.Get("Dev_VhdDifferencing");
        string type = isDifferencing
            ? diffLabel
            : mediaType.ToUpperInvariant() switch
            {
                "DYNAMIC" => L10n.Get("Dev_VhdDynamic"),
                "FIXED" => L10n.Get("Dev_VhdFixed"),
                "DIFFERENCING" => diffLabel,
                _ => string.IsNullOrWhiteSpace(mediaType) ? L10n.Get("Dev_VhdDynamic") : mediaType
            };
        string rawFileName = isPhysical && row.Get(VmStorageFields.DiskModel) is { HasValue: true } model
            ? model.Value!
            : IsMissingText(path)
                ? (optical ? L10n.Get(isPhysical ? "Dev_PhysicalOpticalDrive" : "Dev_VirtualOpticalDrive") : L10n.Get("Dev_VirtualHardDisk"))
                : System.IO.Path.GetFileName(path);
        string title = isDifferencing && isCheckpointDiff
            ? ResolveCheckpointDisplayTitle(rawFileName, basePath)
            : rawFileName;

        var capacity = row.Get(VmStorageFields.CapacityBytes);
        var size = row.Get(VmStorageFields.FileSizeBytes);
        string headerReading = (optical || isPhysical)
            ? (capacity.HasValue ? FormatDiskSize(capacity.Value) : size.HasValue ? FormatDiskSize(size.Value) : "")
            : (capacity.HasValue && size.HasValue ? $"{FormatDiskSize(size.Value)} / {FormatDiskSize(capacity.Value)}"
                : capacity.HasValue ? FormatDiskSize(capacity.Value) : "");

        var details = new StackPanel { Spacing = 10 };
        var entry = new DiskEntry
        {
            Key = row.Key,
            Title = title,
            RawSubtitle = title,
            Tooltip = path,
            IsOptical = optical,
            Pill = type,
            ControllerSummary = slot,
            Details = details,
            HeaderReadingText = headerReading,
            RailStatText = state == VmState.Running ? "—" : ""
        };

        var rate = new TransferRateView(network: false, singleReadOnly: optical, (a, b, combined) =>
        {
            if (a == null || b == null)
            {
                entry.RailStatText = "";
                if (overviewRailByKey.TryGetValue("disk:" + entry.Key, out var r))
                {
                    r.Sparkline.SetInactive();
                    r.StatText.Text = "";
                }
            }
            else
            {
                entry.RailStatText = L10n.Format("Dev_DiskRate", FormatRate(a.Value), FormatRate(b.Value));
                if (overviewRailByKey.TryGetValue("disk:" + entry.Key, out var r))
                {
                    r.Sparkline.Add(combined ?? 0);
                    r.StatText.Text = entry.RailStatText;
                }
            }
        });
        if (state == VmState.Running) rate.SetUnavailable();
        diskRates[row.Key] = rate;
        if (!optical && !isPhysical && capacity.HasValue && size.HasValue)
        {
            entry.HeaderCapacityMeter = CapacityMeter(size.Value, capacity.Value);
        }
        details.Children.Add(rate.Charts);

        string serial = row.Get(VmStorageFields.SerialNumber) is { HasValue: true } sn ? sn.Value ?? "" : "";
        string pathDisplay = isPhysical
            ? (!IsMissingText(path)
                ? path
                : row.Get(VmStorageFields.DiskNumber) is { HasValue: true } dn
                    ? (optical ? $"\\\\.\\CDROM{dn.Value}" : $"\\\\.\\PhysicalDrive{dn.Value}")
                    : title)
            : path;

        var kvSpecs = new List<KvTileSpec> { new(L10n.Get("Dev_Source"), sourceText) };
        if (isPhysical)
        {
            string serialDisplay = string.IsNullOrWhiteSpace(serial) ? "—" : serial;
            kvSpecs.Add(new KvTileSpec(L10n.Get("Dev_Serial"), serialDisplay));
        }
        else if (!optical)
        {
            string? typeTooltip = null;
            if (isDifferencing && diffDepth is > 0)
            {
                string baseName = !string.IsNullOrWhiteSpace(basePath)
                    ? System.IO.Path.GetFileName(basePath)
                    : "";
                typeTooltip = !string.IsNullOrWhiteSpace(baseName)
                    ? L10n.Format("Dev_DiffDepthRootTooltip", type, diffDepth.Value, baseName)
                    : L10n.Format("Dev_DiffDepthTooltip", type, diffDepth.Value);
            }
            kvSpecs.Add(new KvTileSpec(L10n.Get("Dev_Type"), type, Tooltip: typeTooltip));
            if (isDifferencing && !string.IsNullOrWhiteSpace(parentPath))
                kvSpecs.Add(new KvTileSpec(
                    L10n.Get("Dev_ParentPath"),
                    parentPath,
                    Wide: true,
                    CopyValue: parentPath,
                    RevealValue: parentPath));
        }
        bool hasPath = !IsMissingText(pathDisplay);
        kvSpecs.Add(new KvTileSpec(
            L10n.Get("Dev_Path"),
            pathDisplay,
            Wide: true,
            CopyValue: hasPath ? pathDisplay : null,
            RevealValue: !isPhysical && hasPath ? pathDisplay : null));

        details.Children.Add(BuildTitleFirstKvGrid(kvSpecs));

        diskEntries.Add(entry);
    }

    private void AddNetwork(VmQueryRow row)
    {
        bool connected = row.Get(VmNetworkFields.IsConnected) is not { HasValue: true, Value: false };
        string switchName = row.Get(VmNetworkFields.SwitchName) is { HasValue: true } sw ? sw.Value ?? "" : "";
        bool isConnected = connected && !string.IsNullOrWhiteSpace(switchName);
        string connection = isConnected ? switchName : L10n.Get("Overview_Disconnected");
        string adapterTitle = Text(row, VmNetworkFields.Name);
        string mac = FormatMacAddress(Text(row, VmNetworkFields.MacAddress));

        var details = new StackPanel { Spacing = 10 };
        var kvCard = new Border();

        var entry = new NetworkEntry
        {
            Key = row.Key,
            Title = adapterTitle,
            RawSubtitle = connection,
            SwitchDisplay = connection,
            Connected = isConnected,
            Details = details,
            KvCard = kvCard,
            Mac = mac,
            RailStatText = state == VmState.Running && isConnected ? "—" : ""
        };

        var rate = new TransferRateView(network: true, singleReadOnly: false, (a, b, combined) =>
        {
            if (a == null || b == null || !entry.Connected)
            {
                entry.RailStatText = "";
                if (overviewRailByKey.TryGetValue("net:" + entry.Key, out var r))
                {
                    r.Sparkline.SetInactive();
                    r.StatText.Text = "";
                }
            }
            else
            {
                entry.RailStatText = L10n.Format("Dev_NetRate", FormatRate(a.Value), FormatRate(b.Value));
                if (overviewRailByKey.TryGetValue("net:" + entry.Key, out var r))
                {
                    r.Sparkline.Add(combined ?? 0);
                    r.StatText.Text = entry.RailStatText;
                }
            }
        });
        if (state == VmState.Running && isConnected) rate.SetUnavailable();
        networkRates[row.Key] = rate;
        details.Children.Add(rate.Charts);
        details.Children.Add(kvCard);

        networkEntries.Add(entry);
        networkByKey[row.Key] = entry;
        UpdateNetworkAddress(row, initial: true);
    }

    private static VmUsageChart[] CreateChartsForGpu(GpuDeviceKind deviceKind) => deviceKind == GpuDeviceKind.Npu
        ? [new VmUsageChart(L10n.Get("Overview_GpuCompute"), VmUsageChartKind.Gpu)]
        :
        [
            new VmUsageChart(L10n.Get("Overview_Gpu3d"), VmUsageChartKind.Gpu),
            new VmUsageChart(L10n.Get("Overview_GpuCopy"), VmUsageChartKind.Gpu),
            new VmUsageChart(L10n.Get("Overview_GpuEncode"), VmUsageChartKind.Gpu),
            new VmUsageChart(L10n.Get("Overview_GpuDecode"), VmUsageChartKind.Gpu)
        ];

    private static Dictionary<string, string> ReadGuestGpuDriverVersions(VmQueryRow vm)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var meta = vm.GetCollection(VmQueryCollection.Metadata);
        if (meta.State != VmQueryValueState.Available) return map;
        foreach (var row in meta.Rows)
        {
            string key = row.Get(VmMetadataFields.Key) is { HasValue: true } k ? k.Value ?? "" : "";
            if (!string.Equals(key, VmMetadataService.GpuDriversKey, StringComparison.OrdinalIgnoreCase)) continue;
            string raw = row.Get(VmMetadataFields.Value) is { HasValue: true } v ? v.Value ?? "" : "";
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(raw);
                if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    string norm = NormalizeDriverLookupKey(prop.Name);
                    string? ver = prop.Value.ValueKind == System.Text.Json.JsonValueKind.String ? prop.Value.GetString()?.Trim() : null;
                    if (norm.Length > 0 && !string.IsNullOrWhiteSpace(ver))
                        map[norm] = ver;
                }
            }
            catch { }
        }
        return map;
    }

    private static string NormalizeDriverLookupKey(string instanceId)
    {
        if (string.IsNullOrWhiteSpace(instanceId)) return string.Empty;
        string s = instanceId.Trim().ToUpperInvariant();
        if (s.StartsWith(@"\\?\", StringComparison.Ordinal)) s = s[4..];
        int suffix = s.IndexOf("#{", StringComparison.Ordinal);
        if (suffix >= 0) s = s[..suffix];
        return s.Replace('\\', '#').Replace("#", string.Empty, StringComparison.Ordinal);
    }

    private void AddGpu(VmQueryRow row, Dictionary<string, GpuEntry>? previousGpus = null, Dictionary<string, string>? guestDrivers = null)
    {
        ulong? bytes = row.Get(VmGpuFields.MemoryBytes) is { HasValue: true } mem ? mem.Value : null;
        ulong? sharedBytes = row.Get(VmGpuFields.SharedSystemMemoryBytes) is { HasValue: true } smem ? smem.Value : null;
        string memText = bytes switch
        {
            null => MissingText,
            _ => $"{bytes.Value / (1024d * 1024):0} MB"
        };
        var deviceKind = row.Get(VmGpuFields.DeviceKind) is { HasValue: true } kind ? kind.Value : GpuDeviceKind.Gpu;
        string instanceId = Text(row, VmGpuFields.HostDeviceInstanceId);
        string? guestVer = null;
        if (guestDrivers != null && guestDrivers.Count > 0 && !IsMissingText(instanceId))
            guestDrivers.TryGetValue(NormalizeDriverLookupKey(instanceId), out guestVer);
        GpuEntry? prev = previousGpus != null && previousGpus.TryGetValue(row.Key, out var existing) && existing.DeviceKind == deviceKind
            ? existing
            : null;
        var entry = new GpuEntry
        {
            Key = row.Key,
            Title = Text(row, VmGpuFields.Name),
            DeviceKind = deviceKind,
            Manu = row.Get(VmGpuFields.Manu) is { HasValue: true } manu ? manu.Value ?? "" : "",
            Vendor = row.Get(VmGpuFields.Vendor) is { HasValue: true } vendor ? vendor.Value ?? "" : "",
            MemoryText = memText,
            MemoryBytes = bytes,
            SharedSystemMemoryBytes = sharedBytes,
            DriverVersion = Text(row, VmGpuFields.DriverVersion),
            GuestDriverVersion = guestVer,
            InstanceId = instanceId,
            ReadingText = prev?.ReadingText ?? "—",
            EngineBound = prev?.EngineBound,
            DedicatedUsedBytes = prev?.DedicatedUsedBytes,
            SharedUsedBytes = prev?.SharedUsedBytes,
            LocalUsedBytes = prev?.LocalUsedBytes,
            Charts = prev?.Charts ?? CreateChartsForGpu(deviceKind)
        };
        if (prev != null) Array.Copy(prev.Values, entry.Values, entry.Values.Length);
        gpuEntries.Add(entry);
    }

    private static TextBlock Label(string text, double size = 12)
        => new() { Text = text, FontSize = size, Opacity = .8, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };

    private static TextBlock CapacityLabel(string label, long bytes)
    {
        string size = FormatDiskSize(bytes);
        int separator = size.LastIndexOf(' ');
        var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Bottom };
        var caption = new Run { Text = label + "  " };
        text.Inlines.Add(caption);
        text.Inlines.Add(new Run { Text = separator > 0 ? size[..separator] : size, FontSize = 20 });
        if (separator > 0) text.Inlines.Add(new Run { Text = size[separator..] });
        void ApplyTheme() => caption.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        ApplyTheme();
        text.ActualThemeChanged += (_, _) => ApplyTheme();
        return text;
    }

    private static FrameworkElement CapacityMeter(long occupied, long capacity)
    {
        double pct = capacity > 0 ? Math.Clamp((double)occupied * 100.0 / capacity, 0, 100) : 0;
        var meter = new EnergyProgressBar(trackHeight: 16, cornerRadius: 4);
        meter.SetState(pct, active: pct > 0, snap: true);
        string label = L10n.Format("Dev_DiskUsageAria", FormatDiskSize(occupied), FormatDiskSize(capacity));
        ToolTipService.SetToolTip(meter, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(meter, label);
        return meter;
    }

    private static string FormatDiskSize(long bytes) => FormatRate(bytes, false);

    private static string FormatRate(double value, bool rate = true)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}" + (rate ? "/s" : "");
    }

    private void UpdateNetworkAddresses(VmQueryRow row)
    {
        foreach (var adapter in row.GetCollection(VmQueryCollection.NetworkAdapters).Rows)
            UpdateNetworkAddress(adapter);
    }

    private void UpdateNetworkAddress(VmQueryRow row, bool initial = false)
    {
        if (!networkByKey.TryGetValue(row.Key, out var view)) return;
        var addresses = row.Get(VmNetworkFields.IpAddresses);
        if (!addresses.HasValue && !initial) return;
        var ips = addresses.HasValue ? addresses.Value ?? [] : [];
        if (!initial && networkAddresses.TryGetValue(row.Key, out var previous) && previous.SequenceEqual(ips)) return;
        networkAddresses[row.Key] = ips;
        RenderAddresses(row.Key, view);
    }

    private void ClearNetworkAddresses()
    {
        if (networkAddresses.Values.All(values => values.Count == 0)) return;
        networkAddresses.Clear();
        foreach (var pair in networkByKey) RenderAddresses(pair.Key, pair.Value);
    }

    private static string FormatMacAddress(string raw)
    {
        if (IsMissingText(raw)) return raw;
        Span<char> hex = stackalloc char[12];
        int count = 0;
        foreach (char c in raw)
        {
            if (Uri.IsHexDigit(c))
            {
                if (count < 12) hex[count++] = char.ToUpperInvariant(c);
                else return raw;
            }
        }
        if (count != 12) return raw;
        return $"{hex[0..2]}:{hex[2..4]}:{hex[4..6]}:{hex[6..8]}:{hex[8..10]}:{hex[10..12]}";
    }

    private void RenderAddresses(string key, NetworkEntry view)
    {
        var addresses = networkAddresses.GetValueOrDefault(key) ?? [];
        var ipv4 = addresses.Where(ip => ip.Contains('.') && !ip.Contains(':')).ToArray();
        var ipv6 = addresses.Where(ip => ip.Contains(':')).ToArray();

        static KvTileSpec BuildIpSpec(string title, string[] list, bool wide) => list.Length switch
        {
            0 => new KvTileSpec(title, MissingText, Wide: wide),
            1 => new KvTileSpec(title, list[0], Wide: wide, CopyValue: list[0]),
            _ => new KvTileSpec(title, Wide: wide, MultiValues: list)
        };

        string macText = IsMissingText(view.Mac) ? MissingText : view.Mac;
        string? macCopy = IsMissingText(macText) ? null : macText;

        view.KvCard.Child = BuildTitleFirstKvGrid((KvTileSpec[])[
            BuildIpSpec(L10n.Get("Dev_Ipv4"), ipv4, wide: false),
            new KvTileSpec(L10n.Get("Dev_Mac"), macText, CopyValue: macCopy),
            BuildIpSpec(L10n.Get("Dev_Ipv6"), ipv6, wide: true)
        ]);
    }

    private Button CopyAddressButton(string address, string type)
    {
        var icon = new FontIcon { Glyph = "\uE8C8", FontSize = 12, Opacity = .5 };
        var text = new TextBlock
        {
            Text = address,
            FontFamily = AppFonts.Monospace,
            FontSize = 13,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center
        };
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.Children.Add(text);
        Grid.SetColumn(icon, 1);
        grid.Children.Add(icon);
        var button = new Button
        {
            Content = grid,
            HorizontalAlignment = HorizontalAlignment.Left,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = 28,
            Padding = new Thickness(4, 2, 4, 2),
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"]
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, L10n.Format("Dev_CopyTypeAria", type, address));
        ToolTipService.SetToolTip(button, L10n.Get("Dev_CopyTooltip"));
        button.Click += async (_, _) =>
        {
            try
            {
                var data = new DataPackage();
                data.SetText(address);
                Clipboard.SetContent(data);
                icon.Glyph = "\uE73E";
                icon.Opacity = 1;
                ToolTipService.SetToolTip(button, L10n.Get("Dev_Copied"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, L10n.Get("Dev_Copied"));
                await Task.Delay(1600);
                icon.Glyph = "\uE8C8";
                icon.Opacity = .5;
                ToolTipService.SetToolTip(button, L10n.Get("Dev_CopyTooltip"));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, "");
            }
            catch (Exception error)
            {
                ShowError(L10n.Format("Dev_CopyAddrFailed", error.Message));
            }
        };
        return button;
    }

    private void UpdateDeviceRates(VmQueryRow row)
    {
        foreach (var disk in row.GetCollection(VmQueryCollection.Storage).Rows)
            if (diskRates.TryGetValue(disk.Key, out var rate))
            {
                var read = disk.Get(VmStorageFields.ReadBytesPerSecond);
                var write = disk.Get(VmStorageFields.WriteBytesPerSecond);
                rate.Update(read.HasValue ? read.Value : null, write.HasValue ? write.Value : null);
            }
        foreach (var adapter in row.GetCollection(VmQueryCollection.NetworkAdapters).Rows)
            if (networkRates.TryGetValue(adapter.Key, out var rate))
            {
                if (networkByKey.TryGetValue(adapter.Key, out var netEntry) && !netEntry.Connected)
                {
                    rate.SetInactive();
                    continue;
                }
                var send = adapter.Get(VmNetworkFields.SendBytesPerSecond);
                var receive = adapter.Get(VmNetworkFields.ReceiveBytesPerSecond);
                rate.Update(send.HasValue ? send.Value : null, receive.HasValue ? receive.Value : null);
            }
    }

    private sealed class TransferRateView
    {
        public Grid Charts { get; } = new() { ColumnSpacing = 8 };
        private readonly VmUsageChart first;
        private readonly VmUsageChart? second;
        private readonly Action<double?, double?, double?>? onUpdated;
        private double? firstValue, secondValue;

        public TransferRateView(bool network, bool singleReadOnly = false, Action<double?, double?, double?>? onUpdated = null)
        {
            this.onUpdated = onUpdated;
            first = new(L10n.Get(network ? "Dev_Send" : "Dev_Read"), VmUsageChartKind.Transfer);
            Charts.ColumnDefinitions.Add(new());
            Charts.Children.Add(first);
            if (!singleReadOnly)
            {
                second = new(L10n.Get(network ? "Dev_Receive" : "Dev_Write"), VmUsageChartKind.Transfer);
                Charts.ColumnDefinitions.Add(new());
                Grid.SetColumn(second, 1);
                Charts.Children.Add(second);
            }
        }

        public void SetAccentColor(Color? color)
        {
            first.SetAccentColor(color);
            second?.SetAccentColor(color);
        }

        public void Update(double? a, double? b)
        {
            if (a.HasValue) { firstValue = a; first.Add(a.Value, FormatRate(a.Value)); }
            else if (!firstValue.HasValue) first.SetUnavailable();
            if (second == null)
            {
                if (firstValue.HasValue)
                    onUpdated?.Invoke(firstValue, 0, firstValue.Value);
                return;
            }
            if (b.HasValue) { secondValue = b; second.Add(b.Value, FormatRate(b.Value)); }
            else if (!secondValue.HasValue) second.SetUnavailable();
            if (firstValue.HasValue && secondValue.HasValue)
                onUpdated?.Invoke(firstValue, secondValue, firstValue.Value + secondValue.Value);
        }

        public void SetUnavailable()
        {
            if (!firstValue.HasValue) first.SetUnavailable();
            if (second != null && !secondValue.HasValue) second.SetUnavailable();
        }

        public void SetInactive()
        {
            first.SetInactive();
            second?.SetInactive();
            firstValue = secondValue = null;
            onUpdated?.Invoke(null, null, null);
        }

        public void Clear()
        {
            first.Clear();
            second?.Clear();
            firstValue = secondValue = null;
        }

        internal void RestoreFrom(TransferRateView previous)
        {
            first.RestoreFrom(previous.first);
            if (second != null && previous.second != null)
                second.RestoreFrom(previous.second);
            firstValue = previous.firstValue;
            secondValue = previous.secondValue;
        }

        internal (double[] FirstSamples, string FirstLabel, double? FirstValue, double[]? SecondSamples, string? SecondLabel, double? SecondValue) CaptureHistory()
        {
            var (fSamples, fLabel) = first.CaptureHistory();
            if (second == null) return (fSamples, fLabel, firstValue, null, null, null);
            var (sSamples, sLabel) = second.CaptureHistory();
            return (fSamples, fLabel, firstValue, sSamples, sLabel, secondValue);
        }

        internal void RestoreHistory(double[] firstSamples, string firstLabel, double? savedFirst, double[]? secondSamples, string? secondLabel, double? savedSecond)
        {
            first.RestoreHistory(firstSamples, firstLabel);
            firstValue = savedFirst;
            if (second != null && secondSamples != null)
            {
                second.RestoreHistory(secondSamples, secondLabel ?? string.Empty);
                secondValue = savedSecond;
            }
        }

        internal void Redraw()
        {
            first.Redraw();
            second?.Redraw();
        }
    }

    private static readonly Regex CheckpointAvhdNameRegex = new(
        @"^(.+)_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.(avhdx|avhd)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsCheckpointDiffPath(string path)
    {
        string ext = System.IO.Path.GetExtension(path);
        return string.Equals(ext, ".avhdx", StringComparison.OrdinalIgnoreCase)
            || string.Equals(ext, ".avhd", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolveCheckpointDisplayTitle(string fileName, string basePath)
    {
        if (!string.IsNullOrWhiteSpace(basePath))
        {
            string baseName = System.IO.Path.GetFileName(basePath);
            if (!string.IsNullOrWhiteSpace(baseName)) return baseName;
        }
        var match = CheckpointAvhdNameRegex.Match(fileName);
        if (match.Success)
        {
            string ext = string.Equals(match.Groups[2].Value, "avhd", StringComparison.OrdinalIgnoreCase) ? ".vhd" : ".vhdx";
            return match.Groups[1].Value + ext;
        }
        return fileName;
    }
}
