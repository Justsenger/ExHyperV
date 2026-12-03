#if DEBUG
using ExHyperV.Models;
using ExHyperV.Services;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;

#if DEBUG
public sealed partial class VmPcieSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 40 && IsBusy; i++)
            await Task.Delay(40);

        power = VmState.PoweredOff;
        var assignedDev = new VmPcieDeviceSetting
        {
            Name = "Intel(R) Ethernet Controller I226-V",
            ClassType = "Net",
            Vendor = "Intel Corporation",
            DeviceInstanceId = @"PCI\VEN_8086&DEV_125C&SUBSYS_00008086\4&2A8F9901&0&00E4",
            Path = @"PCIROOT(0)#PCI(1C04)#PCI(0000)",
            GuestModeAvailable = true,
            GuestMode = VmPcieGuestMode.Paravirtualized,
            AppliedGuestMode = VmPcieGuestMode.Paravirtualized
        };
        settings = new VmPcieSettings
        {
            SystemSettingsAvailable = true,
            EmulationEnabled = true,
            BootPciExpressAvailable = true,
            BootPciExpress = false,
            Devices = [assignedDev]
        };

        var candSelectable = new PcieDeviceInfo
        {
            FriendlyName = "NVIDIA RTX A2000 12GB",
            ClassType = "Display",
            DisplayClassType = "显示适配器",
            Vendor = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_2571\4&1198AA0&0&0008",
            Path = @"PCIROOT(0)#PCI(0100)#PCI(0000)",
            Assignment = PcieAssignmentTarget.Unassigned
        };
        var candAudio = new PcieDeviceInfo
        {
            FriendlyName = "NVIDIA High Definition Audio Controller",
            ClassType = "Media",
            DisplayClassType = "声音、视频和游戏控制器",
            Vendor = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_228E\4&1198AA0&0&0108",
            Path = @"PCIROOT(0)#PCI(0100)#PCI(0001)",
            Assignment = PcieAssignmentTarget.Host
        };
        var candBlocked = new PcieDeviceInfo
        {
            FriendlyName = "Samsung NVMe 控制器（系统引导盘）",
            ClassType = "SCSIAdapter",
            DisplayClassType = "存储控制器",
            Vendor = "Samsung Electronics Co., Ltd",
            InstanceId = @"PCI\VEN_144D&DEV_A80C\4&38B012&0&0000",
            Path = @"PCIROOT(0)#PCI(0600)#PCI(0000)",
            Assignment = PcieAssignmentTarget.Host
        };

        expanded.Clear();
        poolExpanded.Clear();
        selected.Clear();

        string key = stage.ToLowerInvariant();
        if (key == "vm-pcie-picker")
        {
            pool =
            [
                new Candidate(candSelectable, T("Unassigned"), true),
                new Candidate(candAudio, T("Host"), true),
                new Candidate(candBlocked, T("Unavailable"), false, T("SystemDisk"))
            ];
            selected.Add(candSelectable);
            poolExpanded.Add(candSelectable.InstanceId);
            RenderPicker();
        }
        else if (key == "vm-pcie-workflow")
        {
            targetName = "Windows 11 Dev";
            pool =
            [
                new Candidate(candSelectable, T("Unassigned"), true),
                new Candidate(candAudio, T("Host"), true)
            ];
            queue.Clear();
            queue.Enqueue(candSelectable);
            failures.Clear();
            assigned = 0;
            skipped = 0;
            activeStep = 2;
            var (decisionCard, decisionActions) = RelatedDecision([(candAudio, candSelectable)]);
            RenderSteps(below: decisionCard, hasHeaderAction: true);
            SetHeaderTrailingAction(decisionActions);
        }
        else
        {
            expanded.Add(assignedDev.DeviceInstanceId + "|" + assignedDev.Path);
            RenderList();
        }
    }
}
#endif
