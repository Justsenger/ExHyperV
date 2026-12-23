using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestExecutionTests
{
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
        var sessions = new GuestSessions(new GuestCredentials(), scope);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.DemandAsync(new(id, "admin", Guid.NewGuid()), default));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => sessions.DemandAsync(new(Guid.NewGuid(), "admin", id), default));
    }
}
