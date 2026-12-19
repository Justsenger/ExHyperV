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
    public void Build20348Plus_UsesKernelQueryWithoutEventLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            ResolveRuntimeState(20348, true, 1, () => throw new InvalidOperationException(), () => false));
        Assert.AreEqual(HyperVSchedulerType.Classic,
            ResolveRuntimeState(20348, true, 2, () => throw new InvalidOperationException(), () => false));
        Assert.AreEqual(HyperVSchedulerType.Core,
            ResolveRuntimeState(26100, true, 3, () => NoEvent, () => true));
        Assert.AreEqual(HyperVSchedulerType.Root,
            ResolveRuntimeState(26100, true, 4, () => NoEvent, () => true));
    }

    [TestMethod]
    public void Build20348Plus_ZeroSchedulerDistinguishesNotRunningAndLaunchFailed()
    {
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            ResolveRuntimeState(20348, true, 0, () => NoEvent, () => false));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            ResolveRuntimeState(20348, true, 0, () => new EventLogObservation(true, null), () => false));
    }

    [TestMethod]
    public void Build17134To19045_UsesEventLogAndReturnsUnreadableOnlyWhenRunningWithoutLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            ResolveRuntimeState(18362, false, 0, () => new EventLogObservation(false, 2), () => true));
        Assert.AreEqual(HyperVSchedulerType.Core,
            ResolveRuntimeState(19045, false, 0, () => new EventLogObservation(false, 3), () => true));
        Assert.AreEqual(HyperVSchedulerType.Root,
            ResolveRuntimeState(19041, false, 0, () => new EventLogObservation(false, 4), () => true));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            ResolveRuntimeState(18362, false, 0, () => new EventLogObservation(true, null), () => false));
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            ResolveRuntimeState(18362, false, 0, () => NoEvent, () => false));
        Assert.AreEqual(HyperVSchedulerType.Unreadable,
            ResolveRuntimeState(18362, false, 0, () => NoEvent, () => true));
    }

    [TestMethod]
    public void Build16299AndEarlier_RunningAlwaysResolvesToClassicEvenWithoutEventLog()
    {
        Assert.AreEqual(HyperVSchedulerType.Classic,
            ResolveRuntimeState(10586, false, 0, () => NoEvent, () => true));
        Assert.AreEqual(HyperVSchedulerType.Classic,
            ResolveRuntimeState(16299, false, 0, () => NoEvent, () => true));
        Assert.AreEqual(HyperVSchedulerType.NotRunning,
            ResolveRuntimeState(16299, false, 0, () => NoEvent, () => false));
        Assert.AreEqual(HyperVSchedulerType.LaunchFailed,
            ResolveRuntimeState(14393, false, 0, () => new EventLogObservation(true, null), () => false));
    }
}
