using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostPcieRollbackTests
{
    private const string VmA = "11111111-2222-3333-4444-555555555555";
    private const string VmB = "66666666-7777-8888-9999-aaaaaaaaaaaa";

    [TestMethod]
    public async Task HostToVm_NotDismounted_SkipsMountAndEnablesDirectly()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmA,
            HostPcieService.HostKey,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Ok(false));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Fail("device is not dismounted"));
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Ok();
            });

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "check-dismounted", "enable" }, steps);
    }

    [TestMethod]
    public async Task HostToVm_NotDismounted_EnableFails_ReturnsEnableError()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmA,
            HostPcieService.HostKey,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Ok(false));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Ok());
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Fail("enable failed", kind: ApiErrorKind.OperationFailed);
            });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("enable failed", result.Error);
        CollectionAssert.AreEqual(new[] { "check-dismounted", "enable" }, steps);
    }

    [TestMethod]
    public async Task HostToVm_StillDismounted_MountsThenEnables()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmA,
            HostPcieService.HostKey,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Ok(true));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Ok());
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Ok();
            });

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "check-dismounted", "mount", "enable" }, steps);
    }

    [TestMethod]
    public async Task HostToVm_StillDismounted_MountFails_SkipsEnable()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmA,
            HostPcieService.HostKey,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Ok(true));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Fail("mount failed", kind: ApiErrorKind.OperationFailed));
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Ok();
            });

        Assert.IsFalse(result.Success);
        Assert.AreEqual("mount failed", result.Error);
        CollectionAssert.AreEqual(new[] { "check-dismounted", "mount" }, steps);
    }

    [TestMethod]
    public async Task HostToVm_DismountCheckFails_FallsBackToMountThenEnable()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmA,
            HostPcieService.HostKey,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Fail("wmi error"));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Ok());
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Ok();
            });

        Assert.IsTrue(result.Success);
        CollectionAssert.AreEqual(new[] { "check-dismounted", "mount", "enable" }, steps);
    }

    [TestMethod]
    public async Task VmToVm_DoesNotTouchHostMountOrEnable()
    {
        var steps = new List<string>();
        var result = await HostPcieService.RollbackToHostIfNeededAsync(
            VmB,
            VmA,
            () =>
            {
                steps.Add("check-dismounted");
                return Task.FromResult(ApiResponse<bool>.Ok(true));
            },
            () =>
            {
                steps.Add("mount");
                return Task.FromResult(ApiResponse.Ok());
            },
            () =>
            {
                steps.Add("enable");
                return ApiResponse.Ok();
            });

        Assert.IsTrue(result.Success);
        Assert.AreEqual(0, steps.Count);
    }

    [TestMethod]
    public async Task PcipFailure_CleansPhantomAndRetriesSuccessfully()
    {
        int calls = 0;
        bool cleaned = false;
        var result = await HostPcieService.DismountAssignableDeviceWithPcipRecoveryAsync(
            @"PCI\VEN_10DE&DEV_1F15\1",
            () =>
            {
                calls++;
                return Task.FromResult(calls == 1
                    ? ApiResponse.Fail("The required virtualization driver (pcip.sys) failed to load.")
                    : ApiResponse.Ok());
            },
            () => { cleaned = true; return 1; },
            () => "unused");

        Assert.IsTrue(result.Success);
        Assert.IsTrue(cleaned);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public async Task PcipFailure_RetryFails_UsesVmmsReasonOrRestartHint()
    {
        var withReason = await HostPcieService.DismountAssignableDeviceWithPcipRecoveryAsync(
            @"PCI\VEN_10DE&DEV_1F15\1",
            () => Task.FromResult(ApiResponse.Fail("The required virtualization driver (pcip.sys) failed to load.")),
            () => 0,
            () => "IOMMU domain attach failed");

        Assert.IsFalse(withReason.Success);
        StringAssert.Contains(withReason.Error, "IOMMU domain attach failed");

        var noReason = await HostPcieService.DismountAssignableDeviceWithPcipRecoveryAsync(
            @"PCI\VEN_10DE&DEV_1F15\1",
            () => Task.FromResult(ApiResponse.Fail("The required virtualization driver (pcip.sys) failed to load.")),
            () => 0,
            () => null);

        Assert.IsFalse(noReason.Success);
        StringAssert.Contains(noReason.Error, "pcip.sys");
    }

    [TestMethod]
    public void FormatRollbackFailure_FormatsAllThreeHostToVmOutcomes()
    {
        var orig = ApiResponse.Fail("pcip.sys 加载失败");

        var restored = HostPcieService.FormatRollbackFailure(
            "RTX 2060", VmA, HostPcieService.HostKey, orig,
            new(true, true, true, ApiResponse.Ok()));
        Assert.IsFalse(restored.Success);
        StringAssert.Contains(restored.Error, "RTX 2060");
        StringAssert.Contains(restored.Error, "pcip.sys 加载失败");

        var enableFailed = HostPcieService.FormatRollbackFailure(
            "RTX 2060", VmA, HostPcieService.HostKey, orig,
            new(true, false, true, ApiResponse.Fail("enable err")));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, enableFailed.ErrorKind);
        StringAssert.Contains(enableFailed.Error, "\n");

        var mountFailed = HostPcieService.FormatRollbackFailure(
            "RTX 2060", VmA, HostPcieService.HostKey, orig,
            new(true, false, false, ApiResponse.Fail("mount err")));
        Assert.AreEqual(ApiErrorKind.CleanupRequired, mountFailed.ErrorKind);
        StringAssert.Contains(mountFailed.Error, "\n");
    }

    [TestMethod]
    public void ResetQuirks_ResolvesAmdResetBugBrokenResetAndCleanDevices()
    {
        Assert.AreEqual(ExHyperV.Models.PcieResetQuirk.AmdResetBug,
            PcieResetQuirks.Resolve(@"PCI\VEN_1002&DEV_67DF&SUBSYS_00000000&REV_E7\4&1"));
        Assert.AreEqual(ExHyperV.Models.PcieResetQuirk.AmdResetBug,
            PcieResetQuirks.Resolve(@"PCI\VEN_1002&DEV_731F&SUBSYS_00000000\4&1"));
        Assert.AreEqual(ExHyperV.Models.PcieResetQuirk.BrokenReset,
            PcieResetQuirks.Resolve(@"PCI\VEN_14C3&DEV_0616&SUBSYS_00000000\4&1"));
        Assert.AreEqual(ExHyperV.Models.PcieResetQuirk.BrokenReset,
            PcieResetQuirks.Resolve(@"PCI\VEN_10DE&DEV_2350&SUBSYS_00000000\4&1"));
        Assert.AreEqual(ExHyperV.Models.PcieResetQuirk.None,
            PcieResetQuirks.Resolve(@"PCI\VEN_10DE&DEV_1F15&SUBSYS_00000000\4&1"));
    }
}
