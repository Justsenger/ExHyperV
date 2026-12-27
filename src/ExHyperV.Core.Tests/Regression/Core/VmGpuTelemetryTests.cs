using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Tools.D3dkmtTelemetryReader;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmGpuTelemetryTests
{
    [TestMethod]
    public void WddmQueriesMatchTheNative64BitLayout()
    {
        Assert.AreEqual(808, Unsafe.SizeOf<D3dkmtQueryStatistics>());
        Assert.AreEqual(4096, Unsafe.SizeOf<D3dkmtQueryStatisticsBuffer>());
        Assert.AreEqual((nint)0, Marshal.OffsetOf<D3dkmtQueryStatisticsBuffer>(nameof(D3dkmtQueryStatisticsBuffer.Query)));
        Assert.AreEqual(776, Unsafe.SizeOf<StatisticsResult>());
        Assert.AreEqual(8, Unsafe.SizeOf<StatisticsInput>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<D3dkmtQueryStatistics>());

        var query = new D3dkmtQueryStatistics(StatisticsType.Segment, 0xFFFFFFFF, 17);
        query.Input.SegmentId = 9;
        var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref query, 1));
        Assert.AreEqual(3U, BinaryPrimitives.ReadUInt32LittleEndian(bytes));
        Assert.AreEqual(17U, BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
        Assert.AreEqual(-1, BinaryPrimitives.ReadInt32LittleEndian(bytes[8..]));
        Assert.AreEqual(0L, BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]));
        query.Process = 42;
        Assert.AreEqual(42L, BinaryPrimitives.ReadInt64LittleEndian(bytes[16..]));
        Assert.AreEqual(9UL, BinaryPrimitives.ReadUInt64LittleEndian(bytes[800..]));
        Assert.AreEqual(9U, query.Input.NodeId);

        BinaryPrimitives.WriteUInt64LittleEndian(bytes[24..], (7UL << 32) | 2);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[32..], 13);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes[40..], 11);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes[72..], 1);
        Assert.AreEqual(2U, query.Result.Adapter.NbSegments);
        Assert.AreEqual(7U, query.Result.Adapter.NodeCount);
        Assert.AreEqual((7L << 32) | 2, query.Result.Node.RunningTime);
        Assert.AreEqual((7UL << 32) | 2, query.Result.Segment.CommitLimit);
        Assert.AreEqual(13UL, query.Result.Segment.BytesCommitted);
        Assert.AreEqual(11UL, query.Result.Segment.BytesResident);
        Assert.AreEqual(1U, query.Result.Segment.Aperture);

        Assert.AreEqual(78, Unsafe.SizeOf<NodeMetadata>());
        Assert.AreEqual(80, Unsafe.SizeOf<NodeMetadataBuffer>());
        Assert.AreEqual((nint)4, Marshal.OffsetOf<NodeMetadata>(nameof(NodeMetadata.EngineType)));
        Assert.AreEqual((nint)8, Marshal.OffsetOf<NodeMetadata>(nameof(NodeMetadata.FriendlyName)));
    }

    [TestMethod]
    [DataRow(unchecked((int)0xC000000D), true)]
    [DataRow(0, false)]
    [DataRow(1, false)]
    public void WddmInvalidNodeCanaryCachesTheFirstResult(int status, bool compatible)
    {
        var abi = new StatisticsAbi();
        var events = new List<CoreDiagnosticEvent>();
        int calls = 0;
        int Query(ref D3dkmtQueryStatisticsBuffer buffer)
        {
            calls++;
            Assert.AreEqual(StatisticsType.Node, buffer.Query.Type);
            Assert.AreEqual(-1, buffer.Query.AdapterLuid.High);
            Assert.AreEqual(17u, buffer.Query.AdapterLuid.Low);
            var bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateSpan(ref buffer, 1));
            Assert.AreEqual(0xFFFFu, BinaryPrimitives.ReadUInt32LittleEndian(bytes[800..]));
            Assert.IsFalse(bytes[804..].ContainsAnyExcept((byte)0));
            return status;
        }
        void Observe(CoreDiagnosticEvent item)
        {
            if (item.EventName is "WddmQueryStatisticsAbiChanged" or "WddmQueryStatisticsLayoutRejected")
                events.Add(item);
        }

        CoreDiagnostics.Reported += Observe;
        try
        {
            abi.Probe(0, 0, 0, Query);
            abi.Probe(0, 0, 129, Query);
            Assert.IsFalse(abi.Compatible);
            Assert.AreEqual(0, calls);
            abi.Probe(uint.MaxValue, 17, 128, Query);
            abi.Probe(0, 1, 1, Query);
            Assert.AreEqual(1, calls);
            Assert.AreEqual(compatible, abi.Compatible);
            if (compatible) Assert.IsEmpty(events);
            else
            {
                Assert.AreEqual("WddmQueryStatisticsAbiChanged", events.Single().EventName);
                Assert.AreEqual(status, events.Single().ErrorCode);
            }
        }
        finally { CoreDiagnostics.Reported -= Observe; }
    }

    [TestMethod]
    public void WddmZeroNodeAdapterRetainsSegmentAccessUntilAnotherAdapterCanProbe()
    {
        var abi = new StatisticsAbi();
        D3dkmtQueryStatisticsBuffer buffer = default;
        buffer.Query = new(StatisticsType.Segment, 0, 17);
        buffer.Query.Input.SegmentId = 1;
        int Query(ref D3dkmtQueryStatisticsBuffer request)
        {
            Assert.AreEqual(StatisticsType.Segment, request.Query.Type);
            Assert.AreEqual(1u, request.Query.Input.SegmentId);
            request.Query.Result.Segment.BytesResident = 1024;
            return 0;
        }

        abi.Probe(0, 17, 0, Query);
        Assert.IsTrue(abi.TryQueryStatistics(ref buffer, Query));
        Assert.AreEqual(1024UL, buffer.Query.Result.Segment.BytesResident);
        Assert.IsFalse(abi.Compatible);
        abi.Probe(0, 18, 2, (ref D3dkmtQueryStatisticsBuffer _) => -1);
        Assert.IsTrue(abi.Compatible);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(0)]
    public void WddmInconclusiveAdapterQueryDoesNotBlockDirectNodeRead(int adapterStatus)
    {
        var abi = new StatisticsAbi();
        D3dkmtQueryStatisticsBuffer buffer = default;
        buffer.Query = new(StatisticsType.Node, 0, 17);
        int Query(ref D3dkmtQueryStatisticsBuffer request)
        {
            if (request.Query.Type == StatisticsType.Adapter) return adapterStatus;
            Assert.AreEqual(0u, request.Query.Input.NodeId);
            request.Query.Result.Node.RunningTime = 7;
            return 0;
        }
        Assert.IsTrue(abi.TryQueryStatistics(ref buffer, Query));
        Assert.AreEqual(7L, buffer.Query.Result.Node.RunningTime);
        Assert.IsFalse(abi.Compatible);
    }

    [TestMethod]
    [DataRow(-1, true)]
    [DataRow(0, false)]
    public void WddmDirectNodeQueryProbesItsOwnAdapterAndHonorsTheResult(int canaryStatus, bool allowed)
    {
        var abi = new StatisticsAbi();
        int counts = 0, probes = 0, reads = 0;
        int Query(ref D3dkmtQueryStatisticsBuffer request)
        {
            Assert.AreEqual(-1, request.Query.AdapterLuid.High);
            Assert.AreEqual(17u, request.Query.AdapterLuid.Low);
            if (request.Query.Type == StatisticsType.Adapter)
            {
                counts++;
                request.Query.Result.Adapter.NodeCount = 3;
                return 0;
            }
            Assert.AreEqual(StatisticsType.Node, request.Query.Type);
            if (request.Query.Input.NodeId == 0xFFFF)
            {
                probes++;
                return canaryStatus;
            }
            Assert.AreEqual(2u, request.Query.Input.NodeId);
            reads++;
            request.Query.Result.Node.RunningTime = 42;
            return 0;
        }

        D3dkmtQueryStatisticsBuffer buffer = default;
        buffer.Query = new(StatisticsType.Node, uint.MaxValue, 17);
        buffer.Query.Input.NodeId = 2;
        Assert.AreEqual(allowed, abi.TryQueryStatistics(ref buffer, Query));
        Assert.AreEqual(allowed, abi.TryQueryStatistics(ref buffer, Query));
        Assert.AreEqual(1, counts);
        Assert.AreEqual(1, probes);
        Assert.AreEqual(allowed ? 2 : 0, reads);
        Assert.AreEqual(allowed ? 42L : 0L, buffer.Query.Result.Node.RunningTime);
        if (!allowed)
        {
            buffer.Query = new(StatisticsType.Segment, uint.MaxValue, 17);
            Assert.IsFalse(abi.TryQueryStatistics(ref buffer, Query));
            buffer.Query = new(StatisticsType.Adapter, uint.MaxValue, 17);
            Assert.IsTrue(abi.TryQueryStatistics(ref buffer, Query));
            Assert.AreEqual(2, counts);
        }
    }

    [TestMethod]
    [DataRow(unchecked((int)0xC000000D))]
    [DataRow(unchecked((int)0xC0000023))]
    public void WddmLayoutRejectionReportsOnlyTheFirstStatus(int status)
    {
        int reported = 0;
        var events = new List<CoreDiagnosticEvent>();
        void Observe(CoreDiagnosticEvent item)
        {
            if (item.EventName == "WddmQueryStatisticsLayoutRejected") events.Add(item);
        }

        CoreDiagnostics.Reported += Observe;
        try
        {
            Assert.IsTrue(CheckStatisticsStatus(0, ref reported));
            Assert.IsFalse(CheckStatisticsStatus(-1, ref reported));
            Assert.IsEmpty(events);
            Assert.IsFalse(CheckStatisticsStatus(status, ref reported));
            Assert.IsFalse(CheckStatisticsStatus(unchecked((int)0xC000000D), ref reported));
            Assert.IsFalse(CheckStatisticsStatus(unchecked((int)0xC0000023), ref reported));
            Assert.AreEqual(status, events.Single().ErrorCode);
        }
        finally { CoreDiagnostics.Reported -= Observe; }
    }

    [TestMethod]
    [DataRow(48)]
    [DataRow(256)]
    public void RawEngineSubInstancesKeepSeparateBaselinesAcrossTicks(int length)
    {
        string name = new('a', length);
        var occurrences = new GpuEngineOccurrences();
        var baselines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lookup = baselines.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> buffer = stackalloc char[256];
        for (ulong tick = 1; tick <= 2; tick++)
        {
            int sum = 0;
            for (int i = 0; i < 3; i++)
            {
                var key = occurrences.Key(name, tick, buffer);
                Assert.AreEqual(i == 0 ? name : $"{name}#{i}", key.ToString());
                int value = (int)tick * (i + 1);
                if (tick == 2) sum += value - lookup[key];
                lookup[key] = value;
            }
            if (tick == 2) Assert.AreEqual(6, sum);
            occurrences.Prune(tick);
        }
    }

    [TestMethod]
    public void UniquePidMapDropsOnlyPidsSharedAcrossVirtualMachines()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var map = GpuPerformanceCounterParser.BuildUniquePidMap(new Dictionary<Guid, int[]>
        {
            [first] = [11, 11, 12, 12],
            [second] = [12, 12, 13]
        });
        Assert.AreEqual(2, map.Count);
        Assert.AreEqual(first, map[11]);
        Assert.AreEqual(second, map[13]);
        Assert.IsFalse(map.ContainsKey(12));
    }

    [TestMethod]
    public async Task GpuPerformanceSurvivesDynamicSiblingChurnAndParsesVendorEngineNames()
    {
        var vm = new VmInstance { Id = Guid.NewGuid(), StateCode = 2, GpuName = "Fixture GPU-PV" };
        string[] currentInstances =
        [
            "pid_17_luid_0x0_0x1_phys_0_eng_0_engtype_3D",
            "pid_17_luid_0x0_0x1_phys_0_eng_2_engtype_Video Engine 1#2",
            "pid_17_luid_0x0_0x1_phys_0_eng_3_engtype_Video Engine 2",
            "pid_17_luid_0x0_0x1_phys_0_eng_4_engtype_VideoProcessing"
        ];
        bool failVideoProcessing = false;
        bool failAll = false;
        var created = new List<StubCounter>();

        await using var query = new VmQueryService(
            category => category == "GPU Engine",
            _ => currentInstances,
            (_, _, instance) =>
            {
                var c = new StubCounter(instance, () =>
                {
                    if (failAll) throw new InvalidOperationException("all closed");
                    if (failVideoProcessing && instance.Contains("VideoProcessing", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("transient close");
                    return instance switch
                    {
                        var s when s.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase) => 18f,
                        var s when s.Contains("Video Engine 1#2", StringComparison.OrdinalIgnoreCase) => 12f,
                        var s when s.EndsWith("Video Engine 2", StringComparison.OrdinalIgnoreCase) => 7f,
                        var s when s.EndsWith("VideoProcessing", StringComparison.OrdinalIgnoreCase) => 5f,
                        _ => 9f
                    };
                });
                created.Add(c);
                return c;
            },
            () => Task.FromResult(ApiResponse<List<VmQueryService.GpuProcessInfo>>.Ok(
                [new(17, 1, "vmwp.exe", vm.Id.ToString(), "20200101000000.000000+000")])));

        // 1) Cold tick establishes baselines -> WarmingUp
        var cold = await query.GetGpuPerformanceAsync([vm]);
        Assert.AreEqual(PerformanceSampleState.WarmingUp, cold[vm.Id].Sample?.State);
        Assert.IsTrue(cold[vm.Id].HasGpuEngineInstance);

        // 2) Steady tick aggregates 3D, Decode (Video Engine 1#2 + VideoProcessing), and Encode (Video Engine 2)
        var steady = await query.GetGpuPerformanceAsync([vm]);
        Assert.AreEqual(PerformanceSampleState.Valid, steady[vm.Id].Sample?.State);
        Assert.AreEqual(18d, steady[vm.Id].Gpu3d, 0.001);
        Assert.AreEqual(17d, steady[vm.Id].GpuDecode, 0.001);
        Assert.AreEqual(7d, steady[vm.Id].GpuEncode, 0.001);

        // 3) Churn tick: Video Engine 1#2 disappears, new 3D#8 spawns (warming), and VideoProcessing throws on read.
        // Surviving warm counters (3D + Video Engine 2) must still produce a Valid sample.
        failVideoProcessing = true;
        currentInstances =
        [
            "pid_17_luid_0x0_0x1_phys_0_eng_0_engtype_3D",
            "pid_17_luid_0x0_0x1_phys_0_eng_0_engtype_3D#8",
            "pid_17_luid_0x0_0x1_phys_0_eng_3_engtype_Video Engine 2",
            "pid_17_luid_0x0_0x1_phys_0_eng_4_engtype_VideoProcessing"
        ];
        var churned = await query.GetGpuPerformanceAsync([vm]);
        Assert.AreEqual(PerformanceSampleState.Valid, churned[vm.Id].Sample?.State);
        Assert.AreEqual(18d, churned[vm.Id].Gpu3d, 0.001);
        Assert.AreEqual(7d, churned[vm.Id].GpuEncode, 0.001);

        // 4) Zero valid reads with exception -> Failed
        failAll = true;
        var failed = await query.GetGpuPerformanceAsync([vm]);
        Assert.AreEqual(PerformanceSampleState.Failed, failed[vm.Id].Sample?.State);
    }

    [TestMethod]
    public async Task GpuPerformanceSplitsEngineLoadsPerAdapterViaLuid()
    {
        var vm = new VmInstance { Id = Guid.NewGuid(), StateCode = 2, GpuName = "Dual GPU-PV" };
        string[] instances =
        [
            "pid_77_luid_0x0_0x10_phys_0_eng_0_engtype_3D",
            "pid_77_luid_0x0_0x20_phys_0_eng_0_engtype_3D",
            "pid_77_luid_0x0_0x20_phys_0_eng_2_engtype_VideoDecode",
            "pid_77_luid_0x0_0x20_phys_0_eng_4_engtype_FutureEngine"
        ];
        await using var query = new VmQueryService(
            category => category == "GPU Engine",
            _ => instances,
            (_, _, instance) => new StubCounter(instance, () => instance switch
            {
                var s when s.Contains("0x10", StringComparison.OrdinalIgnoreCase) => 30f,
                var s when s.Contains("0x20", StringComparison.OrdinalIgnoreCase) && s.EndsWith("3D", StringComparison.OrdinalIgnoreCase) => 12f,
                _ => 45f
            }),
            () => Task.FromResult(ApiResponse<List<VmQueryService.GpuProcessInfo>>.Ok(
                [new(77, 1, "vmwp.exe", vm.Id.ToString(), "20200101000000.000000+000")])),
            (_, low) => low switch
            {
                0x10u => @"PCI\VEN_10DE&DEV_2684\0",
                0x20u => @"ACPI\VEN_QCOM&DEV_0C36\0",
                _ => null
            });

        _ = await query.SampleProjectionGpuAsync([vm], includeMemory: false, includePerAdapter: true);
        var steady = await query.SampleProjectionGpuAsync([vm], includeMemory: false, includePerAdapter: true);
        var byDev = steady[vm.Id].ByDeviceId!;
        Assert.AreEqual(30d, byDev[@"PCI\VEN_10DE&DEV_2684\0"].NodePercentages![0]);
        Assert.AreEqual(12d, byDev[@"ACPI\VEN_QCOM&DEV_0C36\0"].NodePercentages![0]);
        Assert.AreEqual(45d, byDev[@"ACPI\VEN_QCOM&DEV_0C36\0"].NodePercentages![4]);
        Assert.AreEqual(42d, steady[vm.Id].Gpu3d, 0.001);
        Assert.AreEqual(45d, steady[vm.Id].GpuDecode, 0.001);
        Assert.AreEqual(30d, byDev[@"PCI\VEN_10DE&DEV_2684\0"].Gpu3d, 0.001);
        Assert.AreEqual(12d, byDev[@"ACPI\VEN_QCOM&DEV_0C36\0"].Gpu3d, 0.001);
        Assert.AreEqual(45d, byDev[@"ACPI\VEN_QCOM&DEV_0C36\0"].GpuDecode, 0.001);
    }

    [TestMethod]
    public async Task SinglePhysicalEngineSubInstancesClampTo100WhileDistinctEnginesSum()
    {
        var vm = new VmInstance { Id = Guid.NewGuid(), StateCode = 2, GpuName = "RTX" };
        string[] instances =
        [
            "pid_88_luid_0x0_0x10_phys_0_eng_0_engtype_3D",
            "pid_88_luid_0x0_0x10_phys_0_eng_0_engtype_3D#1",
            "pid_88_luid_0x0_0x10_phys_0_eng_1_engtype_Copy",
            "pid_88_luid_0x0_0x10_phys_0_eng_2_engtype_Copy"
        ];
        await using var query = new VmQueryService(
            category => category == "GPU Engine",
            _ => instances,
            (_, _, name) => new StubCounter(name, () => name switch
            {
                var s when s.EndsWith("engtype_3D", StringComparison.OrdinalIgnoreCase) => 65f,
                var s when s.EndsWith("engtype_3D#1", StringComparison.OrdinalIgnoreCase) => 48.55f,
                var s when s.Contains("_eng_1_", StringComparison.OrdinalIgnoreCase) => 80f,
                _ => 60f
            }),
            () => Task.FromResult(ApiResponse<List<VmQueryService.GpuProcessInfo>>.Ok(
                [new(88, 1, "vmwp.exe", vm.Id.ToString(), "20200101000000.000000+000")])),
            (_, low) => low == 0x10u ? @"PCI\VEN_10DE&DEV_1F15\0" : null);

        _ = await query.SampleProjectionGpuAsync([vm], includeMemory: false, includePerAdapter: true);
        var steady = await query.SampleProjectionGpuAsync([vm], includeMemory: false, includePerAdapter: true);
        Assert.AreEqual(100d, steady[vm.Id].Gpu3d, 0.001);
        Assert.AreEqual(140d, steady[vm.Id].GpuCopy, 0.001);
        var ad = steady[vm.Id].ByDeviceId![@"PCI\VEN_10DE&DEV_1F15\0"];
        Assert.AreEqual(100d, ad.Gpu3d, 0.001);
        Assert.AreEqual(140d, ad.GpuCopy, 0.001);
    }

    [TestMethod]
    public void ParavirtualizedDisplayAndComputeAdaptersResolveMemoryAndNodeCategories()
    {
        const string vgpuId = @"PCI\VEN_1414&DEV_008E&SUBSYS_00000000&REV_00\5&66D2321&0&0";
        const string vnpuId = @"PCI\VEN_1414&DEV_008A&SUBSYS_00000000&REV_00\5&1A5E2E41&0&0";
        var known = new List<(string InstanceId, string Name, bool IsComputeAccelerator)>
        {
            (vgpuId, "Qualcomm(R) Adreno(TM) X1-85 GPU", false),
            (vnpuId, "Snapdragon(R) X Elite - X1E80100 - Qualcomm(R) Hexagon(TM) NPU", true)
        };
        var unmatchedDisplay = new List<(uint High, uint Low, string Description, ulong Dedicated, ulong Shared)>
        {
            (0u, 0x718Eu, "Qualcomm(R) Adreno(TM) X1-85 GPU", 128UL * 1024 * 1024, 7987UL * 1024 * 1024)
        };
        var unmatchedCompute = new List<WddmAdapterSnapshot>
        {
            new(0u, 0x716Au, null, IsParavirtualized: true, IsComputeOnly: true, 0UL, 7987UL * 1024 * 1024)
        };

        var matched = DxgiGpuMemory.MatchParavirtualizedMemory(
            known,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            unmatchedDisplay,
            unmatchedCompute);

        var merged = DxgiGpuMemory.MergeAdapterReadings(matched);
        Assert.AreEqual(128UL * 1024 * 1024, merged[vgpuId].DedicatedVideoMemory);
        Assert.AreEqual(7987UL * 1024 * 1024, merged[vgpuId].SharedSystemMemory);
        Assert.AreEqual(0UL, merged[vnpuId].DedicatedVideoMemory);
        Assert.AreEqual(7987UL * 1024 * 1024, merged[vnpuId].SharedSystemMemory);

        Assert.AreEqual((int)GpuEngineCategory.ThreeD, D3dkmtTelemetryReader.MapNodeCategory(1, "", isComputeOnly: false));
        Assert.AreEqual((int)GpuEngineCategory.Decode, D3dkmtTelemetryReader.MapNodeCategory(4, "", isComputeOnly: false));
        Assert.AreEqual((int)GpuEngineCategory.Compute, D3dkmtTelemetryReader.MapNodeCategory(0, "Compute", isComputeOnly: false));
        Assert.AreEqual((int)GpuEngineCategory.Compute, D3dkmtTelemetryReader.MapNodeCategory(0, "", isComputeOnly: true));
    }

    [TestMethod]
    public void HostGpuCacheFingerprintIsOrderIndependentAndDetectsHardwareOrDriverChanges()
    {
        var a = (@"PCI\VEN_10DE&DEV_1F15\1", "NVIDIA GeForce RTX 2060", "NVIDIA", "32.0.16.2147", false);
        var b = (@"PCI\VEN_8086&DEV_9A49\1", "Intel(R) Iris(R) Xe Graphics", "Intel", "31.0.101.5522", false);
        var c = (@"PCI\VEN_1002&DEV_7480\1", "AMD Radeon RX 7600M XT", "AMD", "32.0.12033.1030", false);
        var bDriverUpdated = b with { Item4 = "31.0.101.6000" };

        string fpAb = HostGpuService.ComputeAdapterFingerprint([a, b]);
        string fpBa = HostGpuService.ComputeAdapterFingerprint([b, a]);
        string fpAbc = HostGpuService.ComputeAdapterFingerprint([a, b, c]);
        string fpUpdated = HostGpuService.ComputeAdapterFingerprint([a, bDriverUpdated]);

        Assert.AreEqual(fpAb, fpBa);
        Assert.AreNotEqual(fpAb, fpAbc);
        Assert.AreNotEqual(fpAb, fpUpdated);
        Assert.AreEqual(string.Empty, HostGpuService.ComputeAdapterFingerprint([]));
        Assert.AreEqual(0L, ExHyperV.ConsoleIpc.ConsoleGpuAdapter.TryGetAdapterLuidForWindow(0));
    }

    private sealed class StubCounter(string instanceName, Func<float> reader) : VmQueryService.IUsageCounter
    {
        public string InstanceName { get; } = instanceName;
        public float NextValue() => reader();
        public void Dispose() { }
    }
}
