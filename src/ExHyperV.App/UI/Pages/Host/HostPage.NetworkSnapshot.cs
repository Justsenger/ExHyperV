#if DEBUG
using System.Diagnostics;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
#endif

namespace ExHyperV.App.UI.Pages.Host;

#if DEBUG
public sealed partial class HostPage
{
    internal bool IsNetworkSnapshotPage { get; init; }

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
        if (!attemptedLiveRead)
        {
            attemptedLiveRead = true;
            snapshotLive = await TryReadNetworkCaptureAsync();
        }
        bool needsSwitch = target is "host-network-focused" or "host-switches";
        var live = snapshotLive?.Inventory.Network;
        bool useLive = live != null && (live.Switches.Any(s => Guid.TryParse(s.Id, out _)) ||
            !needsSwitch && (live.Interfaces.Count > 0 || target == "host-network" && live.Vms.Count > 0));
        var capture = useLive ? snapshotLive! : (snapshotExample ??= MakeNetworkExample());
        inventory = capture.Inventory;
        activeTabIndex = target == "host-switches" ? 2 : 0;
        PageTabs.Select(activeTabIndex);
        // This page does not start the normal inventory timer or sampling loops.
        // All targets see immutable observations with explicitly recorded provenance.
        if (activeTabIndex == 0)
        {
            overviewView.ApplyInventory(inventory);
            foreach (var sample in capture.Samples) overviewView.ApplyDeviceSample(sample);
        }
        else if (activeTabIndex == 2)
        {
            switchesView?.ApplyInventory(inventory);
        }
        LoadingBar.Visibility = Visibility.Collapsed;
        UpdateVisibleTab();
        if (activeTabIndex == 0) overviewView.ShowNetworkForSnapshot(target == "host-network-focused");
        if (activeTabIndex == 2) switchesView!.ExpandFirstForSnapshot();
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
            return new(loaded, []);

        // Telemetry failure leaves the real inventory intact. Never attach example rates to live ports.
        try
        {
            var samples = await Task.Run(async () =>
            {
                using var devices = new HostDeviceTelemetryService();
                using var monitor = new HostNetworkTelemetryService();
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
            return new(loaded, []);
        }
    }

    private static NetworkCapture MakeNetworkExample()
    {
        static Guid Id(int n) => new(n, 0, 0, new byte[8]);
        static SwitchUpstreamAdapter Nic(int n, string name, string model, string ip, bool management = false) =>
            new(Id(n), "", model, name, true) { InterfaceIndex = (uint)n, InterfaceMetric = management ? 15u : 25u,
                Ipv4Addresses = new[] { ip }, IsManagementPort = management, LinkSpeed = 2_500_000_000 };
        var lan = Nic(1, "Ethernet", "Snapshot Ethernet adapter", "192.0.2.10") with
        { HasDefaultRoute = true, DefaultRouteNextHop = "192.0.2.1", EffectiveRouteMetric = 35, IsPrimaryExit = true };
        var gateway = Nic(2, "vEthernet (Default Switch)", "Hyper-V Virtual Ethernet Adapter", "172.23.16.1", true);
        var local = Nic(3, "vEthernet (Host-Only Lab)", "Hyper-V Virtual Ethernet Adapter", "10.20.0.1", true);
        Guid natId = Guid.Parse("c08cb7b8-9b3c-408e-8e30-5e16a3aeb444");
        var nat = new SwitchInfo { Id = natId.ToString(), SwitchName = "Default Switch", SwitchKind = HyperVSwitchKind.Internal,
            SwitchType = SwitchMode.NAT, NatEngine = SwitchNatEngine.HcnManaged, AllowManagementOS = true,
            HostPorts = new[] { gateway }, NatHostPortIds = new[] { gateway.ConnectionId }, SubnetPrefix = "172.23.16.0/20" };
        var lab = new SwitchInfo { Id = Id(20).ToString(), SwitchName = "Host-Only Lab", SwitchKind = HyperVSwitchKind.Internal,
            SwitchType = SwitchMode.Isolated, AllowManagementOS = true, HostPorts = new[] { local } };
        static VmNetworkUsageEntry Guest(int n, string name, VmState state, SwitchInfo sw, string ip)
        {
            var port = new VmNetworkAdapterUsage(Id(n + 10), "Network Adapter", Guid.Parse(sw.Id), sw.SwitchName, true, false,
                VlanOperationMode.Off, null, null, Array.Empty<int>(), null, null, string.IsNullOrEmpty(ip) ? Array.Empty<string>() : new[] { ip }, "Guest", state == VmState.Running ? 250_000UL : null,
                state == VmState.Running ? 1_050_000UL : null);
            return new(Id(n), name, state, new Dictionary<Guid, VmNetworkAdapterUsage> { [port.DeviceId] = port }, null);
        }
        var vms = new[] { Guest(100, "Snapshot VM", VmState.Running, nat, "172.23.16.10"),
            Guest(200, "Snapshot Lab", VmState.PoweredOff, lab, "") };
        var network = new HostNetworkInventory(new[] { nat, lab }, new[] { lan }, vms.ToDictionary(vm => vm.VmId), null, null);
        var samples = new List<HostLiveSample>();
        for (int i = 0; i < 60; i++)
        {
            var time = DateTimeOffset.UnixEpoch.AddSeconds(i + 1);
            NetworkThroughputReading Reading(double tx, double rx)
            {
                double factor = .8 + .2 * Math.Sin(i / 5d);
                return new(new(PerformanceSampleState.Valid, time), new(tx * factor, rx * factor, (tx + rx) * factor));
            }
            samples.Add(new() { Network = new(
                network.Interfaces.ToDictionary(n => n.ConnectionId, n => n == lan ? Reading(29_000_000, 90_000_000) : Reading(80_000, 250_000)),
                network.Switches.ToDictionary(s => Guid.Parse(s.Id), s => s == nat ? Reading(50_000, 200_000) : Reading(0, 0))) });
        }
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
