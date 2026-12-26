using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestFileTests
{
    [TestMethod]
    public void PullCanCommitWhileDestinationIsPinnedAgainstRename()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var folder = LocalFilePaths.OpenIsoSource(root, [root], destinationDirectory: true);
            string temp = Path.Combine(folder.Path, "file.partial");
            string path = Path.Combine(folder.Path, "file.txt");
            File.WriteAllText(temp, "verified");
            Assert.Throws<IOException>(() => Directory.Move(root, root + "-moved"));
            File.Move(temp, path, false);
            Assert.AreEqual("verified", File.ReadAllText(path));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public void AggregateLimitAndUntrustedRelativePathsAreCheckedBeforeCopy()
    {
        var root = new GuestFiles.Entry("", true, 0);
        var large = new GuestFiles.Entry("large", false, GuestFiles.MaxBytes);
        Assert.AreEqual(2, GuestFiles.Validate([root, large]).Length);
        Assert.Throws<GuestFileException>(() => GuestFiles.Validate([root, large, new("extra", false, 1)]));
        foreach (string name in new[] { @"..\file", "a/b", @"C:\file", @"dir\..\file", "file:stream", "x." })
            Assert.Throws<GuestFileException>(() => GuestFiles.Validate([root, new(name, false, 1)]));
        Assert.Throws<GuestFileException>(() => GuestFiles.Validate([root, large, new("LARGE", false, 0)]));
    }
}
