using System.Runtime.InteropServices;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostDeviceTelemetryTests
{
    [TestMethod]
    public void DuplicateRawEngineNamesContributeToOnePhysicalEngine()
    {
        var occurrences = new GpuEngineOccurrences();
        var baselines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var lookup = baselines.GetAlternateLookup<ReadOnlySpan<char>>();
        var readings = new List<(string, int, int, double?)>();
        Span<char> buffer = stackalloc char[256];
        for (ulong tick = 1; tick <= 2; tick++)
        {
            foreach (int increment in new[] { 5, 10, 15 })
            {
                var key = occurrences.Key("pid_17_luid_0x0_0x1_phys_0_eng_0_engtype_3D", tick, buffer);
                int raw = increment * (int)tick;
                if (tick == 2) readings.Add(("gpu", 0, 0, raw - lookup[key]));
                lookup[key] = raw;
            }
        }
        Assert.AreEqual(30d, HostDeviceTelemetryService.GroupGpuReadings(readings)["gpu"].Pct3D);
    }

    [TestMethod]
    public void SpanParsersPreserveTokenAndSuffixRules()
    {
        Assert.IsFalse(GpuPerformanceCounterParser.TryParseLuid("luid__0x1".AsSpan(), out _));
        Assert.IsFalse(GpuPerformanceCounterParser.TryParseLuid("luid_0x1".AsSpan(), out _));
        Assert.IsTrue(GpuPerformanceCounterParser.TryParseLuid("LUID_0XAa_0xbB".AsSpan(), out var luid));
        Assert.AreEqual((0xAAu, 0xBBu), luid);
        foreach (string name in new[] { "pid_17", "pid_17_" })
        {
            Assert.IsTrue(GpuPerformanceCounterParser.TryParseProcessMemoryPid(name.AsSpan(), out var pid));
            Assert.AreEqual(17, pid);
        }
        foreach (var (suffix, expected, kind) in new[]
        {
            ("  Copy  #8", "Copy", GpuEngineCategory.Copy),
            (" Copy#abc ", "Copy#abc", GpuEngineCategory.Unknown),
            ("   ", "", GpuEngineCategory.Unknown)
        })
        {
            string name = "pid__17_luid_0x0__0x1_eng__2_engtype_" + suffix;
            bool ok = GpuPerformanceCounterParser.TryParseEngineInstance(name.AsSpan(), out int pid, out luid,
                out int engine, out var rawType, out var category);
            Assert.AreEqual(expected.Length != 0, ok);
            Assert.AreEqual(expected, rawType.ToString());
            Assert.AreEqual(kind, category);
            if (!ok) continue;
            Assert.AreEqual(17, pid);
            Assert.AreEqual(2, engine);
            Assert.AreEqual((0u, 1u), luid);
        }
    }

    [TestMethod]
    [DataRow(15, 30, 0, true, 50d)]
    [DataRow(10, 20, 0, true, 0d)]
    [DataRow(11, 20, 0, false, 0d)]
    [DataRow(9, 30, 0, false, 0d)]
    [DataRow(11, 19, 0, false, 0d)]
    [DataRow(15, 30, 1, true, 50d)]
    [DataRow(15, 30, 2, false, 0d)]
    public void TimerDeltasRespectStatusAndMonotonicity(int value, int time, int status, bool valid, double expected)
    {
        var previous = new PdhRawCounter { FirstValue = 10, SecondValue = 20 };
        var current = new PdhRawCounter { FirstValue = value, SecondValue = time, CStatus = (uint)status };
        Assert.AreEqual(valid, PdhCounterBatch.TryCompute100NsPercent(current, previous, out var percent));
        Assert.AreEqual(expected, percent);
    }

    [TestMethod]
    public void RawCounterLayoutMatchesWindowsAbi()
    {
        Assert.AreEqual(4, (int)Marshal.OffsetOf<PdhRawCounter>(nameof(PdhRawCounter.TimeStamp)));
        Assert.AreEqual(0, (int)Marshal.OffsetOf<PdhRawCounter>(nameof(PdhRawCounter.CStatus)));
        Assert.AreEqual(16, (int)Marshal.OffsetOf<PdhRawCounter>(nameof(PdhRawCounter.FirstValue)));
        Assert.AreEqual(24, (int)Marshal.OffsetOf<PdhRawCounter>(nameof(PdhRawCounter.SecondValue)));
        Assert.AreEqual(32, (int)Marshal.OffsetOf<PdhRawCounter>(nameof(PdhRawCounter.MultiCount)));
        Assert.AreEqual(40, Marshal.SizeOf<PdhRawCounter>());
        Assert.AreEqual(48, Marshal.SizeOf<PdhRawCounterItem>());
        Assert.AreEqual(16, Marshal.SizeOf<PdhFmtValue>());
    }

    [TestMethod]
    public void UnknownPdhCategoryIsUnsupported()
    {
        using var batch = new PdhCounterBatch();
        var slot = batch.AddEnglishCounter(@"\NonExistentCategory_ExHyperV_Test(*)\Value");
        Assert.AreEqual(PdhAddCounterState.Unsupported, slot.State);
        Assert.IsFalse(slot.IsAdded);
        batch.Dispose();
    }

    [TestMethod]
    public void HostSamplingPrimesAndReleasesCounters()
    {
        using var service = new HostDeviceTelemetryService();
        for (int tick = 0; tick < 2; tick++)
        {
            var sample = service.Read(Array.Empty<int>());
            Assert.IsTrue(sample.CpuGHz is null || double.IsFinite(sample.CpuGHz.Value) && sample.CpuGHz.Value > 0);
            Assert.AreEqual(0, sample.Disks.Count);
            foreach (var gpu in sample.Gpus.Values)
                foreach (var load in new[] { gpu.Pct3D, gpu.PctCopy, gpu.PctEnc, gpu.PctDec })
                    Assert.IsTrue(load is null || double.IsFinite(load.Value) && load.Value is >= 0 and <= 100);
        }
        service.Dispose();
        service.Dispose();
        Assert.Throws<ObjectDisposedException>(() => service.Read(Array.Empty<int>()));
    }

    [TestMethod]
    public void EngineInstancesResolveBothHalvesOfTheAdapterLuid()
    {
        Assert.IsTrue(HostDeviceTelemetryService.TryParseLuid(
            "pid_1_luid_0x80000000_0x00ABCDEF_phys_0_eng_2_engtype_3D", out var luid));
        Assert.AreEqual((0x80000000u, 0x00ABCDEFu), luid);
        Assert.IsFalse(HostDeviceTelemetryService.TryParseLuid("pid_1_luid_0x01_phys_0_eng_2_engtype_3D", out _));
    }

    [TestMethod]
    public void EngineParserHandlesMultiWordTypesAndDuplicateSuffixAcrossVendors()
    {
        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_3980_luid_0x00000000_0x000191B6_phys_0_eng_0_engtype_3D#8",
            out int pid1, out var luid1, out int eng1, out string raw1, out var cat1));
        Assert.AreEqual(3980, pid1);
        Assert.AreEqual((0u, 0x000191B6u), luid1);
        Assert.AreEqual(0, eng1);
        Assert.AreEqual("3D", raw1);
        Assert.AreEqual(GpuEngineCategory.ThreeD, cat1);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_3980_luid_0x00000000_0x000191B6_phys_0_eng_2_engtype_Video Engine 1#2",
            out _, out _, out int eng2, out string raw2, out var cat2));
        Assert.AreEqual(2, eng2);
        Assert.AreEqual("Video Engine 1", raw2);
        Assert.AreEqual(GpuEngineCategory.Decode, cat2);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_400_luid_0x00000000_0x000191B6_phys_0_eng_3_engtype_Video Engine 2",
            out _, out _, out _, out string raw3, out var cat3));
        Assert.AreEqual("Video Engine 2", raw3);
        Assert.AreEqual(GpuEngineCategory.Encode, cat3);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_400_luid_0x00000000_0x000191B6_phys_0_eng_1_engtype_VideoProcessing",
            out _, out _, out _, out string raw4, out var cat4));
        Assert.AreEqual("VideoProcessing", raw4);
        Assert.AreEqual(GpuEngineCategory.Decode, cat4);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_400_luid_0x00000000_0x000191B6_phys_0_eng_4_engtype_Video Codec 0#1",
            out _, out _, out _, out string raw5, out var cat5));
        Assert.AreEqual("Video Codec 0", raw5);
        Assert.AreEqual(GpuEngineCategory.Decode, cat5);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_400_luid_0x00000000_0x000191B6_phys_0_eng_5_engtype_Compute",
            out _, out _, out _, out string raw6, out var cat6));
        Assert.AreEqual("Compute", raw6);
        Assert.AreEqual(GpuEngineCategory.Compute, cat6);

        Assert.IsTrue(GpuPerformanceCounterParser.TryParseEngineInstance(
            "pid_400_luid_0x00000000_0x000191B6_phys_0_eng_7_engtype_Reserved",
            out _, out _, out _, out string raw7, out var cat7));
        Assert.AreEqual("Reserved", raw7);
        Assert.AreEqual(GpuEngineCategory.Unknown, cat7);
    }

    [TestMethod]
    public void ProcessMemorySnapshotsAggregateHandlesPerVmAndIgnoreAmbiguousOrForeignPids()
    {
        var vmA = Guid.NewGuid();
        var vmB = Guid.NewGuid();
        var processMap = new Dictionary<Guid, int[]>
        {
            [vmA] = [3980, 9999],
            [vmB] = [4012, 9999]
        };

        var fakeCategory = new Dictionary<string, IReadOnlyDictionary<string, long>>
        {
            ["Dedicated Usage"] = new Dictionary<string, long>
            {
                ["pid_3980_luid_0x0_0x1_phys_0#0"] = 100,
                ["pid_3980_luid_0x0_0x1_phys_0#1"] = 200,
                ["pid_4012_luid_0x0_0x1_phys_0"] = 512,
                ["pid_9999_luid_0x0_0x1_phys_0"] = 99999,
                ["pid_1234_luid_0x0_0x1_phys_0"] = 88888
            },
            ["Shared Usage"] = new Dictionary<string, long>
            {
                ["pid_3980_luid_0x0_0x1_phys_0#0"] = 1000,
                ["pid_3980_luid_0x0_0x1_phys_0#1"] = 2500
            },
            ["Local Usage"] = new Dictionary<string, long>
            {
                ["pid_3980_luid_0x0_0x1_phys_0#0"] = 4096
            },
            ["Total Committed"] = new Dictionary<string, long>
            {
                ["pid_3980_luid_0x0_0x1_phys_0#0"] = 8192,
                ["pid_3980_luid_0x0_0x1_phys_0#1"] = 1024
            }
        };

        var snapshots = GpuPerformanceCounterParser.ReadVmGpuMemorySnapshots(
            processMap,
            category => category == "GPU Process Memory",
            () => fakeCategory);

        Assert.AreEqual(2, snapshots.Count);
        Assert.AreEqual(300UL, snapshots[vmA].DedicatedBytes);
        Assert.AreEqual(3500UL, snapshots[vmA].SharedBytes);
        Assert.AreEqual(4096UL, snapshots[vmA].LocalBytes);
        Assert.AreEqual(9216UL, snapshots[vmA].CommittedBytes);
        Assert.AreEqual(2, snapshots[vmA].HandleCount);

        Assert.AreEqual(512UL, snapshots[vmB].DedicatedBytes);
        Assert.AreEqual(0UL, snapshots[vmB].SharedBytes);
        Assert.AreEqual(1, snapshots[vmB].HandleCount);
    }

    [TestMethod]
    public void GpuLoadsStayWithTheirDeviceAndDistinguishIdleFromMissing()
    {
        var readings = HostDeviceTelemetryService.GroupGpuReadings([
            ("gpu-a", 0, 0, 10), ("GPU-A", 0, 0, 25), ("gpu-a", 1, 0, 30),
            ("gpu-a", 3, 1, 5), ("gpu-a", 3, 1, null), ("gpu-b", 0, 0, 0),
            ("warming", 0, 0, null)
        ]);
        Assert.AreEqual(35d, readings["gpu-a"].Pct3D);
        Assert.IsNull(readings["gpu-a"].PctCopy);
        Assert.IsNull(readings["gpu-b"].PctEnc);
        Assert.AreEqual(0d, readings["gpu-b"].Pct3D);
        Assert.IsFalse(readings.ContainsKey("warming"));
    }

    [TestMethod]
    public void MemorySpecSummarizesCommonGenerationAndRunningSpeedAcrossModules()
    {
        Assert.AreEqual("LPDDR5 8448 MT/s",
            HostSystemInfoService.FormatMemoryDisplaySpec([(35u, 35u, 8448u, 8448u)]));
        Assert.AreEqual("DDR5 5600 MT/s",
            HostSystemInfoService.FormatMemoryDisplaySpec([(34u, 0u, 5600u, 5600u), (34u, 0u, 5600u, 5600u)]));
        Assert.AreEqual("DDR5 4800 MT/s",
            HostSystemInfoService.FormatMemoryDisplaySpec([
                (34u, 0u, 4800u, 6000u), (34u, 0u, 4800u, 5600u),
                (34u, 0u, 4800u, 6000u), (34u, 0u, 4800u, 5600u)
            ]));
        Assert.AreEqual("DDR3 1600 MT/s",
            HostSystemInfoService.FormatMemoryDisplaySpec([(0u, 24u, 0u, 1600u), (0u, 24u, null, 1600u)]));
        Assert.AreEqual(string.Empty,
            HostSystemInfoService.FormatMemoryDisplaySpec([(2u, 2u, 0u, 0u)]));
        Assert.AreEqual(string.Empty,
            HostSystemInfoService.FormatMemoryDisplaySpec([(0u, 0u, 0u, 0u), (0u, 0u, 0u, 0u)]));
        Assert.AreEqual(string.Empty, HostSystemInfoService.FormatMemoryDisplaySpec([]));
    }

    [TestMethod]
    public void DxgiAdapterMemoryMergesSharedAndPreservesNullOnConflict()
    {
        var merged = DxgiGpuMemory.MergeAdapterReadings([
            ("gpu-uma", 128UL * 1024 * 1024, 8192UL * 1024 * 1024),
            ("gpu-uma", 128UL * 1024 * 1024, 8192UL * 1024 * 1024),
            ("gpu-conflict", 128UL, 1000UL),
            ("gpu-conflict", 256UL, 1000UL)
        ]);
        Assert.AreEqual(128UL * 1024 * 1024, merged["gpu-uma"].DedicatedVideoMemory);
        Assert.AreEqual(8192UL * 1024 * 1024, merged["gpu-uma"].SharedSystemMemory);
        Assert.IsNull(merged["gpu-conflict"].DedicatedVideoMemory);
        Assert.AreEqual(1000UL, merged["gpu-conflict"].SharedSystemMemory);
    }

    [TestMethod]
    public void GroupGpuReadingsEmitsAdapterMemoryEvenWhenEnginesAreIdle()
    {
        var mem = new Dictionary<string, HostGpuMemoryReading>(StringComparer.OrdinalIgnoreCase)
        {
            ["gpu-a"] = new(1024UL, 4096UL, 512UL, 8192UL),
            ["gpu-idle"] = new(0UL, 2048UL, 256UL, 4096UL)
        };
        var readings = HostDeviceTelemetryService.GroupGpuReadings(
            [("gpu-a", 0, 0, 22d)], mem);

        Assert.AreEqual(22d, readings["gpu-a"].Pct3D);
        Assert.AreEqual(4096UL, readings["gpu-a"].SharedMemoryUsedBytes);
        Assert.IsNull(readings["gpu-idle"].Pct3D);
        Assert.AreEqual(2048UL, readings["gpu-idle"].SharedMemoryUsedBytes);
        Assert.AreEqual(256UL, readings["gpu-idle"].LocalMemoryUsedBytes);
    }

    [TestMethod]
    public void NpuPvComputeTelemetryAndOrderingDistinguishNpuFromGpu()
    {
        var readings = HostDeviceTelemetryService.GroupGpuReadings(
            [("ACPI\\QCOM0D0A\\2&DABA3FF&0", 0, (int)GpuEngineCategory.Compute, 37.5d)]);
        Assert.AreEqual(37.5d, readings["ACPI\\QCOM0D0A\\2&DABA3FF&0"].PctCompute);
        Assert.IsNull(readings["ACPI\\QCOM0D0A\\2&DABA3FF&0"].Pct3D);

        var npu = new ExHyperV.Models.HostGpuInfo
        {
            DeviceKind = ExHyperV.Models.GpuDeviceKind.Npu,
            Name = "Qualcomm Hexagon NPU",
            Manu = "Qualcomm Technologies, Inc.",
            InstanceId = @"ACPI\QCOM0D0A\2&DABA3FF&0",
            DriverVersion = "30.0.220.3000"
        };
        var gpu = new ExHyperV.Models.HostGpuInfo
        {
            DeviceKind = ExHyperV.Models.GpuDeviceKind.Gpu,
            Name = "Qualcomm Adreno X1-85 GPU",
            Manu = "Qualcomm Incorporated",
            InstanceId = @"ACPI\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\0",
            DriverVersion = "31.0.170.0"
        };

        var ordered = GpuDeploymentSession.OrderGpusForDeployment([npu, gpu]);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Gpu, ordered[0].DeviceKind);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Npu, ordered[1].DeviceKind);

        var assignments = VmGpuService.BuildGpuAssignments(
            [("npu-1", @"\\?\ACPI#QCOM0D0A#2&daba3ff&0#{064092b3-625e-43bf-9eb5-dc845897dd59}\GPUPARAV")],
            [gpu, npu]);
        Assert.AreEqual(1, assignments.Count);
        Assert.AreEqual(ExHyperV.Models.GpuDeviceKind.Npu, assignments[0].DeviceKind);
        Assert.AreEqual("Qualcomm Hexagon NPU", assignments[0].Name);
        Assert.AreEqual(@"ACPI\QCOM0D0A\2&DABA3FF&0", assignments[0].HostDeviceInstanceId);
    }

    [TestMethod]
    public void ReadVmGpuMemorySnapshotsAggregatesSharedWhenDedicatedCounterIsAbsent()
    {
        var vmId = Guid.NewGuid();
        var pids = new Dictionary<Guid, int[]> { [vmId] = [1234] };
        const string instance = "pid_1234_luid_0x00000000_0x00010ABC_phys_0";
        var raw = new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Shared Usage"] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [instance] = 4096 },
            ["Local Usage"] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [instance] = 2048 },
            ["Total Committed"] = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { [instance] = 8192 }
        };

        var snapshots = GpuPerformanceCounterParser.ReadVmGpuMemorySnapshots(
            pids,
            category => category == "GPU Process Memory",
            () => raw);
        Assert.IsTrue(snapshots.ContainsKey(vmId));
        Assert.AreEqual(0UL, snapshots[vmId].DedicatedBytes);
        Assert.AreEqual(4096UL, snapshots[vmId].SharedBytes);
        Assert.AreEqual(2048UL, snapshots[vmId].LocalBytes);
        Assert.AreEqual(8192UL, snapshots[vmId].CommittedBytes);
        Assert.AreEqual(1, snapshots[vmId].HandleCount);
    }
}
