#if DEBUG
using ExHyperV.App.Localization;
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

        power = VmState.Running;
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
            DisplayClassType = T("Class_Display"),
            Vendor = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_2571\4&1198AA0&0&0008",
            Path = @"PCIROOT(0)#PCI(0100)#PCI(0000)",
            Assignment = PcieAssignmentTarget.Unassigned
        };
        var candAudio = new PcieDeviceInfo
        {
            FriendlyName = "NVIDIA High Definition Audio Controller",
            ClassType = "Media",
            DisplayClassType = T("Class_Media"),
            Vendor = "NVIDIA",
            InstanceId = @"PCI\VEN_10DE&DEV_228E\4&1198AA0&0&0108",
            Path = @"PCIROOT(0)#PCI(0100)#PCI(0001)",
            Assignment = PcieAssignmentTarget.Host
        };
        var candOtherRunning = new PcieDeviceInfo
        {
            FriendlyName = "Intel(R) Wi-Fi 7 BE200 320MHz",
            ClassType = "Net",
            DisplayClassType = T("Class_Net"),
            Vendor = "Intel Corporation",
            InstanceId = @"PCI\VEN_8086&DEV_272B\4&38B012&0&00E8",
            Path = @"PCIROOT(0)#PCI(1C07)#PCI(0000)",
            Assignment = PcieAssignmentTarget.ForVirtualMachine(Guid.Parse("b3880814-dc25-4902-81a6-cd583543441b"), "Windows 11 Dev")
        };
        var candComposite = new PcieDeviceInfo
        {
            FriendlyName = "SDX65",
            ClassType = "System",
            DisplayClassType = "System",
            Vendor = "Qualcomm Technologies, Inc.",
            InstanceId = @"PCI\VEN_17CB&DEV_0308&SUBSYS_030817CB&REV_00\4&2F7DE55&0&0000",
            Path = @"PCIROOT(0)#PCI(0200)#PCI(0000)",
            Assignment = PcieAssignmentTarget.Host,
            IncludedDevices = new PcieIncludedDevice[]
            {
                new() { Name = "Surface 5G Mobile Broadband", ClassType = "Net" },
                new() { Name = "Qualcomm UDE Device SDX62", ClassType = "USB" }
            }
        };
        var candBlocked = new PcieDeviceInfo
        {
            FriendlyName = L10n.Sample("Samsung NVMe 控制器（系统引导盘）", "Samsung NVMe Controller (System Boot Disk)"),
            ClassType = "SCSIAdapter",
            DisplayClassType = T("Class_Storage"),
            Vendor = "Samsung Electronics Co., Ltd",
            InstanceId = @"PCI\VEN_144D&DEV_A80C\4&38B012&0&0000",
            Path = @"PCIROOT(0)#PCI(0600)#PCI(0000)",
            Assignment = PcieAssignmentTarget.Host
        };

        expanded.Clear();
        poolExpanded.Clear();
        selected.Clear();
        powerStepSkipped = false;
        needsStaticConfig = false;

        string key = stage.ToLowerInvariant();
        if (key == "vm-pcie-picker")
        {
            pool = (Candidate[])
            [
                new Candidate(candSelectable, T("Available"), true),
                new Candidate(candComposite, T("Available"), true),
                new Candidate(candAudio, T("Available"), true),
                new Candidate(candOtherRunning, T("OtherVm"), true, Hint: F("TransferFrom", "Windows 11 Dev")),
                new Candidate(candBlocked, T("Unavailable"), false, T("SystemDisk"))
            ];
            selected.Add(candSelectable);
            poolExpanded.Add(candComposite.InstanceId);
            RenderPicker();
        }
        else if (key == "vm-pcie-poweroff")
        {
            targetName = "Windows 11 Dev";
            pool = (Candidate[])[new Candidate(candSelectable, T("Available"), true)];
            queue.Clear();
            queue.Enqueue(candSelectable);
            failures.Clear();
            assigned = 0;
            skipped = 0;
            activeStep = 0;
            needsStaticConfig = true;
            RenderSteps(hasHeaderAction: true);
            SetHeaderTrailingAction(Actions(
                Command(T("Back"), RenderPicker),
                Command(L10n.Get("Gpu_ForceOffContinue"), () => { }, true)));
        }
        else if (key == "vm-pcie-workflow")
        {
            targetName = "Windows 11 Dev";
            pool = (Candidate[])
            [
                new Candidate(candSelectable, T("Available"), true),
                new Candidate(candAudio, T("Available"), true)
            ];
            queue.Clear();
            queue.Enqueue(candSelectable);
            failures.Clear();
            assigned = 0;
            skipped = 0;
            activeStep = 2;
            powerStepSkipped = true;
            var (decisionCard, decisionActions) = RelatedDecision(((PcieDeviceInfo, PcieDeviceInfo)[])[(candAudio, candSelectable)]);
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
