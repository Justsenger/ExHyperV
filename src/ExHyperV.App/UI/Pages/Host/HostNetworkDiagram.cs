using ExHyperV.Models;

namespace ExHyperV.App.UI.Pages.Host;

internal enum NetworkBoxKind { Host, Vm, Switch, Uplink, HostPort, GuestPort, EmptySwitches, EmptyVms }
internal enum NetworkWireKind { Bridge, ManagementReturn, HostAttachment, GuestAttachment, Route }

internal sealed record NetworkBox(string Id, NetworkBoxKind Kind, double X, double Width, double Height,
    string? Owner = null, SwitchInfo? Switch = null, SwitchUpstreamAdapter? Interface = null,
    VmNetworkUsageEntry? Vm = null, VmNetworkAdapterUsage? Port = null)
{
    internal double Y { get; set; }
    internal double Mid => Y + Height / 2;
    internal double Right => X + Width;
    internal double Bottom => Y + Height;
}

internal sealed record NetworkWire(NetworkBox From, NetworkBox To, NetworkWireKind Kind, bool Online, bool Backup = false, int Lane = 0);

internal sealed class HostNetworkDiagram
{
    internal List<NetworkBox> Boxes { get; } = [];
    internal List<NetworkWire> Wires { get; } = [];
    internal double BridgeBottom { get; private set; }
    internal const double PortHeight = 88, SwitchHeight = 64;
    private const double Header = 43, Step = 96, Top = 24;
    private static double ContainerHeight(int ports) => Header + Math.Max(1, ports) * Step + 3;

    internal static HostNetworkDiagram Build(HostNetworkInventory network)
    {
        var diagram = new HostNetworkDiagram();
        var boxes = diagram.Boxes;
        var wires = diagram.Wires;
        var switches = network.Switches.Where(s => Guid.TryParse(s.Id, out _)).OrderBy(s => s.SwitchKind switch
        {
            HyperVSwitchKind.External => 0, HyperVSwitchKind.Internal when s.NatEngine != SwitchNatEngine.None => 1,
            HyperVSwitchKind.Internal => 2, _ => 3
        }).ToArray();
        var external = switches.Where(s => s.SwitchKind == HyperVSwitchKind.External).ToArray();
        var bound = external.SelectMany(s => s.Uplinks).Select(n => n.ConnectionId).ToHashSet();
        var management = switches.SelectMany(s => s.HostPorts.Select(n => (Nic: n, Switch: (SwitchInfo?)s))).ToArray();
        var hostNics = management.Concat(network.Interfaces.Where(n => !n.IsManagementPort && !bound.Contains(n.ConnectionId) && n.LinkUp)
            .Select(n => (Nic: n, Switch: (SwitchInfo?)null))).DistinctBy(p => p.Nic.ConnectionId)
            .OrderBy(p => p.Nic.InterfaceMetric ?? uint.MaxValue).ThenBy(p => p.Nic.InterfaceIndex).ToArray();

        static bool Routes(SwitchUpstreamAdapter exit, SwitchInfo? sw, SwitchUpstreamAdapter source) =>
            sw != null && sw.SwitchKind == HyperVSwitchKind.Internal && sw.NatEngine != SwitchNatEngine.None &&
            string.IsNullOrEmpty(sw.StateError) && sw.NatHostPortIds.Contains(source.ConnectionId) &&
            exit.LinkUp && source.LinkUp && source.ConnectionId != exit.ConnectionId && exit.HasDefaultRoute == true &&
            exit.DefaultRouteNextHop?.Contains(':') != true &&
            (sw.NatEngine != SwitchNatEngine.IcsShared || sw.Upstream?.ConnectionId == exit.ConnectionId);

        bool bus = hostNics.Any(p => hostNics.Any(e => Routes(e.Nic, p.Switch, p.Nic)));
        double hostWidth = bus ? 330 : 310;
        double inset = bus ? 31 : 11;
        int returns = external.Sum(s => s.HostPorts.Count);
        double switchX = 20 + hostWidth + (returns >= 3 ? 112 : 96);
        double vmX = switchX + 256 + (network.Vms.Count >= 8 ? 156 : network.Vms.Count >= 5 || switches.Length >= 6 ? 124 : 96);
        var swBoxes = new Dictionary<Guid, NetworkBox>();
        var uplinks = new Dictionary<Guid, NetworkBox>();
        double y = Top;
        NetworkBox SwitchBox(SwitchInfo sw, double at)
        {
            var id = Guid.Parse(sw.Id);
            var box = new NetworkBox($"sw:{id:N}", NetworkBoxKind.Switch, switchX, 256, SwitchHeight, Switch: sw) { Y = at };
            boxes.Add(box);
            swBoxes.Add(id, box);
            return box;
        }
        foreach (var sw in external)
        {
            var ports = new List<NetworkBox>();
            double start = y;
            foreach (var nic in sw.Uplinks.DistinctBy(n => n.ConnectionId).OrderBy(n => n.InterfaceIndex))
            {
                if (!uplinks.TryGetValue(nic.ConnectionId, out var port))
                {
                    port = new($"nic:{nic.ConnectionId:N}", NetworkBoxKind.Uplink, 20 + inset, 288, PortHeight, Interface: nic) { Y = y };
                    uplinks.Add(nic.ConnectionId, port);
                    boxes.Add(port);
                    y += PortHeight + 12;
                }
                ports.Add(port);
            }
            var box = SwitchBox(sw, ports.Count == 0 ? start : Math.Max(start, (ports.First().Mid + ports.Last().Mid - SwitchHeight) / 2));
            foreach (var port in ports) wires.Add(new(port, box, NetworkWireKind.Bridge, port.Interface!.LinkUp));
            y = Math.Max(y, box.Bottom + 18);
        }
        diagram.BridgeBottom = swBoxes.Values.Select(b => b.Bottom).DefaultIfEmpty(Top).Max();
        double hostY = external.Length == 0 ? Top : Math.Max(y + 6, diagram.BridgeBottom + (returns > 0 ? 38 + (returns - 1) * 16 : 18));
        var host = new NetworkBox("host-os", NetworkBoxKind.Host, 20, hostWidth, ContainerHeight(hostNics.Length)) { Y = hostY };
        boxes.Add(host);
        var hostPorts = new List<NetworkBox>();
        int lane = 0;
        for (int i = 0; i < hostNics.Length; i++)
        {
            var (nic, sw) = hostNics[i];
            var port = new NetworkBox($"host:{nic.ConnectionId:N}", NetworkBoxKind.HostPort, 20 + inset, 288, PortHeight,
                host.Id, sw, nic) { Y = hostY + Header + i * Step };
            boxes.Add(port);
            hostPorts.Add(port);
            if (sw?.SwitchKind == HyperVSwitchKind.External)
                wires.Add(new(swBoxes[Guid.Parse(sw.Id)], port, NetworkWireKind.ManagementReturn, nic.LinkUp, Lane: lane++));
        }
        y = external.Length == 0 ? Top : Math.Max(diagram.BridgeBottom + 56,
            hostPorts.Where(p => p.Switch?.SwitchKind == HyperVSwitchKind.External).Select(p => p.Mid + 26).DefaultIfEmpty(hostY).Max());
        foreach (var sw in switches.Where(s => s.SwitchKind != HyperVSwitchKind.External))
        {
            var box = SwitchBox(sw, y);
            y += SwitchHeight + 18;
            if (sw.SwitchKind == HyperVSwitchKind.Internal)
                foreach (var port in hostPorts.Where(p => p.Switch == sw))
                    wires.Add(new(port, box, NetworkWireKind.HostAttachment, port.Interface!.LinkUp));
        }
        foreach (var source in hostPorts)
            foreach (var exit in hostPorts.Where(e => Routes(e.Interface!, source.Switch, source.Interface!)))
                wires.Add(new(exit, source, NetworkWireKind.Route, true, !exit.Interface!.IsPrimaryExit));

        var guests = network.Vms.Values.Select(vm =>
        {
            var ports = vm.Adapters.Values.OrderBy(p => p.SwitchId is Guid id && swBoxes.TryGetValue(id, out var box) ? box.Mid : double.MaxValue)
                .ThenBy(p => p.DeviceId).ToArray();
            double center = ports.Where(p => p.IsConnected == true && p.SwitchId.HasValue && swBoxes.ContainsKey(p.SwitchId.Value))
                .Select(p => swBoxes[p.SwitchId!.Value].Mid).DefaultIfEmpty(double.MaxValue).Average();
            return (vm, ports, center);
        }).OrderBy(v => v.center).ThenBy(v => v.vm.Name).ThenBy(v => v.vm.VmId).ToArray();
        double guestSpan = guests.Length == 0 ? 88 : guests.Sum(g => ContainerHeight(g.ports.Length) + 14) - 14;
        double leftSpan = boxes.Max(b => b.Bottom) - Top;
        double span = Math.Max(leftSpan, guestSpan);
        if (external.Length == 0)
        {
            double hostShift = (span - host.Height) / 2;
            host.Y += hostShift;
            foreach (var port in hostPorts) port.Y += hostShift;
            double switchSpan = swBoxes.Values.Select(b => b.Bottom - Top).DefaultIfEmpty(88).Max();
            foreach (var box in swBoxes.Values) box.Y += (span - switchSpan) / 2;
        }
        else
        {
            double shift = (span - leftSpan) / 2;
            foreach (var box in boxes) box.Y += shift;
            diagram.BridgeBottom += shift;
        }
        y = Top + (span - guestSpan) / 2;
        foreach (var (vm, ports, _) in guests)
        {
            var guest = new NetworkBox($"vm:{vm.VmId:N}", NetworkBoxKind.Vm, vmX, 310, ContainerHeight(ports.Length), Vm: vm) { Y = y };
            boxes.Add(guest);
            for (int i = 0; i < ports.Length; i++)
            {
                var nic = ports[i];
                var port = new NetworkBox($"{guest.Id}/{nic.DeviceId:N}", NetworkBoxKind.GuestPort, vmX + 11, 288, PortHeight,
                    guest.Id, Vm: vm, Port: nic) { Y = y + Header + i * Step };
                boxes.Add(port);
                if (nic.IsConnected == true && nic.SwitchId is Guid id && swBoxes.TryGetValue(id, out var sw))
                    wires.Add(new(sw, port, NetworkWireKind.GuestAttachment, vm.State == VmState.Running));
            }
            y = guest.Bottom + 14;
        }
        var ordered = swBoxes.Values.OrderBy(b => b.Y).ToArray();
        double floor = boxes.Max(b => b.Bottom);
        for (int i = ordered.Length - 1; i >= 0; i--)
        {
            var box = ordered[i];
            if (box.Switch!.SwitchKind != HyperVSwitchKind.Private) continue;
            var targets = wires.Where(w => w.From == box && w.Kind == NetworkWireKind.GuestAttachment).ToArray();
            if (targets.Length == 0) continue;
            double target = targets.Sum(w => w.To.Mid * (w.Online ? 1 : .25)) / targets.Sum(w => w.Online ? 1 : .25);
            double ceiling = (i + 1 < ordered.Length ? ordered[i + 1].Y - 18 : floor) - box.Height;
            box.Y = Math.Clamp(target - box.Height / 2, box.Y, Math.Max(box.Y, ceiling));
        }
        if (switches.Length == 0) boxes.Add(new("empty-switch", NetworkBoxKind.EmptySwitches, switchX, 256, 88) { Y = host.Mid - 44 });
        if (guests.Length == 0) boxes.Add(new("empty-vm", NetworkBoxKind.EmptyVms, vmX, 310, 88) { Y = host.Mid - 44 });
        return diagram;
    }

    internal (HashSet<string> Nodes, HashSet<NetworkWire> Edges, HashSet<string> SecondaryNodes, HashSet<NetworkWire> SecondaryEdges) Focus(string id)
    {
        var nodes = new HashSet<string> { id };
        var edges = new HashSet<NetworkWire>();
        var secondaryNodes = new HashSet<string>();
        var secondaryEdges = new HashSet<NetworkWire>();
        var visited = new HashSet<(string, bool, bool)>();
        void Mark(NetworkBox box, bool secondary)
        {
            var set = secondary ? secondaryNodes : nodes;
            set.Add(box.Id);
            if (box.Owner != null) set.Add(box.Owner);
        }
        void Walk(NetworkBox box, bool forward, bool secondary)
        {
            Mark(box, secondary);
            if (!visited.Add((box.Id, forward, secondary))) return;
            foreach (var wire in Wires.Where(w => (forward ? w.From.Id : w.To.Id) == box.Id))
            {
                if (wire.Kind == NetworkWireKind.Route && !forward && box.Id == id && box.Interface?.HasDefaultRoute != true) continue;
                bool alternate = secondary || wire.Backup;
                (alternate ? secondaryEdges : edges).Add(wire);
                var next = forward ? wire.To : wire.From;
                Mark(next, alternate);
                bool stopAtSwitch = box.Id == id && box.Kind == NetworkBoxKind.HostPort && box.Interface?.HasDefaultRoute == false &&
                    wire.Kind == NetworkWireKind.HostAttachment && box.Switch?.NatHostPortIds.Contains(box.Interface.ConnectionId) == true;
                if (!stopAtSwitch && !(forward && wire.Kind == NetworkWireKind.ManagementReturn)) Walk(next, forward, alternate);
            }
        }
        foreach (var start in Boxes.Where(b => b.Id == id || b.Owner == id))
        {
            Walk(start, true, false);
            Walk(start, false, false);
        }
        return (nodes, edges, secondaryNodes, secondaryEdges);
    }
}
