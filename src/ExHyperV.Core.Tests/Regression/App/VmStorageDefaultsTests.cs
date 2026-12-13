using ExHyperV.App.Backend;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmStorageDefaultsTests
{
    [TestMethod]
    [DataRow(VmCreateService.DefaultVmDirectory, VmCreateService.DefaultDiskDirectory)]
    [DataRow(@"c:/ProgramData/Microsoft/Windows/HYPER-V/", null)]
    [DataRow(null, null)]
    public void UsesAppFolderForWindowsDefaults(string? vm, string? disk)
        => Assert.AreEqual(@"C:\Hyper-V", VmStorageDefaults.Resolve(vm, disk));

    [TestMethod]
    [DataRow(@"D:\Hyper-V", @"D:\Hyper-V")]
    [DataRow(@"D:\VMs", @"E:\Disks")]
    [DataRow(@"\\server\share\VMs", @"\\server\share\VMs")]
    [DataRow(VmCreateService.DefaultVmDirectory, @"c:\programdata\Microsoft\Windows\Hyper-V\")]
    public void PreservesExplicitRoot(string vm, string disk)
        => Assert.AreEqual(vm, VmStorageDefaults.Resolve(vm, disk));
}
