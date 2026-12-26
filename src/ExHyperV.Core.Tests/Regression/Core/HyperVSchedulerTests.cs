using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Services.HyperVSchedulerService;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HyperVSchedulerTests
{
    private static readonly EventLogObservation NoEvent = new(false, null);

    [TestMethod]
    public async Task Build20348Plus_UsesKernelQueryWithoutEventLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            await ResolveRuntimeStateAsync(20348, true, 1, () => throw new InvalidOperationException(), () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.Classic,
            await ResolveRuntimeStateAsync(20348, true, 2, () => throw new InvalidOperationException(), () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.Core,
            await ResolveRuntimeStateAsync(26100, true, 3, () => NoEvent, () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.Root,
            await ResolveRuntimeStateAsync(26100, true, 4, () => NoEvent, () => Task.FromResult(true)));
    }

    [TestMethod]
    public async Task Build20348Plus_ZeroSchedulerDistinguishesNotRunningAndLaunchFailed()
    {
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            await ResolveRuntimeStateAsync(20348, true, 0, () => NoEvent, () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            await ResolveRuntimeStateAsync(20348, true, 0, () => new EventLogObservation(true, null), () => Task.FromResult(false)));
    }

    [TestMethod]
    public async Task Build17134To19045_UsesEventLogAndReturnsUnreadableOnlyWhenRunningWithoutLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            await ResolveRuntimeStateAsync(18362, false, 0, () => new EventLogObservation(false, 2), () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.Core,
            await ResolveRuntimeStateAsync(19045, false, 0, () => new EventLogObservation(false, 3), () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.Root,
            await ResolveRuntimeStateAsync(19041, false, 0, () => new EventLogObservation(false, 4), () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            await ResolveRuntimeStateAsync(18362, false, 0, () => new EventLogObservation(true, null), () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            await ResolveRuntimeStateAsync(18362, false, 0, () => NoEvent, () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.Unreadable,
            await ResolveRuntimeStateAsync(18362, false, 0, () => NoEvent, () => Task.FromResult(true)));
    }

    [TestMethod]
    public async Task Build16299AndEarlier_RunningAlwaysResolvesToClassicEvenWithoutEventLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            await ResolveRuntimeStateAsync(10586, false, 0, () => NoEvent, () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.Classic,
            await ResolveRuntimeStateAsync(16299, false, 0, () => NoEvent, () => Task.FromResult(true)));
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            await ResolveRuntimeStateAsync(16299, false, 0, () => NoEvent, () => Task.FromResult(false)));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            await ResolveRuntimeStateAsync(14393, false, 0, () => new EventLogObservation(true, null), () => Task.FromResult(false)));
    }
}
