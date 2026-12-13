using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class HostPcieIncludedDevicesTests
{
    [TestMethod]
    [DataRow("Sound", "Controller", true)]
    [DataRow("AudioEndpoint", "Speakers", true)]
    [DataRow(" media ", "High Definition AUDIO", true)]
    [DataRow("Media", "高清音频设备", true)]
    [DataRow("Media", "Video Capture", false)]
    [DataRow("USB", "USB Audio", false)]
    [DataRow("", "音频", false)]
    public void AudioClassificationUsesNameOnlyForMedia(string classType, string name, bool expected)
        => Assert.AreEqual(expected, PcieIncludedDevice.IsAudio(classType, name));

    [TestMethod]
    public void ResolveIncludedDevices_FiltersNoiseOrdersByPriorityAndStopsAtNestedPci()
    {
        const string root = @"PCI\VEN_17CB&DEV_0308&SUBSYS_030817CB&REV_00\4&2F7DE55&0&0000";
        const string usbNode = @"{3A4D657C-0A42-4501-9627-BA1B76FFC39D}\QCUDE\5&1A16EC31&0&00";
        const string hubNode = @"USB\ROOT_HUB30\6&1FCCB147&0&0";
        const string qmuxNode = @"{B82F6C5F-E258-49B8-B4EA-84E1BB830B50}\QCQMUX\5&1A16EC31&0&01";
        const string netNode = @"{05C9354C-AFD7-40BE-8B68-323EC7FFF97D}\QCMBB\6&322C07EE&0&02";
        const string nestedPci = @"PCI\VEN_8086&DEV_125C\5&9999&0&0000";
        const string nestedPcip = @"PCIP\VEN_8086&DEV_125D\5&999A&0&0000";

        var childrenByParent = new Dictionary<string, List<PciDeviceInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            [root] =
            [
                new PciDeviceInfo { InstanceId = usbNode, FriendlyName = "Qualcomm UDE Device SDX62", Class = "USB", IsPresent = true },
                new PciDeviceInfo { InstanceId = qmuxNode, FriendlyName = "Qualcomm QMUX Interconnect", Class = "System", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"SWD\FIRMWARE\1", FriendlyName = "Qualcomm Mobile Broadband Update Device", Class = "Firmware", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"BTH\OFFLINE\1", FriendlyName = "Offline Bluetooth", Class = "Bluetooth", IsPresent = false },
                new PciDeviceInfo { InstanceId = nestedPci, FriendlyName = "Nested NIC", Class = "Net", IsPresent = true },
                new PciDeviceInfo { InstanceId = nestedPcip, FriendlyName = "Dismounted Nested NIC", Class = "Net", IsPresent = true },
            ],
            [usbNode] =
            [
                new PciDeviceInfo { InstanceId = hubNode, FriendlyName = "USB Root Hub (USB 3.0)", Class = "USB", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"SWD\QCOM\ALIAS", FriendlyName = "Qualcomm UDE Software Alias", Class = "USB", IsPresent = true },
            ],
            [hubNode] =
            [
                new PciDeviceInfo { InstanceId = @"USB\VID_046D&PID_C52B\7&100&0&1", FriendlyName = "USB Receiver", Class = "HIDClass", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"USBSTOR\DISK&VEN_SANDISK\1", FriendlyName = "SanDisk USB Drive", Class = "DiskDrive", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"WPD\PHONE\1", FriendlyName = "MTP Phone", Class = "WPD", IsPresent = true },
            ],
            [qmuxNode] =
            [
                new PciDeviceInfo { InstanceId = netNode, FriendlyName = "Surface 5G Mobile Broadband", Class = "Net", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"QCOM\GNSS\1", FriendlyName = "Qualcomm(R) Location", Class = "System", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"SWD\SMS\1", FriendlyName = "Windows.Devices.Sms.SmsDevice", Class = "SoftwareDevice", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"SWD\COMP\1", FriendlyName = "QCOM Component", Class = "SoftwareComponent", IsPresent = true },
            ],
            [netNode] =
            [
                new PciDeviceInfo { InstanceId = @"SWD\SMS\2", FriendlyName = "Uicc Iso", Class = "SoftwareDevice", IsPresent = true },
            ],
            [nestedPci] =
            [
                new PciDeviceInfo { InstanceId = @"BTH\DOWNSTREAM\1", FriendlyName = "Downstream Bluetooth", Class = "Bluetooth", IsPresent = true },
            ],
            [nestedPcip] =
            [
                new PciDeviceInfo { InstanceId = @"NET\DOWNSTREAM\2", FriendlyName = "Downstream NIC", Class = "Net", IsPresent = true },
            ],
        };

        var result = HostPcieService.ResolveIncludedDevices(root, "System", childrenByParent);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual("Surface 5G Mobile Broadband", result[0].Name);
        Assert.AreEqual("Net", result[0].ClassType);
        Assert.AreEqual("Qualcomm UDE Device SDX62", result[1].Name);
        Assert.AreEqual("USB", result[1].ClassType);
    }

    [TestMethod]
    public void ResolveIncludedDevices_SupportsMultifunctionMultiportSerialAndDirectMfChildren()
    {
        const string serialRoot = @"PCI\VEN_1393&DEV_1180\4&1000&0&0000";
        const string comboRoot = @"PCI\VEN_9710&DEV_9912\4&2000&0&0000";
        const string customRoot = @"PCI\VEN_1234&DEV_5678\4&3000&0&0000";

        var childrenByParent = new Dictionary<string, List<PciDeviceInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            [serialRoot] =
            [
                new PciDeviceInfo { InstanceId = @"MXUPORT\PORT0\1", FriendlyName = "PCIe Serial Port", Class = "Ports", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"MXUPORT\PORT1\2", FriendlyName = "PCIe Serial Port", Class = "Ports", IsPresent = true },
            ],
            [comboRoot] =
            [
                new PciDeviceInfo { InstanceId = @"MF\CHILD0\1", FriendlyName = "COM3", Class = "Ports", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"MF\CHILD1\2", FriendlyName = "Hardware Crypto Engine", Class = "SecurityDevices", IsPresent = true },
            ],
            [customRoot] =
            [
                new PciDeviceInfo { InstanceId = @"MF\VENDOR_NET\1", FriendlyName = "", SystemName = "", BusReportedDescription = "Embedded NIC", Class = "Net", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"MF\VENDOR_MODEM\2", FriendlyName = "", SystemName = "Fallback Modem", Class = "Modem", IsPresent = true },
            ],
        };

        // 同名不同 InstanceId 的多口卡必须保留全部真实实例，不得吞成 1 条。
        var serialResult = HostPcieService.ResolveIncludedDevices(serialRoot, "MultiportSerial", childrenByParent);
        Assert.AreEqual(2, serialResult.Count);
        Assert.AreEqual("PCIe Serial Port", serialResult[0].Name);
        Assert.AreEqual("PCIe Serial Port", serialResult[1].Name);

        // Multifunction 父类与 SecurityDevices 硬件子功能均应保留。
        var comboResult = HostPcieService.ResolveIncludedDevices(comboRoot, "Multifunction", childrenByParent);
        Assert.AreEqual(2, comboResult.Count);
        Assert.AreEqual("Ports", comboResult[0].ClassType);
        Assert.AreEqual("SecurityDevices", comboResult[1].ClassType);

        // 厂商自定义父类只要存在在位 MF\ 直属子节点即视为复合设备，并依次回退名称。
        var customResult = HostPcieService.ResolveIncludedDevices(customRoot, "VendorCompositeBus", childrenByParent);
        Assert.AreEqual(2, customResult.Count);
        Assert.AreEqual("Embedded NIC", customResult[0].Name);
        Assert.AreEqual("Fallback Modem", customResult[1].Name);
    }

    [TestMethod]
    public void ResolveIncludedDevices_ExcludesPlainStorageUsbAndStopsAtPeripheralSoftwareAndAcpiBoundaries()
    {
        const string nvmeRoot = @"PCI\VEN_15B7&DEV_500B\4&3606B996&0&0000";
        const string xhciRoot = @"PCI\VEN_8086&DEV_51ED\3&11583659&0&A0";
        const string hdaRoot = @"PCI\VEN_10DE&DEV_228E\4&1198AA0&0&0108";
        const string codecNode = @"HDAUDIO\FUNC_01&VEN_10DE\5&100&0&0001";
        const string lpcRoot = @"PCI\VEN_8086&DEV_5182\3&11583659&0&F8";
        const string acpiNode = @"ACPI\PNP0303\4&200&0";
        const string dismountedRoot = @"PCI\VEN_17CB&DEV_0308\4&OFFLINE&0&0000";
        const string btRoot = @"PCI\VEN_1999&DEV_0001\4&BT&0&0000";
        const string btCtrl = @"VENDOR\BTCTRL\1";

        var childrenByParent = new Dictionary<string, List<PciDeviceInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            [nvmeRoot] =
            [
                new PciDeviceInfo { InstanceId = @"SCSI\DISK&VEN_NVME\1", FriendlyName = "WD SN530", Class = "DiskDrive", IsPresent = true },
            ],
            [xhciRoot] =
            [
                new PciDeviceInfo { InstanceId = @"USB\ROOT_HUB30\4&10&0&0", FriendlyName = "USB Root Hub", Class = "USB", IsPresent = true },
            ],
            [hdaRoot] =
            [
                new PciDeviceInfo { InstanceId = codecNode, FriendlyName = "NVIDIA High Definition Audio", Class = "Media", IsPresent = true },
            ],
            [codecNode] =
            [
                new PciDeviceInfo { InstanceId = @"SWD\MMDEVAPI\{0.0.0.00000000}", FriendlyName = "Speaker", Class = "AudioEndpoint", IsPresent = true },
            ],
            [lpcRoot] =
            [
                new PciDeviceInfo { InstanceId = acpiNode, FriendlyName = "Standard PS/2 Keyboard", Class = "Keyboard", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"ISAPNP\READDATAPORT\0", FriendlyName = "Legacy ISA Port", Class = "Ports", IsPresent = true },
            ],
            [acpiNode] =
            [
                new PciDeviceInfo { InstanceId = @"HID\DOWNSTREAM\1", FriendlyName = "Leaked HID", Class = "HIDClass", IsPresent = true },
            ],
            [btRoot] =
            [
                new PciDeviceInfo { InstanceId = btCtrl, FriendlyName = "Embedded Bluetooth", Class = "Bluetooth", IsPresent = true },
            ],
            [btCtrl] =
            [
                new PciDeviceInfo { InstanceId = @"BTHENUM\DEV_AABBCC\1", FriendlyName = "Paired Headset", Class = "Media", IsPresent = true },
            ],
            [dismountedRoot] =
            [
                new PciDeviceInfo { InstanceId = @"MF\PORT0\1", FriendlyName = "Phantom Port", Class = "Ports", IsPresent = false },
            ],
        };

        Assert.AreEqual(0, HostPcieService.ResolveIncludedDevices(nvmeRoot, "SCSIAdapter", childrenByParent).Count);
        Assert.AreEqual(0, HostPcieService.ResolveIncludedDevices(xhciRoot, "USB", childrenByParent).Count);

        var hdaResult = HostPcieService.ResolveIncludedDevices(hdaRoot, "System", childrenByParent);
        Assert.AreEqual(1, hdaResult.Count);
        Assert.AreEqual("NVIDIA High Definition Audio", hdaResult[0].Name);

        Assert.AreEqual(0, HostPcieService.ResolveIncludedDevices(lpcRoot, "System", childrenByParent).Count);

        var btResult = HostPcieService.ResolveIncludedDevices(btRoot, "System", childrenByParent);
        Assert.AreEqual(1, btResult.Count);
        Assert.AreEqual("Embedded Bluetooth", btResult[0].Name);

        // 卸除/分配后子设备均为非在位 phantom，直接返回空列表（UI 隐藏该栏）。
        Assert.AreEqual(0, HostPcieService.ResolveIncludedDevices(dismountedRoot, "System", childrenByParent).Count);
    }

    [TestMethod]
    public void ResolveIncludedDevices_DoesNotLetStoppedNoiseStarveBudgetAndStopsBelowPorts()
    {
        const string root = @"PCI\VEN_1393&DEV_1180\4&BUDGET&0&0000";
        const string portNode = @"MXUPORT\PORT0\1";

        var rootChildren = new List<PciDeviceInfo>();
        for (int i = 0; i < 300; i++)
        {
            rootChildren.Add(new PciDeviceInfo
            {
                InstanceId = $@"SWD\NOISE\{i}",
                FriendlyName = $"Software Noise {i}",
                Class = "SoftwareDevice",
                IsPresent = true,
            });
        }
        rootChildren.Add(new PciDeviceInfo { InstanceId = portNode, FriendlyName = "COM3", Class = "Ports", IsPresent = true });
        rootChildren.Add(new PciDeviceInfo { InstanceId = @"SERENUM\PNP0F0C\1", FriendlyName = "Direct Serial Mouse", Class = "Mouse", IsPresent = true });
        rootChildren.Add(new PciDeviceInfo { InstanceId = @"LPTENUM\MICROSOFTRAWPORT\1", FriendlyName = "Parallel Printer", Class = "Printer", IsPresent = true });

        var childrenByParent = new Dictionary<string, List<PciDeviceInfo>>(StringComparer.OrdinalIgnoreCase)
        {
            [root] = rootChildren,
            [portNode] =
            [
                new PciDeviceInfo { InstanceId = @"SERENUM\PNP0F01\2", FriendlyName = "Serial Mouse", Class = "Mouse", IsPresent = true },
                new PciDeviceInfo { InstanceId = @"VENDOR\SERIAL_PERIPH\3", FriendlyName = "Attached Scanner", Class = "HIDClass", IsPresent = true },
            ],
        };

        var result = HostPcieService.ResolveIncludedDevices(root, "MultiportSerial", childrenByParent);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("COM3", result[0].Name);
        Assert.AreEqual("Ports", result[0].ClassType);
    }

    [TestMethod]
    public void ResolveControllerDiskNumbers_EnforcesDownwardChildrenAndRejectsUnverifiableParentChains()
    {
        const string nvmeCtrl = @"PCI\VEN_144D&DEV_A80A\4&NVME&0&0000";
        const string sataCtrl = @"PCI\VEN_8086&DEV_A382\4&SATA&0&0000";
        const string gpuCtrl = @"PCI\VEN_10DE&DEV_2684\4&GPU&0&0000";
        const string lunBus = @"SCSI\BUS&TARGET0\5&1";
        const string nvmeDisk = @"SCSI\DISK&VEN_NVME&PROD_SYS\5&2";
        const string sataDisk = @"SCSI\DISK&VEN_SATA&PROD_DATA\5&3";
        const string orphanDisk = @"SCSI\DISK&VEN_UNKNOWN&PROD_MYSTERY\5&4";

        // 1. Downward DEVPKEY_Device_Children discovers multi-hop child disk even when GetDeviceParent returns empty.
        var children = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [nvmeCtrl] = [lunBus],
            [lunBus] = [nvmeDisk],
            [nvmeDisk] = [],
            [sataCtrl] = [sataDisk],
            [sataDisk] = [],
            [gpuCtrl] = [],
        };
        bool TryChildren(string id, out IReadOnlyList<string> list)
        {
            if (children.TryGetValue(id, out list!)) return true;
            list = [];
            return false;
        }

        var downwardResolved = HostPcieService.ResolveControllerDiskNumbers(
            [nvmeCtrl, sataCtrl, gpuCtrl],
            [(0, nvmeDisk), (1, sataDisk)],
            pnp => pnp == sataDisk ? sataCtrl : string.Empty,
            TryChildren,
            id => id != gpuCtrl);

        Assert.IsTrue(downwardResolved[nvmeCtrl].HasData);
        CollectionAssert.AreEquivalent(new[] { 0 }, downwardResolved[nvmeCtrl].Data!.ToArray());
        Assert.IsTrue(downwardResolved[sataCtrl].HasData);
        CollectionAssert.AreEquivalent(new[] { 1 }, downwardResolved[sataCtrl].Data!.ToArray());
        Assert.IsTrue(downwardResolved[gpuCtrl].HasData);
        Assert.AreEqual(0, downwardResolved[gpuCtrl].Data!.Count);

        // 2. When an unattached disk has an empty/unverifiable parent chain, storage controllers fail closed while non-storage devices stay verifiable.
        var unknownParentResolved = HostPcieService.ResolveControllerDiskNumbers(
            [sataCtrl, gpuCtrl],
            [(1, sataDisk), (2, orphanDisk)],
            pnp => pnp == sataDisk ? sataCtrl : string.Empty,
            TryChildren,
            id => HostPcieService.IsStorageOrUnknownControllerClass(id == gpuCtrl ? "Display" : "SCSIAdapter"));

        Assert.IsFalse(unknownParentResolved[sataCtrl].Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, unknownParentResolved[sataCtrl].ErrorKind);
        Assert.IsTrue(unknownParentResolved[gpuCtrl].HasData);
        Assert.AreEqual(0, unknownParentResolved[gpuCtrl].Data!.Count);

        // 3. When downward DEVPKEY_Device_Children enumeration itself fails, the controller must fail closed instead of returning empty disks.
        var failedChildrenResolved = HostPcieService.ResolveControllerDiskNumbers(
            [nvmeCtrl],
            [(0, nvmeDisk)],
            _ => string.Empty,
            (string _, out IReadOnlyList<string> list) => { list = []; return false; },
            _ => true);

        Assert.IsFalse(failedChildrenResolved[nvmeCtrl].Success);
        Assert.AreEqual(ApiErrorKind.InvalidState, failedChildrenResolved[nvmeCtrl].ErrorKind);
    }
}
