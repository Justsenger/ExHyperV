using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostPcieHardwareRestrictionsTests
{
    private const string RootNode = @"HTREE\ROOT\0";
    private const string AcpiRoot = @"ACPI\PNP0A08\0";
    private const string RootPort = @"PCI\VEN_8086&DEV_9A09\3&11583659&0&30";
    private const string Endpoint = @"PCI\VEN_10DE&DEV_1F15\4&1A2B3C&0&0030";

    [TestMethod]
    public void ResolveHardwareRestrictions_AllowsWhenRootBusGrantsNativePciExpressControl()
    {
        var map = BuildTree(nativeControl: true);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void ResolveHardwareRestrictions_BlocksWhenRootBusDeniesNativePciExpressControl()
    {
        var map = BuildTree(nativeControl: false);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        CollectionAssert.AreEqual(new[] { PcieHardwareRestriction.NoNativePciExpressControl }, result.ToArray());
    }

    [TestMethod]
    public void ResolveHardwareRestrictions_BlocksWhenCompleteParentChainHasNoNativePciExpressControlProperty()
    {
        var map = BuildTree(nativeControl: null);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        CollectionAssert.AreEqual(new[] { PcieHardwareRestriction.NoNativePciExpressControl }, result.ToArray());
    }

    [TestMethod]
    public void ResolveHardwareRestrictions_DoesNotFalsePositiveWhenParentChainIsIncomplete()
    {
        var map = new Dictionary<string, PciDeviceInfo>(StringComparer.OrdinalIgnoreCase)
        {
            [Endpoint] = new PciDeviceInfo { InstanceId = Endpoint, ParentInstanceId = RootPort, IsPresent = false },
        };
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void ResolveHardwareRestrictions_BlocksWhenDeviceRequiresReservedMemoryRegion()
    {
        var map = BuildTree(nativeControl: true, rmrr: true);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        CollectionAssert.AreEqual(new[] { PcieHardwareRestriction.RequiresReservedMemoryRegion }, result.ToArray());
    }

    [TestMethod]
    public void ResolveHardwareRestrictions_CombinesNativeControlAndRmrrRestrictions()
    {
        var map = BuildTree(nativeControl: false, rmrr: true);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        CollectionAssert.AreEqual(
            new[] { PcieHardwareRestriction.NoNativePciExpressControl, PcieHardwareRestriction.RequiresReservedMemoryRegion },
            result.ToArray());
    }

    [TestMethod]
    [DataRow("pci", null, true)]
    [DataRow("vendor_bridge", 6u, true)]
    [DataRow("vendor_bridge", 8u, true)]
    [DataRow("vendor_bridge", 10u, true)]
    [DataRow("vendor_bridge", 14u, true)]
    [DataRow("nvlddmkm", 2u, false)]
    [DataRow("igfxn", 4u, false)]
    [DataRow("nhi", 0u, false)]
    [DataRow("", null, false)]
    public void IsPciBridgeOrPort_FiltersPciServiceAndBridgeDeviceTypes(string service, uint? deviceType, bool expected)
    {
        var dev = new PciDeviceInfo { InstanceId = Endpoint, Service = service, PciDeviceType = deviceType };
        Assert.AreEqual(expected, HostPcieService.IsPciBridgeOrPort(dev));
    }

    [TestMethod]
    [DataRow(0u, 12u, true)]
    [DataRow(1u, 12u, true)]
    [DataRow(5u, 12u, true)]
    [DataRow(0u, 3u, false)]
    [DataRow(2u, 3u, false)]
    [DataRow(3u, 12u, false)]
    [DataRow(4u, 2u, false)]
    public void ResolveHardwareRestrictions_EnforcesStandardPciExpressExceptDisplayClass(uint deviceType, uint baseClass, bool expectBlocked)
    {
        var map = BuildTree(nativeControl: true, rmrr: false, deviceType: deviceType, baseClass: baseClass);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        Assert.AreEqual(expectBlocked, result.Contains(PcieHardwareRestriction.NotPciExpress));
    }

    [TestMethod]
    [DataRow(1u, true)]
    [DataRow(2u, false)]
    [DataRow(3u, false)]
    [DataRow(4u, false)]
    [DataRow(7u, false)]
    [DataRow(0u, false)]
    [DataRow(null, false)]
    public void ResolveHardwareRestrictions_BlocksLegacyIntxOnlyDevices(uint? interruptSupport, bool expectBlocked)
    {
        var map = BuildTree(nativeControl: true, rmrr: false, deviceType: 2u, interruptSupport: interruptSupport);
        var result = HostPcieService.ResolveHardwareRestrictions(Endpoint, map);
        Assert.AreEqual(expectBlocked, result.Contains(PcieHardwareRestriction.NoMessageSignaledInterrupt));
    }

    private static Dictionary<string, PciDeviceInfo> BuildTree(
        bool? nativeControl,
        bool? rmrr = false,
        uint? deviceType = 2u,
        uint? baseClass = 3u,
        uint? interruptSupport = 3u) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            [RootNode] = new PciDeviceInfo { InstanceId = RootNode, ParentInstanceId = "", IsPresent = true },
            [AcpiRoot] = new PciDeviceInfo { InstanceId = AcpiRoot, ParentInstanceId = RootNode, IsPresent = true, NativePciExpressControl = nativeControl },
            [RootPort] = new PciDeviceInfo { InstanceId = RootPort, ParentInstanceId = AcpiRoot, IsPresent = true },
            [Endpoint] = new PciDeviceInfo
            {
                InstanceId = Endpoint,
                ParentInstanceId = RootPort,
                IsPresent = true,
                RequiresReservedMemoryRegion = rmrr,
                PciDeviceType = deviceType,
                PciBaseClass = baseClass,
                PciInterruptSupport = interruptSupport
            },
        };
}
