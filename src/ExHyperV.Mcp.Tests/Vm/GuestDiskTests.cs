using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestDiskTests
{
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
