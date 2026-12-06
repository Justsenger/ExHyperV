#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;

#if DEBUG
public sealed partial class VmStorageSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 40 && IsBusy; i++)
            await Task.Delay(40);

        StopPassthroughPoll();
        draftProbe.Cancel();
        editing?.Cancel();

        generation = 2;
        powerState = VmState.PoweredOff;
        running = false;
        snapshotKnown = true;

        var diskSys = new VmStorageAttachment
        {
            DeviceToken = "scsi:0:0",
            SelectionToken = "sel:scsi:0:0",
            DriveType = "HardDisk",
            DiskType = "Virtual",
            VhdType = "Dynamic",
            ControllerType = "SCSI",
            ControllerNumber = 0,
            ControllerLocation = 0,
            PathOrDiskNumber = @"C:\Hyper-V\Windows11\Virtual Hard Disks\System.vhdx",
            DiskSizeGiB = 42.6,
            VirtualCapacityBytes = 128L * 1073741824L
        };
        var diskDiff = new VmStorageAttachment
        {
            DeviceToken = "scsi:0:3",
            SelectionToken = "sel:scsi:0:3",
            DriveType = "HardDisk",
            DiskType = "Virtual",
            VhdType = "Differencing",
            ParentPath = @"D:\Hyper-V\Base\Win11_24H2_Base.vhdx",
            ControllerType = "SCSI",
            ControllerNumber = 0,
            ControllerLocation = 3,
            PathOrDiskNumber = @"D:\Hyper-V\VMs\win11_dev_diff.vhdx",
            DiskSizeGiB = 4.2,
            VirtualCapacityBytes = 128L * 1073741824L
        };
        var diskData = new VmStorageAttachment
        {
            DeviceToken = "scsi:0:1",
            SelectionToken = "sel:scsi:0:1",
            DriveType = "HardDisk",
            DiskType = "Physical",
            ControllerType = "SCSI",
            ControllerNumber = 0,
            ControllerLocation = 1,
            DiskNumber = 2,
            DiskModel = "Samsung SSD 990 PRO 2TB",
            PathOrDiskNumber = "PhysicalDisk2",
            DiskSizeGiB = 1863.02,
            SerialNumber = "S7HENJ0X401928"
        };
        var dvdMedia = new VmStorageAttachment
        {
            DeviceToken = "scsi:0:2",
            SelectionToken = "sel:scsi:0:2",
            DriveType = "DvdDrive",
            DiskType = "Virtual",
            ControllerType = "SCSI",
            ControllerNumber = 0,
            ControllerLocation = 2,
            PathOrDiskNumber = @"D:\ISO\Win11_26H2_ARM64.iso",
            DiskSizeGiB = 5.42
        };

        attachments = (VmStorageAttachment[])[diskSys, diskData, dvdMedia];
        expanded.Clear();
        adding = null;
        editing = null;
        taskView = null;

        string key = stage.ToLowerInvariant();
        switch (key)
        {
            case "vm-storage-expanded":
                expanded.Add(diskSys.DeviceToken);
                expanded.Add(diskData.DeviceToken);
                Render();
                break;

            case "vm-storage-add-disk":
                adding = new AddDraft
                {
                    Dvd = false,
                    Source = Source.Existing,
                    DiskPath = @"C:\Hyper-V\Shared\DataPool.vhdx"
                };
                Render();
                break;

            case "vm-storage-add-new":
                adding = new AddDraft
                {
                    Dvd = false,
                    Source = Source.New,
                    NewDisk = @"C:\Hyper-V\Windows11\Virtual Hard Disks\Workspace.vhdx",
                    Capacity = "256",
                    Type = "Dynamic",
                    ShowAdvanced = true
                };
                adding.Slot.Automatic = false;
                Render();
                break;

            case "vm-storage-add-diff":
                adding = new AddDraft
                {
                    Dvd = false,
                    Source = Source.New,
                    NewDisk = @"D:\Hyper-V\VMs\win11_dev_diff.vhdx",
                    Type = "Differencing",
                    Parent = @"D:\Hyper-V\Base\Win11_24H2_Base.vhdx",
                    ShowAdvanced = true
                };
                adding.Slot.Automatic = false;
                Render();
                break;

            case "vm-storage-detail-vhdx":
                var normalInspection = new VmDiskInspection(VmDiskAccessKind.Normal, "", VmState.PoweredOff);
                editing = new DetailDraft(diskSys)
                {
                    Access = normalInspection,
                    AccessKnown = true,
                    Safety = new VmResizeSafety(
                        normalInspection,
                        128L * 1073741824L,
                        65536,
                        48L * 1073741824L,
                        46L * 1073741824L,
                        48,
                        VmPartitionLayoutMode.Regular,
                        ""),
                    PathsTab = false
                };
                Render();
                break;

            case "vm-storage-detail-diff":
                var diffInspection = new VmDiskInspection(VmDiskAccessKind.Normal, "", VmState.PoweredOff);
                var chainNodes = Array.AsReadOnly(new[]
                {
                    new VmDiskChainNode(0, diskDiff.PathOrDiskNumber, ".vhdx", "Differencing"),
                    new VmDiskChainNode(1, @"D:\Hyper-V\Base\Win11_24H2_Base.vhdx", ".vhdx", "Dynamic")
                });
                var chainInfo = new VmDiskChainInspection(VmDiskChainStatus.Complete, chainNodes, "");
                editing = new DetailDraft(diskDiff)
                {
                    Access = diffInspection,
                    AccessKnown = true,
                    SavedChain = chainInfo,
                    ParentChain = chainInfo,
                    PathsTab = false,
                    MergeOpen = true,
                    ExportOpen = true,
                    ExportPath = @"D:\Hyper-V\Exports\win11_full.vhdx"
                };
                Render();
                break;

            case "vm-storage-task":
                taskView = new StorageTask(
                    L10n.Get("Storage_ApplyDeviceSettings"),
                    [L10n.Format("Storage_ResizeStep", 256), L10n.Get("Storage_ConvertFixed"), L10n.Get("Storage_MoveSlot")],
                    diskSys.DeviceToken)
                {
                    Step = 1,
                    Percent = 64,
                    Message = "64%"
                };
                Render();
                break;

            case "vm-storage-remove-confirm":
                ShowList();
                var diskWhat = L10n.Get("Storage_DiskFile");
                _ = ConfirmAsync(
                    L10n.Format("Storage_ConfirmDeleteFile", diskWhat),
                    L10n.Format("Storage_ConfirmDeleteFileBody", diskWhat),
                    diskSys.PathOrDiskNumber,
                    L10n.Get("Host_Switches_Delete"));
                await Task.Delay(180);
                break;

            case "vm-storage-add-dvd":
                adding = new AddDraft
                {
                    Dvd = true,
                    Source = Source.New,
                    Folder = @"C:\Drivers\VirtIO",
                    NewIso = @"C:\Hyper-V\ISO\DriversBundle.iso",
                    Label = "DRIVERS_V1"
                };
                Render();
                break;

            case "vm-storage-physical":
                var cand1 = new VmPassthroughCandidate(
                    new HostDiskInfo
                    {
                        Number = 2,
                        FriendlyName = "WD_BLACK SN850X 1000GB",
                        SizeGiB = 931.51,
                        SizeBytes = 1000204886016L,
                        UniqueId = "EUI.001B448B499A0001",
                        SerialNumber = "23144F801209",
                        IsOffline = true,
                        Status = "Offline"
                    },
                    null,
                    VmPassthroughAvailability.Available,
                    null,
                    "");
                var cand2 = new VmPassthroughCandidate(
                    new HostDiskInfo
                    {
                        Number = 0,
                        FriendlyName = "Samsung MZVL21T0HCLR-00B00",
                        SizeGiB = 953.87,
                        SizeBytes = 1024209543168L,
                        UniqueId = "EUI.002538BC21B09981",
                        SerialNumber = "S676NX0T881234",
                        IsOffline = false,
                        Status = L10n.Get("Pcie_SystemDisk")
                    },
                    null,
                    VmPassthroughAvailability.Unavailable,
                    null,
                    L10n.Get("Pcie_SystemDisk"));
                adding = new AddDraft
                {
                    Dvd = false,
                    Source = Source.Physical,
                    Candidates = (VmPassthroughCandidate[])[cand1, cand2]
                };
                adding.Selected.Add(cand1);
                Render();
                break;

            default:
                ShowList();
                break;
        }
    }
}
#endif
