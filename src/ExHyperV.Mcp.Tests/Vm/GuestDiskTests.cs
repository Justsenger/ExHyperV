using System.Globalization;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestDiskTests
{
    [TestMethod]
    [DataRow("en-US")]
    [DataRow("zh-CN")]
    public async Task InspectAndAttachReportTheVhdRootOptionOnly(string culture)
    {
        string root = TestStorage.CreatePath();
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            string allowed = Path.Combine(root, "Allowed");
            string path = Path.Combine(root, "AllowedOther", "a.vhdx");
            var launch = McpLaunchOptions.Parse(["--allowed-vhd-paths", allowed]);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            using var journal = new InvocationJournal(Path.Combine(root, "requests"));
            var scope = new VmScopeGuard(null);
            var disks = new GuestDisks(launch, journal, scope, static () => { });
            var catalog = new ApiCatalog();
            var objects = new ApiObjects();
            var execution = new ApiExecution(catalog, objects, new ApiCodec(catalog, objects), NullLogger<ApiExecution>.Instance);
            var tools = new GuestDiskTools(disks, scope, execution);
            try
            {
                var reply = ToolReply.Normalize(await tools.Inspect(path));
                Assert.IsTrue(reply.IsError == true);
                var error = reply.StructuredContent!.Value.GetProperty("error");
                Assert.AreEqual("AccessDenied", error.GetProperty("kind").GetString());
                var attach = Assert.Throws<UnauthorizedAccessException>(() => disks.PathForWrite(path));
                foreach (string message in new[] { error.GetProperty("message").GetString()!, error.GetProperty("detail").GetString()!, attach.Message })
                {
                    StringAssert.Contains(message, "--allowed-vhd-paths");
                    Assert.IsFalse(message.Contains("--allowed-iso-paths", StringComparison.Ordinal));
                }
                var iso = Assert.Throws<UnauthorizedAccessException>(() => LocalFilePaths.ValidateIsoSource(path, [allowed]));
                StringAssert.Contains(iso.Message, "--allowed-iso-paths");
                Assert.IsFalse(iso.Message.Contains("--allowed-vhd-paths", StringComparison.Ordinal));
            }
            finally { await execution.StopAsync(CancellationToken.None); }
        }
        finally
        {
            CultureInfo.CurrentUICulture = previous;
            TestStorage.Delete(root);
        }
    }

    [TestMethod]
    public void RegisteredCheckpointOutsideRootsCanReferenceManagedAncestor()
    {
        const string target = @"C:\LabRun\child.vhdx";
        const string external = @"D:\Other\checkpoint.avhdx";
        const string middle = @"D:\Other\guest.vhdx";
        static string Key(string file) => file == "alias" ? "leaf" : file;
        Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.DemandNoRegisteredReference(target, "leaf",
            [external], Key, file => file == external ? middle : "alias", default));
        Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.DemandNoRegisteredReference(target, "leaf",
            [external], Key, _ => external, default));
        GuestDisks.DemandNoRegisteredReference(target, "leaf", [external, middle], Key,
            file => file == external ? middle : null, default);
    }

    [TestMethod]
    public async Task DeleteRequiresDurableMatchingLeafAndAllowedRoot()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string child = Path.Combine(root, "LabRun-child.vhdx");
            string parent = Path.Combine(root, "LabRun-parent.vhdx");
            File.WriteAllText(child, "child");
            var ownership = new DiskOwnership(child, "leaf", parent, "base");
            string store = Path.Combine(root, "requests");
            using (var journal = new InvocationJournal(store))
                await journal.RunAsync("key", "vhd_create_differencing", McpJson.Element(new { child }),
                    () => Task.FromResult(ToolReply.Result(new { ownership })));
            using var reopened = new InvocationJournal(store);
            var receipts = reopened.DiskReceipts();
            GuestDisks.DemandOwned(receipts, child, "leaf", "base");
            Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.DemandOwned(receipts, child, "other", "base"));
            Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.DemandOwned([..receipts, new(parent, "base", "root", "rootId")],
                parent, "base", "rootId"));
            Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.AuthorizedPath(child, null));
            Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.AuthorizedPath(child, [root + "2"]));
            Assert.Throws<UnauthorizedAccessException>(() => GuestDisks.AuthorizedPath(Path.Combine(root, "..", "outside.vhdx"), [root]));
            Assert.AreEqual("child", File.ReadAllText(child));
        }
        finally { Directory.Delete(root, true); }
    }
}
