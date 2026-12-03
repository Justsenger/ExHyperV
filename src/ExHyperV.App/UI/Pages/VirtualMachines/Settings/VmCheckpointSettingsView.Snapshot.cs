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
            Name = "初始纯净安装",
            CreatedDate = now.AddDays(-5),
            NodeType = CheckpointNodeType.Snapshot,
            VhdPath = @"C:\Hyper-V\Snapshots\root.avhdx"
        };
        var devBranch = new CheckpointNode
        {
            Id = "cp-branch-a",
            ParentId = rootNode.Id,
            Name = "已安装 CUDA 12.8 与 WSL2",
            CreatedDate = now.AddDays(-2),
            NodeType = CheckpointNodeType.Snapshot,
            IsCurrent = true,
            VhdPath = @"C:\Hyper-V\Snapshots\cuda.avhdx"
        };
        var expBranch = new CheckpointNode
        {
            Id = "cp-branch-b",
            ParentId = rootNode.Id,
            Name = "内核调试快照",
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
        stateAvailable = true;
        interactiveHost.IsEnabled = true;

        SetFullscreen(key == "vm-checkpoints-fullscreen");
        UpdateLayout();
        DrawTree();
        canvas.UpdateLayout();
        await Task.Delay(80);
        disabledBanner.Visibility = checkpointsEnabled ? Visibility.Collapsed : Visibility.Visible;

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

        ports = [com1, com2];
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
            AuthorizedHosts:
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

        if (string.Equals(stage, "vm-adv-console-enhanced", StringComparison.OrdinalIgnoreCase))
        {
            consoleTab = ConsoleSessionMode.RdpEnhanced;
            basicConsolePanel.Visibility = Visibility.Collapsed;
            enhancedConsoleHost.Visibility = Visibility.Visible;
            RenderConsoleTabs();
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
        if (string.Equals(stage, "vm-dev-usb", StringComparison.OrdinalIgnoreCase))
        {
            var mockUsb = new ConsoleDeviceList(
                CanChange: true,
                CanSelectFile: false,
                Items:
                [
                    new ConsoleDeviceItem("usb-1", "Yubico YubiKey OTP+FIDO+CCID", true),
                    new ConsoleDeviceItem("usb-2", "SanDisk Extreme PRO USB 3.2", false)
                ]);
            ShowAttachedUsb(mockUsb);
        }
        else
        {
            var mockCamera = new ConsoleDeviceList(
                CanChange: true,
                CanSelectFile: true,
                Items:
                [
                    new ConsoleDeviceItem("cam-1", "Logitech Brio 4K Stream Edition", false)
                ]);
            ShowCameraDevices(mockCamera);
        }
    }
}
#endif
