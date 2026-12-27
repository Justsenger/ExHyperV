using System.Globalization;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestExecutionTests
{
    [TestMethod]
    [DataRow("zh-CN", VmState.PoweredOff)]
    [DataRow("en-US", VmState.PoweredOff)]
    [DataRow("zh-CN", VmState.Saved)]
    [DataRow("zh-CN", VmState.Suspended)]
    [DataRow("en-US", VmState.FastSaved)]
    [DataRow("en-US", VmState.Hibernated)]
    public async Task NonRunningGuestReturnsItsPowerStateWithoutOpeningAChannel(string culture, VmState state)
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var target = new GuestTarget(Guid.NewGuid(), "admin");
            var reply = ToolReply.Normalize(await GuestSessions.ExecuteCheckedAsync(target,
                id => Task.FromResult(ApiResponse<VmState>.Ok(id == target.VmId ? state : VmState.Unknown)),
                () => throw new AssertFailedException(), "text", default));
            Assert.IsTrue(reply.IsError == true);
            var result = reply.StructuredContent!.Value;
            var error = result.GetProperty("error");
            Assert.AreEqual("InvalidState", error.GetProperty("kind").GetString());
            Assert.AreEqual(state.ToString(), result.GetProperty("data").GetProperty("powerState").GetString());
            string expected = L.Format("Guest_VmNotRunning", VmTools.FormatVmState(state));
            Assert.AreEqual(expected, error.GetProperty("message").GetString());
            Assert.AreEqual(expected, error.GetProperty("detail").GetString());
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    }

    [TestMethod]
    [DataRow(VmState.PoweredOff)]
    [DataRow(VmState.Running)]
    [DataRow(VmState.Unknown)]
    public async Task ChannelFailureRechecksPowerAndPreservesUnconfirmedFailures(VmState after)
    {
        int probes = 0;
        var reply = ToolReply.Normalize(await ToolReply.Run(() => GuestSessions.ExecuteCheckedAsync(
            new(Guid.NewGuid(), "admin"),
            _ => Task.FromResult(ApiResponse<VmState>.Ok(++probes == 1 ? VmState.Running : after)),
            () => throw new InvalidOperationException(L.Get("Guest_Failed")), "text", default)));
        Assert.AreEqual(2, probes);
        var error = reply.StructuredContent!.Value.GetProperty("error");
        Assert.AreEqual("InvalidState", error.GetProperty("kind").GetString());
        Assert.AreEqual(after == VmState.PoweredOff ? L.Format("Guest_VmNotRunning", VmTools.FormatVmState(after))
            : L.Get("Guest_Failed"), error.GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task NestedGuestFailureDoesNotUseTheLocalHostsPowerState()
    {
        int probes = 0;
        var target = new GuestTarget(Guid.NewGuid(), "admin", Guid.NewGuid());
        var reply = ToolReply.Normalize(await ToolReply.Run(() => GuestSessions.ExecuteCheckedAsync(target,
            _ => { probes++; return Task.FromResult(ApiResponse<VmState>.Ok(VmState.PoweredOff)); },
            () => throw new InvalidOperationException(L.Get("Guest_Failed")), "text", default)));
        Assert.AreEqual(0, probes);
        Assert.AreEqual(L.Get("Guest_Failed"), reply.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString());
    }

    [TestMethod]
    public async Task ScriptsAndCredentialsStayOffCommandLineAndOutOfReceipts()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var journal = new InvocationJournal(Path.Combine(root, "requests"));
            string script = Guid.NewGuid().ToString("N");
            var info = GuestSessions.StartInfo();
            Assert.IsTrue(info.RedirectStandardInput && info.RedirectStandardError && info.RedirectStandardOutput);
            Assert.IsFalse(info.ArgumentList.Any(arg => arg.Contains(script)));
            await journal.RunAsync("key", "vm_guest_exec", McpJson.Element(new { script }),
                () => Task.FromResult(ToolReply.Result(new { exitCode = 0 })));
            string record = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "requests")).Single());
            Assert.IsFalse(record.Contains(script));
            StringAssert.Contains(record, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(script))));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task NestedTargetsBothRequireWriteAccess()
    {
        var id = Guid.NewGuid();
        var scope = new VmScopeGuard(null, writeRules: [id.ToString()]);
        using var query = new VmQueryService();
        var sessions = new GuestSessions(new GuestCredentials(), scope, query);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.DemandAsync(new(id, "admin", Guid.NewGuid()), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.DemandAsync(new(Guid.NewGuid(), "admin", id), default));
    }
}
