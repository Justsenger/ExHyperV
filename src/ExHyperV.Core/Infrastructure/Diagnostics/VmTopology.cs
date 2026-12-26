using System.Buffers;
using System.Management;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Tools;

internal static class HostQuery
{
    internal static void Each(string ns, string query, Action<ManagementObject> read)
    {
        using var search = new ManagementObjectSearcher(new ManagementScope(ns), new ObjectQuery(query),
            new System.Management.EnumerationOptions { Rewindable = false, Timeout = TimeSpan.FromSeconds(4) });
        using var rows = search.Get();
        foreach (var row in rows) using (row) read(row);
    }

    // Intersect the closed selection with this provider's schema. No wildcard query or localized descriptors.
    internal static string Select(string type, IEnumerable<string> fields)
    {
        using var schema = new ManagementClass(new ManagementScope(WmiScope.HyperV), new ManagementPath(type), null);
        schema.Get();
        var available = schema.Properties.Cast<PropertyData>().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selected = fields.Where(available.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length == 0) throw new NotSupportedException();
        return $"SELECT {string.Join(", ", selected)} FROM {type}";
    }

    internal static object? Field(ManagementBaseObject row, string name)
    {
        try { return row[name]; }
        catch (Exception) { return null; }
    }

    internal static void Scalars(Utf8JsonWriter json, Func<string, object?> get, params string[] keys)
    {
        foreach (string key in keys)
        {
            object? raw = get(key);
            if (raw is bool flag) json.WriteBoolean(key, flag);
            else if (WindowsEvents.TryCode(raw, out ulong n)) json.WriteNumber(key, n);
            else json.WriteNull(key);
        }
    }
}

internal static class VmTopology
{
    private static readonly string[] SystemFields =
    [
        "LowMmioGapSize", "LowMmioGapBase", "HighMmioGapSize", "HighMmioGapBase", "GuestControlledCacheTypes",
        "VirtualNumaEnabled", "NumaAligned", "AutomaticStartupAction", "AutomaticShutdownAction", "AutomaticRecoveryAction",
        "AutomaticStartupActionDelay", "SecureBootEnabled", "BootPciExpress", "BootOrderEnabled", "PauseAfterBootFailure",
        "NetworkBootPreferredProtocol", "UserSnapshotType", "AutomaticCheckpointsEnabled", "SnapshotDataRootEnabled",
        "AllowFullSCSICommandSet", "BIOSNumLock", "EnableHibernation", "TurnOffOnGuestRestart",
        "EnhancedSessionTransportType", "VirtualSystemTypeId", "IsSaved", "LockOnDisconnect", "BatteryEnabled"
    ];
    private static readonly Dictionary<string, string[]> Classes = new()
    {
        ["Msvm_MemorySettingData"] = ["VirtualQuantity", "Reservation", "Limit", "Weight", "DynamicMemoryEnabled",
            "TargetMemoryBuffer", "BackingType", "BackingPageSize", "HugePagesEnabled", "DynMemOperationAlignment",
            "MemoryAccessTrackingPolicy", "MemoryAccessTrackingState", "SgxEnabled", "SgxSize", "SgxLaunchControlMode",
            "CxlEnabled", "EnableColdHint", "EnableEpf", "EnableHotHint", "EnablePrivateCompressionStore",
            "MemoryEncryptionPolicy", "SgxLaunchControlDefault", "EnableGpaPinning", "MaxMemoryBlocksPerNumaNode", "LowMemoryMappedIoSpace", "HighMemoryMappedIoSpace"],
        ["Msvm_ProcessorSettingData"] = ["VirtualQuantity", "Reservation", "Limit", "Weight", "HwThreadsPerCore",
            "ExposeVirtualizationExtensions", "EnableHostResourceProtection", "LimitProcessorFeatures", "LimitCPUID",
            "PhysicalAddressWidth", "MaxProcessorsPerNumaNode", "MaxNumaNodesPerSocket", "EnablePerfmonArchPmu",
            "EnablePerfmonPebs", "EnablePerfmonLbr", "EnablePerfmonIpt", "DisableSpeculationControls", "L3CacheWays",
            "ApicMode", "EnablePageShattering", "EnablePerfmonPmu", "ExtendedVirtualizationExtensions",
            "L3ProcessorDistributionPolicy", "LimitProcessorFeaturesMode", "LpiMode", "MaxClusterCountPerSocket",
            "MaxHwIsolatedGuests", "MaxProcessorCountPerL3", "PerfCpuAutonomousActivityWindow",
            "PerfCpuEnergyPerformancePreference", "PerfCpuIgnoreHostMaxFrequency",
            "AllowAcountMcount", "PerfCpuFreqCapMhz", "PerfCpuFreqMinMhz", "PerfCpuFreqDesiredMhz", "CpuGroupIdEnabled"],
        ["Msvm_SecuritySettingData"] = ["TpmEnabled", "Shielded", "ShieldingRequested", "MigratablePolicy", "EncryptStateAndVmMigrationTraffic", "KsdEnabled",
            "VirtualizationBasedSecurityOptOut", "BindToHostTpm", "GuestStateIsolationType", "GuestStateIsolationTrustAuthority"],
        ["Msvm_VirtualSystemPciExpressSettingData"] = ["EmulationMode", "Topology"],
        ["Msvm_PciExpressSettingData"] = ["GuestPciExpressMode", "Address", "AddressOnParent", "VirtualQuantity", "ResourceType"],
        ["Msvm_GpuPartitionSettingData"] = ["Address", "AddressOnParent", "PartitionId", "PartitionCount",
            "MinPartitionVRAM", "MaxPartitionVRAM", "OptimalPartitionVRAM", "MinPartitionEncode", "MaxPartitionEncode",
            "OptimalPartitionEncode", "MinPartitionDecode", "MaxPartitionDecode", "OptimalPartitionDecode",
            "MinPartitionCompute", "MaxPartitionCompute", "OptimalPartitionCompute"],
        ["Msvm_StorageAllocationSettingData"] = ["ResourceType", "AddressOnParent", "VirtualQuantity", "HostExtentStartingAddress",
            "IOPSLimit", "IOPSReservation", "PersistentReservationsSupported", "WriteHardeningMethod", "IgnoreFlushes"],
        ["Msvm_ResourceAllocationSettingData"] = ["ResourceType", "AddressOnParent", "VirtualQuantity", "AutomaticAllocation"],
        ["Msvm_EmulatedEthernetPortSettingData"] = ["StaticMacAddress", "ResourceType"],
        ["Msvm_SyntheticEthernetPortSettingData"] = ["StaticMacAddress", "DeviceNamingEnabled", "AllowPacketDirect",
            "VirtualSystemIdentifiersEnabled", "ResourceType"],
        ["Msvm_EthernetPortAllocationSettingData"] = ["ResourceType", "EnabledState", "Weight", "Limit", "Reservation"],
        ["Msvm_EthernetSwitchPortVlanSettingData"] = ["OperationMode", "PvlanMode", "AccessVlanId", "NativeVlanId", "PrimaryVlanId", "SecondaryVlanId"],
        ["Msvm_EthernetSwitchPortSecuritySettingData"] = ["AllowMacSpoofing", "EnableDhcpGuard", "EnableRouterGuard", "StormLimit", "AllowTeaming", "MonitorMode"],
        ["Msvm_EthernetSwitchPortOffloadSettingData"] = ["IOVOffloadWeight", "IPSecOffloadLimit", "VMQOffloadWeight"],
        ["Msvm_EthernetSwitchPortBandwidthSettingData"] = ["Limit", "Reservation"],
        ["Msvm_BatterySettingData"] = ["BatteryEnabled"],
        ["Msvm_SerialPortSettingData"] = ["DebuggerMode", "AddressOnParent"],
        ["Msvm_SyntheticDisplayControllerSettingData"] = ["HorizontalResolution", "VerticalResolution", "ResolutionType"],
        ["Msvm_Synthetic3DDisplayControllerSettingData"] = ["MaximumMonitors", "MaximumScreenResolution", "VRAMSizeBytes"],
        ["Msvm_VideoHeadSettingData"] = ["HorizontalResolution", "VerticalResolution", "ResolutionType"]
    };

    internal static void Machine(Utf8JsonWriter json, Guid id, Func<string, object?> get)
    {
        json.WriteString("vmId", DiagnosticIdentity.Vm(id));
        if (Version.TryParse(get("Version") as string, out var version)) json.WriteString("version", version.ToString());
        else json.WriteNull("version");
        int gen = get("VirtualSystemSubType") switch
        {
            "Microsoft:Hyper-V:SubType:1" => 1, "Microsoft:Hyper-V:SubType:2" => 2, _ => 0
        };
        json.WriteNumber("generation", gen);
        if (Guid.TryParse(get("SecureBootTemplateId") as string, out var template))
            json.WriteString("secureBootTemplate", template.ToString("D") switch
            {
                "1734c6e8-3154-4dda-ba5f-a874cc483422" => "Windows",
                "272e7447-90a4-4563-a4b9-8e4ab00526ce" => "UefiCA",
                _ => "Other"
            });
        HostQuery.Scalars(json, get, SystemFields);
        json.WriteStartArray("bootOrder");
        if (get("BootOrder") is Array order)
            foreach (var v in order) if (WindowsEvents.TryCode(v, out var n)) json.WriteNumberValue(n);
        json.WriteEndArray();
    }

    internal static string? Reference(string? path, string field)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(field)) return null;
        int firstEq = path.IndexOf('=');
        if (firstEq <= 0) return null;
        int start = firstEq;
        while (start > 0 && (char.IsAsciiLetterOrDigit(path[start - 1]) || path[start - 1] == '_'))
            start--;
        if (start > 0 && path[start - 1] is not ('.' or ':' or ',')) return null;
        for (int i = start; i < path.Length;)
        {
            while (i < path.Length && path[i] == ' ') i++;
            int eq = i;
            while (eq < path.Length && (char.IsAsciiLetterOrDigit(path[eq]) || path[eq] == '_')) eq++;
            if (eq == i || eq >= path.Length || path[eq] != '=') return null;
            bool match = path.AsSpan(i, eq - i).Equals(field, StringComparison.OrdinalIgnoreCase);
            int p = eq + 1;
            string value;
            if (p < path.Length && path[p] == '"')
            {
                p++;
                var sb = match ? new System.Text.StringBuilder() : null;
                bool closed = false;
                while (p < path.Length)
                {
                    char c = path[p++];
                    if (c == '\\')
                    {
                        if (p >= path.Length) return null;
                        char escaped = path[p++];
                        sb?.Append(escaped);
                    }
                    else if (c == '"')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb?.Append(c);
                    }
                }
                if (!closed) return null;
                value = sb?.ToString() ?? string.Empty;
            }
            else
            {
                int end = p;
                while (end < path.Length && path[end] != ',') end++;
                value = match ? path[p..end].Trim() : string.Empty;
                p = end;
            }
            if (match) return value;
            while (p < path.Length && path[p] == ' ') p++;
            if (p >= path.Length || path[p] != ',') return null;
            i = p + 1;
        }
        return null;
    }

    internal static void Resource(Utf8JsonWriter json, PackageIds ids, string type, int index, Func<string, object?> get)
    {
        if (!Classes.TryGetValue(type, out var fields)) return;
        string? instance = get("InstanceID") as string;
        string[]? segments = instance?.Split('\\');
        json.WriteStartObject();
        json.WriteNumber("index", index);
        json.WriteString("id", ids.Map("resource", instance));
        var parent = get("Parent") as string;
        json.WriteString("parent", ids.Map("resource", Reference(parent, "InstanceID") ?? parent));
        if (Guid.TryParse(segments?.LastOrDefault(), out Guid slot) ||
            (type is "Msvm_PciExpressSettingData" or "Msvm_GpuPartitionSettingData" &&
             Guid.TryParse(segments?.ElementAtOrDefault(1), out slot)))
            json.WriteString("instance", ids.Map("vdev", slot.ToString("D")));
        HostQuery.Scalars(json, get, fields);
        var resource = (get("HostResource") as string[])?.FirstOrDefault();
        if ((type.StartsWith("Msvm_Ethernet", StringComparison.Ordinal) ||
            type is "Msvm_EmulatedEthernetPortSettingData" or "Msvm_SyntheticEthernetPortSettingData") &&
            Guid.TryParse(segments?.ElementAtOrDefault(1), out Guid nic))
            json.WriteString("nicId", ids.Map("NicGuid", nic.ToString("D")));
        switch (type)
        {
            case "Msvm_ProcessorSettingData":
                string? rawGroup = get("CpuGroupId") as string;
                if (!string.IsNullOrWhiteSpace(rawGroup) && rawGroup != "0" &&
                    Guid.TryParse(rawGroup, out Guid cpuGroup) && cpuGroup != Guid.Empty)
                    json.WriteString("cpuGroupId", ids.Map("CpuGroup", cpuGroup.ToString("D")));
                else
                    json.WriteNull("cpuGroupId");
                break;
            case "Msvm_EthernetSwitchPortVlanSettingData":
                json.WriteStartArray("trunkVlans");
                if (get("TrunkVlanIdArray") is Array tags)
                    foreach (var tag in tags) if (WindowsEvents.TryCode(tag, out var v) && v <= 4095) json.WriteNumberValue(v);
                json.WriteEndArray();
                break;
            case "Msvm_PciExpressSettingData":
                json.WriteString("deviceId", ids.Device(resource));
                break;
            case "Msvm_GpuPartitionSettingData":
                bool pinned = !string.IsNullOrWhiteSpace(resource);
                json.WriteBoolean("pinned", pinned);
                json.WriteString("deviceId", pinned ? ids.Device(resource) : null);
                break;
            case "Msvm_EthernetPortAllocationSettingData":
                if (Guid.TryParse(Reference(resource, "Name"), out Guid sw))
                    json.WriteString("switchId", ids.Map("SwitchId", sw.ToString("D")));
                break;
            case "Msvm_StorageAllocationSettingData":
                json.WriteString("diskId", ids.Map("media", resource));
                json.WriteString("media", Path.GetExtension(resource)?.ToUpperInvariant() switch
                {
                    ".AVHDX" => "avhdx", ".VHDX" => "vhdx", ".VHD" => "vhd", ".ISO" => "iso", _ => "other"
                });
                break;
            case "Msvm_ResourceAllocationSettingData":
                json.WriteString("subtype", get("ResourceSubType") switch
                {
                    "Microsoft:Hyper-V:Synthetic SCSI Controller" => "scsi",
                    "Microsoft:Hyper-V:Emulated IDE Controller" => "ide",
                    "Microsoft:Hyper-V:Synthetic Disk Drive" => "disk",
                    "Microsoft:Hyper-V:Synthetic DVD Drive" => "dvd", _ => "other"
                });
                break;
        }
        json.WriteEndObject();
    }

    // Same ownership boundary as VmQueryEngine.Owned. A checkpoint or a lookalike prefix cannot supply live settings.
    internal static Guid? Owner(string? instance)
    {
        if (Guid.TryParseExact(instance, "D", out var id)) return id;
        const string prefix = "Microsoft:";
        if (instance == null || !instance.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            instance.Length <= prefix.Length + 36 || instance[prefix.Length + 36] != '\\') return null;
        return Guid.TryParseExact(instance.AsSpan(prefix.Length, 36), "D", out id) ? id : null;
    }

    // One pass per setting class, including indirect NIC feature rows. Keep only projected JSON after each WMI row.
    internal sealed class Resources(PackageIds ids)
    {
        private readonly Dictionary<(Guid Machine, string Type), List<JsonElement>> records = [];
        private readonly Dictionary<string, int> unavailable = [];

        internal void Add(string type, Func<string, object?> get)
        {
            if (!Classes.ContainsKey(type) || Owner(get("InstanceID") as string) is not Guid machine) return;
            if (type == "Msvm_ResourceAllocationSettingData" && get("__CLASS") is string cls &&
                cls != type && Classes.ContainsKey(cls)) return;
            if (!records.TryGetValue((machine, type), out var items)) records[(machine, type)] = items = [];
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer)) Resource(writer, ids, type, items.Count, get);
            using var document = JsonDocument.Parse(buffer.WrittenMemory);
            items.Add(document.RootElement.Clone());
        }

        internal void Load()
        {
            foreach (var (type, fields) in Classes)
            {
                try
                {
                    string[] extra = type switch
                    {
                        "Msvm_ProcessorSettingData" => ["CpuGroupId"],
                        "Msvm_StorageAllocationSettingData" or "Msvm_PciExpressSettingData" or
                        "Msvm_GpuPartitionSettingData" or "Msvm_EthernetPortAllocationSettingData" => ["HostResource"],
                        "Msvm_ResourceAllocationSettingData" => ["ResourceSubType"],
                        "Msvm_EthernetSwitchPortVlanSettingData" => ["TrunkVlanIdArray"],
                        _ => []
                    };
                    var query = HostQuery.Select(type, ["InstanceID", "Parent", .. fields, .. extra]);
                    HostQuery.Each(WmiScope.HyperV, query, row => Add(type, key => HostQuery.Field(row, key)));
                }
                catch (Exception e) { unavailable[type] = e.HResult; }
            }
        }

        internal bool HasAssignedDevices(Guid machine) =>
            (records.TryGetValue((machine, "Msvm_PciExpressSettingData"), out var dda) && dda.Count > 0) ||
            (records.TryGetValue((machine, "Msvm_GpuPartitionSettingData"), out var gpu) && gpu.Count > 0);

        internal void Write(Utf8JsonWriter json, Guid machine)
        {
            json.WriteStartObject("resources");
            foreach (var type in Classes.Keys)
            {
                json.WriteStartArray(type);
                if (records.TryGetValue((machine, type), out var items))
                    foreach (var item in items) item.WriteTo(json);
                json.WriteEndArray();
            }
            json.WriteEndObject();
            json.WriteStartObject("unavailable");
            foreach (var (name, hr) in unavailable) json.WriteNumber(name, hr);
            json.WriteEndObject();
        }
    }

    internal static void Collect(Utf8JsonWriter json, PackageIds ids)
    {
        const string vssd = "Msvm_VirtualSystemSettingData";
        var states = new Dictionary<Guid, ushort>();
        var snapshots = new Dictionary<Guid, int>();
        int? stateError = null, snapshotError = null;
        try
        {
            HostQuery.Each(WmiScope.HyperV, "SELECT Name, EnabledState FROM Msvm_ComputerSystem", row =>
            {
                if (Guid.TryParse(row["Name"] as string, out var id) && row["EnabledState"] is ushort state) states[id] = state;
            });
        }
        catch (Exception e) { stateError = e.HResult; }
        try
        {
            HostQuery.Each(WmiScope.HyperV, $"SELECT VirtualSystemIdentifier FROM {vssd} WHERE VirtualSystemType LIKE 'Microsoft:Hyper-V:Snapshot:%'", row =>
            {
                if (Guid.TryParse(row["VirtualSystemIdentifier"] as string, out var id))
                    snapshots[id] = snapshots.GetValueOrDefault(id) + 1;
            });
        }
        catch (Exception e) { snapshotError = e.HResult; }
        if (stateError.HasValue) json.WriteNumber("stateHResult", stateError.Value);
        if (snapshotError.HasValue) json.WriteNumber("checkpointHResult", snapshotError.Value);
        var resources = new Resources(ids);
        resources.Load();
        var settings = HostQuery.Select(vssd, ["VirtualSystemIdentifier", "ConfigurationID", "Version", "VirtualSystemSubType",
            "ConfigurationDataRoot", "ConfigurationFile", "SecureBootTemplateId", "BootOrder", "BootSourceOrder", .. SystemFields]);
        json.WriteStartArray("machines");
        HostQuery.Each(WmiScope.HyperV, settings + " WHERE VirtualSystemType='Microsoft:Hyper-V:System:Realized'", row =>
        {
            object? Get(string key) => HostQuery.Field(row, key);
            if (!Guid.TryParse(Get("ConfigurationID") as string, out var id) &&
                !Guid.TryParse(Get("VirtualSystemIdentifier") as string, out id)) return;
            json.WriteStartObject();
            Machine(json, id, Get);
            if (resources.HasAssignedDevices(id)) VmcxManifest.Write(json, ids, Get);
            if (states.TryGetValue(id, out var state)) json.WriteNumber("state", state);
            if (!snapshotError.HasValue) json.WriteNumber("checkpointCount", snapshots.GetValueOrDefault(id));
            json.WriteStartArray("bootSourceOrder");
            if (Get("BootSourceOrder") is string[] order)
                foreach (var path in order) json.WriteStringValue(ids.Map("resource", Reference(path, "InstanceID") ?? path));
            json.WriteEndArray();
            resources.Write(json, id);
            json.WriteEndObject();
        });
        json.WriteEndArray();
        WriteNetworkTopology(json, ids);
    }

    internal readonly record struct SwitchOffload(ulong? IovQueuePairCapacity, ulong? IovQueuePairUsage, ulong? IovVfCapacity, ulong? IovVfUsage);

    internal static void WriteSwitch(Utf8JsonWriter json, PackageIds ids, SwitchInfo sw, SwitchOffload? offload = null)
    {
        string switchKey = Guid.TryParse(sw.Id, out var parsedId) ? parsedId.ToString("D") : sw.Id;
        json.WriteStartObject();
        json.WriteString("switchId", ids.Map("SwitchId", switchKey));
        json.WriteString("switchMode", sw.SwitchType.ToString());
        json.WriteString("switchKind", sw.SwitchKind.ToString());
        json.WriteString("natEngine", sw.NatEngine.ToString());
        json.WriteBoolean("allowManagementOS", sw.AllowManagementOS);
        json.WriteBoolean("hasSubnetPrefix", !string.IsNullOrWhiteSpace(sw.SubnetPrefix));
        json.WriteBoolean("hasStateError", !string.IsNullOrWhiteSpace(sw.StateError));
        if (sw.Upstream != null)
        {
            json.WriteString("upstreamMediaKind", sw.Upstream.MediaKind.ToString());
            json.WriteBoolean("upstreamLinkUp", sw.Upstream.LinkUp);
            if (sw.Upstream.LinkSpeed.HasValue) json.WriteNumber("upstreamLinkSpeedBps", sw.Upstream.LinkSpeed.Value);
            else json.WriteNull("upstreamLinkSpeedBps");
            if (sw.Upstream.InternetAccessKnown) json.WriteBoolean("upstreamHasInternet", sw.Upstream.HasInternetAccess);
            else json.WriteNull("upstreamHasInternet");
        }
        else
        {
            json.WriteNull("upstreamMediaKind");
            json.WriteNull("upstreamLinkUp");
            json.WriteNull("upstreamLinkSpeedBps");
            json.WriteNull("upstreamHasInternet");
        }
        json.WriteStartArray("uplinkDeviceIds");
        foreach (var uplink in sw.Uplinks)
            if (ids.Device(uplink.DeviceId) is string devId) json.WriteStringValue(devId);
        json.WriteEndArray();
        if (offload is { } o)
        {
            if (o.IovQueuePairCapacity.HasValue) json.WriteNumber("iovQueuePairCapacity", o.IovQueuePairCapacity.Value);
            else json.WriteNull("iovQueuePairCapacity");
            if (o.IovQueuePairUsage.HasValue) json.WriteNumber("iovQueuePairUsage", o.IovQueuePairUsage.Value);
            else json.WriteNull("iovQueuePairUsage");
            if (o.IovVfCapacity.HasValue) json.WriteNumber("iovVfCapacity", o.IovVfCapacity.Value);
            else json.WriteNull("iovVfCapacity");
            if (o.IovVfUsage.HasValue) json.WriteNumber("iovVfUsage", o.IovVfUsage.Value);
            else json.WriteNull("iovVfUsage");
        }
        json.WriteEndObject();
    }

    internal static void WriteUpstreamAdapter(Utf8JsonWriter json, PackageIds ids, SwitchUpstreamAdapter adapter)
    {
        json.WriteStartObject();
        if (ids.Device(adapter.DeviceId) is string devId) json.WriteString("deviceId", devId);
        else json.WriteNull("deviceId");
        json.WriteString("mediaKind", adapter.MediaKind.ToString());
        json.WriteBoolean("canBridge", adapter.CanBridge);
        json.WriteBoolean("isMetered", adapter.IsMetered);
        json.WriteBoolean("linkUp", adapter.LinkUp);
        json.WriteBoolean("isPrimaryExit", adapter.IsPrimaryExit);
        if (adapter.HasDefaultRoute.HasValue) json.WriteBoolean("hasDefaultRoute", adapter.HasDefaultRoute.Value);
        else json.WriteNull("hasDefaultRoute");
        json.WriteBoolean("hasApipa", adapter.HasApipa);
        if (adapter.InternetAccessKnown) json.WriteBoolean("hasInternetAccess", adapter.HasInternetAccess);
        else json.WriteNull("hasInternetAccess");
        if (adapter.LinkSpeed.HasValue) json.WriteNumber("linkSpeedBps", adapter.LinkSpeed.Value);
        else json.WriteNull("linkSpeedBps");
        json.WriteEndObject();
    }

    private static void WriteNetworkTopology(Utf8JsonWriter json, PackageIds ids)
    {
        var offloads = new Dictionary<Guid, SwitchOffload>();
        try
        {
            var offloadQuery = HostQuery.Select("Msvm_EthernetSwitchHardwareOffloadData",
                ["SystemName", "InstanceID", "IovQueuePairCapacity", "IovQueuePairUsage", "IovVfCapacity", "IovVfUsage"]);
            HostQuery.Each(WmiScope.HyperV, offloadQuery, row =>
            {
                Guid swGuid;
                if (!Guid.TryParse(HostQuery.Field(row, "SystemName") as string, out swGuid) &&
                    Owner(HostQuery.Field(row, "InstanceID") as string) is not Guid ownerGuid)
                    return;
                else if (swGuid == Guid.Empty)
                    swGuid = Owner(HostQuery.Field(row, "InstanceID") as string) ?? Guid.Empty;
                if (swGuid == Guid.Empty) return;
                offloads[swGuid] = new SwitchOffload(
                    WindowsEvents.TryCode(HostQuery.Field(row, "IovQueuePairCapacity"), out var qCap) ? qCap : null,
                    WindowsEvents.TryCode(HostQuery.Field(row, "IovQueuePairUsage"), out var qUse) ? qUse : null,
                    WindowsEvents.TryCode(HostQuery.Field(row, "IovVfCapacity"), out var vfCap) ? vfCap : null,
                    WindowsEvents.TryCode(HostQuery.Field(row, "IovVfUsage"), out var vfUse) ? vfUse : null);
            });
        }
        catch (Exception) { }

        List<SwitchInfo>? switches = null;
        List<SwitchUpstreamAdapter>? adapters = null;
        int? switchError = null;
        try
        {
            (switches, adapters) = HyperVSwitchService.GetNetworkInfoAsync()
                .WaitAsync(TimeSpan.FromSeconds(6)).GetAwaiter().GetResult();
        }
        catch (Exception e)
        {
            switchError = e.HResult;
        }

        json.WriteStartArray("switches");
        if (switches != null)
        {
            foreach (var sw in switches)
            {
                SwitchOffload? offload = Guid.TryParse(sw.Id, out var id) && offloads.TryGetValue(id, out var o) ? o : null;
                WriteSwitch(json, ids, sw, offload);
            }
        }
        else
        {
            try
            {
                HostQuery.Each(WmiScope.HyperV, "SELECT Name FROM Msvm_VirtualEthernetSwitch", row =>
                {
                    if (!Guid.TryParse(row["Name"] as string, out var id)) return;
                    SwitchOffload? offload = offloads.TryGetValue(id, out var o) ? o : null;
                    WriteSwitch(json, ids, new SwitchInfo
                    {
                        Id = id.ToString("D"),
                        SwitchType = SwitchMode.Unknown,
                        SwitchKind = HyperVSwitchKind.Unknown,
                        NatEngine = SwitchNatEngine.None,
                        StateError = "Unavailable"
                    }, offload);
                });
            }
            catch (Exception e) { switchError ??= e.HResult; }
        }
        json.WriteEndArray();

        json.WriteStartArray("upstreamAdapters");
        if (adapters != null)
        {
            foreach (var adapter in adapters)
                WriteUpstreamAdapter(json, ids, adapter);
        }
        json.WriteEndArray();

        if (switchError.HasValue) json.WriteNumber("switchHResult", switchError.Value);
    }
}
