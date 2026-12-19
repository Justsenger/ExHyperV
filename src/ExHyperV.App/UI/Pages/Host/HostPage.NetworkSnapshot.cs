using ExHyperV.App.Backend;
#if DEBUG
using System.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
#endif

namespace ExHyperV.App.UI.Pages.Host;

#if DEBUG
public sealed partial class HostPage
{
    internal bool IsNetworkSnapshotPage { get; private set; }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        IsNetworkSnapshotPage = e.Parameter is "snapshot-network-host";
        if (IsNetworkSnapshotPage) IsHitTestVisible = false;
    }

    internal void ShowDebugFeedbackForSnapshot(string kind, string text, bool openDetails)
    {
        ClearSettingsNotice();
        HideSuccessToast();
        if (kind == "toast")
        {
            HostNoticeBanner.ShowSuccess(text);
            return;
        }
        var severity = kind switch
        {
            "banner-warning" => InfoBarSeverity.Warning,
            "banner-info" => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Error
        };
        if (openDetails)
            HostNoticeBanner.ShowDebugDetailsDialog(text, severity);
        else
            HostNoticeBanner.Show(text, severity);
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        ClearSettingsNotice();
        HideSuccessToast();
    }

    private sealed record NetworkCapture(HostInventorySnapshot Inventory, IReadOnlyList<HostLiveSample> Samples);
    private NetworkCapture? snapshotLive;
    private NetworkCapture? snapshotExample;
    private bool attemptedLiveRead;

    internal async Task<string> ShowNetworkSnapshotAsync(string target)
    {
        if (!IsNetworkSnapshotPage) throw new InvalidOperationException(nameof(IsNetworkSnapshotPage));
        if (target == "host-cpu-shared")
        {
            activeTabIndex = 0;
            PageTabs.Select(0);
            var (report, runningVms) = MakeCpuSharedExample();
            inventory = inventory with
            {
                CpuModel = "Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz",
                LogicalProcessorCount = report.Threads.Count,
                RunningScheduler = HyperVSchedulerType.Classic
            };
            overviewView.ApplyInventory(inventory);
            LoadingBar.Visibility = Visibility.Collapsed;
            UpdateVisibleTab();
            overviewView.ShowCpuSharedForSnapshot(report, runningVms);
            UpdateLayout();
            return "sample";
        }
        if (target is "host-settings" or "host-settings-scheduler" or "host-settings-compat"
            or "host-settings-spoof-confirm" or "host-settings-spoof-client-confirm")
        {
            activeTabIndex = 1;
            PageTabs.Select(1);
            inventory = MakeSettingsExample();
            LoadingBar.Visibility = Visibility.Collapsed;
            UpdateVisibleTab();
            settingsView?.ApplyInventory(inventory);
            string subKey = target switch
            {
                "host-settings-scheduler" => "scheduler",
                "host-settings-compat" or "host-settings-spoof-confirm" or "host-settings-spoof-client-confirm" => "compat",
                _ => "general"
            };
            settingsView?.SelectSection(subKey);
            UpdateLayout();
            if (target is "host-settings-spoof-confirm" or "host-settings-spoof-client-confirm" && XamlRoot != null)
            {
                bool toServer = target == "host-settings-spoof-confirm";
                var confirm = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get(toServer ? "Host_Set_ServerSpoof_ToServerTitle" : "Host_Set_ServerSpoof_ConfirmTitle"),
                    Content = new TextBlock
                    {
                        Text = L10n.Get(toServer ? "Host_Set_ServerSpoof_ConfirmToServer" : "Host_Set_ServerSpoof_ConfirmToClient"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = L10n.Get(toServer ? "Host_Set_ServerSpoof_ToServerBtn" : "Common_Confirm"),
                    PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                    CloseButtonText = L10n.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.None
                };
                _ = confirm.ShowAsync();
                await Task.Delay(180);
            }
            return "sample";
        }
        if (target is "host-env" or "host-mem" or "host-gpu" or "host-npu" or "host-storage")
        {
            activeTabIndex = 0;
            PageTabs.Select(0);
            var (section, slices) = target switch
            {
                "host-mem" => (HostOverviewSection.Memory, HostInventorySlices.Compute),
                "host-gpu" => (HostOverviewSection.Gpu, HostInventorySlices.Gpu),
                "host-npu" => (HostOverviewSection.Npu, HostInventorySlices.Gpu),
                "host-storage" => (HostOverviewSection.Storage, HostInventorySlices.Storage),
                _ => (HostOverviewSection.Env, HostInventorySlices.Environment)
            };
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                var tok = cts.Token;
                inventory = await Task.Run(() => sampler.LoadSlicesAsync(inventory, slices, tok), tok).WaitAsync(tok);
                overviewView.ApplyInventory(inventory);
                LoadingBar.Visibility = Visibility.Collapsed;
                UpdateVisibleTab();
                overviewView.SelectSectionForSnapshot(section);

                if (section == HostOverviewSection.Memory)
                {
                    var memSample = await Task.Run(() =>
                    {
                        var mem = AppBackend.Current.Host.TryReadHostMemoryMiB();
                        var nodes = AppBackend.Current.Host.TryReadHostMemoryNodes();
                        return new HostLiveSample
                        {
                            Memory = mem is { TotalMiB: > 0 } m && m.AvailableMiB <= m.TotalMiB
                                ? new((m.TotalMiB - m.AvailableMiB) / 1024d, m.TotalMiB / 1024d, m.AvailableMiB / 1024d,
                                    (int)Math.Round(100d * (m.TotalMiB - m.AvailableMiB) / m.TotalMiB))
                                : null,
                            MemoryNodes = nodes.Count > 0 ? nodes : null
                        };
                    }, tok).WaitAsync(tok);
                    overviewView.ApplyProcessorAndMemory(memSample);
                }

                if (section is HostOverviewSection.Memory or HostOverviewSection.Gpu or HostOverviewSection.Npu or HostOverviewSection.Storage)
                {
                    var scope = overviewView.GetTelemetryScope();
                    var backend = AppBackend.Current;
                    using var devices = backend.Host.CreateDeviceTelemetry();
                    using var network = backend.Host.CreateNetworkTelemetry();
                    await using var vmQuery = backend.Query.CreateScope();
                    var devSample = await Task.Run(
                        () => HostTelemetrySampler.SampleDevicesAsync(inventory, devices, network, scope, refreshVms: true, tok, vmQuery),
                        tok).WaitAsync(tok);
                    if (section is HostOverviewSection.Gpu or HostOverviewSection.Npu)
                    {
                        await Task.Delay(300, tok);
                        devSample = await Task.Run(
                            () => HostTelemetrySampler.SampleDevicesAsync(inventory, devices, network, scope, refreshVms: section == HostOverviewSection.Gpu, tok, vmQuery),
                            tok).WaitAsync(tok);
                    }
                    overviewView.ApplyDeviceSample(devSample);
                }
            }
            catch
            {
                overviewView.ApplyInventory(inventory);
                LoadingBar.Visibility = Visibility.Collapsed;
                UpdateVisibleTab();
                overviewView.SelectSectionForSnapshot(section);
            }
            UpdateLayout();
            return "live";
        }
        if (!attemptedLiveRead)
        {
            attemptedLiveRead = true;
            snapshotLive = await TryReadNetworkCaptureAsync();
        }
        bool needsWmiSwitch = target == "host-network-edit";
        bool needsSwitch = target is "host-network-focused" or "host-network-edit";
        var live = snapshotLive?.Inventory.Network;
        bool hasWmi = live?.Switches.Any(s => Guid.TryParse(s.Id, out _) && !HostUiHelpers.IsHcnSwitch(s)) == true;
        bool useLive = live != null && (!needsWmiSwitch || hasWmi) &&
            (live.Switches.Any(s => Guid.TryParse(s.Id, out _)) && live.Switches.Count >= 3 ||
            !needsSwitch && live.Switches.Count >= 3);
        var capture = useLive ? snapshotLive! : (snapshotExample ??= MakeNetworkExample());
        inventory = capture.Inventory;
        activeTabIndex = 0;
        PageTabs.Select(0);
        overviewView.ApplyInventory(inventory);
        foreach (var sample in capture.Samples) overviewView.ApplyDeviceSample(sample);
        LoadingBar.Visibility = Visibility.Collapsed;
        UpdateVisibleTab();
        overviewView.ShowNetworkForSnapshot(
            focused: target == "host-network-focused",
            openEditDrawer: target == "host-network-edit");
        UpdateLayout();
        return useLive ? "live" : "sample";
    }

    private async Task<NetworkCapture?> TryReadNetworkCaptureAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var initial = inventory;
        HostInventorySnapshot loaded;
        try
        {
            loaded = await Task.Run(() => sampler.LoadSlicesAsync(initial, HostInventorySlices.Network, token), token).WaitAsync(token);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Snapshot network inventory: {0}", ex.Message);
            return null;
        }
        if (loaded.Network is not { } net || net.Interfaces.Count == 0 && net.Switches.Count == 0)
            return new(loaded, (HostLiveSample[])[]);

        try
        {
            var samples = await Task.Run(async () =>
            {
                var host = AppBackend.Current.Host;
                using var devices = host.CreateDeviceTelemetry();
                using var monitor = host.CreateNetworkTelemetry();
                var scope = new HostTelemetryScope(false, false, false, false, false, false, IncludeNetworkRates: true);
                var first = await HostTelemetrySampler.SampleDevicesAsync(loaded, devices, monitor, scope, false, token);
                await Task.Delay(650, token);
                var second = await HostTelemetrySampler.SampleDevicesAsync(loaded, devices, monitor, scope, false, token);
                return new[] { first, second };
            }, token).WaitAsync(token);
            return new(loaded, samples);
        }
        catch (Exception ex)
        {
            Trace.TraceWarning("Snapshot network samples: {0}", ex.Message);
            return new(loaded, (HostLiveSample[])[]);
        }
    }

    private static HostInventorySnapshot MakeSettingsExample() => new()
    {
        LoadedSlices = HostInventorySlices.Environment | HostInventorySlices.Settings,
        HostSettings = new HyperVHostSettings(
            EnhancedSessionModeEnabled: true,
            DefaultVirtualMachinePath: VmCreateService.DefaultVmDirectory,
            DefaultVirtualHardDiskPath: VmCreateService.DefaultDiskDirectory,
            MinimumMacAddress: "00-15-5D-01-00-00",
            MaximumMacAddress: "00-15-5D-01-FF-FF"),
        VolumeAutoMountEnabled = true,
        GpuRestrictionsRelaxed = false,
        NativeNvmeSupported = true,
        NativeNvmeEnabled = false,
        OpenHclFromFileEnabled = false,
        NumaSpanningEnabled = true,
        RunningScheduler = HyperVSchedulerType.Classic,
        ConfiguredScheduler = HyperVSchedulerType.Classic,
        LogicalProcessorCount = 12,
        CpuModel = "Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz"
    };

    private static NetworkCapture MakeNetworkExample()
    {
        static Guid Id(int n) => new(n, 0, 0, new byte[8]);
        static SwitchUpstreamAdapter Nic(int n, string name, string model, string ip, AdapterMediaKind media = AdapterMediaKind.Wired, bool management = false, uint metric = 25) =>
            new(Id(n), $"DEV-{n}", model, name, true)
            {
                InterfaceIndex = (uint)n,
                InterfaceMetric = metric,
                MediaKind = media,
                Ipv4Addresses = string.IsNullOrEmpty(ip) ? Array.Empty<string>() : new[] { ip },
                IsManagementPort = management
            };

        var eth1 = Nic(1, L10n.Sample("以太网", "Ethernet"), "Intel(R) Ethernet Controller I226-V", "", AdapterMediaKind.Wired, false, 25);
        var eth2 = Nic(2, L10n.Sample("以太网 2", "Ethernet 2"), "Intel(R) X550 10GbE Dual Port", "", AdapterMediaKind.Wired, false, 30);
        var tun = Nic(3, "Clash TUN", "Meta / Wintun Userspace Tunnel", "198.18.0.1", AdapterMediaKind.Tunnel, false, 5) with
        { HasDefaultRoute = true, DefaultRouteNextHop = "198.18.0.2", EffectiveRouteMetric = 5, IsPrimaryExit = true };
        var veExt = Nic(4, "vEthernet (External vSwitch)", "Hyper-V Virtual Ethernet Adapter", "192.168.1.100", AdapterMediaKind.Wired, true, 25) with
        { HasDefaultRoute = true, DefaultRouteNextHop = "192.168.1.1", EffectiveRouteMetric = 25 };
        var wifi = Nic(5, "WLAN", "Qualcomm FastConnect 7800 Wi-Fi 7", "192.168.1.108", AdapterMediaKind.WiFi, false, 35) with
        { HasDefaultRoute = true, DefaultRouteNextHop = "192.168.1.1", EffectiveRouteMetric = 35 };
        var cell = Nic(6, L10n.Sample("手机网络", "Cellular"), "Qualcomm Snapdragon Cellular Modem", "10.168.42.19", AdapterMediaKind.Cellular, false, 280) with
        { HasDefaultRoute = true, DefaultRouteNextHop = "10.168.42.1", EffectiveRouteMetric = 280 };
        var veDef = Nic(7, "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "172.30.240.1", AdapterMediaKind.Wired, true, 5000);
        var veWsl = Nic(8, "vEthernet (WSL (Hyper-V firewall))", "Hyper-V Virtual Ethernet Adapter", "172.24.160.1", AdapterMediaKind.Wired, true, 5010);
        var veWinNat = Nic(9, "vEthernet (Dev WinNat)", "Hyper-V Virtual Ethernet Adapter", "192.168.50.1", AdapterMediaKind.Wired, true, 5020);
        var veIcs = Nic(10, "vEthernet (ICS Shared Net)", "Hyper-V Virtual Ethernet Adapter", "192.168.137.1", AdapterMediaKind.Wired, true, 5030);
        var veHostOnly = Nic(11, "vEthernet (Host-Only Lab)", "Hyper-V Virtual Ethernet Adapter", "10.20.0.1", AdapterMediaKind.Wired, true, 5040);

        Guid defId = Guid.Parse("c08cb7b8-9b3c-408e-8e30-5e16a3aeb444");
        var swExt = new SwitchInfo
        {
            Id = Id(21).ToString(), SwitchName = "External vSwitch",
            SwitchKind = HyperVSwitchKind.External, SwitchType = SwitchMode.Bridge,
            NatEngine = SwitchNatEngine.None, AllowManagementOS = true,
            Uplinks = new[] { eth1 }, Upstream = eth1, HostPorts = new[] { veExt }
        };
        var swDed = new SwitchInfo
        {
            Id = Id(22).ToString(), SwitchName = "External Dedicated",
            SwitchKind = HyperVSwitchKind.External, SwitchType = SwitchMode.Bridge,
            NatEngine = SwitchNatEngine.None, AllowManagementOS = false,
            Uplinks = new[] { eth2 }, Upstream = eth2, HostPorts = Array.Empty<SwitchUpstreamAdapter>()
        };
        var swDef = new SwitchInfo
        {
            Id = defId.ToString(), SwitchName = "Default Switch",
            SwitchKind = HyperVSwitchKind.Internal, SwitchType = SwitchMode.NAT,
            NatEngine = SwitchNatEngine.HcnManaged, AllowManagementOS = true,
            HostPorts = new[] { veDef }, NatHostPortIds = new[] { veDef.ConnectionId }, SubnetPrefix = "172.30.240.0/20"
        };
        var swWsl = new SwitchInfo
        {
            Id = Id(23).ToString(), SwitchName = "WSL (Hyper-V firewall)",
            SwitchKind = HyperVSwitchKind.Internal, SwitchType = SwitchMode.NAT,
            NatEngine = SwitchNatEngine.HcnManaged, AllowManagementOS = true,
            HostPorts = new[] { veWsl }, NatHostPortIds = new[] { veWsl.ConnectionId }, SubnetPrefix = "172.24.160.0/20"
        };
        var swWinNat = new SwitchInfo
        {
            Id = Id(24).ToString(), SwitchName = "Dev WinNat",
            SwitchKind = HyperVSwitchKind.Internal, SwitchType = SwitchMode.NAT,
            NatEngine = SwitchNatEngine.WinNat, AllowManagementOS = true,
            HostPorts = new[] { veWinNat }, NatHostPortIds = new[] { veWinNat.ConnectionId }, SubnetPrefix = "192.168.50.0/24"
        };
        var swIcs = new SwitchInfo
        {
            Id = Id(25).ToString(), SwitchName = "ICS Shared Net",
            SwitchKind = HyperVSwitchKind.Internal, SwitchType = SwitchMode.NAT,
            NatEngine = SwitchNatEngine.IcsShared, AllowManagementOS = true,
            Upstream = cell, HostPorts = new[] { veIcs }, NatHostPortIds = new[] { veIcs.ConnectionId }, SubnetPrefix = "192.168.137.0/24"
        };
        var swHostOnly = new SwitchInfo
        {
            Id = Id(26).ToString(), SwitchName = "Host-Only Lab",
            SwitchKind = HyperVSwitchKind.Internal, SwitchType = SwitchMode.Isolated,
            NatEngine = SwitchNatEngine.None, AllowManagementOS = true,
            HostPorts = new[] { veHostOnly }
        };
        var swIso = new SwitchInfo
        {
            Id = Id(27).ToString(), SwitchName = "Lab Isolated",
            SwitchKind = HyperVSwitchKind.Private, SwitchType = SwitchMode.Isolated,
            NatEngine = SwitchNatEngine.None, AllowManagementOS = false,
            HostPorts = Array.Empty<SwitchUpstreamAdapter>()
        };

        static VmNetworkAdapterUsage Port(int id, string name, SwitchInfo? sw, bool connected, string ip, bool running) =>
            new(Id(id), name, sw != null ? Guid.Parse(sw.Id) : null, sw?.SwitchName, connected, false,
                VlanOperationMode.Off, null, null, Array.Empty<int>(), null, null,
                string.IsNullOrEmpty(ip) ? Array.Empty<string>() : new[] { ip }, "Guest",
                running && connected ? 140_000UL : null, running && connected ? 620_000UL : null);

        string defaultAdapter = L10n.Sample("网络适配器", "Network adapter");
        var vm1Ports = new[]
        {
            Port(101, defaultAdapter, swExt, true, "192.168.1.142", true),
            Port(102, L10n.Sample("隔离测试网卡", "Isolated test adapter"), swIso, true, "10.99.0.11", true)
        };
        var vm2Ports = new[] { Port(201, defaultAdapter, swDef, true, "172.30.244.18", true) };
        var vm3Ports = new[]
        {
            Port(301, defaultAdapter, swWinNat, true, "192.168.50.12", true),
            Port(302, L10n.Sample("备用网卡", "Backup adapter"), null, false, "", true)
        };
        var vm4Ports = new[] { Port(401, defaultAdapter, swHostOnly, true, "", false) };

        var vms = new VmNetworkUsageEntry[]
        {
            new(Id(100), "Win11-Dev", VmState.Running, vm1Ports.ToDictionary(p => p.DeviceId), null),
            new(Id(200), "Ubuntu-24.04", VmState.Running, vm2Ports.ToDictionary(p => p.DeviceId), null),
            new(Id(300), "Docker-Node", VmState.Running, vm3Ports.ToDictionary(p => p.DeviceId), null),
            new(Id(400), "Lab-Offline", VmState.PoweredOff, vm4Ports.ToDictionary(p => p.DeviceId), null)
        };

        var allSwitches = new[] { swExt, swDed, swDef, swWsl, swWinNat, swIcs, swHostOnly, swIso };
        var allInterfaces = new[] { eth1, eth2, tun, veExt, wifi, cell, veDef, veWsl, veWinNat, veIcs, veHostOnly };
        var network = new HostNetworkInventory(allSwitches, allInterfaces, vms.ToDictionary(vm => vm.VmId), null, null);

        var samples = new List<HostLiveSample>();
        var time = DateTimeOffset.UnixEpoch.AddSeconds(10);
        NetworkThroughputReading R(double tx, double rx) => new(new(PerformanceSampleState.Valid, time), new(tx, rx, tx + rx));
        samples.Add(new()
        {
            Network = new(
                allInterfaces.ToDictionary(n => n.ConnectionId, n => n == tun ? R(175_000, 775_000) : n == eth1 ? R(420_000, 1_900_000) : R(30_000, 110_000)),
                allSwitches.ToDictionary(s => Guid.Parse(s.Id), s => s == swExt ? R(380_000, 1_750_000) : s == swDef ? R(95_000, 340_000) : R(18_000, 62_000)))
        });

        return new(new HostInventorySnapshot { LoadedSlices = HostInventorySlices.Network, Network = network }, samples);
    }

    private static (HostCpuThreadReport Report, IReadOnlyList<HostRunningVmEntry> RunningVms) MakeCpuSharedExample()
    {
        var now = DateTimeOffset.UtcNow;
        var sample = new PerformanceSampleInfo(PerformanceSampleState.Valid, now);
        (int host, int guest)[] pairs =
        [
            (12, 0), (18, 4), (34, 8), (48, 2),
            (15, 0), (22, 6), (8, 0), (10, 0),
            (6, 28), (12, 14), (4, 65), (0, 100)
        ];
        var threads = new HostCpuThreadSnapshot[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            var (h, g) = pairs[i];
            threads[i] = new HostCpuThreadSnapshot
            {
                LogicalProcessorIndex = i,
                CoreType = i < 4 ? CpuCoreType.Efficient : CpuCoreType.Performance,
                TotalUsagePercent = h + g,
                HostUsagePercent = h,
                UnattributedGuestUsagePercent = g,
                Consumers = h > 0
                    ? new[] { new HostCpuThreadConsumerUsage { IsHost = true, Name = "Host", UsagePercent = h } }
                    : Array.Empty<HostCpuThreadConsumerUsage>(),
                Sample = sample
            };
        }
        var report = new HostCpuThreadReport
        {
            SchedulerType = HyperVSchedulerType.Classic,
            AttributionSource = HostCpuAttributionSource.PerformanceCounter,
            ObservedAtUtc = now,
            Sample = sample,
            Threads = threads
        };
        var vms = new HostRunningVmEntry[]
        {
            new(Guid.NewGuid(), "test"),
            new(Guid.NewGuid(), "NewVM (5)"),
            new(Guid.NewGuid(), "ubuntu-dev")
        };
        return (report, vms);
    }
}
#endif
