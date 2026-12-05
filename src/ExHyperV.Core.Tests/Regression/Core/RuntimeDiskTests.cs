using System;
using System.Collections.Generic;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class RuntimeDiskTests
{
    [TestMethod]
    public void ApplyDiskPerformance_PopulatesThroughputIopsQueueAndErrorCount()
    {
        var diskPath = @"C:\VMs\system.vhdx";
        var wmiName = "C:-VMs-system.vhdx";
        var disk = new VmDiskStatus
        {
            Name = "system.vhdx",
            Path = diskPath,
            DiskType = "Virtual"
        };
        var vm = new VmInstance
        {
            Id = Guid.NewGuid(),
            Name = "vm-disk-test",
            StateCode = 2
        };
        vm.Disks.Add(disk);

        var observedAt = new DateTimeOffset(2026, 11, 15, 4, 0, 0, TimeSpan.Zero);
        VmQueryService.PerfItem[] samples =
        [
            new(wmiName, 1_048_576UL, 524_288UL, 142UL, 38UL, 3UL, 2UL)
        ];

        VmQueryService.ApplyDiskPerformance([vm], samples, [diskPath], observedAt);

        Assert.AreEqual(PerformanceSampleState.Valid, disk.PerformanceSample.State);
        Assert.AreEqual(observedAt, disk.PerformanceSample.ObservedAtUtc);
        Assert.AreEqual(1_048_576L, disk.ReadBytesPerSecond);
        Assert.AreEqual(524_288L, disk.WriteBytesPerSecond);
        Assert.AreEqual(142L, disk.ReadOperationsPerSecond);
        Assert.AreEqual(38L, disk.WriteOperationsPerSecond);
        Assert.AreEqual(3L, disk.QueueLength);
        Assert.AreEqual(2L, disk.ErrorCount);
    }

    [TestMethod]
    public void ApplyDiskPerformance_HandlesThreeArgSampleAndRejectsOverflowedThroughput()
    {
        var diskPath = @"D:\Hyper-V\data.vhdx";
        var wmiName = "D:-Hyper-V-data.vhdx";
        var disk = new VmDiskStatus
        {
            Name = "data.vhdx",
            Path = diskPath,
            DiskType = "Virtual",
            ReadOperationsPerSecond = 99,
            QueueLength = 4
        };
        var vm = new VmInstance
        {
            Id = Guid.NewGuid(),
            Name = "vm-disk-fallback",
            StateCode = 2
        };
        vm.Disks.Add(disk);

        var observedAt = new DateTimeOffset(2026, 11, 15, 4, 1, 0, TimeSpan.Zero);
        VmQueryService.ApplyDiskPerformance([vm], [new VmQueryService.PerfItem(wmiName, 2048UL, 4096UL)], [diskPath], observedAt);

        Assert.AreEqual(PerformanceSampleState.Valid, disk.PerformanceSample.State);
        Assert.AreEqual(2048L, disk.ReadBytesPerSecond);
        Assert.AreEqual(4096L, disk.WriteBytesPerSecond);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.ReadOperationsSample.State);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.WriteOperationsSample.State);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.QueueLengthSample.State);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.ErrorCountSample.State);

        VmQueryService.ApplyDiskPerformance([vm], [new VmQueryService.PerfItem(wmiName, (ulong)long.MaxValue + 1, 0UL, 0, ulong.MaxValue, 0, 7)], [diskPath], observedAt);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.PerformanceSample.State);
        Assert.IsTrue(disk.WriteBytesSample.IsValid);
        Assert.IsTrue(disk.ReadOperationsSample.IsValid);
        Assert.AreEqual(0L, disk.ReadOperationsPerSecond);
        Assert.AreEqual(PerformanceSampleState.Unavailable, disk.WriteOperationsSample.State);
        Assert.IsTrue(disk.ErrorCountSample.IsValid);
        Assert.AreEqual(7L, disk.ErrorCount);
    }

    [TestMethod]
    public void VmStorageFields_ExposesNewDiskPerfFields()
    {
        IReadOnlyList<VmQueryField> items = VmStorageFields.Items;
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.ReadOperationsPerSecond);
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.WriteOperationsPerSecond);
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.QueueLength);
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.ErrorCount);
    }

    [TestMethod]
    public void ApplyDiskPerformance_MatchesUniqueStaleAvhdxCounterAfterOnlineMerge()
    {
        var diskPath = @"C:\ProgramData\Microsoft\Windows\Hyper-V\test.vhdx";
        var staleCounter = "C:-ProgramData-Microsoft-Windows-Hyper-V-test_324F0FD1-8757-420D-BDFA-8BBB013B46D5.avhdx";
        var disk = new VmDiskStatus { Name = "test.vhdx", Path = diskPath, DiskType = "Virtual" };
        var vm = new VmInstance { Id = Guid.NewGuid(), Name = "test", StateCode = 2 };
        vm.Disks.Add(disk);

        var observedAt = new DateTimeOffset(2026, 12, 5, 8, 50, 0, TimeSpan.Zero);
        VmQueryService.ApplyDiskPerformance([vm], [new(staleCounter, 4096UL, 8192UL)], [diskPath], observedAt, realizedPaths: [diskPath]);

        Assert.AreEqual(PerformanceSampleState.Valid, disk.PerformanceSample.State);
        Assert.AreEqual(4096L, disk.ReadBytesPerSecond);
        Assert.AreEqual(8192L, disk.WriteBytesPerSecond);
    }

    [TestMethod]
    public void ApplyDiskPerformance_MatchesUniqueBaseCounterAfterOnlineCheckpointCreate()
    {
        var basePath = @"C:\VMs\test.vhdx";
        var activeAvhdx = @"C:\VMs\test_11111111-2222-3333-4444-555555555555.avhdx";
        var disk = new VmDiskStatus { Name = "test.vhdx", Path = activeAvhdx, DiskType = "Virtual" };
        var vm = new VmInstance { Id = Guid.NewGuid(), Name = "test", StateCode = 2 };
        vm.Disks.Add(disk);

        var observedAt = new DateTimeOffset(2026, 12, 5, 8, 51, 0, TimeSpan.Zero);
        VmQueryService.ApplyDiskPerformance(
            [vm],
            [new("C:-VMs-test.vhdx", 1024UL, 2048UL)],
            [basePath, activeAvhdx],
            observedAt,
            realizedPaths: [activeAvhdx]);

        Assert.AreEqual(PerformanceSampleState.Valid, disk.PerformanceSample.State);
        Assert.AreEqual(1024L, disk.ReadBytesPerSecond);
        Assert.AreEqual(2048L, disk.WriteBytesPerSecond);
    }

    [TestMethod]
    public void ApplyDiskPerformance_RejectsAmbiguousOrCollidingCheckpointFamilyCounters()
    {
        var observedAt = new DateTimeOffset(2026, 12, 5, 8, 52, 0, TimeSpan.Zero);

        // 1. Encoding collision across directories
        var diskA = new VmDiskStatus { Name = "test.vhdx", Path = @"C:\a-b\test.vhdx", DiskType = "Virtual" };
        var vmA = new VmInstance { Id = Guid.NewGuid(), Name = "vmA", StateCode = 2 };
        vmA.Disks.Add(diskA);
        VmQueryService.ApplyDiskPerformance(
            [vmA],
            [new("C:-a-b-test_324F0FD1-8757-420D-BDFA-8BBB013B46D5.avhdx", 512UL, 512UL)],
            [@"C:\a-b\test.vhdx", @"C:\a\b-test.vhdx"],
            observedAt,
            realizedPaths: [@"C:\a-b\test.vhdx", @"C:\a\b-test.vhdx"]);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, diskA.PerformanceSample.State);

        // 2. Two realized disks in same checkpoint family
        var diskB = new VmDiskStatus { Name = "test.vhdx", Path = @"C:\VMs\test.vhdx", DiskType = "Virtual" };
        var vmB = new VmInstance { Id = Guid.NewGuid(), Name = "vmB", StateCode = 2 };
        vmB.Disks.Add(diskB);
        var sibling = @"C:\VMs\test_AAAAAAAA-BBBB-CCCC-DDDD-EEEEEEEEEEEE.avhdx";
        VmQueryService.ApplyDiskPerformance(
            [vmB],
            [new("C:-VMs-test_11111111-2222-3333-4444-555555555555.avhdx", 512UL, 512UL)],
            [@"C:\VMs\test.vhdx", sibling],
            observedAt,
            realizedPaths: [@"C:\VMs\test.vhdx", sibling]);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, diskB.PerformanceSample.State);

        // 3. Duplicate PDH #1 suffix on stale .avhdx counter
        var diskC = new VmDiskStatus { Name = "test.vhdx", Path = @"C:\VMs\test.vhdx", DiskType = "Virtual" };
        var vmC = new VmInstance { Id = Guid.NewGuid(), Name = "vmC", StateCode = 2 };
        vmC.Disks.Add(diskC);
        VmQueryService.ApplyDiskPerformance(
            [vmC],
            [
                new("C:-VMs-test_11111111-2222-3333-4444-555555555555.avhdx", 512UL, 512UL),
                new("C:-VMs-test_11111111-2222-3333-4444-555555555555.avhdx#1", 256UL, 256UL)
            ],
            [@"C:\VMs\test.vhdx"],
            observedAt,
            realizedPaths: [@"C:\VMs\test.vhdx"]);
        Assert.AreEqual(PerformanceSampleState.Ambiguous, diskC.PerformanceSample.State);

        // 4. Non-GUID suffix is ignored (stays Unavailable)
        var diskD = new VmDiskStatus { Name = "test.vhdx", Path = @"C:\VMs\test.vhdx", DiskType = "Virtual" };
        var vmD = new VmInstance { Id = Guid.NewGuid(), Name = "vmD", StateCode = 2 };
        vmD.Disks.Add(diskD);
        VmQueryService.ApplyDiskPerformance(
            [vmD],
            [new("C:-VMs-test_backup.avhdx", 512UL, 512UL)],
            [@"C:\VMs\test.vhdx"],
            observedAt,
            realizedPaths: [@"C:\VMs\test.vhdx"]);
        Assert.AreEqual(PerformanceSampleState.Unavailable, diskD.PerformanceSample.State);
    }
}
