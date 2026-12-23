using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestFileTests
{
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
