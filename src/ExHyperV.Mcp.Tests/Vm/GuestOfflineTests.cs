using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class GuestOfflineTests
{
    [TestMethod]
    public void OnlyVolumeGuidRootsCanBecomeOfflineServicingTargets()
    {
        string path = @"\\?\Volume{" + Guid.NewGuid() + @"}\";
        Assert.IsTrue(OfflineWindows.ValidVolume(path));
        foreach (var invalid in new[] { path + "..", @"C:\", @"\\server\folder", "DISM_ONLINE_IMAGE", path + "Windows" })
            Assert.IsFalse(OfflineWindows.ValidVolume(invalid));
    }
}
