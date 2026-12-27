using ExHyperV.App.UI.Shared;
using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Globalization;
using ExHyperV.Models;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;

internal sealed class VmNetworkCardExpansion
{
    private readonly ConcurrentDictionary<Guid, ImmutableHashSet<Guid>> expandedByVm = new();

    internal ImmutableHashSet<Guid> GetExpanded(Guid vmId, IReadOnlyList<VmNetworkAdapter> adapters) =>
        adapters.Count == 0 ? [] : expandedByVm.GetOrAdd(vmId, _ => [adapters[0].DeviceId]);

    internal void SetExpanded(Guid vmId, Guid deviceId, bool expanded) =>
        expandedByVm.AddOrUpdate(vmId, expanded ? [deviceId] : ImmutableHashSet<Guid>.Empty,
            (_, ids) => expanded ? ids.Add(deviceId) : ids.Remove(deviceId));

    internal void ExpandNew(Guid vmId, Guid deviceId) => expandedByVm[vmId] = [deviceId];
}

internal static class VmNetworkAddressRefresh
{
    // The settings cache contains configuration only. Keep the last sample on the same live connection.
    internal static VmNetworkAdapter ForDisplay(VmNetworkAdapter source, IReadOnlyList<VmNetworkAdapter> previous)
    {
        var adapter = source.Clone();
        if (!adapter.IsConnected || adapter.DeviceId == Guid.Empty || adapter.SwitchId == null ||
            !adapter.HasReportedMac || string.IsNullOrEmpty(adapter.MacAddress) || adapter.IpAddresses.Count != 0) return adapter;

        var last = previous.FirstOrDefault(a => a.DeviceId == adapter.DeviceId);
        if (last is { IsConnected: true, HasReportedMac: true } && last.SwitchId == adapter.SwitchId &&
            string.Equals(last.MacAddress, adapter.MacAddress, StringComparison.OrdinalIgnoreCase) && SameVlan(last, adapter))
            adapter.IpAddresses = [.. last.IpAddresses];
        return adapter;
    }

    private static bool SameVlan(VmNetworkAdapter a, VmNetworkAdapter b) => a.VlanMode == b.VlanMode && a.VlanMode switch
    {
        VlanOperationMode.Off => true,
        VlanOperationMode.Access => a.AccessVlanId == b.AccessVlanId,
        VlanOperationMode.Trunk => a.NativeVlanId == b.NativeVlanId && a.TrunkAllowedVlanIds.SequenceEqual(b.TrunkAllowedVlanIds),
        VlanOperationMode.Private => a.PvlanMode == b.PvlanMode && a.PvlanPrimaryId == b.PvlanPrimaryId &&
            a.PvlanSecondaryId == b.PvlanSecondaryId && a.PvlanSecondaryIds.SequenceEqual(b.PvlanSecondaryIds),
        _ => false
    };

    internal static VmNetworkAdapter ForLookup(VmNetworkAdapter adapter)
    {
        // Core treats prefilled addresses as a fresh guest report and skips the guest query.
        var read = adapter.Clone();
        read.IpAddresses.Clear();
        return read;
    }

    internal static void Publish(VmNetworkAdapter adapter, VmNetworkAdapter read, bool success)
    {
        // A successful empty result removes the addresses. A failed lookup can still return partial data.
        if (success || read.IpAddresses.Count > 0) adapter.IpAddresses = read.IpAddresses;
    }
}

// Keep text edits (including temporarily invalid input) separate from the queried adapter.
internal sealed class VmNetworkPolicyDraft
{
    internal VmNetworkAdapter Saved { get; }
    internal VmNetworkAdapter Values { get; }
    internal Guid? SwitchId { get; set; }
    internal string AllowedVlans { get; set; }
    internal string SecondaryVlans { get; set; }

    internal VmNetworkPolicyDraft(VmNetworkAdapter saved)
    {
        Saved = saved;
        Values = saved.Clone();
        RestoreMac();
        SwitchId = saved.IsConnected ? saved.SwitchId : null;
        if (saved.VlanMode != VlanOperationMode.Access) Values.AccessVlanId = 20;
        if (saved.VlanMode != VlanOperationMode.Trunk) Values.NativeVlanId = 1;
        if (saved.VlanMode != VlanOperationMode.Private)
        {
            Values.PvlanMode = PvlanMode.Isolated;
            Values.PvlanPrimaryId = 100;
            Values.PvlanSecondaryId = 101;
        }
        else if (saved.PvlanMode == PvlanMode.Promiscuous) Values.PvlanSecondaryId = 101;
        AllowedVlans = saved.VlanMode == VlanOperationMode.Trunk ? FormatVlanList(saved.TrunkAllowedVlanIds) : "10, 20, 30-40";
        SecondaryVlans = saved.VlanMode == VlanOperationMode.Private && saved.PvlanMode == PvlanMode.Promiscuous
            ? FormatVlanList(saved.PvlanSecondaryIds) : "";
    }

    internal bool ConnectionChanged => SwitchId != (Saved.IsConnected ? Saved.SwitchId : null);
    internal string? ReportedDynamicMac => !Saved.IsStaticMac && Saved.HasReportedMac &&
        NormalizeUnicastMac(Saved.MacAddress) != null ? Saved.MacAddress : null;

    internal static string? NormalizeUnicastMac(string text)
    {
        string? mac = NetworkAddressUtility.NormalizeStaticMac(text);
        if (mac == null || mac == "000000000000" || (Convert.ToByte(mac[..2], 16) & 1) != 0) return null;
        return mac;
    }

    internal static VmNetworkAdapter? FindStaticMacOwner(IReadOnlyList<VmNetworkAdapter> adapters,
        Guid switchId, string normalizedMac, Guid? exceptDeviceId) =>
        adapters.FirstOrDefault(a => a.DeviceId != exceptDeviceId && a.IsConnected && a.SwitchId == switchId &&
            a.IsStaticMac && NormalizeUnicastMac(a.MacAddress) == normalizedMac);

    internal void RestoreMac()
    {
        Values.IsStaticMac = Saved.IsStaticMac;
        Values.MacAddress = Saved.IsStaticMac ? Saved.MacAddress : ReportedDynamicMac ?? string.Empty;
    }

    internal static string? SuggestStaticMac(IReadOnlyList<VmNetworkAdapter> adapters)
    {
        var occupied = adapters.Select(a => NormalizeUnicastMac(a.MacAddress)).ToHashSet();
        for (int offset = 0; offset < 256; offset++)
        {
            int tail = (0x0E + adapters.Count + offset) & 0xFF;
            string candidate = $"00:15:5D:01:2A:{tail:X2}";
            if (!occupied.Contains(NetworkAddressUtility.NormalizeStaticMac(candidate))) return candidate;
        }
        return null;
    }

    internal bool MacChanged => Values.IsStaticMac != Saved.IsStaticMac || Values.IsStaticMac &&
        !string.Equals(NetworkAddressUtility.NormalizeStaticMac(Values.MacAddress) ?? Values.MacAddress,
                       NetworkAddressUtility.NormalizeStaticMac(Saved.MacAddress) ?? Saved.MacAddress, StringComparison.Ordinal);
    internal bool BandwidthChanged => Values.BandwidthLimitBitsPerSecond != Saved.BandwidthLimitBitsPerSecond;
    // Keep incomplete edits across tab switches without overwriting the last valid slider value.
    internal Dictionary<string, string> InvalidVlanText { get; } = new();
    internal bool HasInvalidVlanId => Values.VlanMode switch
    {
        VlanOperationMode.Access => InvalidVlanText.ContainsKey(nameof(Values.AccessVlanId)),
        VlanOperationMode.Trunk => InvalidVlanText.ContainsKey(nameof(Values.NativeVlanId)),
        VlanOperationMode.Private => InvalidVlanText.ContainsKey(nameof(Values.PvlanPrimaryId)) ||
            (Values.PvlanMode != PvlanMode.Promiscuous && InvalidVlanText.ContainsKey(nameof(Values.PvlanSecondaryId))),
        _ => false
    };

    internal bool IsDirty => HasInvalidVlanId || ConnectionChanged || MacChanged || BandwidthChanged || VlanChanges().Count > 0 || SecurityChanges().Count > 0;

    internal List<string> SecurityChanges()
    {
        List<string> changes = [];
        if (Values.MacSpoofingAllowed != Saved.MacSpoofingAllowed) changes.Add(nameof(Values.MacSpoofingAllowed));
        if (Values.TeamingAllowed != Saved.TeamingAllowed) changes.Add(nameof(Values.TeamingAllowed));
        if (Values.DhcpGuardEnabled != Saved.DhcpGuardEnabled) changes.Add(nameof(Values.DhcpGuardEnabled));
        if (Values.RouterGuardEnabled != Saved.RouterGuardEnabled) changes.Add(nameof(Values.RouterGuardEnabled));
        if (Values.MonitorMode != Saved.MonitorMode) changes.Add(nameof(Values.MonitorMode));
        if (Values.StormLimit != Saved.StormLimit) changes.Add(nameof(Values.StormLimit));
        if (Values.SriovEnabled != Saved.SriovEnabled) changes.Add(nameof(Values.SriovEnabled));
        return changes;
    }

    internal List<string> VlanChanges()
    {
        List<string> changes = [];
        bool mode = Values.VlanMode != Saved.VlanMode;
        if (mode) changes.Add(nameof(Values.VlanMode));
        switch (Values.VlanMode)
        {
            case VlanOperationMode.Access:
                if (mode || Values.AccessVlanId != Saved.AccessVlanId) changes.Add(nameof(Values.AccessVlanId));
                break;
            case VlanOperationMode.Trunk:
                if (mode || Values.NativeVlanId != Saved.NativeVlanId) changes.Add(nameof(Values.NativeVlanId));
                if (mode || !SameIds(AllowedVlans, Saved.TrunkAllowedVlanIds)) changes.Add(nameof(Values.TrunkAllowedVlanIds));
                break;
            case VlanOperationMode.Private:
                bool role = mode || Values.PvlanMode != Saved.PvlanMode;
                if (role) changes.Add(nameof(Values.PvlanMode));
                if (mode || Values.PvlanPrimaryId != Saved.PvlanPrimaryId) changes.Add(nameof(Values.PvlanPrimaryId));
                if (Values.PvlanMode != PvlanMode.Promiscuous && (role || Values.PvlanSecondaryId != Saved.PvlanSecondaryId))
                    changes.Add(nameof(Values.PvlanSecondaryId));
                if (Values.PvlanMode == PvlanMode.Promiscuous && (role || !SameIds(SecondaryVlans, Saved.PvlanSecondaryIds)))
                    changes.Add(nameof(Values.PvlanSecondaryIds));
                break;
        }
        return changes;
    }

    private static bool SameIds(string text, List<int> ids) =>
        text == string.Join(",", ids) || TryParseVlanList(text, out var parsed) && parsed.ToHashSet().SetEquals(ids);

    internal string? PrepareVlan()
    {
        switch (Values.VlanMode)
        {
            case VlanOperationMode.Access when !ValidId(Values.AccessVlanId):
            case VlanOperationMode.Trunk when !ValidId(Values.NativeVlanId) && !(Values.NativeVlanId == 0 && Saved.VlanMode == VlanOperationMode.Trunk && Saved.NativeVlanId == 0):
            case VlanOperationMode.Private when !ValidId(Values.PvlanPrimaryId):
                return "Net_InvalidVlanId";
            case VlanOperationMode.Trunk:
                if (!TryParseVlanList(AllowedVlans, out var trunks)) return "Net_InvalidVlanList";
                Values.TrunkAllowedVlanIds = trunks;
                break;
            case VlanOperationMode.Private when Values.PvlanMode == PvlanMode.Promiscuous:
                if (string.IsNullOrWhiteSpace(SecondaryVlans)) return "Net_SecondaryListRequired";
                if (!TryParseVlanList(SecondaryVlans, out var secondary)) return "Net_VlanListHelp";
                if (secondary.Contains(Values.PvlanPrimaryId)) return "Net_SecondaryListOverlap";
                Values.PvlanSecondaryIds = secondary;
                break;
            case VlanOperationMode.Private:
                if (!ValidId(Values.PvlanSecondaryId) || Values.PvlanSecondaryId == Values.PvlanPrimaryId)
                    return "Net_InvalidSecondaryVlan";
                break;
        }
        return null;
    }

    private static bool ValidId(int id) => id is >= 1 and <= 4094;

    internal static string FormatBandwidthMbps(ulong bits) =>
        (bits / 1_000_000m).ToString("0.######", CultureInfo.InvariantCulture);

    internal static bool TryParseBandwidthMbps(string text, out ulong bits)
    {
        bits = 0;
        if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var mbps)
            || mbps > ulong.MaxValue / 1_000_000m) return false;
        decimal value = mbps * 1_000_000m;
        if (value != decimal.Truncate(value)) return false;
        bits = (ulong)value;
        return true;
    }

    private static string FormatVlanList(IEnumerable<int> values)
    {
        var ids = values.Distinct().Order().ToArray();
        var ranges = new List<string>();
        for (int i = 0; i < ids.Length; i++)
        {
            int first = ids[i];
            while (i + 1 < ids.Length && ids[i + 1] == ids[i] + 1) i++;
            ranges.Add(first == ids[i] ? first.ToString(CultureInfo.InvariantCulture) : $"{first}-{ids[i]}");
        }
        return string.Join(",", ranges);
    }

    internal static bool TryParseVlanList(string text, out List<int> ids)
    {
        ids = [];
        var unique = new SortedSet<int>();
        foreach (string part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            string[] bounds = part.Split('-', StringSplitOptions.TrimEntries);
            if (bounds.Length > 2 || !TryId(bounds[0], out int first)) return false;
            int last = first;
            if (bounds.Length == 2 && (!TryId(bounds[1], out last) || last < first)) return false;
            for (int id = first; id <= last; id++) unique.Add(id);
        }
        ids = [.. unique];
        return true;

        static bool TryId(string value, out int id) =>
            int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id) && ValidId(id);
    }
}
