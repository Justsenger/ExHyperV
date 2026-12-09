using ExHyperV.Core.Tests.ResourceInspection;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostPolicyResourceTests
{
    [TestMethod]
    public void SuccessfulReadOfDisabledPolicyKeepsPcieBlocked()
    {
        Assert.AreEqual(InspectionStatus.Missing, ResourceProbes.EvaluateAssignmentPolicy(ApiResponse<bool>.Ok(false)).Status);
        Assert.AreEqual(InspectionStatus.Ready, ResourceProbes.EvaluateAssignmentPolicy(ApiResponse<bool>.Ok(true)).Status);
    }

    [TestMethod]
    public void PolicyReadFailureRemainsAnInspectionError()
    {
        var error = Assert.Throws<InvalidOperationException>(() => ResourceProbes.EvaluateAssignmentPolicy(ApiResponse<bool>.Fail("读取失败")));
        StringAssert.Contains(error.Message, "读取失败");
    }

    [TestMethod]
    public void ConsoleAudioProbeVerifiesBidirectionalBackendsAndNativeBridge()
    {
        var ready = ResourceProbes.InspectConsoleAudio(hasNativeBridge: () => true);
        Assert.AreEqual(InspectionStatus.Ready, ready.Status, ready.Detail);
        StringAssert.Contains(ready.Detail, ConsoleService.RdpEnhancedBackendId);

        var noAudio = ResourceProbes.InspectConsoleAudio(
            backends: [new ConsoleBackendInfo(ConsoleService.RdpBasicBackendId, "RDP Basic", ConsoleCapabilities.Video | ConsoleCapabilities.Input)],
            hasNativeBridge: () => true);
        Assert.AreEqual(InspectionStatus.Missing, noAudio.Status);

        var missingBridge = ResourceProbes.InspectConsoleAudio(hasNativeBridge: () => false);
        Assert.AreEqual(InspectionStatus.Missing, missingBridge.Status);
    }
}
