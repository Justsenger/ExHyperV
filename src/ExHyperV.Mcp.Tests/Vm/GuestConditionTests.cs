using ExHyperV.Mcp.Vm;
using ExHyperV.Models;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestConditionTests
{
    [TestMethod]
    public async Task TimeoutRetainsTheLastCompleteState()
    {
        using var deadline = new CancellationTokenSource();
        var state = new GuestState(Guid.NewGuid(), VmState.Running, Heartbeat: true, Merging: true, MergePercent: 71);
        var result = await GuestConditions.WaitAsync("merge-done", _ =>
        {
            deadline.Cancel();
            return Task.FromResult(state);
        }, deadline.Token);
        Assert.IsTrue(result.IsError);
        Assert.AreEqual(71, result.StructuredContent!.Value.GetProperty("last").GetProperty("mergePercent").GetInt32());
        Assert.IsTrue(state.Matches("heartbeat"));
        Assert.IsFalse(state.Matches("desktop-ready"));
        Assert.IsTrue((state with { ExecReady = true, Guest = McpJson.Element(new { desktopReady = true }) }).Matches("desktop-ready"));
        Assert.IsFalse(new GuestState(Guid.NewGuid(), VmState.Unknown).Matches("merge-done"));
    }
}
