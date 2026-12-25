using ExHyperV.Tools;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmCreationBootTests
{
    [TestMethod]
    public async Task BootOrderDistinguishesMissingSettingsFromQueryFailure()
    {
        var vm = Guid.NewGuid();
        using (WmiApi.UseQuerySource((_, _) => new()))
        {
            var missing = await VmBootService.GetBootOrderAsync(vm);
            Assert.AreEqual(ApiErrorKind.NotFound, missing.ErrorKind);
            Assert.IsNull(missing.Data);
        }

        using var fault = WmiApi.UseQuerySource((_, _) =>
            new(new ApiFailure(ApiErrorKind.AccessDenied, 5, ApiErrorSource.Wmi, "denied")));
        var failed = await VmBootService.GetBootOrderAsync(vm);
        Assert.AreEqual(ApiErrorKind.AccessDenied, failed.ErrorKind);
        Assert.AreEqual(ApiErrorSource.Wmi, failed.ErrorSource);
        Assert.AreEqual(5, failed.Code);
        Assert.IsNull(failed.Data);
    }

    [TestMethod]
    public void SystemDiskPrecedesPxeAndPreservesOtherSources()
    {
        var network = new BootOrderItem { Kind = BootDeviceKind.Network };
        var dvd = new BootOrderItem { Kind = BootDeviceKind.OpticalDrive };
        var disk = new BootOrderItem { Kind = BootDeviceKind.HardDisk, Description = "system.vhdx" };
        List<BootOrderItem> order = [network, dvd, disk];
        Assert.IsTrue(VmBootService.PrioritizeBootMedia(order, false, true));
        CollectionAssert.AreEqual(new[] { disk, network, dvd }, order);
        Assert.IsFalse(VmBootService.PrioritizeBootMedia(order, false, true));
    }

    [TestMethod]
    public void InstallationMediaThenDiskBeforeNetwork()
    {
        var dvd = VmBootService.CreateGen1(1);
        dvd.Description = "Setup.ISO";
        var disk = VmBootService.CreateGen1(2);
        var network = VmBootService.CreateGen1(3);
        List<BootOrderItem> order = [network, disk, dvd];
        Assert.IsTrue(VmBootService.PrioritizeBootMedia(order, true, true));
        CollectionAssert.AreEqual(new[] { dvd, disk, network }, order);
        Assert.IsFalse(VmBootService.PrioritizeBootMedia(order, true, true));
    }

    [TestMethod]
    public void IsoOnlyOperationDoesNotReorderOtherDevices()
    {
        var dvd = new BootOrderItem { Kind = BootDeviceKind.OpticalDrive, Description = "setup.iso" };
        var disk = new BootOrderItem { Kind = BootDeviceKind.HardDisk };
        var network = new BootOrderItem { Kind = BootDeviceKind.Network };
        List<BootOrderItem> order = [network, disk, dvd];
        Assert.IsTrue(VmBootService.PrioritizeBootMedia(order, true, false));
        CollectionAssert.AreEqual(new[] { dvd, network, disk }, order);
        Assert.IsFalse(VmBootService.PrioritizeBootMedia([network], true, true));
        Assert.IsFalse(VmBootService.PrioritizeBootMedia([], false, true));
    }
}
