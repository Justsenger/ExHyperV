using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[TestCategory("OperationQuery")]
public sealed class SwitchDisplayQueryTests
{
    [TestMethod]
    public void DisplayRead_DoesNotRunReadersOnTheCallingContext()
    {
        Exception? failure = null;
        var caller = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new RejectingSynchronizationContext());
            int callerThread = Environment.CurrentManagedThreadId;
            void CheckWorker()
            {
                Assert.AreNotEqual(callerThread, Environment.CurrentManagedThreadId);
                Assert.IsNull(SynchronizationContext.Current);
            }

            try
            {
                HyperVSwitchService.ReadNetworkInfoAsync(
                    async () =>
                    {
                        CheckWorker();
                        await Task.Yield();
                        CheckWorker();
                        return new List<SwitchUpstreamAdapter>();
                    },
                    () =>
                    {
                        CheckWorker();
                        return Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([]));
                    },
                    async context =>
                    {
                        CheckWorker();
                        await HyperVSwitchService.ReadSwitchNetworkStateAsync(0, Guid.Empty,
                            () => { CheckWorker(); return Task.FromResult(Guid.Empty); }, context);
                        CheckWorker();
                        return new List<SwitchInfo>();
                    }).GetAwaiter().GetResult();
            }
            catch (Exception ex) { failure = ex; }
            finally { SynchronizationContext.SetSynchronizationContext(null); }
        }) { IsBackground = true };

        caller.Start();
        Assert.IsTrue(caller.Join(TimeSpan.FromSeconds(10)), "The display read waited for the caller's context.");
        Assert.IsNull(failure, failure?.ToString());
    }

    [TestMethod]
    public async Task DisplayRead_SharesOneAdapterAndIcsReadAcrossAllSwitches()
    {
        int adapterReads = 0, icsReads = 0, hostReads = 0;
        var adapter = Adapter(Guid.NewGuid());
        var hostId = Guid.NewGuid();
        List<SwitchUpstreamAdapter> adapters = [adapter];
        var pendingAdapters = new TaskCompletionSource<List<SwitchUpstreamAdapter>>(TaskCreationOptions.RunContinuationsAsynchronously);

        var result = await HyperVSwitchService.ReadNetworkInfoAsync(
            () => { Interlocked.Increment(ref adapterReads); return pendingAdapters.Task; },
            () =>
            {
                Interlocked.Increment(ref icsReads);
                return Task.FromResult(ApiResponse<List<IcsConnection>>.Ok(
                    [new(adapter.ConnectionId, "upstream", true, 0), new(hostId, "host", true, 1)]));
            },
            async context =>
            {
                var reads = Enumerable.Range(0, 23).Select(_ =>
                    HyperVSwitchService.ReadSwitchNetworkStateAsync(0, Guid.Empty,
                        () => { Interlocked.Increment(ref hostReads); return Task.FromResult(hostId); }, context)).ToArray();
                pendingAdapters.SetResult(adapters);
                var states = await Task.WhenAll(reads);
                return states.Select(state => new SwitchInfo
                {
                    SwitchType = state.Type, Upstream = state.Upstream, StateError = state.StateError
                }).ToList();
            });

        Assert.AreEqual(1, adapterReads);
        Assert.AreEqual(1, icsReads);
        Assert.AreEqual(23, hostReads, "Per-switch host identity must still be read separately.");
        Assert.AreSame(adapters, result.PhysicalAdapters);
        Assert.AreEqual(23, result.Switches.Count);
        foreach (var item in result.Switches)
        {
            Assert.AreEqual(SwitchMode.NAT, item.SwitchType);
            Assert.AreSame(adapter, item.Upstream);
            Assert.IsNull(item.StateError);
        }
    }

    [TestMethod]
    public async Task DisplayRead_DoesNotReuseSnapshotsAcrossCalls()
    {
        int adapterReads = 0, icsReads = 0;
        var contexts = new List<HyperVSwitchService.SwitchDisplayReadContext>();
        async Task<List<SwitchUpstreamAdapter>> ReadOnceAsync()
        {
            var result = await HyperVSwitchService.ReadNetworkInfoAsync(
                () =>
                {
                    Interlocked.Increment(ref adapterReads);
                    return Task.FromResult(new List<SwitchUpstreamAdapter> { Adapter(Guid.NewGuid()) });
                },
                () =>
                {
                    Interlocked.Increment(ref icsReads);
                    return Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([]));
                },
                async context =>
                {
                    contexts.Add(context);
                    await HyperVSwitchService.ReadSwitchNetworkStateAsync(0, Guid.Empty,
                        () => Task.FromResult(Guid.Empty), context);
                    return new List<SwitchInfo>();
                });
            return result.PhysicalAdapters;
        }

        var first = await ReadOnceAsync();
        var second = await ReadOnceAsync();
        Assert.AreEqual(2, adapterReads);
        Assert.AreEqual(2, icsReads);
        Assert.AreNotSame(first, second);
        Assert.AreNotSame(contexts[0], contexts[1]);
        Assert.AreNotSame(contexts[0].Connections.Value, contexts[1].Connections.Value);
    }

    [TestMethod]
    public async Task DisplayRead_PropagatesPhysicalAdapterFailureWithoutReadingIcs()
    {
        var expected = new InvalidOperationException("adapter query failed");
        Exception? actual = null;
        int icsReads = 0;
        try
        {
            await HyperVSwitchService.ReadNetworkInfoAsync(
                () => Task.FromException<List<SwitchUpstreamAdapter>>(expected),
                () => { Interlocked.Increment(ref icsReads); return Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([])); },
                async context =>
                {
                    await HyperVSwitchService.ReadSwitchNetworkStateAsync(0, Guid.Empty,
                        () => Task.FromResult(Guid.Empty), context);
                    return new List<SwitchInfo>();
                });
        }
        catch (Exception ex) { actual = ex; }

        Assert.AreSame(expected, actual);
        Assert.AreEqual(0, icsReads);
    }

    [TestMethod]
    public async Task DisplayRead_IcsFailureKeepsBridgeInformationAndReportsStateError()
    {
        var adapter = Adapter(Guid.NewGuid());
        var context = new HyperVSwitchService.SwitchDisplayReadContext(
            Task.FromResult(new List<SwitchUpstreamAdapter> { adapter }),
            () => Task.FromResult(ApiResponse<List<IcsConnection>>.Fail("ICS query failed", source: ApiErrorSource.Com)));
        int hostReads = 0;
        var state = await HyperVSwitchService.ReadSwitchNetworkStateAsync(1, adapter.ConnectionId,
            () => { hostReads++; return Task.FromResult(Guid.Empty); }, context);

        Assert.AreEqual(SwitchMode.Bridge, state.Type);
        Assert.AreSame(adapter, state.Upstream);
        Assert.AreEqual("ICS query failed", state.StateError);
        Assert.AreEqual(0, hostReads);
    }

    [TestMethod]
    public async Task DisplayRead_NoParsedSwitchesDoesNotReadIcs()
    {
        int icsReads = 0;
        var result = await HyperVSwitchService.ReadNetworkInfoAsync(
            () => Task.FromResult(new List<SwitchUpstreamAdapter>()),
            () => { icsReads++; return Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([])); },
            _ => Task.FromResult(new List<SwitchInfo>()));

        Assert.AreEqual(0, result.Switches.Count);
        Assert.AreEqual(0, icsReads);
    }

    [TestMethod]
    public async Task DisplayRead_MissingIcsPublicConnectionKeepsExistingDiagnostic()
    {
        var hostId = Guid.NewGuid();
        var context = new HyperVSwitchService.SwitchDisplayReadContext(
            Task.FromResult(new List<SwitchUpstreamAdapter>()),
            () => Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([new(hostId, "host", true, 1)])));
        var state = await HyperVSwitchService.ReadSwitchNetworkStateAsync(0, Guid.Empty,
            () => Task.FromResult(hostId), context);

        Assert.AreEqual(SwitchMode.NAT, state.Type);
        Assert.IsNull(state.Upstream);
        Assert.AreEqual("ICS private connection has no public connection.", state.StateError);
    }

    [TestMethod]
    public void ResolveInternalNatState_DistinguishesHcnWinNatIcsAndPureInternal()
    {
        var hcn = HyperVSwitchService.ResolveInternalNatState(
            "C08CB7B8-9B3C-408E-8E30-5E16A3AEB444",
            SwitchMode.Isolated,
            new(true, "172.30.240.0/20"),
            [],
            ["172.30.240.1"]);
        Assert.AreEqual(SwitchMode.NAT, hcn.Mode);
        Assert.AreEqual(SwitchNatEngine.HcnManaged, hcn.NatEngine);
        Assert.AreEqual("172.30.240.0/20", hcn.SubnetPrefix);

        var winNat = HyperVSwitchService.ResolveInternalNatState(
            Guid.NewGuid().ToString("D"),
            SwitchMode.Isolated,
            null,
            ["192.168.253.0/24"],
            ["192.168.253.1"]);
        Assert.AreEqual(SwitchMode.NAT, winNat.Mode);
        Assert.AreEqual(SwitchNatEngine.WinNat, winNat.NatEngine);
        Assert.AreEqual("192.168.253.0/24", winNat.SubnetPrefix);

        var ics = HyperVSwitchService.ResolveInternalNatState(
            Guid.NewGuid().ToString("D"),
            SwitchMode.NAT,
            null,
            ["192.168.253.0/24"],
            ["192.168.137.1"]);
        Assert.AreEqual(SwitchMode.NAT, ics.Mode);
        Assert.AreEqual(SwitchNatEngine.IcsShared, ics.NatEngine);
        Assert.IsNull(ics.SubnetPrefix, "ICS association alone does not identify a subnet.");

        var pureInternal = HyperVSwitchService.ResolveInternalNatState(
            Guid.NewGuid().ToString("D"),
            SwitchMode.Isolated,
            null,
            ["192.168.253.0/24"],
            ["10.0.0.1"]);
        Assert.AreEqual(SwitchMode.Isolated, pureInternal.Mode);
        Assert.AreEqual(SwitchNatEngine.None, pureInternal.NatEngine);
        Assert.IsNull(pureInternal.SubnetPrefix);
    }

    [TestMethod]
    public void ClassifyMediaKind_IdentifiesWiredWiFiCellularAndTunnel()
    {
        Assert.AreEqual(AdapterMediaKind.WiFi, HyperVSwitchService.ClassifyMediaKind(9, true, "Qualcomm(R) FastConnect(TM) 7800"));
        Assert.AreEqual(AdapterMediaKind.Cellular, HyperVSwitchService.ClassifyMediaKind(8, true, "Surface 5G Mobile Broadband"));
        Assert.AreEqual(AdapterMediaKind.Tunnel, HyperVSwitchService.ClassifyMediaKind(0, false, "Tailscale Tunnel"));
        Assert.AreEqual(AdapterMediaKind.Wired, HyperVSwitchService.ClassifyMediaKind(14, true, "Intel(R) Ethernet Controller I226-V"));
        Assert.AreEqual(AdapterMediaKind.Wired, HyperVSwitchService.ClassifyMediaKind(0, true, "Realtek Gaming 2.5GbE Family Controller"));
        Assert.AreEqual(AdapterMediaKind.Other, HyperVSwitchService.ClassifyMediaKind(0, false, "Bluetooth Device (Personal Area Network)"));
    }

    [TestMethod]
    public void TelemetryNormalizationAndHcnSubnetParsing_HandleRealWindowsFormats()
    {
        Assert.AreEqual("Qualcomm[R] FastConnect[TM] 7800 _2",
            HostNetworkTelemetryService.NormalizePerfInstanceName("Qualcomm(R) FastConnect(TM) 7800 #2"));
        Assert.AreEqual("172.30.240.0/20",
            HyperVSwitchService.ParseHcnSubnetPrefix("{\"Type\":\"ICS\",\"Subnets\":[{\"AddressPrefix\":\"172.30.240.0/20\"}]}")?.Prefix);
        Assert.IsFalse(HyperVSwitchService.ParseHcnSubnetPrefix("{}")!.Managed);
    }

    [TestMethod]
    [DataRow("Internal", false)]
    [DataRow("Private", false)]
    [DataRow("Transparent", false)]
    [DataRow("ICS", true)]
    [DataRow("NAT", true)]
    public void HnsTypeControlsNatEvenWhenIpamHasAnAddress(string type, bool managed)
    {
        var json = $$"""{"Type":"{{type}}","Ipams":[{"Subnets":[{"AddressPrefix":"172.19.0.0/20"}]}]}""";
        var hcn = HyperVSwitchService.ParseHcnSubnetPrefix(json);
        var result = HyperVSwitchService.ResolveInternalNatState(Guid.NewGuid().ToString(), SwitchMode.Isolated, hcn, [], []);
        Assert.AreEqual(managed ? SwitchNatEngine.HcnManaged : SwitchNatEngine.None, result.NatEngine);
        Assert.AreEqual(managed ? "172.19.0.0/20" : null, result.SubnetPrefix);
    }

    [TestMethod]
    public void RouteUsesRealDefaultAndSameFamilyCost()
    {
        var tunnel = Adapter(Guid.NewGuid()) with { InterfaceIndex = 1, Ipv4Addresses = ["169.254.83.107"] };
        var lan = Adapter(Guid.NewGuid()) with { InterfaceIndex = 2, Ipv4Addresses = ["169.254.201.143"] };
        var wlan = Adapter(Guid.NewGuid()) with { InterfaceIndex = 3, Ipv4Addresses = ["192.168.5.110"] };
        var result = HyperVSwitchService.ApplyRoutes([tunnel, lan, wlan],
            [new(1, 2, 5), new(2, 2, 25), new(3, 2, 5000), new(3, 23, 7)], [new(3, 2, 5000, "192.168.5.1")]);
        Assert.IsTrue(result[0].HasApipa);
        Assert.IsFalse(result[0].HasDefaultRoute);
        Assert.IsFalse(result[1].IsPrimaryExit);
        Assert.IsTrue(result[2].IsPrimaryExit);
        Assert.AreEqual(10000L, result[2].EffectiveRouteMetric);
        Assert.AreEqual(5000u, result[2].InterfaceMetric);
        var hosts = HyperVSwitchService.ProjectHostPorts([tunnel.ConnectionId, wlan.ConnectionId], result);
        Assert.AreEqual(2, hosts.Count);
        Assert.IsTrue(hosts.All(h => h.IsManagementPort));
        Assert.AreEqual(AdapterMediaKind.WiFi, HyperVSwitchService.ClassifyMediaKind(1, true, "radio"));
    }

    [TestMethod]
    public async Task MultipleUplinksAreValidAndDoNotSelectAnArbitraryPhysicalPort()
    {
        var a = Adapter(Guid.NewGuid());
        var b = Adapter(Guid.NewGuid());
        var context = new HyperVSwitchService.SwitchDisplayReadContext(Task.FromResult(new List<SwitchUpstreamAdapter> { a, b }),
            () => Task.FromResult(ApiResponse<List<IcsConnection>>.Ok([])));
        var state = await HyperVSwitchService.ReadSwitchNetworkStateAsync(2, a.ConnectionId, () => Task.FromResult(Guid.Empty), context);
        Assert.AreEqual(SwitchMode.Bridge, state.Type);
        Assert.IsNull(state.StateError);
        Assert.IsNull(state.Upstream);
        var uplinks = HyperVSwitchService.ProjectUplinks([$"Msvm_ExternalEthernetPort.DeviceID=\"Microsoft:{a.ConnectionId}\"", $"Msvm_ExternalEthernetPort.DeviceID=\"Microsoft:{b.ConnectionId}\""], [a, b]);
        CollectionAssert.AreEquivalent(new[] { a, b }, uplinks);
        Assert.AreEqual(SwitchMode.Unknown, new SwitchInfo { StateError = "error" }.SwitchType);
    }

    [TestMethod]
    public void DisconnectedTargetAndAbsentCableRemainDistinct()
    {
        Assert.IsFalse(VmNetworkService.ConnectionEnabled("2", []));
        Assert.IsFalse(VmNetworkService.ConnectionEnabled("3", ["switch"]));
        Assert.IsTrue(VmNetworkService.ConnectionEnabled("2", ["switch"]));
        var vm = Guid.NewGuid();
        var device = Guid.NewGuid();
        Assert.AreNotEqual(VmQueryService.NetworkDeviceKey($"{vm}/{device}"),
            VmQueryService.NetworkDeviceKey($"{Guid.NewGuid()}/{device}"));
    }

    [TestMethod]
    public void UsbAndWifiBridgeRequireFullExternalPortPaths()
    {
        // Selecting only DeviceID on the real provider loses __PATH even for an enabled NIC.
        CollectionAssert.AreEqual(
            new[] { "SELECT * FROM Msvm_ExternalEthernetPort", "SELECT * FROM Msvm_WiFiPort" },
            HyperVSwitchService.ExternalPortQueries);
        var usb = InterfaceRow("ASIX AX88179 USB 3.0 to Gigabit Ethernet Adapter", 2);
        var wifi = InterfaceRow("WLAN", 1) with { PhysicalMedium = 9 };
        var wifiWithoutPort = InterfaceRow("WLAN Unbound", 1) with { PhysicalMedium = 9 };
        var usbPath = $@"\\host\root\virtualization\v2:Msvm_ExternalEthernetPort.DeviceID=""Microsoft:{usb.Id}""";
        var wifiPath = $@"\\host\root\virtualization\v2:Msvm_WiFiPort.DeviceID=""Microsoft:{wifi.Id}""";
        var inventory = Inventory(
            [usb, wifi, wifiWithoutPort],
            [new(usb.Id, @"USB\ASIX", true, false), new(wifi.Id, @"PCI\WLAN", true, false), new(wifiWithoutPort.Id, @"PCI\WLAN2", true, false)],
            new() { [usb.Id] = usbPath, [wifi.Id] = wifiPath });
        var wired = inventory.Single(a => a.ConnectionId == usb.Id);
        var wireless = inventory.Single(a => a.ConnectionId == wifi.Id);
        Assert.IsFalse(wired.LinkUp);
        Assert.IsTrue(wired.CanBridge);
        Assert.AreEqual(usbPath, wired.ExternalPortPath);
        Assert.IsTrue(wireless.CanBridge);
        Assert.AreEqual(wifiPath, wireless.ExternalPortPath);
        Assert.IsFalse(inventory.Single(a => a.ConnectionId == wifiWithoutPort.Id).CanBridge);
        CollectionAssert.AreEquivalent(
            new[] { wired, wireless },
            HyperVSwitchService.ProjectUplinks([usbPath, wifiPath, $"Msvm_InternalEthernetPort.DeviceID=\"Microsoft:{wifiWithoutPort.Id}\""], inventory));
    }

    [TestMethod]
    public void RenameRulesProtectDefaultRejectEmptyAndAllowCaseOnlySelfRename()
    {
        var def = new SwitchInfo { Id = "{C08CB7B8-9B3C-408E-8E30-5E16A3AEB444}", SwitchName = "Default Switch" };
        var lab = new SwitchInfo { Id = "20000000-0000-0000-0000-000000000001", SwitchName = "lab bridge" };
        var other = new SwitchInfo { Id = "20000000-0000-0000-0000-000000000002", SwitchName = "Prod" };
        SwitchInfo[] all = [def, lab, other];

        Assert.IsNotNull(SwitchConfigurationRules.GetRenameError(def.Id, "Renamed", all));
        Assert.IsNotNull(SwitchConfigurationRules.GetRenameError(lab.Id, "   ", all));
        Assert.IsNotNull(SwitchConfigurationRules.GetRenameError(lab.Id, "prod", all));
        Assert.IsNull(SwitchConfigurationRules.GetRenameError("{" + lab.Id.ToUpperInvariant() + "}", "Lab Bridge", all));
        Assert.IsNull(SwitchConfigurationRules.GetRenameError(lab.Id, "  New Name  ", all));
    }

    [TestMethod]
    public void IcsHomeNetGuidParsingAndErrorFormattingAvoidDuplicateHResult()
    {
        Assert.IsTrue(IcsCore.TryParseHomeNetConnectionGuid(
            "HNet_Connection.Guid=\"{4244A511-3121-44EC-A5B0-F56E5152FB9C}\"", out var g1));
        Assert.AreEqual(Guid.Parse("4244a511-3121-44ec-a5b0-f56e5152fb9c"), g1);

        Assert.IsTrue(IcsCore.TryParseHomeNetConnectionGuid(
            "HNet_Connection.Guid=\"437AE864-8F15-4A8C-84B2-03C6AB5216AF\"", out var g2));
        Assert.AreEqual(Guid.Parse("437ae864-8f15-4a8c-84b2-03c6ab5216af"), g2);

        Assert.IsFalse(IcsCore.TryParseHomeNetConnectionGuid(null, out _));
        Assert.IsFalse(IcsCore.TryParseHomeNetConnectionGuid("invalid", out _));

        var withHex = new System.Runtime.InteropServices.COMException("事件无法调用任何订户 (0x80040201)", unchecked((int)0x80040201));
        Assert.AreEqual("Enable public ICS: 事件无法调用任何订户 (0x80040201)", IcsCore.FormatComFailure("Enable public ICS", withHex));

        var withoutHex = new System.Runtime.InteropServices.COMException("Failed", unchecked((int)0x80040201));
        Assert.AreEqual("Enable public ICS: Failed (0x80040201)", IcsCore.FormatComFailure("Enable public ICS", withoutHex));

        var live = new HashSet<int> { 5, 20, 23, 61, 66 };
        Assert.IsFalse(IcsCore.IsStaleSharedAccessIndex(null, live));
        Assert.IsFalse(IcsCore.IsStaleSharedAccessIndex(-1, live));
        Assert.IsFalse(IcsCore.IsStaleSharedAccessIndex(unchecked((int)0xFFFFFFFF), live));
        Assert.IsFalse(IcsCore.IsStaleSharedAccessIndex(5, live));
        Assert.IsTrue(IcsCore.IsStaleSharedAccessIndex(62, live));
        Assert.IsTrue(IcsCore.IsStaleSharedAccessIndex(74, live));

        var wired = new SwitchUpstreamAdapter(Guid.NewGuid(), "w", "Ethernet", "LAN", "ext", true);
        var wsl = new SwitchInfo { Id = Guid.NewGuid().ToString(), SwitchName = "WSL (Hyper-V firewall)", SwitchType = SwitchMode.NAT, NatEngine = SwitchNatEngine.HcnManaged };
        var winNat = new SwitchInfo { Id = Guid.NewGuid().ToString(), SwitchName = "Dev WinNat", SwitchType = SwitchMode.NAT, NatEngine = SwitchNatEngine.WinNat };
        var ics = new SwitchInfo { Id = Guid.NewGuid().ToString(), SwitchName = "Custom ICS", SwitchType = SwitchMode.NAT, NatEngine = SwitchNatEngine.IcsShared };
        Assert.IsNull(SwitchConfigurationRules.GetCreationError("NewNat", SwitchMode.NAT, wired, [wsl, winNat], [wired], [wired]));
        Assert.IsNotNull(SwitchConfigurationRules.GetCreationError("NewNat", SwitchMode.NAT, wired, [wsl, winNat, ics], [wired], [wired]));
        Assert.IsNull(SwitchConfigurationRules.GetUpdateConflict(Guid.NewGuid().ToString(), SwitchMode.NAT, wired, [wsl, winNat]));
        Assert.IsNotNull(SwitchConfigurationRules.GetUpdateConflict(Guid.NewGuid().ToString(), SwitchMode.NAT, wired, [ics]));
    }

    [TestMethod]
    public void InventoryFiltersHiddenMissingAndNotPresentRowsWhileRetainingManagementPortsAndTunnels()
    {
        var missing = InterfaceRow("WAN Miniport (IP)", 1);
        var hidden = InterfaceRow("WLAN 3", 1);
        var absent = InterfaceRow("Mobile broadband", 6);
        var management = InterfaceRow("Hyper-V Virtual Ethernet Adapter", 6);
        var tunnel = InterfaceRow("Tailscale Tunnel", 1) with { Flags = 0, Type = 53, PhysicalMedium = 0 };
        var inventory = Inventory([missing, hidden, absent, management, tunnel],
            [new(hidden.Id, "wifi", true, true), new(absent.Id, "modem", true, false), new(tunnel.Id, "wintun", false, false)],
            new() { [missing.Id] = "external-path", [absent.Id] = "external-path" });
        CollectionAssert.AreEquivalent(new[] { management.Id, tunnel.Id }, inventory.Select(a => a.ConnectionId).ToArray());
        Assert.IsTrue(inventory.Single(a => a.ConnectionId == management.Id).IsManagementPort);
        Assert.AreEqual(AdapterMediaKind.Tunnel, inventory.Single(a => a.ConnectionId == tunnel.Id).MediaKind);

        var clock = new Clock();
        using var telemetry = new HostNetworkTelemetryService(() => [hidden], clock);
        Assert.AreEqual(PerformanceSampleState.WarmingUp, telemetry.GetAdapterThroughput(hidden.Id).Sample.State);
        clock.Seconds++;
        Assert.AreEqual(PerformanceSampleState.Valid, telemetry.GetAdapterThroughput(hidden.Id).Sample.State);
    }

    [TestMethod]
    public void PnpClonesPreferOnlineThenBridgeableWithoutMergingDistinctPorts()
    {
        var online = InterfaceRow("same Wi-Fi model", 1);
        var offline = InterfaceRow("same Wi-Fi model", 2);
        var port = InterfaceRow("same USB model", 2);
        var clone = InterfaceRow("same USB model", 2);
        var secondPort = InterfaceRow("same USB model", 2);
        var unkeyedA = InterfaceRow("same model", 1);
        var unkeyedB = InterfaceRow("same model", 1);
        var path = $"Msvm_ExternalEthernetPort.DeviceID=\"Microsoft:{offline.Id}\"";
        var inventory = Inventory([offline, clone, online, port, secondPort, unkeyedA, unkeyedB],
            [new(online.Id, @"PCI\WLAN", true, false), new(offline.Id, @"pci\wlan", true, false),
             new(port.Id, @"USB\A", true, false), new(clone.Id, @"USB\A", true, false),
             new(secondPort.Id, @"USB\B", true, false), new(unkeyedA.Id, "", true, false), new(unkeyedB.Id, "", true, false)],
            new() { [offline.Id] = path, [port.Id] = "usb-port" });
        CollectionAssert.AreEquivalent(new[] { online.Id, port.Id, secondPort.Id, unkeyedA.Id, unkeyedB.Id },
            inventory.Select(a => a.ConnectionId).ToArray());
        var bound = HyperVSwitchService.ProjectUplinks([path], inventory).Single();
        Assert.AreEqual(offline.Id, bound.ConnectionId);
        Assert.IsFalse(bound.LinkUp);
    }

    private static HostInterfaceRow InterfaceRow(string description, uint operStatus) =>
        new(Guid.NewGuid(), 1, 1, description, description, operStatus, operStatus == 1, 6, 14, 1, 0, "", 0, 0);

    private static List<SwitchUpstreamAdapter> Inventory(HostInterfaceRow[] rows,
        HyperVSwitchService.NetAdapterMeta[] metadata, Dictionary<Guid, string> ports) =>
        HyperVSwitchService.ProjectHostInterfaces(rows, metadata.ToDictionary(m => m.Guid), ports,
            new[] { (Family: (ushort)2, Address: "169.254.83.107", Prefix: 16) }.ToLookup(_ => 1u),
            new Dictionary<uint, HyperVSwitchService.ConnectionProfileMeta>());

    [TestMethod]
    public void SwitchWithNoBackplaneInstancesHasNoRate()
    {
        using var sampler = new HostNetworkTelemetryService(() => throw new AssertFailedException("Backplane sampled a host adapter"),
            TimeProvider.System, () => []);
        var reading = sampler.GetSwitchThroughput("Default Switch");
        Assert.AreEqual(PerformanceSampleState.Unavailable, reading.Sample.State);
        Assert.IsNull(reading.Throughput);
    }

    private sealed class Clock : TimeProvider
    {
        internal long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddSeconds(Seconds);
    }

    [TestMethod]
    public void InterfaceCountersKeepZeroAndRestartAfterRemovalOrDisconnect()
    {
        var clock = new Clock();
        var id = Guid.NewGuid();
        var other = Guid.NewGuid();
        var row = new HostInterfaceRow(id, 9, 12, "USB", "identical", 1, true, 6, 14, 1, 0, "", 23, 59);
        List<HostInterfaceRow> rows = [row, row with { Id = other }];
        using var sampler = new HostNetworkTelemetryService(() => rows, clock);
        NetworkThroughputReading Next()
        {
            clock.Seconds++;
            return sampler.GetAdapterThroughput([id, other])[id];
        }
        Assert.AreEqual(PerformanceSampleState.Ambiguous, sampler.GetAdapterThroughput("identical").Sample.State);
        Assert.AreEqual(PerformanceSampleState.WarmingUp, Next().Sample.State);
        Assert.AreEqual(new NetworkThroughputSample(0, 0, 0), Next().Throughput);
        rows[0] = row with { Received = 25, Sent = 64 };
        Assert.AreEqual(new NetworkThroughputSample(5, 2, 7), Next().Throughput);
        rows.RemoveAt(0);
        Assert.AreEqual(PerformanceSampleState.Unavailable, Next().Sample.State);
        rows.Add(row);
        Assert.AreEqual(PerformanceSampleState.WarmingUp, Next().Sample.State);
        rows[1] = row with { Online = false };
        Assert.IsNull(Next().Throughput);
        rows[1] = row;
        Assert.AreEqual(PerformanceSampleState.WarmingUp, Next().Sample.State);
    }

    private static SwitchUpstreamAdapter Adapter(Guid id) => new(id, "device", "adapter", "adapter", "external-port", true);

    private sealed class RejectingSynchronizationContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state)
            => throw new InvalidOperationException("The network reader captured the caller's context.");
    }
    [TestMethod]
    public void NetworkThroughputDistinguishesWarmupInvalidAndIdle()
    {
        var now = DateTimeOffset.UtcNow;
        var warmup = HostNetworkTelemetryService.ClassifySample(false, 0, 0, now);
        Assert.AreEqual(PerformanceSampleState.WarmingUp, warmup.Sample.State);
        Assert.AreEqual(now, warmup.Sample.ObservedAtUtc);
        Assert.IsNull(warmup.Throughput);
        var missing = HostNetworkTelemetryService.ClassifySample(true, float.NaN, 3, now);
        Assert.AreEqual(PerformanceSampleState.Unavailable, missing.Sample.State);
        Assert.IsNull(missing.Throughput);
        var idle = HostNetworkTelemetryService.ClassifySample(true, 0, 0, now);
        Assert.IsTrue(idle.Sample.IsValid);
        Assert.AreEqual(0d, idle.Throughput!.TotalBytesPerSec);
        using var monitor = new HostNetworkTelemetryService();
        monitor.Reset();
        monitor.Dispose();
        Assert.ThrowsExactly<ObjectDisposedException>(monitor.Reset);
    }

    [TestMethod]
    public async Task ExternalUnbindReconciliationAndRestoreHelpersMatchExpectedContracts()
    {
        var wlanId = Guid.Parse("1ef03f7a-c21f-42d4-bd8c-c28fce5dfe5d");
        var otherId = Guid.Parse("4244a511-3121-44ec-a5b0-f56e5152fb9c");

        Assert.IsTrue(HyperVSwitchService.TryExtractExternalPortId(
            @"\\HOST\root\virtualization\v2:Msvm_WiFiPort.CreationClassName=""Msvm_WiFiPort"",DeviceID=""Microsoft:{1EF03F7A-C21F-42D4-BD8C-C28FCE5DFE5D}"",SystemName=""HOST""",
            out var parsedWifi));
        Assert.AreEqual(wlanId, parsedWifi);
        Assert.IsTrue(HyperVSwitchService.TryExtractExternalPortId(
            @"\\HOST\root\virtualization\v2:Msvm_ExternalEthernetPort.DeviceID=""{4244A511-3121-44EC-A5B0-F56E5152FB9C}""",
            out var parsedWired));
        Assert.AreEqual(otherId, parsedWired);
        Assert.IsFalse(HyperVSwitchService.TryExtractExternalPortId(
            @"\\HOST\root\virtualization\v2:Msvm_ComputerSystem.Name=""HOST""", out _));
        Assert.IsFalse(HyperVSwitchService.TryExtractExternalPortId("", out _));

        Assert.IsTrue(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("删除虚拟以太网交换机连接时失败。", 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));
        Assert.IsTrue(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("InvalidParameter", 32773, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));
        Assert.IsTrue(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("unbind failed (0x80071A2D)", 999, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));
        Assert.IsFalse(HyperVSwitchService.IsRecoverableExternalUnbindFailure(ApiResponse.Ok()));
        Assert.IsFalse(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("denied", 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.AccessDenied)));
        Assert.IsFalse(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("unknown", 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OutcomeUnknown)));
        Assert.IsFalse(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("com", 32768, ApiErrorSource.Com, kind: ApiErrorKind.OperationFailed)));
        Assert.IsFalse(HyperVSwitchService.IsRecoverableExternalUnbindFailure(
            ApiResponse.Fail("other wmi failure", 32769, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)));

        var targetSet = new HashSet<Guid> { wlanId };
        Assert.IsTrue(HyperVSwitchService.AreSwitchBindingsConfirmedDisabled([
            ("{1EF03F7A-C21F-42D4-BD8C-C28FCE5DFE5D}::vms_pp", "vms_pp", false),
            ("{1ef03f7a-c21f-42d4-bd8c-c28fce5dfe5d}::ms_implat", "MS_IMPLAT", false),
            ("{4244A511-3121-44EC-A5B0-F56E5152FB9C}::vms_pp", "vms_pp", true),
        ], targetSet));
        Assert.IsFalse(HyperVSwitchService.AreSwitchBindingsConfirmedDisabled([
            ("{1EF03F7A-C21F-42D4-BD8C-C28FCE5DFE5D}::vms_pp", "vms_pp", false),
            ("{1EF03F7A-C21F-42D4-BD8C-C28FCE5DFE5D}::ms_implat", "ms_implat", true),
        ], targetSet));
        Assert.IsFalse(HyperVSwitchService.AreSwitchBindingsConfirmedDisabled([
            ("{4244A511-3121-44EC-A5B0-F56E5152FB9C}::vms_pp", "vms_pp", false),
        ], targetSet));
        Assert.IsFalse(HyperVSwitchService.AreSwitchBindingsConfirmedDisabled([], new HashSet<Guid>()));

        int stillPresentProbes = 0;
        Assert.IsFalse(await HyperVSwitchService.PollExternalUnbindSettledAsync(
            () => { stillPresentProbes++; return Task.FromResult((false, false)); },
            () => Task.CompletedTask,
            maxAttempts: 20, maxPortPresentChecks: 3, requiredConsecutiveClean: 2));
        Assert.AreEqual(3, stillPresentProbes, "Should fail fast when VMMS kept the external port attached.");

        var sequence = new Queue<(bool, bool)>([
            (true, false),
            (true, true),
            (true, false),
            (true, true),
            (true, true),
        ]);
        int settleProbes = 0;
        Assert.IsTrue(await HyperVSwitchService.PollExternalUnbindSettledAsync(
            () => { settleProbes++; return Task.FromResult(sequence.Dequeue()); },
            () => Task.CompletedTask,
            maxAttempts: 10, maxPortPresentChecks: 3, requiredConsecutiveClean: 2));
        Assert.AreEqual(5, settleProbes, "Bounce must reset consecutive clean counter before accepting unbind.");

        Assert.AreEqual("SavedPort", HyperVSwitchService.ResolveRestoreElementName(false, "SavedPort", "MySwitch"));
        Assert.IsNull(HyperVSwitchService.ResolveRestoreElementName(false, "", "MySwitch"));
        Assert.AreEqual("MySwitch", HyperVSwitchService.ResolveRestoreElementName(true, "", "MySwitch"));
        Assert.AreEqual("CustomHostPort", HyperVSwitchService.ResolveRestoreElementName(true, "CustomHostPort", "MySwitch"));
    }
}
