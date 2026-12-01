using System.Threading.Channels;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class RuntimeCpuTests
{
    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(5);

    [TestMethod]
    public void PerfCounterInstanceName_NormalizesReservedCharsAndDetectsDuplicateSuffix()
    {
        Assert.AreEqual("NewVM [5]", PerfCounterInstanceName.Normalize("NewVM (5)"));
        Assert.AreEqual("VM_1_a_b", PerfCounterInstanceName.Normalize(@"VM#1/a\b"));
        Assert.IsTrue(PerfCounterInstanceName.HasDuplicateSuffix("NewVM [5]:Hv VP 0#1", "NewVM [5]:Hv VP 0"));
        Assert.IsFalse(PerfCounterInstanceName.HasDuplicateSuffix("NewVM [5]:Hv VP 0#bar", "NewVM [5]:Hv VP 0"));
        Assert.IsFalse(PerfCounterInstanceName.HasDuplicateSuffix("NewVM [5]:Hv VP 10", "NewVM [5]:Hv VP 0"));
    }

    [TestMethod]
    public void EvaluateProcessorPerformance_ResolvesNormalizedVmNamesClampsAndFlagsCollisions()
    {
        var vmId = Guid.NewGuid();
        var vms = new[] { new VmQueryEngine.ProcessorPerfVmInput(vmId, "NewVM (5)", true, 4) };
        var perfRows = new (string Key, double? PercentTotalRunTime)[]
        {
            ("NewVM [5]:Hv VP 0", 101.4),
            ("NewVM [5]:Hv VP 1", 0),
            ("NewVM [5]:Hv VP 2", 18.6),
            ("NewVM [5]:Hv VP 3", 0)
        };

        var result = VmQueryEngine.EvaluateProcessorPerformance(vms, [vmId], VmQueryValueState.Available, perfRows)[vmId];
        Assert.AreEqual(VmQueryValueState.Available, result.OverallState);
        Assert.AreEqual(29.65, result.OverallUsagePercent!.Value, 0.001);
        Assert.AreEqual(100.0, result.Cores[0].UsagePercent);
        Assert.AreEqual(VmQueryValueState.Available, result.Cores[0].State);

        var collidedId = Guid.NewGuid();
        var collidedVms = new[]
        {
            new VmQueryEngine.ProcessorPerfVmInput(vmId, "NewVM (5)", true, 2),
            new VmQueryEngine.ProcessorPerfVmInput(collidedId, "NewVM [5]", false, 2)
        };
        var collision = VmQueryEngine.EvaluateProcessorPerformance(collidedVms, [vmId, collidedId], VmQueryValueState.Available, perfRows);
        Assert.AreEqual(VmQueryValueState.Ambiguous, collision[vmId].OverallState);
        Assert.IsNull(collision[vmId].OverallUsagePercent);
        Assert.AreEqual(VmQueryValueState.NotApplicable, collision[collidedId].OverallState);

        var dupRows = new (string Key, double? PercentTotalRunTime)[]
        {
            ("NewVM [5]:Hv VP 0", 50),
            ("NewVM [5]:Hv VP 0#1", 10),
            ("NewVM [5]:Hv VP 1", 0)
        };
        var duplicate = VmQueryEngine.EvaluateProcessorPerformance(
            [new VmQueryEngine.ProcessorPerfVmInput(vmId, "NewVM (5)", true, 2)],
            [vmId],
            VmQueryValueState.Available,
            dupRows)[vmId];
        Assert.AreEqual(VmQueryValueState.Ambiguous, duplicate.OverallState);
        Assert.AreEqual(VmQueryValueState.Ambiguous, duplicate.Cores[0].State);
        Assert.AreEqual(VmQueryValueState.Available, duplicate.Cores[1].State);
    }

    [TestMethod]
    public async Task HyperVCpuMonitorService_SamplesNormalizedVmNamesAndFlagsCollisions()
    {
        var vmId = Guid.NewGuid();
        var delays = Channel.CreateUnbounded<TaskCompletionSource>();
        IReadOnlyList<HyperVCpuMonitorService.VmCpuInfo> vmList =
        [
            new(vmId, "NewVM (5)", 2, true)
        ];
        string[] vmInstances = ["NewVM [5]:Hv VP 0", "NewVM [5]:Hv VP 1"];
        var backend = new HyperVCpuMonitorService.Backend(
            category => category.EndsWith("Logical Processor", StringComparison.Ordinal) ? ["LP 0"] : vmInstances,
            (_, instance) => new HyperVCpuMonitorService.Counter(() => instance.EndsWith(" 0", StringComparison.Ordinal) ? 42f : 8f, () => { }),
            _ => Task.FromResult<IReadOnlyList<HyperVCpuMonitorService.VmCpuInfo>?>(vmList),
            async (_, token) =>
            {
                var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                delays.Writer.TryWrite(next);
                await next.Task.WaitAsync(token);
            });

        await using var service = new HyperVCpuMonitorService(backend);
        var nextCycle = await delays.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);

        var warmup = service.GetCpuUsage().Where(m => m.VmId == vmId).ToArray();
        Assert.HasCount(2, warmup);
        Assert.IsTrue(warmup.All(m => m.Sample.State == PerformanceSampleState.WarmingUp));

        var sampled = service.GetCpuUsage().Where(m => m.VmId == vmId).OrderBy(m => m.CoreId).ToArray();
        Assert.HasCount(2, sampled);
        Assert.AreEqual("NewVM (5)", sampled[0].VmName);
        Assert.AreEqual(PerformanceSampleState.Valid, sampled[0].Sample.State);
        Assert.AreEqual(42f, sampled[0].Usage);
        Assert.AreEqual(8f, sampled[1].Usage);

        vmInstances = ["NewVM [5]:Hv VP 0", "NewVM [5]:Hv VP 0#1", "NewVM [5]:Hv VP 1"];
        nextCycle.TrySetResult();
        nextCycle = await delays.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);
        var dupSampled = service.GetCpuUsage().Where(m => m.VmId == vmId).OrderBy(m => m.CoreId).ToArray();
        Assert.AreEqual(PerformanceSampleState.Ambiguous, dupSampled[0].Sample.State);
        Assert.AreEqual(PerformanceSampleState.Valid, dupSampled[1].Sample.State);

        var otherId = Guid.NewGuid();
        vmList = [new(vmId, "NewVM (5)", 2, true), new(otherId, "NewVM [5]", 2, true)];
        vmInstances = ["NewVM [5]:Hv VP 0", "NewVM [5]:Hv VP 1"];
        nextCycle.TrySetResult();
        await delays.Reader.ReadAsync().AsTask().WaitAsync(TestTimeout);
        var collided = service.GetCpuUsage().Where(m => m.VmId == vmId).ToArray();
        Assert.HasCount(2, collided);
        Assert.IsTrue(collided.All(m => m.Sample.State == PerformanceSampleState.Ambiguous));
    }
}
