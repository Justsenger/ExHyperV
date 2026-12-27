using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Services.HyperVSchedulerService;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HyperVSchedulerTests
{
    private static readonly EventLogObservation NoEvent = new(false, null);

    [TestMethod]
    public async Task MissingKernelAndEventsRequirePhysicalRoot()
    {
        foreach (var role in new HypervisorPartitionRole?[] { null, HypervisorPartitionRole.NoHypervisor,
            HypervisorPartitionRole.GuestOrOtherHypervisor, HypervisorPartitionRole.NestedL1Guest, HypervisorPartitionRole.HyperVRoot })
        {
            var state = await ResolveRuntimeStateAsync(26100, false, 0, () => NoEvent,
                () => IsLocalHypervisorRunningAsync(() => HypervisorPlatformInfo.IsRootPartition(role)));
            Assert.AreEqual(role == HypervisorPartitionRole.HyperVRoot
                ? HyperVSchedulerType.Unreadable : HyperVSchedulerType.NotRunning, state);
        }
    }

    [TestMethod]
    [DataRow(19045, "ServerNT", HyperVSchedulerType.Core)]
    [DataRow(17134, "LanmanNT", HyperVSchedulerType.Classic)]
    [DataRow(17763, "servernt", HyperVSchedulerType.Core)]
    [DataRow(26100, "WinNT", HyperVSchedulerType.Root)]
    [DataRow(26100, "unknown", HyperVSchedulerType.Unreadable)]
    public void BootProductTypeOverridesRegistry(int build, string type, HyperVSchedulerType expected)
    {
        int registryReads = 0;
        Assert.AreEqual(expected, GetDefaultSchedulerByProductType(build, ApiResponse<string>.Ok(type),
            () => { registryReads++; return "WinNT"; }));
        Assert.AreEqual(0, registryReads);
    }

    [TestMethod]
    public void OnlyMissingBootElementFallsBackToRegistry()
    {
        Assert.AreEqual(HyperVSchedulerType.Root, GetDefaultSchedulerByProductType(19045, ApiResponse<string>.Empty(), () => "WinNT"));
        Assert.AreEqual(HyperVSchedulerType.Core, GetDefaultSchedulerByProductType(19045, ApiResponse<string>.Empty(), () => "LanmanNT"));
        Assert.AreEqual(HyperVSchedulerType.Unreadable, GetDefaultSchedulerByProductType(19045, ApiResponse<string>.Empty(), () => null));
        Assert.AreEqual(HyperVSchedulerType.Unreadable, GetDefaultSchedulerByProductType(19045, ApiResponse<string>.Fail("BCD"), () => "WinNT"));
    }

    [TestMethod]
    [DataRow(true, 28000)]
    [DataRow(false, 29531)]
    public async Task SingleThreadedReportOneUsesCoreHintAndRetainsAmbiguousRawCode(bool kernel, int build)
    {
        CoreDiagnosticEvent? observation = null;
        void Observe(CoreDiagnosticEvent evt)
        {
            if (evt.EventName == "SchedulerClassicOrCoreAmbiguous") observation = evt;
        }
        CoreDiagnostics.Reported += Observe;
        try
        {
            Task<HyperVSchedulerType> Resolve(Func<HyperVSchedulerType> hint) =>
                ResolveRuntimeStateAsync(build, kernel, kernel ? (byte)1 : (byte)0,
                    () => kernel ? throw new AssertFailedException() : new(false, 1),
                    () => throw new AssertFailedException(), () => true, hint);
            Assert.AreEqual(HyperVSchedulerType.Core, await Resolve(() => MapConfiguredType(1)));
            Assert.IsNotNull(observation);
            Assert.AreEqual(1L, observation.Metrics.Value);
            Assert.AreEqual((long)HyperVSchedulerType.Core, observation.Metrics.State);
            Assert.AreEqual(HyperVSchedulerType.Core, await Resolve(() =>
                GetDefaultSchedulerByProductType(build, ApiResponse<string>.Empty(), () => "ServerNT")));
            Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(() => MapConfiguredType(0)));
            Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(() => MapConfiguredType(2)));
            Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(() => HyperVSchedulerType.Unreadable));
        }
        finally { CoreDiagnostics.Reported -= Observe; }
    }

    [TestMethod]
    public async Task UnambiguousReportsNeverConsultBootConfiguration()
    {
        static Task<HyperVSchedulerType> Resolve(int build, byte value, bool noSmt) =>
            ResolveRuntimeStateAsync(build, true, value, () => throw new AssertFailedException(),
                () => throw new AssertFailedException(), () => noSmt, () => throw new AssertFailedException());
        Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(27999, 1, true));
        Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(28000, 1, false));
        Assert.AreEqual(HyperVSchedulerType.Classic, await Resolve(28000, 2, true));
        Assert.AreEqual(HyperVSchedulerType.Core, await Resolve(28000, 3, true));
        Assert.AreEqual(HyperVSchedulerType.Root, await Resolve(28000, 4, true));
    }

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
