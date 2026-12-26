using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression"), DoNotParallelize]
public sealed class DiagnosticsV2Tests
{
    private const string Secret = "CANARY-SECRET-剪贴板-7a9c";
    private readonly Guid vm = Guid.NewGuid();
    private readonly string root = Directory.CreateTempSubdirectory("ExHyperV-DiagnosticsV2-").FullName;
    private string Config => Path.Combine(root, "Config.xml");
    private string Zip => Path.Combine(root, "bundle.zip");

    [TestCleanup]
    public void Cleanup() => Directory.Delete(root, recursive: true);

    private sealed class Lease : IDisposable
    {
        internal int Stops;
        public void Dispose() => Stops++;
    }

    private void Synthetic(DiagnosticBundle.Section section, Utf8JsonWriter json, PackageIds ids, bool detailed)
    {
        var fields = new Dictionary<string, object?>
        {
            ["Name"] = Secret, ["ElementName"] = Secret, ["Notes"] = new[] { Secret }, ["SwitchName"] = Secret,
            ["HostResource"] = new[] { @"C:\Users\" + Secret + @"\boot.vhdx" }, ["Parent"] = Secret, ["InstanceID"] = Secret,
            ["VirtualSystemSubType"] = "Microsoft:Hyper-V:SubType:2", ["Version"] = "12.0",
            ["LowMmioGapSize"] = 128UL, ["HighMmioGapBase"] = 8192UL, ["GuestControlledCacheTypes"] = true,
            ["BackingType"] = (byte)2, ["BackingPageSize"] = (byte)1, ["DynamicMemoryEnabled"] = true,
            ["ExposeVirtualizationExtensions"] = true, ["PhysicalAddressWidth"] = 48, ["VirtualQuantity"] = 4096,
            ["MaxPartitionVRAM"] = ulong.MaxValue, ["OptimalPartitionEncode"] = 42UL, ["GuestPciExpressMode"] = 1,
            ["VmId"] = vm.ToString(), ["FormattedMessage"] = Secret, ["Message"] = Secret, ["ErrorCode"] = "0x80070005",
            ["Status"] = Secret, ["ProblemStatus"] = -1073741819, ["HResult"] = Secret, ["unknown"] = Secret
        };
        object? Get(string key) => fields.GetValueOrDefault(key);
        switch (section)
        {
            case DiagnosticBundle.Section.Host:
                HostQuery.Scalars(json, Get, "PhysicalAddressWidth");
                break;
            case DiagnosticBundle.Section.Devices:
                PnpInventory.PciIdentity(json, @"PCI\VEN_10DE&DEV_1F08&SUBSYS_102210DE&REV_A1\" + Secret);
                json.WriteStartArray("bars");
                var data = new byte[32];
                BitConverter.GetBytes(0x100000000UL).CopyTo(data, 8);
                BitConverter.GetBytes(0x10FFFFFFFUL).CopyTo(data, 16);
                data[24] = 0x84;
                PciResources.Project(json, 2, data);
                json.WriteEndArray();
                break;
            case DiagnosticBundle.Section.Topology:
                VmTopology.Machine(json, vm, Get);
                json.WriteStartArray("resources");
                string[] types = ["Memory", "Processor", "GpuPartition", "PciExpress", "StorageAllocation",
                    "SyntheticEthernetPort", "EthernetPortAllocation", "Security"];
                for (int i = 0; i < types.Length; i++)
                    VmTopology.Resource(json, ids, $"Msvm_{types[i]}SettingData", i, Get);
                fields["HostResource"] = new[] { @"D:\" + Secret + ".iso" };
                VmTopology.Resource(json, ids, "Msvm_StorageAllocationSettingData", 8, Get);
                json.WriteEndArray();
                break;
            case DiagnosticBundle.Section.Events:
                json.WriteStartArray("events");
                WindowsEvents.Project(json, ids, Secret, 0, null, null, null, null, fields);
                WindowsEvents.Project(json, ids, "Microsoft-Windows-Hyper-V-VMMS", 123, DateTime.UtcNow, 4, 1, 2, fields);
                json.WriteEndArray();
                break;
            case DiagnosticBundle.Section.Crashes:
                json.WriteStartArray("watchdog");
                using (var input = Header("PAGEDU64", 0x193))
                    CrashHeader.Read(input)!.Write(json, true, DateTime.UtcNow);
                json.WriteEndArray();
                break;
            case DiagnosticBundle.Section.Binaries:
                throw new UnauthorizedAccessException(Secret);
        }
    }

    private static KernelFact Fact(Guid id, int number)
    {
        var raw = Encoding.Unicode.GetBytes(Secret);
        Assert.IsNull(KernelProperties.Decode("Status", 1, raw));
        Assert.IsNull(KernelProperties.Decode("Status", 14, raw));
        Assert.IsNull(KernelProperties.Decode("Message", 8, raw));
        var code = KernelProperties.Decode("NTStatus", 20, BitConverter.GetBytes(0xC0000005u));
        return new(DateTime.UtcNow.ToFileTimeUtc(), FlightRecorder.Providers[0], (ushort)number, 1, 2, 3, 4, 5, id, [code!.Value]);
    }

    private static JsonElement Json(ZipArchive archive, string name)
    {
        using var stream = archive.GetEntry(name)!.Open();
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.Clone();
    }

    [TestMethod]
    public void EveryEntryRejectsFreeTextAndCorrelatesOnlyTypedEvidenceAcrossAllModes()
    {
        File.WriteAllText(Config, $"<Config hidden='{Secret}'><MmioCeilingMb attr='{Secret}'>4096</MmioCeilingMb><Future>{Secret}</Future></Config>");
        using (var offHost = new DiagnosticHost(root, DiagnosticMode.Off, _ => new Lease()))
        {
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                DiagnosticBundle.Export(offHost.Log, Config, Zip, Synthetic, offHost.Flight));
            Assert.IsFalse(File.Exists(Zip));
        }
        foreach (var mode in new[] { DiagnosticMode.Basic, DiagnosticMode.Detailed })
        {
            using var host = new DiagnosticHost(root, mode, _ => new Lease());
            var exception = new IOException(Secret);
            exception.Data["secret"] = Secret;
            using (DiagnosticScope.Begin(vm, caller: "SetVmMemorySettingsAsync", file: "VmMemoryService.cs"))
            {
                DiagnosticScope.Target(ResourceKind.Disk, @"C:\Users\" + Secret + @"\boot.vhdx");
                ApiResponse.Fail(Secret, 5, ApiErrorSource.Win32, exception);
                CoreDiagnostics.Report(Secret, details: Secret, caller: Secret, file: Secret);
                host.Failure(Secret, Secret, exception);
                host.Write(Secret, Secret, Secret);
                host.Write("Console", "FirstFrameDisplayed", $"vmId={vm:D} path={Secret} codecs=0x01");
                host.Write("HostMonitor", "Sample", level: TraceEventType.Verbose);
                host.Flight?.Append(Fact(vm, 23));
            }
            host.Log.Flush();
            File.AppendAllText(Path.Combine(root, "runtime-0.log"), $"legacy {Secret}\nv2 utc=5 pid=1 session=1 level=1 module=App event={Secret}\n");
            DiagnosticBundle.Export(host.Log, Config, Zip, Synthetic, host.Flight);
            using var archive = ZipFile.OpenRead(Zip);
            var all = new StringBuilder();
            foreach (var entry in archive.Entries)
            {
                using var stream = entry.Open();
                using var bytes = new MemoryStream();
                stream.CopyTo(bytes);
                var raw = bytes.ToArray();
                foreach (var token in new[] { Secret, "CANARY", vm.ToString(), vm.ToString("N"), "boot.vhdx", "Sample" })
                {
                    Assert.IsFalse(entry.FullName.Contains(token), entry.FullName);
                    Assert.IsFalse(raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(token)) >= 0, entry.FullName);
                    Assert.IsFalse(raw.AsSpan().IndexOf(Encoding.Unicode.GetBytes(token)) >= 0, entry.FullName);
                }
                all.Append(Encoding.UTF8.GetString(raw));
                if (entry.FullName.EndsWith(".json")) Assert.AreEqual(2, Json(archive, entry.FullName).GetProperty("schema").GetInt32());
            }
            string alias = DiagnosticIdentity.Vm(vm);
            var top = Json(archive, "Snapshot/Topology.json");
            Assert.AreEqual(alias, top.GetProperty("vmId").GetString());
            Assert.AreEqual(2, top.GetProperty("generation").GetInt32());
            Assert.IsTrue(top.GetProperty("GuestControlledCacheTypes").GetBoolean());
            var resources = top.GetProperty("resources");
            Assert.AreEqual(2, resources[0].GetProperty("BackingType").GetInt32());
            Assert.IsTrue(resources[1].GetProperty("ExposeVirtualizationExtensions").GetBoolean());
            Assert.AreEqual(ulong.MaxValue, resources[2].GetProperty("MaxPartitionVRAM").GetUInt64());
            Assert.AreEqual(3, resources[3].GetProperty("index").GetInt32());
            Assert.AreNotEqual(resources[4].GetProperty("diskId").GetString(), resources[8].GetProperty("diskId").GetString());
            Assert.IsTrue(Json(archive, "Snapshot/Binaries.json").TryGetProperty("unavailableHResult", out _));
            var device = Json(archive, "Snapshot/Devices.json");
            Assert.AreEqual(0x10DE, device.GetProperty("VEN").GetInt32());
            Assert.AreEqual(268435456, device.GetProperty("bars")[0].GetProperty("bytes").GetInt32());
            Assert.AreEqual(mode == DiagnosticMode.Detailed, archive.GetEntry("Kernel/Flight.json") != null);
            Assert.AreEqual(mode != DiagnosticMode.Off, archive.GetEntry("Snapshot/Crashes.json") != null);
            Assert.AreEqual(mode != DiagnosticMode.Off, archive.GetEntry("Snapshot/Events.json") != null);
            Assert.AreEqual(mode != DiagnosticMode.Off, archive.Entries.Any(e => e.FullName.StartsWith("Logs/")));
            if (mode == DiagnosticMode.Off) continue;
            StringAssert.Contains(all.ToString(), "vmId=" + alias);
            StringAssert.Contains(all.ToString(), "diskId=" + resources[4].GetProperty("diskId").GetString());
            Assert.IsFalse(archive.Entries.Any(e => e.FullName.Contains(".identity")));
            StringAssert.Contains(all.ToString(), "caller=SetVmMemorySettingsAsync");
            var events = Json(archive, "Snapshot/Events.json").GetProperty("events");
            Assert.AreEqual(1, events.GetArrayLength());
            Assert.AreEqual(0x80070005u, events[0].GetProperty("ErrorCode").GetUInt32());
            Assert.AreEqual(0xc0000005u, events[0].GetProperty("ProblemStatus").GetUInt32());
            Assert.AreEqual(alias, events[0].GetProperty("vmId").GetString());
            if (mode != DiagnosticMode.Detailed) continue;
            var kernel = Json(archive, "Kernel/Flight.json").GetProperty("events")[0];
            Assert.AreEqual(alias, kernel.GetProperty("vmId").GetString());
            Assert.AreEqual(0xc0000005u, kernel.GetProperty("NTStatus").GetUInt32());
        }
    }

    [TestMethod]
    public void BulkTopologyUsesExactResourceOwnersAndKeepsDeviceRelationships()
    {
        var ids = new PackageIds();
        var index = new VmTopology.Resources(ids);
        Guid other = Guid.NewGuid(), nic = Guid.NewGuid(), sw = Guid.NewGuid();
        string prefix = $"Microsoft:{vm:D}\\{nic:D}";
        var raw = new Dictionary<string, object?>
        {
            ["InstanceID"] = prefix, ["ElementName"] = Secret, ["Address"] = Secret,
            ["HostResource"] = new[] { $"Msvm_VirtualEthernetSwitch.Name=\"{sw:D}\"" },
            ["IOVOffloadWeight"] = 88, ["ResolutionType"] = 2, ["HorizontalResolution"] = 1920,
            ["TrunkVlanIdArray"] = new object[] { 120, 400, Secret, 99999 },
            ["EnableDhcpGuard"] = true, ["BootOrder"] = new[] { Secret }
        };
        object? Get(string k) => raw.GetValueOrDefault(k);
        index.Add("Msvm_SyntheticEthernetPortSettingData", Get);
        raw["InstanceID"] = prefix + @"\allocation";
        raw["Parent"] = prefix;
        index.Add("Msvm_EthernetPortAllocationSettingData", Get);
        index.Add("Msvm_EthernetSwitchPortOffloadSettingData", Get);
        index.Add("Msvm_EthernetSwitchPortSecuritySettingData", Get);
        index.Add("Msvm_EthernetSwitchPortVlanSettingData", Get);
        index.Add("Msvm_SyntheticDisplayControllerSettingData", Get);
        raw["InstanceID"] = $"Microsoft:{other:D}\\{nic:D}";
        index.Add("Msvm_SyntheticDisplayControllerSettingData", Get);
        raw["InstanceID"] = $"Microsoft:{vm:D}x\\{nic:D}";
        index.Add("Msvm_SyntheticDisplayControllerSettingData", Get);
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            index.Write(json, vm);
            json.WriteEndObject();
        }
        using var doc = JsonDocument.Parse(stream.ToArray());
        var resources = doc.RootElement.GetProperty("resources");
        Assert.IsFalse(index.HasAssignedDevices(vm));
        raw["InstanceID"] = prefix;
        index.Add("Msvm_GpuPartitionSettingData", Get);
        Assert.IsTrue(index.HasAssignedDevices(vm));
        var display = resources.GetProperty("Msvm_SyntheticDisplayControllerSettingData");
        Assert.AreEqual(1, display.GetArrayLength());
        Assert.AreEqual(1920, display[0].GetProperty("HorizontalResolution").GetInt32());
        var port = resources.GetProperty("Msvm_SyntheticEthernetPortSettingData")[0];
        var allocation = resources.GetProperty("Msvm_EthernetPortAllocationSettingData")[0];
        Assert.AreEqual(ids.Map("NicGuid", nic.ToString("D")), port.GetProperty("nicId").GetString());
        Assert.AreEqual(port.GetProperty("id").GetString(), allocation.GetProperty("parent").GetString());
        Assert.AreEqual(ids.Map("SwitchId", sw.ToString("D")), allocation.GetProperty("switchId").GetString());
        Assert.AreEqual(88, resources.GetProperty("Msvm_EthernetSwitchPortOffloadSettingData")[0].GetProperty("IOVOffloadWeight").GetInt32());
        Assert.IsTrue(resources.GetProperty("Msvm_EthernetSwitchPortSecuritySettingData")[0].GetProperty("EnableDhcpGuard").GetBoolean());
        Assert.AreEqual(2, resources.GetProperty("Msvm_EthernetSwitchPortVlanSettingData")[0].GetProperty("trunkVlans").GetArrayLength());
        foreach (var forbidden in new[] { "CANARY", vm.ToString(), nic.ToString(), sw.ToString() })
            Assert.IsFalse(doc.RootElement.GetRawText().Contains(forbidden));
    }

    [TestMethod]
    public void OnlyFixedGuidShapesCanJoinVmmsUnicodeFieldsToOtherEvidence()
    {
        Assert.AreEqual(vm, KernelProperties.VmGuid(15, vm.ToByteArray()));
        foreach (var format in new[] { "D", "B" })
        {
            var bytes = Encoding.Unicode.GetBytes(vm.ToString(format) + '\0');
            Assert.AreEqual(vm, KernelProperties.VmGuid(1, bytes));
            Assert.IsNull(KernelProperties.VmGuid(14, bytes));
            Assert.IsNull(KernelProperties.VmGuid(1, bytes.AsSpan(0, bytes.Length - 2)));
            bytes[^2] = 1;
            Assert.IsNull(KernelProperties.VmGuid(1, bytes));
        }
        Assert.IsNull(KernelProperties.VmGuid(1, Encoding.Unicode.GetBytes(Secret.PadRight(36) + '\0')));
        Assert.IsNull(KernelProperties.VmGuid(1, Encoding.Unicode.GetBytes(vm.ToString() + Secret + '\0')));
        Assert.IsNull(KernelProperties.Decode("ErrorCode", 1, Encoding.Unicode.GetBytes(Secret + '\0')));
        Assert.IsNull(KernelProperties.Decode("ErrorCode", 1, Encoding.Unicode.GetBytes("AB\0")));
        Assert.AreEqual(0x80070057UL, KernelProperties.Decode("ErrorCode", 1, Encoding.Unicode.GetBytes("0x80070057\0"))!.Value.Value);
        Assert.AreEqual(2147942487UL, KernelProperties.Decode("ErrorCode", 1, Encoding.Unicode.GetBytes("%%2147942487\0"))!.Value.Value);
        Assert.IsTrue(WindowsEvents.TryCode("%%2147942455", out ulong msgRef) && msgRef == 2147942455UL);
        Assert.IsFalse(WindowsEvents.TryCode("%%" + Secret, out _));
    }

    [TestMethod]
    public void GatewaysRespectDesktopModesAndSuppressRoutineReadSuccesses()
    {
        string settings = Path.Combine(root, "appearance.json");
        Assert.AreEqual(DiagnosticMode.Basic, GatewayDiagnostics.ReadMode(settings));
        File.WriteAllText(settings, """{"LoggingEnabled":false,"VerboseDiagnostics":true}""");
        Assert.AreEqual(DiagnosticMode.Off, GatewayDiagnostics.ReadMode(settings));
        File.WriteAllText(settings, """{"LoggingEnabled":true,"VerboseDiagnostics":true}""");
        Assert.AreEqual(DiagnosticMode.Detailed, GatewayDiagnostics.ReadMode(settings));
        File.WriteAllText(settings, Secret);
        Assert.AreEqual(DiagnosticMode.Off, GatewayDiagnostics.ReadMode(settings));
        using var host = new DiagnosticHost(root, DiagnosticMode.Detailed, _ => new Lease());
        using var entry = DiagnosticScope.Context("Execute", "Server.cs");
        for (int i = 0; i < 100; i++)
            using (GatewayDiagnostics.Invocation("VmMemoryService", "GetVmMemorySettingsAsync", vm, true)) { }
        Assert.IsEmpty(host.Log.Snapshot(out _));
        using (GatewayDiagnostics.Invocation("VmMemoryService", "GetVmMemorySettingsAsync", vm, true))
            ApiResponse.Fail(Secret, 5, ApiErrorSource.Win32);
        using (GatewayDiagnostics.Invocation("VmMemoryService", "SetVmMemorySettingsAsync", vm, false)) { }
        string logs = Encoding.UTF8.GetString(host.Log.Snapshot(out _).Single().Bytes);
        Assert.AreEqual(3, logs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
        StringAssert.Contains(logs, "caller=GetVmMemorySettingsAsync");
        StringAssert.Contains(logs, "caller=SetVmMemorySettingsAsync");
        StringAssert.Contains(logs, "entryModule=Server");
        StringAssert.Contains(logs, "vmId=" + DiagnosticIdentity.Vm(vm));
        Assert.IsFalse(logs.Contains(Secret));
    }

    [TestMethod]
    public void DynamicQuotaRecorderBoundsAndDisposalFollowPreferences()
    {
        var defaults = new AppearanceSettings();
        Assert.IsTrue(defaults.LoggingEnabled && !defaults.VerboseDiagnostics);
        var lease = new Lease();
        using var host = new DiagnosticHost(root, DiagnosticMode.Off, _ => lease);
        host.Write("App", "Startup");
        Assert.IsEmpty(Directory.GetFiles(root));
        host.Configure(DiagnosticMode.Basic);
        long basic = host.Log.Quota;
        Assert.AreEqual(8L * 1024 * 1024, basic);
        Assert.IsNull(host.Flight);
        DiagnosticScope.Step("Handshake");
        host.Configure(DiagnosticMode.Detailed);
        Assert.AreEqual(64L * 1024 * 1024, host.Log.Quota);
        using (DiagnosticScope.Begin(vm)) DiagnosticScope.Step("WmiJobState", 7, 5);
        var ring = host.Flight!;
        for (int i = 0; i < 9000; i++) ring.Append(Fact(vm, i));
        int admitted = 0;
        for (int i = 0; i < 512; i++) if (ring.Admit(FlightRecorder.Providers[0], 2)) admitted++;
        Assert.IsTrue(admitted is > 0 and < 512);
        Assert.IsFalse(ring.Admit(FlightRecorder.Providers[6], 0));
        Assert.IsTrue(ring.Admit(FlightRecorder.Providers[1], 2));
        DiagnosticBundle.Export(host.Log, Config, Zip, Synthetic, ring);
        using (var archive = ZipFile.OpenRead(Zip))
        {
            var flight = Json(archive, "Kernel/Flight.json");
            Assert.AreEqual(808, flight.GetProperty("overwritten").GetInt32());
            Assert.AreEqual(8192, flight.GetProperty("events").GetArrayLength());
            Assert.AreEqual(808, flight.GetProperty("events")[0].GetProperty("eventId").GetInt32());
        }
        string logs = Encoding.UTF8.GetString(host.Log.Snapshot(out _).Single().Bytes);
        StringAssert.Contains(logs, "event=WmiJobState");
        StringAssert.Contains(logs, "elapsedUs=");
        Assert.IsFalse(logs.Contains("event=Handshake"));
        host.Configure(DiagnosticMode.Basic);
        Assert.AreEqual(1, lease.Stops);
        Assert.AreEqual(basic, host.Log.Quota);
        Assert.IsNull(host.Flight);
        host.Configure(DiagnosticMode.Detailed);
        host.Configure(DiagnosticMode.Off);
        Assert.AreEqual(2, lease.Stops);
        Assert.IsNull(host.Flight);
        Assert.IsEmpty(host.Log.Snapshot(out _));
        using var denied = new FlightRecorder(_ => throw new UnauthorizedAccessException(Secret));
        Assert.IsNotNull(denied.Error);
    }

    [TestMethod]
    public async Task FailureKeepsTheEntryAcrossAwaitAndConversionDoesNotRepublish()
    {
        var received = new List<CoreDiagnosticEvent>();
        CoreDiagnostics.Reported += received.Add;
        try
        {
            using var scope = DiagnosticScope.Begin(vm);
            await Task.Yield();
            using var child = DiagnosticScope.Begin(caller: "ApplyMemorySettingsAsync", file: "VmMemoryService.cs");
            var failure = await Task.Run(() => ApiResponse<int>.Fail(Secret, 5, ApiErrorSource.Win32));
            Assert.AreEqual(failure.DiagnosticCode, ApiResponse.FromFailure(failure).DiagnosticCode);
            Assert.AreEqual(5, ApiResponse.FromFailure(failure).Code);
            var item = received.Single(e => e.EventName == "ApiResponse.Fail");
            Assert.AreEqual(scope!.OperationId, item.OperationId);
            Assert.AreEqual(vm, item.VmId);
            Assert.AreEqual("VmMemoryService", item.Category);
            Assert.AreEqual("ApplyMemorySettingsAsync", item.Caller);
            Assert.AreEqual(nameof(FailureKeepsTheEntryAcrossAwaitAndConversionDoesNotRepublish), item.Entry);
            Assert.AreEqual(5, item.ErrorCode);
        }
        finally { CoreDiagnostics.Reported -= received.Add; }
        Assert.IsNull(DiagnosticScope.Current);
    }

    private static MemoryStream Header(string format, uint code)
    {
        byte[] bytes = new byte[512];
        Encoding.ASCII.GetBytes(format).CopyTo(bytes, 0);
        bool wide = format == "PAGEDU64";
        if (format == "MDMP") BitConverter.GetBytes(1700000000u).CopyTo(bytes, 20);
        else
        {
            BitConverter.GetBytes(code).CopyTo(bytes, wide ? 56 : 40);
            for (uint i = 0; i < 4; i++)
            {
                if (wide) BitConverter.GetBytes(ulong.MaxValue - i).CopyTo(bytes, 64 + 8 * i);
                else BitConverter.GetBytes(uint.MaxValue - i).CopyTo(bytes, 44 + 4 * i);
            }
        }
        Encoding.UTF8.GetBytes(Secret).CopyTo(bytes, wide ? 96 : format == "MDMP" ? 32 : 60);
        return new(bytes);
    }

    [TestMethod]
    public void OnlyReadTheDocumentedFixedHeaderForEachFormat()
    {
        foreach (var (format, code, length) in new[] { ("PAGEDU64", 0x193u, 96), ("PAGEDUMP", 0x116u, 60), ("MDMP", 0u, 32) })
        {
            using var file = Header(format, code);
            var header = CrashHeader.Read(file)!;
            Assert.AreEqual(length, file.Position);
            Assert.AreEqual(format, header.Format);
            if (format == "MDMP")
            {
                Assert.IsNull(header.Code);
                Assert.AreEqual(1700000000u, header.UnixTime);
                Assert.IsEmpty(header.Parameters);
            }
            else
            {
                Assert.AreEqual(code, header.Code);
                Assert.HasCount(4, header.Parameters);
                for (uint i = 0; i < 4; i++) Assert.AreEqual((length == 96 ? ulong.MaxValue : uint.MaxValue) - i, header.Parameters[i]);
            }
            Assert.IsNull(CrashHeader.Read(new MemoryStream(file.ToArray()[..(length - 1)])));
        }
        Assert.IsNull(CrashHeader.Read(new MemoryStream(new byte[1024])));
    }

    [TestMethod]
    public void VmcxDeviceOrderIsTakenFromManifestNumbersAndReadsNoOtherValues()
    {
        var g = Guid.NewGuid();
        var d = Guid.NewGuid();
        var keys = new Dictionary<string, string>
        {
            ["/configuration/manifest/vdev001/device"] = Guid.NewGuid().ToString(),
            ["/configuration/manifest/vdev002/device"] = "2fcc454e-a36a-4c77-bb5e-a2d75a51f02c",
            ["/configuration/manifest/vdev002/instance"] = d.ToString(),
            ["/configuration/manifest/vdev003/device"] = "99dcd00c-fbd6-42d3-9dfd-1b5ad7058f61",
            ["/configuration/manifest/vdev003/instance"] = g.ToString()
        };
        var devices = VmcxManifest.Read(3, name => keys[name]);
        Assert.AreEqual(new VmcxManifest.Slot(2, false, d), devices[0]);
        Assert.AreEqual(new VmcxManifest.Slot(3, true, g), devices[1]);
        Assert.ThrowsExactly<InvalidDataException>(() => VmcxManifest.Read(4097, _ => Secret));
        var ids = new PackageIds();
        const string device = @"PCI\VEN_10DE&DEV_1F08\4&ABC";
        Assert.AreEqual(ids.Device(device), ids.Device(@"\\?\PCI#VEN_10DE&DEV_1F08#4&ABC#{12345678-1234-1234-1234-123456789ABC}\GPUPARAV"));
        Assert.AreEqual(ids.Device(device), ids.Device(@"PCIP\VEN_10DE&DEV_1F08\4&ABC"));
        Assert.AreNotEqual(ids.Device(device), new PackageIds().Device(device));
    }

    [TestMethod]
    public void SaturatedQueueDoesNotHoldAdmissionWhileAnErrorWaitsForDisk()
    {
        using var log = new RollingLog(root, true, false, capacity: 1);
        var key = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant()));
        using var gate = new Mutex(false, @"Local\ExHyperV.Logs." + Convert.ToHexString(key));
        Assert.IsTrue(gate.WaitOne(TimeSpan.FromSeconds(5)));
        Task reliable;
        try
        {
            for (int i = 0; i < 100; i++) log.Write(TraceEventType.Information, "App", "Startup");
            Assert.IsTrue(log.Dropped > 0);
            using var start = new ManualResetEventSlim();
            reliable = Task.Run(() => { start.Set(); log.Write(TraceEventType.Error, "App", "ExecutionFailed"); });
            Assert.IsTrue(start.Wait(TimeSpan.FromSeconds(3)));
            var task = Task.Run(() => log.Write(TraceEventType.Warning, "App", "Startup"));
            Assert.IsTrue(task.Wait(TimeSpan.FromSeconds(3)));
            Assert.IsFalse(reliable.IsCompleted);
        }
        finally { gate.ReleaseMutex(); }
        Assert.IsTrue(reliable.Wait(TimeSpan.FromSeconds(5)));
        StringAssert.Contains(File.ReadAllText(Path.Combine(root, "runtime-0.log")), "event=ExecutionFailed");
    }

    [TestMethod]
    public void PcieGatesAndNetworkSwitchProjectionsPreserveCausalFactsWithoutLeakingNamesOrSubnets()
    {
        var ids = new PackageIds();
        var groupGuid = Guid.NewGuid();
        var swGuid = Guid.NewGuid();
        var rootBus = new PciDeviceInfo
        {
            InstanceId = @"ACPI\PNP0A08\0",
            IsPresent = true,
            NativePciExpressControl = true
        };
        var rmrrIgpu = new PciDeviceInfo
        {
            InstanceId = @"PCI\VEN_8086&DEV_9A49&SUBSYS_208F1043&REV_01\3&11583659&0&10",
            FriendlyName = Secret,
            SystemName = Secret,
            Manufacturer = Secret,
            Class = "Display",
            ParentInstanceId = rootBus.InstanceId,
            IsPresent = true,
            PciDeviceType = 4,
            PciBaseClass = 3,
            PciInterruptSupport = 3,
            RequiresReservedMemoryRegion = true,
            AcsCompatibleUpHierarchy = 4,
            IsDisableable = true,
            OnPostPath = true,
            DriverVersion = "32.0.101.6078",
            LocationPaths = ["PCIROOT(0)#PCI(0200)"]
        };
        var rtxGpu = new PciDeviceInfo
        {
            InstanceId = @"PCIP\VEN_10DE&DEV_1F15&SUBSYS_208F1043&REV_A1\4&" + Secret + "&0&0008",
            FriendlyName = Secret,
            Class = "Display",
            ParentInstanceId = rootBus.InstanceId,
            IsPresent = false,
            PciDeviceType = 2,
            PciBaseClass = 3,
            PciInterruptSupport = 3,
            RequiresReservedMemoryRegion = false,
            AcsCompatibleUpHierarchy = 3,
            IsDisableable = true,
            DriverVersion = Secret,
            LocationPaths = ["PCIROOT(0)#PCI(0100)#PCI(0000)"]
        };
        var rtxAudio = new PciDeviceInfo
        {
            InstanceId = @"PCI\VEN_10DE&DEV_10F9&SUBSYS_208F1043&REV_A1\4&" + Secret + "&0&0108",
            FriendlyName = Secret,
            Class = "MEDIA",
            ParentInstanceId = rootBus.InstanceId,
            IsPresent = true,
            PciDeviceType = 2,
            PciBaseClass = 4,
            PciInterruptSupport = 3,
            RequiresReservedMemoryRegion = false,
            IsDisableable = true,
            LocationPaths = ["PCIROOT(0)#PCI(0100)#PCI(0001)"]
        };
        var map = new Dictionary<string, PciDeviceInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [rootBus.InstanceId] = rootBus,
            [rmrrIgpu.InstanceId] = rmrrIgpu,
            [rtxGpu.InstanceId] = rtxGpu,
            [rtxAudio.InstanceId] = rtxAudio
        };

        var upstream = new SwitchUpstreamAdapter(Guid.NewGuid(), @"PCI\VEN_8086&DEV_A0F0\3&" + Secret, Secret, Secret, "ext-port", true)
        {
            MediaKind = AdapterMediaKind.WiFi,
            ConnectionProfileName = "SSID-" + Secret,
            Ipv4Addresses = ["192.168.50.88"],
            MacAddress = "AA-BB-CC-DD-EE-FF",
            InternetAccessKnown = true,
            HasInternetAccess = true,
            IsPrimaryExit = true,
            HasDefaultRoute = true,
            LinkSpeed = 1_200_000_000UL
        };
        var sw = new SwitchInfo
        {
            Id = swGuid.ToString("D"),
            SwitchName = "Switch-" + Secret,
            SwitchType = SwitchMode.NAT,
            SwitchKind = HyperVSwitchKind.Internal,
            NatEngine = SwitchNatEngine.HcnManaged,
            AllowManagementOS = true,
            SubnetPrefix = "172.30.240.0/20",
            StateError = Secret,
            Upstream = upstream,
            Uplinks = [upstream]
        };

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("devices");
            PnpInventory.ProjectDevice(json, ids, rmrrIgpu, map, false, false, null, null, true,
                new DxgiAdapterMemoryInfo(134217728UL, 17179869184UL));
            PnpInventory.ProjectDevice(json, ids, rtxGpu, map, false, false, DiagnosticIdentity.Vm(vm), null, false, null);
            PnpInventory.ProjectDevice(json, ids, rtxAudio, map, false, false, null, true, false, null);
            json.WriteEndArray();
            json.WriteStartArray("switches");
            VmTopology.WriteSwitch(json, ids, sw, new VmTopology.SwitchOffload(16, 2, 8, 1));
            json.WriteEndArray();
            json.WriteStartArray("upstreamAdapters");
            VmTopology.WriteUpstreamAdapter(json, ids, upstream);
            json.WriteEndArray();
            json.WriteStartArray("processors");
            VmTopology.Resource(json, ids, "Msvm_ProcessorSettingData", 0, key => key == "CpuGroupId" ? groupGuid.ToString("D") : null);
            json.WriteEndArray();
            json.WriteEndObject();
        }

        string rawJson = Encoding.UTF8.GetString(stream.ToArray());
        foreach (var forbidden in new[]
        {
            Secret, "CANARY", "192.168.50.88", "172.30.240.0", "AA-BB-CC-DD-EE-FF",
            "PCIROOT", swGuid.ToString("D"), groupGuid.ToString("D")
        })
        {
            Assert.IsFalse(rawJson.Contains(forbidden, StringComparison.OrdinalIgnoreCase), forbidden);
        }

        using var doc = JsonDocument.Parse(rawJson);
        var devices = doc.RootElement.GetProperty("devices");
        Assert.AreEqual("RequiresReservedMemoryRegion", devices[0].GetProperty("restrictions")[0].GetString());
        Assert.IsTrue(devices[0].GetProperty("onPostPath").GetBoolean());
        Assert.IsTrue(devices[0].GetProperty("nativePciExpressControl").GetBoolean());
        Assert.IsTrue(devices[0].GetProperty("isPartitionable").GetBoolean());
        Assert.AreEqual("32.0.101.6078", devices[0].GetProperty("driverVersion").GetString());
        Assert.AreEqual(JsonValueKind.Null, devices[1].GetProperty("driverVersion").ValueKind);
        Assert.AreEqual("VirtualMachine", devices[1].GetProperty("assignment").GetString());
        Assert.AreEqual(DiagnosticIdentity.Vm(vm), devices[1].GetProperty("assignedVmId").GetString());
        Assert.AreEqual(devices[1].GetProperty("cardGroupId").GetString(), devices[2].GetProperty("cardGroupId").GetString());
        Assert.IsTrue(devices[2].GetProperty("hostsCriticalDisk").GetBoolean());

        var swElem = doc.RootElement.GetProperty("switches")[0];
        Assert.AreEqual("Internal", swElem.GetProperty("switchKind").GetString());
        Assert.AreEqual("HcnManaged", swElem.GetProperty("natEngine").GetString());
        Assert.IsTrue(swElem.GetProperty("hasSubnetPrefix").GetBoolean());
        Assert.AreEqual("WiFi", swElem.GetProperty("upstreamMediaKind").GetString());
        Assert.AreEqual(8UL, swElem.GetProperty("iovVfCapacity").GetUInt64());

        var procElem = doc.RootElement.GetProperty("processors")[0];
        Assert.AreEqual(ids.Map("CpuGroup", groupGuid.ToString("D")), procElem.GetProperty("cpuGroupId").GetString());
    }

    [TestMethod]
    public async Task WmiOnlyRecordsTransitionsAndTheTerminalNativeCode()
    {
        var states = new Queue<WmiJobObservation>([new(4, null, Secret, 1), new(4, null, Secret, 11),
            new(10, 32773, Secret, 100, [17, 6])]);
        using var host = new DiagnosticHost(root, DiagnosticMode.Detailed, _ => new Lease());
        using var scope = DiagnosticScope.Begin(vm);
        var response = await WmiJobWaiter.WaitAsync(states.Dequeue, CancellationToken.None, true);
        Assert.IsFalse(response.Success);
        string lines = Encoding.UTF8.GetString(host.Log.Snapshot(out _).Single().Bytes);
        Assert.AreEqual(2, lines.Split("event=WmiJobState").Length - 1);
        StringAssert.Contains(lines, "state=10 value=32773");
        Assert.IsFalse(lines.Contains(Secret));
    }

    [TestMethod]
    public void RealCimPathsWithCreationClassNameJoinAcrossHostDevicesTopologyAndVmcx()
    {
        Assert.AreEqual("Right", VmTopology.Reference(
            "Msvm_Test.CreationClassName=\"Fake\\\",Name=\\\"Wrong\\\"\",Name=\"Right\"", "Name"));

        var ids = new PackageIds();
        Guid sw = Guid.NewGuid(), nic = Guid.NewGuid(), ddaSlot = Guid.NewGuid(), gpuSlot = Guid.NewGuid();
        const string pnpGpu = @"PCI\VEN_1002&DEV_7480&SUBSYS_0E3B1002&REV_C0\6&1D4B43E&0&00000008";
        const string pnpDda = @"PCI\VEN_10DE&DEV_1F15&SUBSYS_208F1043&REV_A1\4&1A2B3C4D&0&0008";
        const string pcipDda = @"PCIP\VEN_10DE&DEV_1F15&SUBSYS_208F1043&REV_A1\4&1A2B3C4D&0&0008";
        string cimSwitch = $@"\\WIN-HOST\root\virtualization\v2:Msvm_VirtualEthernetSwitch.CreationClassName=""Msvm_VirtualEthernetSwitch"",Name=""{sw:D}""";
        string cimGpu = @"\\WIN-HOST\root\virtualization\v2:Msvm_PartitionableGpu.CreationClassName=""Msvm_PartitionableGpu"",Name=""\\\\?\\PCI#VEN_1002&DEV_7480&SUBSYS_0E3B1002&REV_C0#6&1D4B43E&0&00000008#{064092b3-625e-43bf-9eb5-dc845897dd59}\\GPUPARAV""";
        string cimDdaPcip = @"\\WIN-HOST\root\virtualization\v2:Msvm_PciExpress.CreationClassName=""Msvm_PciExpress"",DeviceID=""Microsoft:PCIP\\VEN_10DE&DEV_1F15&SUBSYS_208F1043&REV_A1\\4&1A2B3C4D&0&0008"",SystemCreationClassName=""Msvm_ComputerSystem"",SystemName=""WIN-HOST""";
        string cimDdaGuid = $@"\\WIN-HOST\root\virtualization\v2:Msvm_PciExpress.CreationClassName=""Msvm_PciExpress"",DeviceID=""Microsoft:{Guid.NewGuid():D}\\VEN_10DE&DEV_1F15&SUBSYS_208F1043&REV_A1\\4&1A2B3C4D&0&0008""";

        Assert.AreEqual(ids.Device(pnpGpu), ids.Device(cimGpu));
        Assert.AreEqual(ids.Device(pnpDda), ids.Device(pcipDda));
        Assert.AreEqual(ids.Device(pnpDda), ids.Device(cimDdaPcip));
        Assert.AreEqual(ids.Device(pnpDda), ids.Device(cimDdaGuid));

        var index = new VmTopology.Resources(ids);
        string nicInstance = $"Microsoft:{vm:D}\\{nic:D}";
        index.Add("Msvm_SyntheticEthernetPortSettingData", k => k == "InstanceID" ? nicInstance : null);
        index.Add("Msvm_EthernetPortAllocationSettingData", k => k switch
        {
            "InstanceID" => nicInstance + @"\C",
            "Parent" => $@"\\WIN-HOST\root\virtualization\v2:Msvm_SyntheticEthernetPortSettingData.InstanceID=""Microsoft:{vm:D}\\{nic:D}""",
            "HostResource" => new[] { cimSwitch },
            _ => null
        });
        index.Add("Msvm_PciExpressSettingData", k => k switch
        {
            "InstanceID" => $"Microsoft:{vm:D}\\{ddaSlot:D}\\0",
            "HostResource" => new[] { cimDdaPcip },
            _ => null
        });
        index.Add("Msvm_GpuPartitionSettingData", k => k switch
        {
            "InstanceID" => $"Microsoft:{vm:D}\\{gpuSlot:D}",
            "HostResource" => new[] { cimGpu },
            _ => null
        });
        index.Add("Msvm_GpuPartitionSettingData", k => k switch
        {
            "InstanceID" => $"Microsoft:{vm:D}\\{Guid.NewGuid():D}",
            "HostResource" => Array.Empty<string>(),
            _ => null
        });

        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            index.Write(json, vm);
            json.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(stream.ToArray());
        var resources = doc.RootElement.GetProperty("resources");
        var port = resources.GetProperty("Msvm_SyntheticEthernetPortSettingData")[0];
        var alloc = resources.GetProperty("Msvm_EthernetPortAllocationSettingData")[0];
        Assert.AreEqual(port.GetProperty("id").GetString(), alloc.GetProperty("parent").GetString());
        Assert.AreEqual(ids.Map("SwitchId", sw.ToString("D")), alloc.GetProperty("switchId").GetString());

        var dda = resources.GetProperty("Msvm_PciExpressSettingData")[0];
        Assert.AreEqual(ids.Device(pnpDda), dda.GetProperty("deviceId").GetString());
        Assert.AreEqual(ids.Map("vdev", ddaSlot.ToString("D")), dda.GetProperty("instance").GetString());

        var pinnedGpu = resources.GetProperty("Msvm_GpuPartitionSettingData")[0];
        Assert.IsTrue(pinnedGpu.GetProperty("pinned").GetBoolean());
        Assert.AreEqual(ids.Device(pnpGpu), pinnedGpu.GetProperty("deviceId").GetString());
        Assert.AreEqual(ids.Map("vdev", gpuSlot.ToString("D")), pinnedGpu.GetProperty("instance").GetString());

        var pooledGpu = resources.GetProperty("Msvm_GpuPartitionSettingData")[1];
        Assert.IsFalse(pooledGpu.GetProperty("pinned").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, pooledGpu.GetProperty("deviceId").ValueKind);

        using var host = new DiagnosticHost(root, DiagnosticMode.Basic, null);
        using (DiagnosticScope.Begin(vm))
        {
            DiagnosticScope.Target(ResourceKind.Switch, sw.ToString("B"));
            DiagnosticScope.Target(ResourceKind.Nic, nic.ToString("N"));
            DiagnosticScope.Target(ResourceKind.Device, cimDdaGuid);
        }
        string logText = Encoding.UTF8.GetString(host.Log.Snapshot(out _).Single().Bytes);
        var hostIds = host.Log.Ids!;
        StringAssert.Contains(logText, "switchId=" + hostIds.Map("SwitchId", sw.ToString("D")));
        StringAssert.Contains(logText, "nicId=" + hostIds.Map("NicGuid", nic.ToString("D")));
        StringAssert.Contains(logText, "deviceId=" + hostIds.Device(pnpDda));
    }

    [TestMethod]
    public void VmcxManifestReadsWriteLockedRunningVmConfigAndCleansUpSnapshot()
    {
        string vmcxPath = Path.Combine(root, "running.vmcx");
        byte[] payload = Encoding.UTF8.GetBytes("running-vmcx-binary-header");
        File.WriteAllBytes(vmcxPath, payload);

        Guid ddaSlot = Guid.NewGuid(), gpuSlot = Guid.NewGuid();
        var ids = new PackageIds();

        // Simulate vmms.exe holding GENERIC_READ | GENERIC_WRITE with FILE_SHARE_READ only.
        using var vmmsWriteLock = new FileStream(vmcxPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var sharingViolation = Assert.ThrowsExactly<IOException>(() =>
            File.Open(vmcxPath, FileMode.Open, FileAccess.Read, FileShare.Read));
        Assert.AreEqual(unchecked((int)0x80070020), sharingViolation.HResult);

        string? capturedTempPath = null;
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            VmcxManifest.Write(json, ids, key => key switch
            {
                "ConfigurationDataRoot" => root,
                "ConfigurationFile" => "running.vmcx",
                _ => null
            }, snapshotPath =>
            {
                capturedTempPath = snapshotPath;
                CollectionAssert.AreEqual(payload, File.ReadAllBytes(snapshotPath));
                return [new(2, false, ddaSlot), new(3, true, gpuSlot)];
            });
            json.WriteEndObject();
        }

        Assert.IsNotNull(capturedTempPath);
        Assert.IsFalse(File.Exists(capturedTempPath), "Temporary .vmcx snapshot must be deleted immediately after read.");

        using var doc = JsonDocument.Parse(stream.ToArray());
        Assert.IsFalse(doc.RootElement.TryGetProperty("vmcxHResult", out _));
        var manifest = doc.RootElement.GetProperty("manifestDevices");
        Assert.AreEqual(2, manifest.GetArrayLength());
        Assert.AreEqual(2, manifest[0].GetProperty("vdev").GetInt32());
        Assert.AreEqual("dda", manifest[0].GetProperty("type").GetString());
        Assert.AreEqual(ids.Map("vdev", ddaSlot.ToString("D")), manifest[0].GetProperty("instance").GetString());
        Assert.AreEqual(3, manifest[1].GetProperty("vdev").GetInt32());
        Assert.AreEqual("gpuPartition", manifest[1].GetProperty("type").GetString());
        Assert.AreEqual(ids.Map("vdev", gpuSlot.ToString("D")), manifest[1].GetProperty("instance").GetString());
    }
}
