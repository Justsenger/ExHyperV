using ExHyperV.App.UI.Pages.Host;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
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
        Assert.AreEqual(1, route.Count);
        Assert.AreEqual(wlan.ConnectionId, route.Single().From.Interface!.ConnectionId);
        Assert.IsFalse(route.Single().Backup);
        var privateFocus = diagram.Focus($"sw:{Guid.Parse(local.Id):N}");
        Assert.IsTrue(privateFocus.Nodes.Contains(HostId(lab)));
        Assert.IsFalse(privateFocus.Nodes.Contains(HostId(share)));
        Assert.IsFalse(privateFocus.Edges.Any(w => w.Kind is NetworkWireKind.Route or NetworkWireKind.Bridge));
        Assert.AreEqual(0, diagram.Focus(HostId(tun)).Edges.Count);
        var gatewayFocus = diagram.Focus(HostId(gateway));
        Assert.IsFalse(gatewayFocus.Edges.Any(w => w.Kind is NetworkWireKind.Route or NetworkWireKind.GuestAttachment));
        var natFocus = diagram.Focus($"sw:{Guid.Parse(nat.Id):N}");
        Assert.IsTrue(natFocus.Nodes.Contains(HostId(wlan)));
        Assert.IsFalse(natFocus.Nodes.Contains(HostId(share)));
        Assert.AreEqual(0, natFocus.SecondaryNodes.Count);
        Assert.AreEqual(0, natFocus.SecondaryEdges.Count);

        // Exit routes sort above non-exit tunnels and downstream vEthernet ports using EffectiveRouteMetric, keeping host-to-switch wires planar.
        CollectionAssert.AreEqual(
            new[] { HostId(wlan), HostId(share), HostId(tun), HostId(gateway), HostId(lab) },
            diagram.Boxes.Where(b => b.Kind == NetworkBoxKind.HostPort).OrderBy(b => b.Y).Select(b => b.Id).ToArray());
        Assert.AreEqual(10000L, HostNetworkDiagram.ExitRouteMetric(wlan));
        Assert.AreEqual(12000L, HostNetworkDiagram.ExitRouteMetric(share));
        Assert.IsNull(HostNetworkDiagram.ExitRouteMetric(tun));
        Assert.IsNull(HostNetworkDiagram.ExitRouteMetric(gateway));
        Assert.IsNull(HostNetworkDiagram.ExitRouteMetric(lab));
        var hostSwitchPairs = diagram.Wires
            .Where(w => w.Kind is NetworkWireKind.ManagementReturn or NetworkWireKind.HostAttachment)
            .Select(w => w.Kind == NetworkWireKind.ManagementReturn ? (HostY: w.To.Mid, SwY: w.From.Mid) : (HostY: w.From.Mid, SwY: w.To.Mid))
            .ToArray();
        for (int i = 0; i < hostSwitchPairs.Length; i++)
            for (int j = i + 1; j < hostSwitchPairs.Length; j++)
                Assert.IsTrue((hostSwitchPairs[i].HostY - hostSwitchPairs[j].HostY) * (hostSwitchPairs[i].SwY - hostSwitchPairs[j].SwY) >= 0);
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
        Assert.IsTrue(switches.Single(s => s.Switch == hcn).Y >= host.Y);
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

    [TestMethod]
    public void ConnectingDisconnectingHostAttachAndRenameKeepSwitchVmAndPortPositionsStable()
    {
        static SwitchInfo NamedSwitch(Guid id, string name, HyperVSwitchKind kind, SwitchNatEngine engine, params SwitchUpstreamAdapter[] host) =>
            new()
            {
                Id = id.ToString(),
                SwitchName = name,
                SwitchKind = kind,
                NatEngine = engine,
                SwitchType = kind == HyperVSwitchKind.External ? SwitchMode.Bridge : engine == SwitchNatEngine.None ? SwitchMode.Isolated : SwitchMode.NAT,
                HostPorts = host,
                Uplinks = [],
                AllowManagementOS = host.Length > 0,
                NatHostPortIds = host.Select(n => n.ConnectionId).ToArray()
            };

        static VmNetworkAdapterUsage NamedPort(Guid deviceId, string name, SwitchInfo? sw, bool connected) =>
            new(deviceId, name, sw == null ? null : Guid.Parse(sw.Id), sw?.SwitchName, connected, false,
                VlanOperationMode.Access, null, null, [], null, null, [], null, null, null);

        static VmNetworkUsageEntry NamedVm(Guid vmId, string name, params VmNetworkAdapterUsage[] ports) =>
            new(vmId, name, VmState.Running, ports.ToDictionary(p => p.DeviceId), null);

        static Dictionary<string, (double X, double Y)> Positions(HostNetworkDiagram diagram) =>
            diagram.Boxes
                .Where(b => b.Kind is NetworkBoxKind.Switch or NetworkBoxKind.Vm or NetworkBoxKind.GuestPort)
                .ToDictionary(b => b.Id, b => (b.X, b.Y));

        var defaultId = Guid.Parse("c08cb7b8-9b3c-408e-8e30-5e16a3aeb444");
        var isoAId = Guid.NewGuid();
        var isoBId = Guid.NewGuid();
        var wlan = Nic("WLAN", 25) with { HasDefaultRoute = true, IsPrimaryExit = true };
        var natHost = Nic("vEthernet (Default Switch)", 5000);
        var defaultSw = NamedSwitch(defaultId, "Default Switch", HyperVSwitchKind.Internal, SwitchNatEngine.HcnManaged, natHost);
        var isoA = NamedSwitch(isoAId, "Alpha", HyperVSwitchKind.Private, SwitchNatEngine.None);
        var isoB = NamedSwitch(isoBId, "Beta", HyperVSwitchKind.Private, SwitchNatEngine.None);

        var vm1Id = Guid.NewGuid();
        var vm2Id = Guid.NewGuid();
        var vm3Id = Guid.NewGuid();
        var vm4Id = Guid.NewGuid();
        var vm1P1 = Guid.NewGuid();
        var vm1P2 = Guid.NewGuid();
        var vm2P1 = Guid.NewGuid();
        var vm3P1 = Guid.NewGuid();
        var vm4P1 = Guid.NewGuid();

        var vms0 = new[]
        {
            NamedVm(vm1Id, "App", NamedPort(vm1P1, "NIC-1", null, false), NamedPort(vm1P2, "NIC-2", defaultSw, true)),
            NamedVm(vm2Id, "Build", NamedPort(vm2P1, "NIC-1", defaultSw, true)),
            NamedVm(vm3Id, "Client", NamedPort(vm3P1, "NIC-1", null, false)),
            NamedVm(vm4Id, "Db", NamedPort(vm4P1, "NIC-1", null, false))
        }.ToDictionary(v => v.VmId);

        var order = new HostNetworkLayoutOrder();
        var d0 = HostNetworkDiagram.Build(new([isoB, defaultSw, isoA], [wlan], vms0, null, null), order);
        var pos0 = Positions(d0);

        // 1. Connect/disconnect VM ports (including bottom VM -> Private switch): zero movement (pinned & stateless)
        var vms1 = new[]
        {
            NamedVm(vm1Id, "App", NamedPort(vm1P1, "NIC-1", isoB, true), NamedPort(vm1P2, "NIC-2", defaultSw, true)),
            NamedVm(vm2Id, "Build", NamedPort(vm2P1, "NIC-1", null, false)),
            NamedVm(vm3Id, "Client", NamedPort(vm3P1, "NIC-1", defaultSw, true)),
            NamedVm(vm4Id, "Db", NamedPort(vm4P1, "NIC-1", isoB, true))
        }.ToDictionary(v => v.VmId);

        var net1 = new HostNetworkInventory([isoB, defaultSw, isoA], [wlan], vms1, null, null);
        CollectionAssert.AreEqual(pos0, Positions(HostNetworkDiagram.Build(net1, order)));
        CollectionAssert.AreEqual(pos0, Positions(HostNetworkDiagram.Build(net1)));

        // 2. Attach Host OS to Beta (Private -> Internal): Beta does not jump above Alpha
        var isoBHost = Nic("vEthernet (Beta)", 5050);
        var isoBInternal = NamedSwitch(isoBId, "Beta", HyperVSwitchKind.Internal, SwitchNatEngine.None, isoBHost);
        var net2 = new HostNetworkInventory([isoBInternal, defaultSw, isoA], [wlan], vms1, null, null);
        var d2 = HostNetworkDiagram.Build(net2, order);
        var d2Stateless = HostNetworkDiagram.Build(net2);
        var expectedSwIds = new[] { $"sw:{defaultId:N}", $"sw:{isoAId:N}", $"sw:{isoBId:N}" };
        CollectionAssert.AreEqual(expectedSwIds, d2.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch).OrderBy(b => b.Y).Select(b => b.Id).ToArray());
        CollectionAssert.AreEqual(expectedSwIds, d2Stateless.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch).OrderBy(b => b.Y).Select(b => b.Id).ToArray());
        CollectionAssert.AreEqual(pos0, Positions(d2));

        // 3. Rename Beta -> AAA and convert to NAT: pinned order keeps exact switch & VM coordinates
        var isoBRenamed = NamedSwitch(isoBId, "AAA", HyperVSwitchKind.Internal, SwitchNatEngine.IcsShared, isoBHost);
        var d3 = HostNetworkDiagram.Build(new([isoBRenamed, defaultSw, isoA], [wlan], vms1, null, null), order);
        CollectionAssert.AreEqual(pos0, Positions(d3));

        // 4. Create new switch "A-New": appends after existing switches instead of displacing them
        var newId = Guid.NewGuid();
        var newSw = NamedSwitch(newId, "A-New", HyperVSwitchKind.Private, SwitchNatEngine.None);
        var d4 = HostNetworkDiagram.Build(new([newSw, isoBRenamed, defaultSw, isoA], [wlan], vms1, null, null), order);
        CollectionAssert.AreEqual(
            new[] { $"sw:{defaultId:N}", $"sw:{isoAId:N}", $"sw:{isoBId:N}", $"sw:{newId:N}" },
            d4.Boxes.Where(b => b.Kind == NetworkBoxKind.Switch).OrderBy(b => b.Y).Select(b => b.Id).ToArray());
    }
}
