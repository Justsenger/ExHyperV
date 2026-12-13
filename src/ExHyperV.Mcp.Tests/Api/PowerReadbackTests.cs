using ExHyperV.Mcp.Tools;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Mcp.Tests.Api;

[TestClass]
public sealed class PowerReadbackTests
{
    [TestMethod]
    public async Task PowerVerifiesOnlyTheRequestedTransition()
    {
        var id = Guid.NewGuid();
        foreach (var (action, first, last, expected) in new[]
        {
            (VmPowerAction.Start, VmState.Starting, VmState.Running, true),
            (VmPowerAction.Restart, VmState.Running, VmState.Running, false),
            (VmPowerAction.Restart, VmState.ForceRestarting, VmState.Running, true),
            (VmPowerAction.Save, VmState.Saving, VmState.FastSaved, true),
            (VmPowerAction.Stop, VmState.ShuttingDown, VmState.PoweredOff, true),
            (VmPowerAction.TurnOff, VmState.Stopping, VmState.PoweredOff, true),
            (VmPowerAction.Suspend, VmState.Suspending, VmState.Suspended, true),
            (VmPowerAction.Start, VmState.PoweredOff, VmState.PoweredOff, false)
        })
        {
            int reads = 0;
            var reply = await VmTools.ReadBackPowerAsync(id, action,
                _ => Task.FromResult<VmState?>(reads++ == 0 ? first : last), ApiResponse.Ok(), 0);
            var data = reply.StructuredContent!.Value;
            Assert.AreEqual(expected ? 2 : 10, reads);
            Assert.AreEqual(id, data.GetProperty("vmId").GetGuid());
            Assert.AreEqual(expected, data.GetProperty("verified").GetBoolean());
            Assert.AreEqual(last.ToString(), data.GetProperty("powerState").GetString());
        }
    }

    [TestMethod]
    public async Task FailedReadDoesNotTurnAppliedPowerIntoRetryableFailure()
    {
        var reply = await VmTools.ReadBackPowerAsync(Guid.NewGuid(), VmPowerAction.Start,
            _ => throw new IOException(), ApiResponse.Ok(), 0);
        var data = reply.StructuredContent!.Value;
        Assert.IsTrue(data.GetProperty("writeApplied").GetBoolean());
        Assert.IsFalse(data.GetProperty("verified").GetBoolean());
    }
}
