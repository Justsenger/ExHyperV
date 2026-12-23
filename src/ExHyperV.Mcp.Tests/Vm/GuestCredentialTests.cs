using System.Text;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestCredentialTests
{
    [TestMethod]
    public async Task OnlyNamesAreReturnedAndNoSecretsPersistInReceiptsOrErrors()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var journal = new InvocationJournal(Path.Combine(root, "requests"));
            string path = Path.Combine(root, "credentials");
            var store = new GuestCredentials(path);
            var tools = new GuestCredentialTools(store);
            string secret = Guid.NewGuid().ToString("N");
            var result = await journal.RunAsync("key", "guest_credential_set", McpJson.Element(new { password = secret }),
                () => tools.Set("test", secret));
            Assert.AreEqual(false, result.IsError);
            Assert.AreEqual(secret, (await store.ReadAsync("ADMIN", default)).GetProperty("password").GetString());
            StringAssert.Contains((await tools.List()).StructuredContent.ToString()!, "admin");
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
                Assert.IsFalse(Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(secret));
            Assert.IsFalse(result.StructuredContent.ToString()!.Contains(secret));
            File.WriteAllText(Directory.GetFiles(path).Single(), secret);
            var ex = await Assert.ThrowsAsync<CredentialUnavailableException>(() => store.ReadAsync("admin", default));
            Assert.IsFalse(ex.ToString().Contains(secret));
            var failure = ToolReply.Normalize(await tools.Set("test", secret, "../" + secret));
            StringAssert.Contains(failure.StructuredContent.ToString()!, "CredentialUnavailable");
            Assert.IsFalse(failure.StructuredContent.ToString()!.Contains(secret));
            await tools.Remove();
            Assert.IsEmpty(Directory.GetFiles(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void CredentialToolsRespectAccessAndProfile()
    {
        var launch = McpLaunchOptions.Parse(["--toolsets", "guest"]);
        Assert.IsTrue(launch.Definitions.Any(d => d.Name == "guest_credential_list"));
        Assert.IsFalse(launch.Definitions.Any(d => d.Name == "guest_credential_set"));
        var profile = McpLaunchOptions.Parse(["--access", "manage", "--profile", "computer-use"]);
        Assert.IsFalse(profile.Definitions.Any(d => ToolRegistry.Group(d.Name) == "guest"));
    }
}
