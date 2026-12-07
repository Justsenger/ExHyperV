#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.ConsoleIpc;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

#if DEBUG
public sealed partial class VmCheckpointSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        await Task.Delay(120);
        for (int i = 0; i < 30 && busy; i++)
            await Task.Delay(40);

        CloseRenameEditor();
        dialog?.Hide();

        var now = new DateTime(2026, 12, 2, 10, 30, 0);
        var rootNode = new CheckpointNode
        {
            Id = "cp-root-01",
            ParentId = null,
            Name = L10n.Sample("初始纯净安装", "Clean initial install"),
            CreatedDate = now.AddDays(-5),
            NodeType = CheckpointNodeType.Snapshot,
            VhdPath = @"C:\Hyper-V\Snapshots\root.avhdx"
        };
        var devBranch = new CheckpointNode
        {
            Id = "cp-branch-a",
            ParentId = rootNode.Id,
            Name = L10n.Sample("已安装 CUDA 12.8 与 WSL2", "CUDA 12.8 and WSL2 installed"),
            CreatedDate = now.AddDays(-2),
            NodeType = CheckpointNodeType.Snapshot,
            IsCurrent = true,
            VhdPath = @"C:\Hyper-V\Snapshots\cuda.avhdx"
        };
        var expBranch = new CheckpointNode
        {
            Id = "cp-branch-b",
            ParentId = rootNode.Id,
            Name = L10n.Sample("内核调试快照", "Kernel debug snapshot"),
            CreatedDate = now.AddDays(-1),
            NodeType = CheckpointNodeType.Snapshot,
            VhdPath = @"C:\Hyper-V\Snapshots\kd.avhdx"
        };
        var currentRun = new CheckpointNode
        {
            Id = CheckpointNode.CurrentId,
            ParentId = devBranch.Id,
            Name = L10n.Get("Cp_BadgeCurrent"),
            CreatedDate = now,
            NodeType = CheckpointNodeType.Current,
            IsCurrent = true
        };

        string key = stage.ToLowerInvariant();
        checkpointsEnabled = key != "vm-checkpoints-disabled";
        nodes = [rootNode, devBranch, expBranch, currentRun];
        selected = devBranch;
        powerState = VmState.PoweredOff;
        powerStateKnown = true;
        stateAvailable = true;
        interactiveHost.IsEnabled = true;

        SetFullscreen(key == "vm-checkpoints-fullscreen");
        UpdateLayout();
        DrawTree();
        canvas.UpdateLayout();
        await Task.Delay(80);
        RefreshOverlays();

        if (key == "vm-checkpoints-menu" && cardVisuals.TryGetValue(devBranch.Id, out var entry))
        {
            var menu = BuildNodeContextMenu(devBranch);
            menu.ShouldConstrainToRootBounds = true;
            menu.ShowAt(entry.Host, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
            {
                Position = new Windows.Foundation.Point(CardWidth * 0.72, CardHeight * 0.65)
            });
            await Task.Delay(160);
        }
    }
}

public sealed partial class VmSerialPortSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 30 && IsBusy; i++)
            await Task.Delay(40);

        var com1 = new VmSerialPort
        {
            PortNumber = 1,
            Name = "COM 1",
            PipePath = @"\\.\pipe\win11-dev-kd",
            DebuggerMode = true,
            DebuggerModeAvailable = true
        };
        var com2 = new VmSerialPort
        {
            PortNumber = 2,
            Name = "COM 2",
            PipePath = "",
            DebuggerMode = false,
            DebuggerModeAvailable = true
        };

        ports = (VmSerialPort[])[com1, com2];
        vmName = "Windows 11 Dev";
        powerState = VmState.PoweredOff;
        lockReason = null;
        hasLoadedData = true;
        editing = null;

        if (string.Equals(stage, "vm-serial-edit", StringComparison.OrdinalIgnoreCase))
            OpenEditor(com1);
        else
            Render();
    }
}

public sealed partial class VmVtpmSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 30 && IsBusy; i++)
            await Task.Delay(40);

        generation = 2;
        power = VmState.PoweredOff;
        info = new VmVtpmInfo(
            TpmEnabled: true,
            EncryptEnabled: true,
            Shielded: false,
            KeyProtectorConfigured: true,
            LocalGuardianName: "UntrustedGuardian",
            LocalSigningThumbprint: "8F4A2C91E07B3D5612AC9904B7E81203D4C5A6B7",
            AuthorizedHosts: (VtpmHost[])
            [
                new VtpmHost("UntrustedGuardian", "8F4A2C91E07B3D5612AC9904B7E81203D4C5A6B7", "51C9E002A4B87123F09D66E128A7C33490B1D2E3", IsLocal: true, IsOwner: true)
            ],
            HasPreviousKey: true,
            KeyReadError: null,
            GuestStateFile: @"C:\Hyper-V\Windows11\Virtual Machines\B3880814.vmgs",
            GuestStateDescription: @"C:\Hyper-V\Windows11\Virtual Machines\B3880814.vmgs",
            BindToHostTpm: false,
            VirtualizationBasedSecurityOptOut: false,
            MigratablePolicy: 0);
        hasLoadedData = true;
        confirmDisable = false;

        string key = stage.ToLowerInvariant();
        if (key == "vm-vtpm-keys")
        {
            settings = true;
            policyTab = false;
        }
        else if (key == "vm-vtpm-policy")
        {
            settings = true;
            policyTab = true;
        }
        else
        {
            settings = false;
            policyTab = false;
        }
        Render();
    }
}

public sealed partial class VmAdvancedSettingsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 30 && IsBusy; i++)
            await Task.Delay(40);

        if (string.Equals(stage, "vm-adv-console-basic", StringComparison.OrdinalIgnoreCase))
        {
            consoleTab = ConsoleSubTab.Basic;
            RenderConsoleTabs(forceShowExternal: true);
        }
        else if (string.Equals(stage, "vm-adv-console-enhanced", StringComparison.OrdinalIgnoreCase))
        {
            consoleTab = ConsoleSubTab.Enhanced;
            RenderConsoleTabs(forceShowExternal: true);
        }
        else if (string.Equals(stage, "vm-adv-console-extreme", StringComparison.OrdinalIgnoreCase))
        {
            consoleTab = ConsoleSubTab.External;
            displayCards.Children.Clear();
            var rates = new ComboBox
            {
                MinWidth = 140,
                ItemsSource = (string[])["60 Hz", "120 Hz", "144 Hz"],
                SelectedItem = "120 Hz",
                IsEnabled = true
            };
            AddDisplayRow(DisplayText("RefreshRate"), rates);
            var transport = new ComboBox
            {
                MinWidth = 140,
                ItemsSource = (string[])[DisplayText("TransportAuto"), "CPU", "GPU"],
                SelectedIndex = 0,
                IsEnabled = true
            };
            AddDisplayRow(DisplayText("TransportMode"), transport);
            RenderConsoleTabs(forceShowExternal: true);
        }
    }
}

public sealed partial class VmDeviceOperationsView
{
    internal async Task ApplyDebugSnapshotStageAsync(string stage)
    {
        for (int i = 0; i < 30 && IsBusy; i++)
            await Task.Delay(40);

        cards.Children.Clear();
        if (string.Equals(stage, "vm-usb-picker", StringComparison.OrdinalIgnoreCase))
        {
            cards.Spacing = 10;
            var mockUsbPicker = new ConsoleDeviceList(
                CanChange: true,
                CanSelectFile: false,
                Items: (ConsoleDeviceItem[])
                [
                    new ConsoleDeviceItem(
                        "usb-2",
                        "SanDisk Extreme PRO USB 3.2",
                        false,
                        new ConsoleUsbInfo("0781:5588", 8, 2, 4, "SanDisk Extreme PRO USB 3.2", 256L << 30, "EF"),
                        UsbAvailability.Available),
                    new ConsoleDeviceItem(
                        "usb-3",
                        "Logitech G Pro Wireless Receiver",
                        false,
                        new ConsoleUsbInfo("046D:C539", 3, 1, 3, "Logitech G Pro Wireless Receiver", 0, ""),
                        UsbAvailability.Available),
                    new ConsoleDeviceItem(
                        "usb-5",
                        "Sony WH-1000XM5 USB Audio",
                        false,
                        new ConsoleUsbInfo("054C:0E56", 1, 1, 5, "Sony WH-1000XM5 USB Audio", 0, ""),
                        UsbAvailability.OtherVm),
                    new ConsoleDeviceItem(
                        "usb-1",
                        "Yubico YubiKey OTP+FIDO+CCID",
                        true,
                        new ConsoleUsbInfo("1050:0407", 11, 1, 6, "Yubico YubiKey OTP+FIDO+CCID", 0, ""),
                        UsbAvailability.AttachedHere),
                    new ConsoleDeviceItem(
                        "usb-4",
                        "Samsung Portable SSD T7",
                        false,
                        new ConsoleUsbInfo("04E8:4001", 8, 3, 1, "Samsung Portable SSD T7", 1024L << 30, "C"),
                        UsbAvailability.SystemDisk)
                ]);
            ShowUsbPicker(mockUsbPicker, preselectedId: "usb-2", expandedId: "usb-2");
        }
        else if (string.Equals(stage, "vm-dev-usb", StringComparison.OrdinalIgnoreCase))
        {
            cards.Spacing = 10;
            var mockUsb = new ConsoleDeviceList(
                CanChange: true,
                CanSelectFile: false,
                Items: (ConsoleDeviceItem[])
                [
                    new ConsoleDeviceItem(
                        "usb-1",
                        "Yubico YubiKey OTP+FIDO+CCID",
                        true,
                        new ConsoleUsbInfo("1050:0407", 11, 1, 6, "Yubico YubiKey OTP+FIDO+CCID", 0, ""),
                        UsbAvailability.AttachedHere),
                    new ConsoleDeviceItem(
                        "usb-2",
                        "SanDisk Extreme PRO USB 3.2",
                        false,
                        new ConsoleUsbInfo("0781:5588", 8, 2, 4, "SanDisk Extreme PRO USB 3.2", 256L << 30, "EF"),
                        UsbAvailability.RecoverHere)
                ]);
            ShowAttachedUsb(mockUsb, expandedId: "usb-1");
        }
        else
        {
            var mockCamera = new ConsoleDeviceList(
                CanChange: true,
                CanSelectFile: true,
                Items: (ConsoleDeviceItem[])
                [
                    new ConsoleDeviceItem("cam-1", "Logitech Brio 4K Stream Edition", false)
                ]);
            ShowCameraDevices(mockCamera);
        }
    }
}
#endif
