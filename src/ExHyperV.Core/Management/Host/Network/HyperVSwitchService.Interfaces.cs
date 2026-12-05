using ExHyperV.Models;
using ExHyperV.Tools;
using System.Net;
using System.Net.Sockets;

namespace ExHyperV.Services;

public static partial class HyperVSwitchService
{
    // A DeviceID-only projection on this provider can omit __PATH, which is the bridge HostResource.
    private const string ExternalEthernetPortClass = "Msvm_ExternalEthernetPort";
    private const string WiFiPortClass = "Msvm_WiFiPort";
    internal static readonly string[] ExternalPortQueries =
    [
        "SELECT * FROM " + ExternalEthernetPortClass,
        "SELECT * FROM " + WiFiPortClass
    ];
    internal static bool IsExternalPortClass(string? className) =>
        string.Equals(className, ExternalEthernetPortClass, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(className, WiFiPortClass, StringComparison.OrdinalIgnoreCase);
    internal sealed record InterfaceCost(uint Index, ushort Family, uint Metric);
    internal sealed record DefaultRoute(uint Index, ushort Family, uint Metric, string NextHop);

    // Use the same family for both halves of the cost. The single overview path prefers IPv4.
    internal static List<SwitchUpstreamAdapter> ApplyRoutes(List<SwitchUpstreamAdapter> adapters,
        IReadOnlyList<InterfaceCost> costs, IReadOnlyList<DefaultRoute>? routes)
    {
        var ranked = adapters.Select(adapter =>
        {
            var metrics = costs.Where(c => c.Index == adapter.InterfaceIndex).ToArray();
            var candidates = (routes ?? []).Where(r => r.Index == adapter.InterfaceIndex)
                .Select(r => (Route: r, Cost: metrics.FirstOrDefault(c => c.Family == r.Family)))
                .OrderBy(r => r.Route.Family).ThenBy(r => r.Cost == null ? long.MaxValue : (long)r.Cost.Metric + r.Route.Metric)
                .ThenBy(r => r.Route.NextHop, StringComparer.Ordinal).ToArray();
            var best = candidates.FirstOrDefault();
            return (Family: best.Route?.Family, Adapter: adapter with
            {
                InterfaceMetric = best.Route != null ? best.Cost?.Metric : metrics.OrderBy(c => c.Family).FirstOrDefault()?.Metric,
                HasDefaultRoute = routes == null ? null : candidates.Length > 0,
                DefaultRouteNextHop = best.Route?.NextHop,
                EffectiveRouteMetric = best.Cost == null ? null : (long)best.Route!.Metric + best.Cost.Metric
            });
        }).ToList();
        var primary = ranked.Where(x => x.Adapter.LinkUp && x.Adapter.EffectiveRouteMetric.HasValue)
            .OrderBy(x => x.Family).ThenBy(x => x.Adapter.EffectiveRouteMetric).FirstOrDefault();
        return ranked.Select(x => x.Adapter with { IsPrimaryExit = primary.Adapter != null && x.Adapter.LinkUp &&
            x.Family == primary.Family && x.Adapter.EffectiveRouteMetric == primary.Adapter.EffectiveRouteMetric }).ToList();
    }

    private static async Task<List<SwitchUpstreamAdapter>> ReadHostInterfacesAsync()
    {
        var (metadata, profiles) = await ReadAdapterMetadataAsync();
        var costs = await WmiApi.QueryCimAsync("SELECT InterfaceIndex, AddressFamily, InterfaceMetric FROM MSFT_NetIPInterface",
            p => new InterfaceCost(Convert.ToUInt32(p["InterfaceIndex"]), Convert.ToUInt16(p["AddressFamily"]),
                Convert.ToUInt32(p["InterfaceMetric"])), WmiScope.StdCimV2);
        var routes = await WmiApi.QueryCimAsync(
            "SELECT InterfaceIndex, AddressFamily, RouteMetric, NextHop FROM MSFT_NetRoute WHERE DestinationPrefix = '0.0.0.0/0' OR DestinationPrefix = '::/0'",
            p => new DefaultRoute(Convert.ToUInt32(p["InterfaceIndex"]), Convert.ToUInt16(p["AddressFamily"]),
                Convert.ToUInt32(p["RouteMetric"]), p["NextHop"]?.ToString() ?? ""), WmiScope.StdCimV2);
        var addresses = await WmiApi.QueryCimAsync("SELECT InterfaceIndex, AddressFamily, IPAddress, PrefixLength FROM MSFT_NetIPAddress WHERE Type = 1",
            p => (Index: Convert.ToUInt32(p["InterfaceIndex"]), Family: Convert.ToUInt16(p["AddressFamily"]),
                Address: p["IPAddress"]?.ToString() ?? "", Prefix: Convert.ToInt32(p["PrefixLength"])), WmiScope.StdCimV2);
        RequireSuccess(addresses);
        var byIndex = addresses.Data!.ToLookup(a => a.Index, a => (a.Family, a.Address, a.Prefix));
        var ports = new Dictionary<Guid, string>();
        foreach (var query in ExternalPortQueries)
        {
            var response = await WmiApi.QueryAsync(query, p =>
                (Id: ParsePortId(p["DeviceID"]?.ToString()), Path: p.Path.Path), WmiScope.HyperV);
            RequireSuccess(response);
            foreach (var port in response.Data!)
                if (port.Id != Guid.Empty && !string.IsNullOrWhiteSpace(port.Path)) ports.TryAdd(port.Id, port.Path);
        }
        var adapters = ProjectHostInterfaces(HostInterfaceTable.Read(), metadata, ports, byIndex, profiles);
        return ApplyRoutes(adapters, costs.Data ?? [], routes.Success ? routes.Data : null);
    }

    internal static List<SwitchUpstreamAdapter> ProjectHostInterfaces(IEnumerable<HostInterfaceRow> rows,
        IReadOnlyDictionary<Guid, NetAdapterMeta> metadata, IReadOnlyDictionary<Guid, string> ports,
        ILookup<uint, (ushort Family, string Address, int Prefix)> byIndex, IReadOnlyDictionary<uint, ConnectionProfileMeta> profiles)
    {
        var inventory = new List<SwitchUpstreamAdapter>();
        foreach (var row in rows)
        {
            if (row.Type == 24 || (row.Flags & 0x82) != 0) continue;
            metadata.TryGetValue(row.Id, out var meta);
            profiles.TryGetValue(row.Index, out var profile);
            bool physical = meta?.HardwareInterface == true || (row.Flags & 1) != 0;
            bool management = meta?.PnPDeviceId.StartsWith(@"ROOT\VMS_MP", StringComparison.OrdinalIgnoreCase) == true
                || row.Description.StartsWith("Hyper-V Virtual Ethernet Adapter", StringComparison.OrdinalIgnoreCase);
            if (!management && (row.OperStatus == 6 || meta is not { Hidden: false })) continue;
            var ips = byIndex[row.Index].Where(x => x.Address.Length != 0).ToArray();
            var kind = !physical && row.Type is 23 or 53 or 131 ? AdapterMediaKind.Tunnel
                : ClassifyMediaKind((int)row.PhysicalMedium, physical || (row.Flags & 4) != 0, row.Description);
            if (!physical && !management && !ports.ContainsKey(row.Id) && !(row.Online && ips.Length > 0 && kind == AdapterMediaKind.Tunnel))
                continue;
            inventory.Add(new(row.Id, meta?.PnPDeviceId ?? "", row.Description, row.Name, row.Online)
            {
                InterfaceIndex = row.Index, MacAddress = row.Mac, MediaKind = management ? AdapterMediaKind.Other : kind,
                LinkSpeed = row.Speed is 0 or ulong.MaxValue ? null : row.Speed,
                ExternalPortPath = ports.GetValueOrDefault(row.Id, ""), IsManagementPort = management,
                ConnectionProfileName = profile?.Name, InternetAccessKnown = profile != null,
                HasInternetAccess = profile is { Ipv4Connectivity: 4 } or { Ipv6Connectivity: 4 },
                Ipv4Addresses = ips.Where(a => a.Family == (ushort)AddressFamily.InterNetwork).Select(a => a.Address)
                    .Distinct().OrderBy(ip => ip.StartsWith("169.254.", StringComparison.Ordinal)).ToList(),
                Ipv4Prefixes = ips.Where(a => a.Family == (ushort)AddressFamily.InterNetwork && !a.Address.StartsWith("169.254."))
                    .Select(a => Ipv4NetworkPrefix(a.Address, a.Prefix)).OfType<string>().Distinct().ToArray(),
                Ipv6Addresses = ips.Where(a => a.Family == (ushort)AddressFamily.InterNetworkV6).Select(a => a.Address).Distinct().ToList()
            });
        }
        // Management vNICs and interfaces without a PnP identity each keep their own GUID.
        return inventory.GroupBy(a => a.IsManagementPort ? "" : a.DeviceId.Trim(), StringComparer.OrdinalIgnoreCase)
            .SelectMany(group => group.Key.Length == 0 ? group.AsEnumerable() : group
                .OrderByDescending(a => a.LinkUp).ThenByDescending(a => a.CanBridge).ThenBy(a => a.ConnectionId).Take(1))
            .ToList();
    }

    private static string? Ipv4NetworkPrefix(string address, int prefix)
    {
        if (prefix is < 0 or > 32 || !IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        var bytes = ip.GetAddressBytes();
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] &= (byte)(0xff << (8 - Math.Clamp(prefix - 8 * i, 0, 8)));
        return $"{new IPAddress(bytes)}/{prefix}";
    }

    private static Guid ParsePortId(string? value) =>
        Guid.TryParse(value?.Replace("Microsoft:", "", StringComparison.OrdinalIgnoreCase), out var id) ? id : Guid.Empty;
}
