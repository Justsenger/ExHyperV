using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmPowerGpuSaveTests
{
    private static readonly Guid VmId = Guid.Parse("77777777-8888-9999-aaaa-bbbbbbbbbbbb");

    private static VmGpuPartitionHotSwap.CapturedGpuPartition SamplePartition(string suffix = "1") => new(
        WmiPath: $@"\\.\root\virtualization\v2:Msvm_GpuPartitionSettingData.InstanceID=""Microsoft:{VmId:D}\\{suffix}""",
        HostResource: [$@"\\?\PCI#VEN_10DE&DEV_2684#{suffix}#{{064092b3-625e-43bf-9eb5-dc845897dd59}}\GPUPARAV"],
        VirtualSystemIdentifiers: ["11111111-2222-3333-4444-55555555555" + suffix],
        MinPartitionVRAM: 100, MaxPartitionVRAM: 200, OptimalPartitionVRAM: 150,
        MinPartitionEncode: 10, MaxPartitionEncode: 20, OptimalPartitionEncode: 15,
        MinPartitionDecode: 30, MaxPartitionDecode: 40, OptimalPartitionDecode: 35,
        MinPartitionCompute: 50, MaxPartitionCompute: 60, OptimalPartitionCompute: 55);

    [TestMethod]
    public void SavedGpuPartitionRecord_RoundTripsThroughCoreJsonWithAll12Quotas()
    {
        var original = new[] { SamplePartition("1") };
        var records = VmGpuPartitionHotSwap.ToSavedRecords(original);
        string json = JsonSerializer.Serialize(records, CoreJson.Default.SavedGpuPartitionRecordArray);
        var deserialized = JsonSerializer.Deserialize(json, CoreJson.Default.SavedGpuPartitionRecordArray);

        Assert.IsNotNull(deserialized);
        Assert.AreEqual(1, deserialized.Length);
        var restored = VmGpuPartitionHotSwap.FromSavedRecords(deserialized)[0];
        CollectionAssert.AreEqual(original[0].HostResource, restored.HostResource);
        CollectionAssert.AreEqual(original[0].VirtualSystemIdentifiers, restored.VirtualSystemIdentifiers);
        Assert.AreEqual(original[0].MinPartitionVRAM, restored.MinPartitionVRAM);
        Assert.AreEqual(original[0].MaxPartitionVRAM, restored.MaxPartitionVRAM);
        Assert.AreEqual(original[0].OptimalPartitionVRAM, restored.OptimalPartitionVRAM);
        Assert.AreEqual(original[0].MinPartitionEncode, restored.MinPartitionEncode);
        Assert.AreEqual(original[0].MaxPartitionEncode, restored.MaxPartitionEncode);
        Assert.AreEqual(original[0].OptimalPartitionEncode, restored.OptimalPartitionEncode);
        Assert.AreEqual(original[0].MinPartitionDecode, restored.MinPartitionDecode);
        Assert.AreEqual(original[0].MaxPartitionDecode, restored.MaxPartitionDecode);
        Assert.AreEqual(original[0].OptimalPartitionDecode, restored.OptimalPartitionDecode);
        Assert.AreEqual(original[0].MinPartitionCompute, restored.MinPartitionCompute);
        Assert.AreEqual(original[0].MaxPartitionCompute, restored.MaxPartitionCompute);
        Assert.AreEqual(original[0].OptimalPartitionCompute, restored.OptimalPartitionCompute);
    }

    [TestMethod]
    public async Task Save_DirectSuccess_NeverTouchesGpuOrMetadata()
    {
        var log = new List<string>();
        var backend = CreateBackend(log, saveResults: [ApiResponse.Ok()]);

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "gate:enter", "save", "gate:exit" }, log);
    }

    [TestMethod]
    public async Task Save_NonUnsupportedFailure_NeverTouchesGpuOrMetadata()
    {
        var log = new List<string>();
        var backend = CreateBackend(log, saveResults: [ApiResponse.Fail("invalid state", kind: ApiErrorKind.InvalidState)]);

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, result.ErrorKind);
        CollectionAssert.AreEqual(new[] { "gate:enter", "save", "gate:exit" }, log);
    }

    [TestMethod]
    public async Task Save_UnsupportedWithNoGpuPartitions_ReturnsOriginalError()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var backend = CreateBackend(log, saveResults: [unsupported], captured: []);

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(CoreErrorCode.Unsupported, result.DiagnosticCode);
        Assert.IsFalse(log.Contains("write-meta"));
        Assert.IsFalse(log.Contains("detach"));
    }

    [TestMethod]
    public async Task Save_UnsupportedWithGpu_PersistsBeforeDetachInCorrectLockOrderAndRetriesSave()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var backend = CreateBackend(log, saveResults: [unsupported, ApiResponse.Ok()], captured: [SamplePartition("1")]);

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[]
        {
            "gate:enter", "save", "gate:exit",
            "lock:enter", "gate:enter", "capture", "write-meta", "detach", "save", "gate:exit", "lock:exit"
        }, log);
    }

    [TestMethod]
    public async Task Save_MetadataPersistFailure_AbortsBeforeDetachingGpu()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var backend = CreateBackend(
            log,
            saveResults: [unsupported],
            captured: [SamplePartition("1")],
            writeMetaResult: ApiResponse.Fail("kvp denied", kind: ApiErrorKind.AccessDenied));

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.AccessDenied, result.ErrorKind);
        Assert.IsFalse(log.Contains("detach"));
    }

    [TestMethod]
    public async Task Save_DetachFailure_ClearsPersistedMetadataWhenKnownFailure()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var backend = CreateBackend(
            log,
            saveResults: [unsupported],
            captured: [SamplePartition("1")],
            detachResult: ApiResponse.Fail("remove failed", kind: ApiErrorKind.OperationFailed));

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.IsTrue(log.Contains("clear-meta"));
    }

    [TestMethod]
    public async Task Save_DetachOutcomeUnknown_PreservesPersistedMetadata()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var backend = CreateBackend(
            log,
            saveResults: [unsupported],
            captured: [SamplePartition("1")],
            detachResult: ApiResponse.Fail("timeout", kind: ApiErrorKind.OutcomeUnknown));

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
        Assert.IsFalse(log.Contains("clear-meta"));
    }

    [TestMethod]
    public async Task Save_RetryFailure_ReattachesGpuAndClearsMetadata()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var diskFull = ApiResponse.Fail("disk full", kind: ApiErrorKind.OperationFailed);
        var backend = CreateBackend(log, saveResults: [unsupported, diskFull], captured: [SamplePartition("1")]);

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("disk full", result.Error);
        CollectionAssert.Contains(log, "reattach:skip=False");
        CollectionAssert.Contains(log, "clear-meta");
    }

    [TestMethod]
    public async Task Save_RetryFailureAndRollbackFailure_PreservesMetadataAndReturnsCleanupRequired()
    {
        var log = new List<string>();
        var unsupported = ApiResponse.Fail("0x80070032", kind: ApiErrorKind.Unsupported).WithDiagnostic(CoreErrorCode.Unsupported);
        var diskFull = ApiResponse.Fail("disk full", kind: ApiErrorKind.OperationFailed);
        var backend = CreateBackend(
            log,
            saveResults: [unsupported, diskFull],
            captured: [SamplePartition("1")],
            reattachResult: ApiResponse.Fail("gpu gone", kind: ApiErrorKind.OperationFailed));

        var result = await VmPowerService.ExecuteSaveWithGpuHotSwapAsync(VmId, backend);

        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, result.ErrorKind);
        StringAssert.Contains(result.Error, "disk full");
        StringAssert.Contains(result.Error, "gpu gone");
        Assert.IsFalse(log.Contains("clear-meta"));
    }

    [TestMethod]
    public async Task Restore_OnStartTurnOffRestart_ReattachesWithSkipIfAlreadyAttachedAndClearsMetadata()
    {
        foreach (var action in new[] { VmPowerAction.Start, VmPowerAction.TurnOff, VmPowerAction.Restart })
        {
            var log = new List<string>();
            var saved = VmGpuPartitionHotSwap.ToSavedRecords([SamplePartition("1")]);
            var backend = CreateBackend(log, savedMeta: saved);

            var result = await VmPowerService.RestoreSavedGpuPartitionsIfAnyAsync(VmId, action, backend);

            Assert.IsTrue(result.Success, $"action={action}");
            CollectionAssert.AreEqual(new[]
            {
                "read-meta", "lock:enter", "read-meta", "reattach:skip=True", "clear-meta", "lock:exit"
            }, log);
        }
    }

    [TestMethod]
    public async Task Restore_ReattachFailure_PreservesMetadataAndSkipsSessionRepairPrompts()
    {
        var log = new List<string>();
        var saved = VmGpuPartitionHotSwap.ToSavedRecords([SamplePartition("1")]);
        var backend = CreateBackend(
            log,
            savedMeta: saved,
            reattachResult: ApiResponse.Fail("adapter missing", kind: ApiErrorKind.NotFound));

        var restoreResult = await VmPowerService.RestoreSavedGpuPartitionsIfAnyAsync(VmId, VmPowerAction.Start, backend);

        Assert.IsFalse(restoreResult.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, restoreResult.ErrorKind);
        StringAssert.Contains(restoreResult.Error, "adapter missing");
        Assert.IsFalse(log.Contains("clear-meta"));

        var powerBackend = new PowerWorkflowChecks.Backend
        {
            Execute = () => Task.FromResult(restoreResult)
        };
        var session = new VmPowerOperationSession(VmId, VmPowerAction.Start, powerBackend, "gpu-vm");
        await session.RunAsync(_ => throw new AssertFailedException("CleanupRequired must not prompt repair"));

        Assert.AreEqual(VmPowerOperationStage.Failed, session.Stage);
        Assert.AreEqual(0, powerBackend.GpuQueries);
        Assert.AreEqual(0, powerBackend.DiskQueries);
    }

    private static VmPowerService.GpuSaveBackend CreateBackend(
        List<string> log,
        ApiResponse[]? saveResults = null,
        VmGpuPartitionHotSwap.CapturedGpuPartition[]? captured = null,
        ApiResponse? detachResult = null,
        ApiResponse? reattachResult = null,
        VmGpuPartitionHotSwap.SavedGpuPartitionRecord[]? savedMeta = null,
        ApiResponse? writeMetaResult = null,
        ApiResponse? clearMetaResult = null)
    {
        var saves = new Queue<ApiResponse>(saveResults ?? [ApiResponse.Ok()]);
        IReadOnlyList<VmGpuPartitionHotSwap.SavedGpuPartitionRecord> storedMeta = savedMeta ?? [];

        return new VmPowerService.GpuSaveBackend(
            SaveDirect: () =>
            {
                log.Add("save");
                return Task.FromResult(saves.Count > 0 ? saves.Dequeue() : ApiResponse.Ok());
            },
            CapturePartitions: () =>
            {
                log.Add("capture");
                return Task.FromResult(ApiResponse<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>>.Ok(captured ?? []));
            },
            DetachPartitions: _ =>
            {
                log.Add("detach");
                return Task.FromResult(detachResult ?? ApiResponse.Ok());
            },
            ReattachPartitions: (_, skipIfAlreadyAttached) =>
            {
                log.Add($"reattach:skip={skipIfAlreadyAttached}");
                return Task.FromResult(reattachResult ?? ApiResponse.Ok());
            },
            ReadSavedMetadata: () =>
            {
                log.Add("read-meta");
                return Task.FromResult(ApiResponse<IReadOnlyList<VmGpuPartitionHotSwap.SavedGpuPartitionRecord>>.Ok(storedMeta));
            },
            WriteSavedMetadata: records =>
            {
                log.Add("write-meta");
                var res = writeMetaResult ?? ApiResponse.Ok();
                if (res.Success) storedMeta = records;
                return Task.FromResult(res);
            },
            ClearSavedMetadata: () =>
            {
                log.Add("clear-meta");
                var res = clearMetaResult ?? ApiResponse.Ok();
                if (res.Success) storedMeta = [];
                return Task.FromResult(res);
            },
            WithWriteLock: async action =>
            {
                log.Add("lock:enter");
                try { return await action().ConfigureAwait(false); }
                finally { log.Add("lock:exit"); }
            },
            WithPowerGate: async action =>
            {
                log.Add("gate:enter");
                try { return await action().ConfigureAwait(false); }
                finally { log.Add("gate:exit"); }
            });
    }
}
