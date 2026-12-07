using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass, TestCategory("Regression")]
public sealed class CheckpointCaptureTests
{
    [TestMethod]
    public async Task EnabledPoliciesExecuteSingleCaptureWithoutPolicyMutation()
    {
        foreach (ushort policy in new ushort[] { 3, 4, 5 })
        {
            int captures = 0;
            var result = await VmCheckpointService.CreateWithPolicyAsync(policy,
                () => { captures++; return Task.FromResult(ApiResponse.Ok()); });
            Assert.IsTrue(result.Success);
            Assert.AreEqual(1, captures);
        }
    }

    [TestMethod]
    public async Task DisabledAndUnknownPoliciesRefuseCapture()
    {
        foreach (ushort policy in new ushort[] { 2, 0, 42 })
        {
            var result = await VmCheckpointService.CreateWithPolicyAsync(policy,
                () => throw new AssertFailedException("Unexpected capture"));
            Assert.AreEqual(policy == 2 ? ApiErrorKind.InvalidState : ApiErrorKind.Unsupported, result.ErrorKind);
        }
    }

    [TestMethod]
    public async Task ThrownCaptureIsUnknownAndNeverRetriggers()
    {
        var result = await VmCheckpointService.CreateWithPolicyAsync(3,
            () => throw new IOException("lost reply"));
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, result.ErrorKind);
    }

    [TestMethod]
    public void CombineCreateAndReattachResultSurfacesReattachFailureWithThreeSteps()
    {
        var okCreateFailReattach = VmCheckpointService.CombineCreateAndReattachResult(
            ApiResponse.Ok(),
            ApiResponse.Fail("reattach boom", kind: ApiErrorKind.OperationFailed));
        Assert.IsFalse(okCreateFailReattach.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, okCreateFailReattach.ErrorKind);
        Assert.AreEqual(3, okCreateFailReattach.Steps.Count);

        var okCreateUnknownReattach = VmCheckpointService.CombineCreateAndReattachResult(
            ApiResponse.Ok(),
            ApiResponse.Fail("reattach unknown", kind: ApiErrorKind.OutcomeUnknown));
        Assert.IsFalse(okCreateUnknownReattach.Success);
        Assert.AreEqual(ApiErrorKind.OutcomeUnknown, okCreateUnknownReattach.ErrorKind);
        Assert.AreEqual(3, okCreateUnknownReattach.Steps.Count);

        var failCreateFailReattach = VmCheckpointService.CombineCreateAndReattachResult(
            ApiResponse.Fail("create boom", kind: ApiErrorKind.OperationFailed),
            ApiResponse.Fail("reattach boom", kind: ApiErrorKind.OperationFailed));
        Assert.IsFalse(failCreateFailReattach.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, failCreateFailReattach.ErrorKind);
        Assert.AreEqual(3, failCreateFailReattach.Steps.Count);

        var okBoth = VmCheckpointService.CombineCreateAndReattachResult(ApiResponse.Ok(), ApiResponse.Ok());
        Assert.IsTrue(okBoth.Success);
    }

    [TestMethod]
    public async Task ExecuteApplySnapshotRestoresGpusAcrossFailurePaths()
    {
        // 1. Running VM detaches GPU, saves, then ReadState fails during StateBeforeApply poll -> restores GPU
        int reattachCalls = 0;
        int readFailCount = 0;
        var readFail = await VmCheckpointService.ExecuteApplySnapshotAsync(new VmCheckpointService.SnapshotApplyBackend(
            ReadState: () => Task.FromResult(++readFailCount == 1
                ? ApiResponse<ushort>.Ok((ushort)2)
                : ApiResponse<ushort>.Fail("state lost")),
            Power: _ => Task.FromResult(ApiResponse.Ok()),
            Apply: () => Task.FromResult(ApiResponse.Ok()),
            Delay: _ => Task.CompletedTask,
            DetachGpuPartitions: () => Task.FromResult(ApiResponse<int>.Ok(1)),
            ReattachGpuPartitions: _ => { reattachCalls++; return Task.FromResult(ApiResponse.Ok()); }));
        Assert.IsFalse(readFail.Success);
        Assert.AreEqual(1, reattachCalls);

        // 2. CIM v2 Paused (state 9) detaches GPU, saves, applies, restarts, reattach fails -> propagates CleanupRequired
        int pausedReadCount = 0;
        var pausedActions = new List<ExHyperV.Models.VmPowerAction>();
        var offReattachFail = await VmCheckpointService.ExecuteApplySnapshotAsync(new VmCheckpointService.SnapshotApplyBackend(
            ReadState: () => Task.FromResult(ApiResponse<ushort>.Ok(++pausedReadCount == 1 ? (ushort)9 : (ushort)6)),
            Power: action => { pausedActions.Add(action); return Task.FromResult(ApiResponse.Ok()); },
            Apply: () => Task.FromResult(ApiResponse.Ok()),
            Delay: _ => Task.CompletedTask,
            DetachGpuPartitions: () => Task.FromResult(ApiResponse<int>.Ok(1)),
            ReattachGpuPartitions: _ => Task.FromResult(ApiResponse.Fail("reattach failed"))));
        Assert.IsFalse(offReattachFail.Success);
        Assert.AreEqual(ApiErrorKind.CleanupRequired, offReattachFail.ErrorKind);
        CollectionAssert.AreEqual(new[] { ExHyperV.Models.VmPowerAction.Save, ExHyperV.Models.VmPowerAction.Start }, pausedActions);

        // 3. Running VM (state 2 -> save -> apply -> Start fails) still reattaches GPU
        int startFailReattach = 0;
        int stateRead = 0;
        var startFail = await VmCheckpointService.ExecuteApplySnapshotAsync(new VmCheckpointService.SnapshotApplyBackend(
            ReadState: () => Task.FromResult(ApiResponse<ushort>.Ok(++stateRead == 1 ? (ushort)2 : (ushort)3)),
            Power: action => Task.FromResult(action == ExHyperV.Models.VmPowerAction.Start
                ? ApiResponse.Fail("start failed")
                : ApiResponse.Ok()),
            Apply: () => Task.FromResult(ApiResponse.Ok()),
            Delay: _ => Task.CompletedTask,
            DetachGpuPartitions: () => Task.FromResult(ApiResponse<int>.Ok(1)),
            ReattachGpuPartitions: _ => { startFailReattach++; return Task.FromResult(ApiResponse.Ok()); }));
        Assert.IsFalse(startFail.Success);
        Assert.AreEqual(1, startFailReattach);
    }

    [TestMethod]
    [DataRow((ushort)3)]
    [DataRow((ushort)6)]
    [DataRow((ushort)32769)]
    [DataRow((ushort)32779)]
    [DataRow((ushort)32783)]
    public async Task ExecuteApplySnapshotSkipsSaveAndRestartForOffSavedFastSavedAndHibernated(ushort stateCode)
    {
        int applyCalls = 0;
        var result = await VmCheckpointService.ExecuteApplySnapshotAsync(new VmCheckpointService.SnapshotApplyBackend(
            ReadState: () => Task.FromResult(ApiResponse<ushort>.Ok(stateCode)),
            Power: action => throw new AssertFailedException($"Unexpected power action {action} for state {stateCode}"),
            Apply: () => { applyCalls++; return Task.FromResult(ApiResponse.Ok()); },
            Delay: _ => Task.CompletedTask,
            DetachGpuPartitions: () => throw new AssertFailedException($"Unexpected GPU detach for state {stateCode}"),
            ReattachGpuPartitions: _ => throw new AssertFailedException($"Unexpected GPU reattach for state {stateCode}")));
        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(1, applyCalls);
    }

    [TestMethod]
    [DataRow((ushort)0)]
    [DataRow((ushort)4)]
    [DataRow((ushort)10)]
    [DataRow((ushort)32772)]
    [DataRow((ushort)32773)]
    [DataRow((ushort)32774)]
    [DataRow((ushort)32780)]
    public async Task ExecuteApplySnapshotRejectsTransitionalAndUnknownStatesWithoutSaving(ushort stateCode)
    {
        var result = await VmCheckpointService.ExecuteApplySnapshotAsync(new VmCheckpointService.SnapshotApplyBackend(
            ReadState: () => Task.FromResult(ApiResponse<ushort>.Ok(stateCode)),
            Power: action => throw new AssertFailedException($"Unexpected power action {action} for state {stateCode}"),
            Apply: () => throw new AssertFailedException($"Unexpected apply for state {stateCode}"),
            Delay: _ => Task.CompletedTask,
            DetachGpuPartitions: () => throw new AssertFailedException($"Unexpected GPU detach for state {stateCode}")));
        Assert.IsFalse(result.Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, result.ErrorKind);
    }
}
