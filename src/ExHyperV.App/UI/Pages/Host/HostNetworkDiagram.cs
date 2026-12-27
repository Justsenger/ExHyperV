using ExHyperV.App.Backend;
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

internal sealed class HostNetworkLayoutOrder
{
    internal Dictionary<Guid, int> Switches { get; } = [];
    internal Dictionary<Guid, int> Vms { get; } = [];
    internal Dictionary<(Guid VmId, Guid DeviceId), int> Ports { get; } = [];

    internal int GetSwitch(Guid id) => Switches.TryGetValue(id, out int index) ? index : int.MaxValue;
    internal int GetVm(Guid id) => Vms.TryGetValue(id, out int index) ? index : int.MaxValue;
    internal int GetPort(Guid vmId, Guid deviceId) => Ports.TryGetValue((vmId, deviceId), out int index) ? index : int.MaxValue;

    internal void Record(IEnumerable<SwitchInfo> switches, IEnumerable<(VmNetworkUsageEntry Vm, VmNetworkAdapterUsage[] Ports)> guests)
    {
        foreach (var sw in switches)
            if (Guid.TryParse(sw.Id, out var id) && !Switches.ContainsKey(id))
                Switches[id] = Switches.Count;
        foreach (var (vm, ports) in guests)
        {
            if (!Vms.ContainsKey(vm.VmId)) Vms[vm.VmId] = Vms.Count;
            foreach (var port in ports)
                if (!Ports.ContainsKey((vm.VmId, port.DeviceId))) Ports[(vm.VmId, port.DeviceId)] = Ports.Count;
        }
    }
}

internal sealed class HostNetworkDiagram
{
    internal List<NetworkBox> Boxes { get; } = [];
    internal List<NetworkWire> Wires { get; } = [];
    internal double BridgeBottom { get; private set; }
    internal const double PortHeight = 88, SwitchHeight = 64;
    private const double Header = 43, Step = 96, Top = 24;
    private static double ContainerHeight(int ports) => Header + Math.Max(1, ports) * Step + 3;

    internal static long? ExitRouteMetric(SwitchUpstreamAdapter? nic) =>
        nic?.HasDefaultRoute == true ? nic.EffectiveRouteMetric ?? nic.InterfaceMetric : null;

    private static int HostPortBucket(SwitchUpstreamAdapter nic, SwitchInfo? sw) =>
        sw != null && sw.SwitchKind != HyperVSwitchKind.External ? 3 :
        ExitRouteMetric(nic).HasValue ? 0 :
        sw != null ? 1 : 2;

    internal static HostNetworkDiagram Build(HostNetworkInventory network, HostNetworkLayoutOrder? order = null)
    {
        var diagram = new HostNetworkDiagram();
        var boxes = diagram.Boxes;
        var wires = diagram.Wires;
        var switches = network.Switches
            .Select(s => (Switch: s, Valid: Guid.TryParse(s.Id, out var id), Id: id))
            .Where(x => x.Valid)
            .OrderBy(x => x.Switch.SwitchKind == HyperVSwitchKind.External ? 0 : 1)
            .ThenBy(x => order?.GetSwitch(x.Id) ?? int.MaxValue)
            .ThenBy(x => x.Switch.SwitchKind switch
            {
                HyperVSwitchKind.External => 0,
                HyperVSwitchKind.Internal when x.Switch.NatEngine != SwitchNatEngine.None => 1,
                _ => 2
            })
            .ThenBy(x => AppBackend.Current.Host.IsDefaultSwitch(x.Switch.Id) ? 0 : 1)
            .ThenBy(x => x.Switch.SwitchName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Id)
            .Select(x => x.Switch)
            .ToArray();
        var external = switches.Where(s => s.SwitchKind == HyperVSwitchKind.External).ToArray();
        var bound = external.SelectMany(s => s.Uplinks).Select(n => n.ConnectionId).ToHashSet();
        var management = switches.SelectMany(s => s.HostPorts.Select(n => (Nic: n, Switch: (SwitchInfo?)s))).ToArray();
        var hostNics = management.Concat(network.Interfaces.Where(n => !n.IsManagementPort && !bound.Contains(n.ConnectionId) && n.LinkUp)
            .Select(n => (Nic: n, Switch: (SwitchInfo?)null))).DistinctBy(p => p.Nic.ConnectionId)
            .OrderBy(p => HostPortBucket(p.Nic, p.Switch))
            .ThenBy(p => p.Switch != null && p.Switch.SwitchKind != HyperVSwitchKind.External ? Array.IndexOf(switches, p.Switch) : 0)
            .ThenBy(p => p.Nic.IsPrimaryExit ? 0 : 1)
            .ThenBy(p => ExitRouteMetric(p.Nic) ?? long.MaxValue)
            .ThenBy(p => p.Switch is { SwitchKind: HyperVSwitchKind.External } ? 0 : 1)
            .ThenBy(p => p.Switch == null ? int.MaxValue : Array.IndexOf(switches, p.Switch))
            .ThenBy(p => p.Nic.InterfaceMetric ?? uint.MaxValue)
            .ThenBy(p => p.Nic.InterfaceIndex)
            .ThenBy(p => p.Nic.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Nic.ConnectionId)
            .ToArray();

        static bool Routes(SwitchUpstreamAdapter exit, SwitchInfo? sw, SwitchUpstreamAdapter source) =>
            sw != null && sw.SwitchKind == HyperVSwitchKind.Internal && sw.NatEngine != SwitchNatEngine.None &&
            string.IsNullOrEmpty(sw.StateError) && sw.NatHostPortIds.Contains(source.ConnectionId) &&
            exit.LinkUp && source.LinkUp && source.ConnectionId != exit.ConnectionId && exit.HasDefaultRoute == true &&
            exit.DefaultRouteNextHop?.Contains(':') != true &&
            (sw.NatEngine == SwitchNatEngine.IcsShared ? sw.Upstream?.ConnectionId == exit.ConnectionId : exit.IsPrimaryExit);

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
        double hostY = external.Length == 0 ? Top : Math.Max(y + 6, diagram.BridgeBottom + 18);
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
        y = external.Length == 0 ? Top : Math.Max(diagram.BridgeBottom + 28, hostY + Header);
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

        var guests = network.Vms.Values
            .OrderBy(vm => order?.GetVm(vm.VmId) ?? int.MaxValue)
            .ThenBy(vm => vm.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(vm => vm.VmId)
            .Select(vm => (
                Vm: vm,
                Ports: vm.Adapters.Values
                    .OrderBy(p => order?.GetPort(vm.VmId, p.DeviceId) ?? int.MaxValue)
                    .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.DeviceId)
                    .ToArray()))
            .ToArray();
        order?.Record(switches, guests);
        double guestSpan = guests.Length == 0 ? 88 : guests.Sum(g => ContainerHeight(g.Ports.Length) + 14) - 14;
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
        foreach (var (vm, ports) in guests)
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
