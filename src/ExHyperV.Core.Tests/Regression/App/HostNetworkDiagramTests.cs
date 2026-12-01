using ExHyperV.App.UI.Pages.Host;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
public sealed class HostNetworkDiagramTests
{
    private static SwitchUpstreamAdapter Nic(string name, uint metric, bool up = true) =>
        new(Guid.NewGuid(), "", "same model", name, up) { InterfaceMetric = metric };

    private static SwitchInfo Switch(HyperVSwitchKind kind, SwitchNatEngine engine, SwitchUpstreamAdapter[] host, params SwitchUpstreamAdapter[] uplinks) =>
        new() { Id = Guid.NewGuid().ToString(), SwitchName = "same switch", SwitchKind = kind, NatEngine = engine,
            SwitchType = kind == HyperVSwitchKind.External ? SwitchMode.Bridge : engine == SwitchNatEngine.None ? SwitchMode.Isolated : SwitchMode.NAT,
            HostPorts = host, Uplinks = uplinks, AllowManagementOS = host.Length > 0, NatHostPortIds = host.Select(n => n.ConnectionId).ToArray() };

    private static VmNetworkAdapterUsage Port(SwitchInfo sw, bool connected) => new(Guid.NewGuid(), "NIC", Guid.Parse(sw.Id),
        sw.SwitchName, connected, false, VlanOperationMode.Access, 7, null, [], null, null, [], null, null, null);

    private static VmNetworkUsageEntry Vm(params VmNetworkAdapterUsage[] ports) =>
        new(Guid.NewGuid(), "same VM", VmState.Running, ports.ToDictionary(p => p.DeviceId), null);

    [TestMethod]
    public void OfflineBindingDedicatedBridgeAndDisconnectedVmKeepTheirIdentity()
    {
        var usb = Nic("ASIX", 25, false);
        var other = Nic("USB", 25);
        var bridge = Switch(HyperVSwitchKind.External, SwitchNatEngine.None, [], usb);
        var isolated = Switch(HyperVSwitchKind.Private, SwitchNatEngine.None, []);
        var guest = Vm(Port(bridge, true), Port(isolated, false));
        var empty = Vm();
        var guests = new[] { guest, empty }.ToDictionary(v => v.VmId);
        var network = new HostNetworkInventory([bridge, isolated], [other, usb], guests, null, null);
        var diagram = HostNetworkDiagram.Build(network);
        var upstream = diagram.Boxes.Single(b => b.Kind == NetworkBoxKind.Uplink);
        var sw = diagram.Boxes.Single(b => b.Kind == NetworkBoxKind.Switch && b.Switch == bridge);
        Assert.AreEqual(usb.ConnectionId, upstream.Interface!.ConnectionId);
        Assert.AreEqual(88d, upstream.Height);
        Assert.AreEqual(64d, sw.Height);
        Assert.AreEqual(upstream.Mid, sw.Mid);
        Assert.AreEqual(2, diagram.Boxes.Count(b => b.Kind == NetworkBoxKind.Vm));
        Assert.AreEqual(2, diagram.Boxes.Count(b => b.Kind == NetworkBoxKind.GuestPort));
        Assert.AreEqual(1, diagram.Wires.Count(w => w.Kind == NetworkWireKind.GuestAttachment));
        Assert.IsFalse(diagram.Wires.Single(w => w.Kind == NetworkWireKind.Bridge).Online);
        Assert.IsFalse(diagram.Wires.Any(w => w.Kind == NetworkWireKind.ManagementReturn));
        Assert.AreEqual(1, network.ConnectedPorts(Guid.Parse(bridge.Id)).Count());
        Assert.IsFalse(network.ConnectedPorts(Guid.Parse(isolated.Id)).Any());
    }

    [TestMethod]
    public void FocusFollowsExplicitL2PortsAndOnlyConfirmedDefaultRoutes()
    {
        var usb = Nic("ASIX", 25);
        var share = Nic("management", 25) with { HasDefaultRoute = true, EffectiveRouteMetric = 12000 };
        var wlan = Nic("WLAN", 5000) with { IsPrimaryExit = true, HasDefaultRoute = true, EffectiveRouteMetric = 10000 };
        var tun = Nic("Tailscale", 5) with { Ipv4Addresses = ["169.254.83.107"], HasDefaultRoute = false };
        var gateway = Nic("gateway", 15) with { HasDefaultRoute = false };
        var lab = Nic("lab", 15);
        var ext = Switch(HyperVSwitchKind.External, SwitchNatEngine.None, [share], usb);
        var nat = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.HcnManaged, [gateway]);
        var local = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.None, [lab]);
        var vm = Vm(Port(nat, true), Port(local, true));
        var network = new HostNetworkInventory([ext, nat, local], [usb, wlan, tun], new Dictionary<Guid, VmNetworkUsageEntry> { [vm.VmId] = vm }, null, null);
        var diagram = HostNetworkDiagram.Build(network);
        string HostId(SwitchUpstreamAdapter n) => $"host:{n.ConnectionId:N}";
        var route = diagram.Wires.Where(w => w.Kind == NetworkWireKind.Route).ToList();
        Assert.AreEqual(2, route.Count);
        Assert.AreEqual(wlan.ConnectionId, route.Single(w => !w.Backup).From.Interface!.ConnectionId);
        Assert.AreEqual(share.ConnectionId, route.Single(w => w.Backup).From.Interface!.ConnectionId);
        var privateFocus = diagram.Focus($"sw:{Guid.Parse(local.Id):N}");
        Assert.IsTrue(privateFocus.Nodes.Contains(HostId(lab)));
        Assert.IsFalse(privateFocus.Nodes.Contains(HostId(share)));
        Assert.IsFalse(privateFocus.Edges.Any(w => w.Kind is NetworkWireKind.Route or NetworkWireKind.Bridge));
        Assert.AreEqual(0, diagram.Focus(HostId(tun)).Edges.Count);
        var gatewayFocus = diagram.Focus(HostId(gateway));
        Assert.IsFalse(gatewayFocus.Edges.Any(w => w.Kind is NetworkWireKind.Route or NetworkWireKind.GuestAttachment));
        var natFocus = diagram.Focus($"sw:{Guid.Parse(nat.Id):N}");
        Assert.IsTrue(natFocus.Nodes.Contains(HostId(wlan)));
        Assert.IsTrue(natFocus.SecondaryNodes.Contains(HostId(share)));
    }

    [TestMethod]
    public void MultipleHostPortsAndUplinksUseDistinctLanesAndStableRatesDoNotRebuild()
    {
        var usb = Nic("ASIX", 25);
        var ethernet = Nic("Ethernet", 25);
        var a = Nic("vEthernet A", 15);
        var b = Nic("vEthernet B", 15);
        var sw = Switch(HyperVSwitchKind.External, SwitchNatEngine.None, [a, b], usb, ethernet);
        var vm = Vm(Port(sw, true), Port(sw, true));
        HostNetworkInventory Snapshot(VmNetworkUsageEntry v) => new([sw], [usb, ethernet],
            new Dictionary<Guid, VmNetworkUsageEntry> { [v.VmId] = v }, null, null);
        var net = Snapshot(vm);
        var diagram = HostNetworkDiagram.Build(net);
        var returns = diagram.Wires.Where(w => w.Kind == NetworkWireKind.ManagementReturn).ToArray();
        Assert.AreEqual(2, returns.Length);
        Assert.AreNotEqual(returns[0].Lane, returns[1].Lane);
        Assert.AreEqual(2, diagram.Wires.Count(w => w.Kind == NetworkWireKind.Bridge));
        Assert.AreEqual(2, net.ConnectedPorts(Guid.Parse(sw.Id)).Count());
        Assert.AreEqual(1, net.ConnectedPorts(Guid.Parse(sw.Id)).Select(p => p.Vm.VmId).Distinct().Count());
        Assert.IsTrue(net.SameStructure(Snapshot(vm with { Adapters = vm.Adapters.ToDictionary(p => p.Key, p => p.Value with { SendBytesPerSec = 1200 }) })));
        Assert.IsFalse(net.SameStructure(Snapshot(vm with { State = null })));
    }

    [TestMethod]
    public void ReferenceLayoutHasTwoBridgePairsEightHostPortsAndSevenCompactSwitches()
    {
        var first = Nic("Ethernet", 25);
        var second = Nic("Ethernet 2", 30);
        var shared = Switch(HyperVSwitchKind.External, SwitchNatEngine.None, [Nic("Management", 25)], first);
        var dedicated = Switch(HyperVSwitchKind.External, SwitchNatEngine.None, [], second);
        var hcn = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.HcnManaged, [Nic("HCN", 5000)]);
        var winNat = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.WinNat, [Nic("WinNat", 5010)]);
        var ics = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.IcsShared, [Nic("ICS", 5020)]);
        var lab = Switch(HyperVSwitchKind.Internal, SwitchNatEngine.None, [Nic("Host-Only Lab", 5500)]);
        var isolated = Switch(HyperVSwitchKind.Private, SwitchNatEngine.None, []);
        var wlan = Nic("WLAN", 35) with { HasDefaultRoute = true, IsPrimaryExit = true };
        var guests = new[] { Vm(Port(shared, true), Port(dedicated, true)), Vm(Port(shared, true), Port(dedicated, true), Port(hcn, true)),
            Vm(Port(winNat, true), Port(ics, true), Port(lab, true), Port(isolated, true)) };
        var diagram = HostNetworkDiagram.Build(new([shared, dedicated, hcn, winNat, ics, lab, isolated],
            [first, second, wlan, Nic("Cellular", 280), Nic("TUN", 5)], guests.ToDictionary(v => v.VmId), null, null));
        var host = diagram.Boxes.Single(n => n.Kind == NetworkBoxKind.Host);
        var switches = diagram.Boxes.Where(n => n.Kind == NetworkBoxKind.Switch).ToArray();
        Assert.AreEqual(7, switches.Length);
        Assert.IsTrue(switches.All(n => n.Width == 256 && n.Height == 64 && n.X - host.X == 426));
        Assert.AreEqual(8, diagram.Boxes.Count(n => n.Owner == host.Id));
        Assert.AreEqual(3, diagram.Boxes.Count(n => n.Kind == NetworkBoxKind.Vm));
        Assert.IsTrue(diagram.Boxes.Where(n => n.Kind == NetworkBoxKind.Vm).All(n => n.X - host.X == 806 && n.Width == 310));
        var bridges = diagram.Wires.Where(w => w.Kind == NetworkWireKind.Bridge).ToArray();
        Assert.AreEqual(2, bridges.Length);
        Assert.IsTrue(bridges.All(w => w.From.Mid == w.To.Mid && w.From.Width == 288 && w.From.Height == 88 && w.From.Bottom < host.Y));
        var returnWire = diagram.Wires.Single(w => w.Kind == NetworkWireKind.ManagementReturn);
        Assert.IsTrue(returnWire.From.Switch == shared && returnWire.To.Owner == host.Id);
        Assert.IsTrue(switches.Single(s => s.Switch == hcn).Y > returnWire.To.Mid);
    }

    [TestMethod]
    public void ChartHistoryKeepsZeroAndGapsAndRejectsReplayedObservations()
    {
        var history = new NetworkRateHistory();
        var now = DateTimeOffset.UtcNow;
        NetworkThroughputReading Sample(int tick, PerformanceSampleState state, double? value = null) =>
            new(new(state, now.AddSeconds(tick)), value is double v ? new(v, 0, v) : null);
        history.Observe(Sample(1, PerformanceSampleState.WarmingUp));
        history.Observe(Sample(2, PerformanceSampleState.Valid, 0));
        history.Observe(Sample(3, PerformanceSampleState.Unavailable));
        Assert.IsFalse(history.Observe(Sample(2, PerformanceSampleState.Valid, 700)));
        history.Observe(Sample(4, PerformanceSampleState.Valid, 312_500_000));
        Assert.IsFalse(history.Observe(Sample(4, PerformanceSampleState.Valid, 0)));
        CollectionAssert.AreEqual(new double?[] { null, 0, null, 312_500_000 }, history.Points.Select(p => p?.BytesSentPerSec).ToArray());
        Assert.AreEqual(312_500_000d, history.Ceiling(1_000_000_000));
        Assert.AreEqual(1_250_000_000d, history.Ceiling(10_000_000_000));
    }
}
