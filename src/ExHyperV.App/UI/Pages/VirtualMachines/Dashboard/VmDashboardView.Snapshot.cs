#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

#if DEBUG
public sealed partial class VmDashboardView
{
    internal void EnsureDebugOverviewBaseline()
    {
        if (current == null)
        {
            var demoVm = new VmListItem(
                new Guid("b3880814-dc25-4902-81a6-cd583543441b"),
                "Windows 11 Dev",
                VmState.Running,
                "02:18:45")
            {
                OsIconName = "Windows"
            };
            Select(demoVm);
            Stop();
        }

        Body.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Collapsed;
        OverviewPane.Visibility = Visibility.Visible;
        PreviewHoverCard.Visibility = Visibility.Collapsed;
        previewHovered = false;
        HideSuccessToast();
        DashboardNoticeBanner.Hide();

        state ??= VmState.Running;
        stateVerified = true;
        StateText.Text = VirtualMachinesPageViewModel.StateText(state.Value);
        if (string.IsNullOrWhiteSpace(UptimeText.Text) || UptimeText.Text == "--")
            UptimeText.Text = "02:18:45";
        if (string.IsNullOrWhiteSpace(OsText.Text))
            ApplyOperatingSystem("Windows");
        if (GenerationPanel.Visibility != Visibility.Visible)
        {
            GenerationText.Text = L10n.Format("Dash_GenFormat", 2);
            GenerationPanel.Visibility = Visibility.Visible;
        }
        if (VersionPanel.Visibility != Visibility.Visible)
        {
            VersionText.Text = L10n.Format("Dash_VersionFormat", "12.0");
            VersionPanel.Visibility = Visibility.Visible;
        }
        PowerButton.Visibility = Visibility.Visible;
        UpdatePowerAppearance();

        if (charts.Count == 0)
        {
            for (int i = 0; i < 8; i++)
            {
                var c = new VmUsageChart(i.ToString(), VmUsageChartKind.Processor, VmUsageChart.ProcessorHeight);
                for (int s = 0; s < 40; s++)
                    c.Add(18 + ((i * 7 + s * 5) % 42), $"{24 + (i * 5 % 30)}%");
                charts.Add(i, c);
                CoreCharts.Children.Add(c);
            }
            LayoutCoreCharts();
        }
        cpuCoreCount ??= charts.Count;
        cpuNestedVirt ??= true;
        cpuSmtMode ??= SmtMode.MultiThread;
        cpuUsagePercent ??= 28.4;
        if (cpuReadingText is "--" or "0%" or "")
            cpuReadingText = $"{cpuUsagePercent.Value:N1}%";

        memStartupMiB ??= 8192;
        memAssignedMiB ??= memStartupMiB;
        memUsedPercent ??= 64;
        memReadingText = FormatMemoryHeaderReading();
        int memPctDisplay = (int)Math.Round(memUsedPercent.Value);
        for (int s = 0; s < 40; s++)
            memoryChart.Add(Math.Clamp(memPctDisplay - 6 + (s % 9), 0, 100), $"{memPctDisplay}%");

        if (diskEntries.Count == 0)
        {
            const string diskPath = @"C:\Hyper-V\Windows11\Virtual Hard Disks\System.vhdx";
            const long sizeBytes = 42L * 1024 * 1024 * 1024;
            const long capBytes = 128L * 1024 * 1024 * 1024;
            var diskPanel = new StackPanel { Spacing = 10 };
            var rate = new TransferRateView(network: false, singleReadOnly: false, (_, _, _) => { });
            double[] readSamples = [620_000, 980_000, 1_450_000, 1_120_000, 1_258_291];
            double[] writeSamples = [180_000, 340_000, 510_000, 390_000, 430_080];
            for (int s = 0; s < readSamples.Length; s++) rate.Update(readSamples[s], writeSamples[s]);
            diskPanel.Children.Add(rate.Charts);
            diskPanel.Children.Add(BuildTitleFirstKvGrid((KvTileSpec[])[
                new KvTileSpec(L10n.Get("Dev_Source"), L10n.Get("Dev_VirtualDisk")),
                new KvTileSpec(L10n.Get("Dev_Type"), L10n.Get("Dev_VhdDynamic")),
                new KvTileSpec(L10n.Get("Dev_Path"), diskPath, Wide: true, RevealValue: diskPath)
            ]));
            diskEntries.Add(new DiskEntry
            {
                Key = "0",
                Title = "System.vhdx",
                RawSubtitle = "System.vhdx",
                Tooltip = diskPath,
                Pill = L10n.Get("Dev_VhdDynamic"),
                ControllerSummary = L10n.Format("Dev_ControllerLocation", "SCSI", 0, 0),
                Details = diskPanel,
                HeaderCapacityMeter = CapacityMeter(sizeBytes, capBytes),
                Rate = rate,
                HeaderReadingText = $"{FormatDiskSize(sizeBytes)} / {FormatDiskSize(capBytes)}",
                RailStatText = L10n.Format("Dev_DiskRate", "1.2 MB/s", "420 KB/s")
            });
        }

        if (networkEntries.Count == 0)
        {
            var netPanel = new StackPanel { Spacing = 10 };
            var netRate = new TransferRateView(network: true, singleReadOnly: false, (_, _, _) => { });
            double[] sendSamples = [85_000, 160_000, 140_000, 110_000, 122_880];
            double[] recvSamples = [1_800_000, 2_900_000, 4_100_000, 3_200_000, 3_565_158];
            for (int s = 0; s < sendSamples.Length; s++) netRate.Update(sendSamples[s], recvSamples[s]);
            var kvCard = new Border();
            netPanel.Children.Add(netRate.Charts);
            netPanel.Children.Add(kvCard);
            var netEntry = new NetworkEntry
            {
                Key = "0",
                Title = L10n.Sample("网络适配器", "Network adapter"),
                RawSubtitle = "Default Switch",
                SwitchDisplay = "Default Switch",
                Connected = true,
                Details = netPanel,
                KvCard = kvCard,
                Mac = FormatMacAddress("00155D012A01"),
                Rate = netRate,
                RailStatText = L10n.Format("Dev_NetRate", "120 KB/s", "3.4 MB/s")
            };
            networkEntries.Add(netEntry);
            networkByKey["0"] = netEntry;
            networkAddresses["0"] = (string[])["172.24.118.42", "fe80::215:5dff:fe01:2a01"];
            RenderAddresses("0", netEntry);
        }

        if (gpuEntries.Count == 0)
        {
            hasGpu = true;
            gpuDriverBound = true;
            GpuCharts.Visibility = Visibility.Visible;
            var snapshotCharts = CreateChartsForGpu(GpuDeviceKind.Gpu);
            for (int g = 0; g < snapshotCharts.Length; g++)
            {
                for (int s = 0; s < 40; s++)
                    snapshotCharts[g].Add(12 + ((g * 9 + s * 4) % 36), $"{18 + g * 6}%");
            }
            gpuReadingText = "24.0%";
            gpuEntries.Add(new GpuEntry
            {
                Key = "0",
                Title = "NVIDIA GeForce RTX 4080",
                DeviceKind = GpuDeviceKind.Gpu,
                Manu = "NVIDIA",
                Vendor = "NVIDIA",
                MemoryText = "16384 MB",
                MemoryBytes = 16UL * 1024 * 1024 * 1024,
                DriverVersion = "32.0.15.6636",
                InstanceId = @"PCI\VEN_10DE&DEV_2704",
                ReadingText = gpuReadingText,
                EngineBound = true,
                Charts = snapshotCharts
            });
        }

        RebuildOverviewRail();
    }

    internal async Task ApplyDebugTopologyTargetAsync(string target)
    {
        string key = target.ToLowerInvariant();

        // Reset immersive state if previous target was fullscreen checkpoints
        if (settingsImmersive)
            SetSettingsImmersive(false);

        // Return to overview first for overview-level targets
        if (key is "virtual-machines" or "vm-memory" or "vm-memory-fixed" or "vm-overview-disk" or "vm-overview-net" or "vm-overview-gpu"
            or "vm-standby" or "dashboard-preview" or "vm-os-picker" or "vm-power-menu" or "vm-power-force-confirm"
            or "vm-banner-error" or "vm-notice-details" or "vm-toast-success"
            or "vm-power-repair-gpu")
        {
            if (activeTopKey != "overview")
                await NavigatePageAsync(0);
            EnsureDebugOverviewBaseline();

            switch (key)
            {
                case "vm-memory":
                    await ShowMemorySnapshotAsync();
                    break;
                case "vm-memory-fixed":
                    await ShowFixedMemorySnapshotAsync();
                    break;
                case "vm-overview-disk":
                    if (diskEntries.Count > 0) SelectOverviewResource("disk:" + diskEntries[0].Key);
                    break;
                case "vm-overview-net":
                    if (networkEntries.Count > 0) SelectOverviewResource("net:" + networkEntries[0].Key);
                    break;
                case "vm-overview-gpu":
                    if (gpuEntries.Count > 0) SelectOverviewResource("gpu:" + gpuEntries[0].Key);
                    break;
                case "vm-standby":
                    await ShowPreviewStandbySnapshotAsync();
                    break;
                case "dashboard-preview":
                    await ShowPreviewHoverSnapshotAsync();
                    break;
                case "vm-os-picker":
                    osPickerFlyout ??= new OsPickerFlyout(Brush, () => OsText.Text, _ => { });
                    osPickerFlyout.Flyout.ShouldConstrainToRootBounds = true;
                    osPickerFlyout.Flyout.AreOpenCloseAnimationsEnabled = false;
                    osPickerFlyout.ShowAt(OsBadgeButton);
                    await Task.Delay(180);
                    break;
                case "vm-power-menu":
                    state = VmState.Running;
                    stateVerified = true;
                    UpdatePowerAppearance();
                    if (PowerMenu.Flyout is MenuFlyout mf)
                    {
                        mf.ShouldConstrainToRootBounds = true;
                        mf.ShowAt(PowerMenu);
                    }
                    await Task.Delay(160);
                    break;
                case "vm-banner-error":
                    ShowError(L10n.Get("Err_GenericDefault"), InfoBarSeverity.Error);
                    break;
                case "vm-notice-details":
                    DashboardNoticeBanner.ShowDebugDetailsDialog(
                        L10n.Get("Err_GenericDefault") + "\n\n" +
                        "WMI Error 0x80070020: The process cannot access the file because it is being used by another process.");
                    await Task.Delay(180);
                    break;
                case "vm-power-force-confirm":
                    _ = ExHyperV.App.UI.Shared.Feedback.VmPowerFallback.ConfirmForceTurnOffAsync(
                        XamlRoot,
                        ActualTheme,
                        current?.Name ?? "Windows 11 Dev",
                        L10n.Sample("已发送关机请求，但虚拟机未响应。", "Shutdown request sent, but the VM did not respond."));
                    await Task.Delay(180);
                    break;
                case "vm-power-repair-gpu":
                    if (XamlRoot != null)
                    {
                        string vmName = current?.Name ?? "test";
                        var panel = new StackPanel { Spacing = 12 };
                        panel.Children.Add(new TextBlock
                        {
                            Text = string.Format(ExHyperV.Properties.Resources.Gpu_StalePathMessage, vmName),
                            TextWrapping = TextWrapping.Wrap
                        });
                        panel.Children.Add(new TextBlock
                        {
                            Text = L10n.Format("Dash_PowerRepair_SelectGpu", 1),
                            FontSize = 12.5
                        });
                        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
                        box.Items.Add(new ComboBoxItem { Content = @"ACPI\VEN_QCOM&DEV_0C36&SUBSYS_CRD08380&REV_0088\0" });
                        box.SelectedIndex = 0;
                        panel.Children.Add(box);
                        var repairDlg = new ContentDialog
                        {
                            XamlRoot = XamlRoot,
                            RequestedTheme = ActualTheme,
                            Title = ExHyperV.Properties.Resources.Gpu_StalePathTitle,
                            Content = panel,
                            PrimaryButtonText = ExHyperV.Properties.Resources.Gpu_StaleRebindConfirm,
                            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                            CloseButtonText = L10n.Get("Common_Cancel"),
                            DefaultButton = ContentDialogButton.None
                        };
                        _ = repairDlg.ShowAsync();
                        await Task.Delay(180);
                    }
                    break;
                case "vm-toast-success":
                    ShowSuccessToast(L10n.Get("Common_Applied"));
                    break;
                default:
                    SelectOverviewResource("cpu");
                    break;
            }
            return;
        }

        EnsureDebugOverviewBaseline();

        // Info Flyout on Processor Compute
        if (key == "vm-info-flyout")
        {
            await ShowTabForSnapshotAsync("processor", "0");
            var infoBtn = FindDebugDescendant<SettingInfoButton>(SettingsHost);
            if (infoBtn?.Flyout is Flyout f)
            {
                f.ShouldConstrainToRootBounds = true;
                f.AreOpenCloseAnimationsEnabled = false;
                f.ShowAt(infoBtn);
                await Task.Delay(180);
            }
            return;
        }

        // Memory 6 sections
        if (key.StartsWith("vm-mem-", StringComparison.Ordinal))
        {
            string memSec = key["vm-mem-".Length..] switch
            {
                "compute" => "0",
                "mmio" => "1",
                "pages" => "2",
                "mapping" => "3",
                "security" => "4",
                "ext" => "5",
                _ => "0"
            };
            await ShowTabForSnapshotAsync("memory", memSec);
            return;
        }

        // Storage stages
        if (key == "vm-dev-storage" || key.StartsWith("vm-storage-", StringComparison.Ordinal))
        {
            await ShowTabForSnapshotAsync("devices", "storage");
            if (UnwrapSettingsView<VmStorageSettingsView>() is { } storageView)
                await storageView.ApplyDebugSnapshotStageAsync(key);
            return;
        }

        // Network stages
        if (key == "vm-dev-network" || key.StartsWith("vm-net-", StringComparison.Ordinal))
        {
            await ShowTabForSnapshotAsync("devices", "network");
            if (UnwrapSettingsView<VmNetworkSettingsView>() is { } netView)
                await netView.ApplyDebugSnapshotStageAsync(key);
            return;
        }

        // Serial stages
        if (key is "vm-dev-serial" or "vm-serial-edit")
        {
            await ShowTabForSnapshotAsync("devices", "serial");
            if (UnwrapSettingsView<VmSerialPortSettingsView>() is { } serialView)
                await serialView.ApplyDebugSnapshotStageAsync(key);
            return;
        }

        // vTPM stages + dialogs
        if (key is "vm-dev-vtpm" or "vm-vtpm-keys" or "vm-vtpm-policy" or "vm-vtpm-pfx-dialog" or "vm-vtpm-guardian-dialog")
        {
            await ShowTabForSnapshotAsync("devices", "vtpm");
            if (UnwrapSettingsView<VmVtpmSettingsView>() is { } vtpmView)
            {
                string sub = key is "vm-vtpm-pfx-dialog" or "vm-vtpm-guardian-dialog" ? "vm-vtpm-keys" : key;
                await vtpmView.ApplyDebugSnapshotStageAsync(sub);
            }
            if (key == "vm-vtpm-pfx-dialog" && XamlRoot != null)
            {
                var input = new PasswordBox { Header = L10n.Get("Vtpm_CertificatePassword") };
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get("Vtpm_ReadCertificate"),
                    Content = input,
                    PrimaryButtonText = L10n.Get("Common_Continue"),
                    CloseButtonText = L10n.Get("Common_Cancel")
                };
                _ = dlg.ShowAsync();
                await Task.Delay(180);
            }
            else if (key == "vm-vtpm-guardian-dialog" && XamlRoot != null)
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get("Vtpm_VerifyCertificate"),
                    Content = new TextBlock
                    {
                        Text = ExHyperV.Properties.Resources.Err_GuardianMetadataRequired,
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = L10n.Get("Vtpm_SelectHostXml"),
                    CloseButtonText = L10n.Get("Common_Cancel")
                };
                _ = dlg.ShowAsync();
                await Task.Delay(180);
            }
            return;
        }

        // PCIe stages + permanent emulation confirm dialog
        if (key is "vm-dev-pcie" or "vm-pcie-picker" or "vm-pcie-poweroff" or "vm-pcie-workflow" or "vm-pcie-permanent-confirm")
        {
            await ShowTabForSnapshotAsync("devices", "pcie");
            if (UnwrapSettingsView<VmPcieSettingsView>() is { } pcieView)
                await pcieView.ApplyDebugSnapshotStageAsync(key == "vm-pcie-permanent-confirm" ? "vm-dev-pcie" : key);
            if (key == "vm-pcie-permanent-confirm" && XamlRoot != null)
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get("Pcie_Emulation"),
                    Content = new TextBlock
                    {
                        Text = L10n.Get("Pcie_PermanentConfirmation"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = L10n.Get("Common_Confirm"),
                    PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                    CloseButtonText = L10n.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.None
                };
                _ = dlg.ShowAsync();
                await Task.Delay(180);
            }
            return;
        }

        // Extension Camera & USB stages (force open even when ShowExtensionEntries is false)
        if (key is "vm-dev-camera" or "vm-dev-usb" or "vm-usb-picker")
        {
            string extKey = key is "vm-dev-usb" or "vm-usb-picker" ? "usb" : "camera";
            await CloseSettingsCoreAsync(keepSettingsAreaVisible: true);
            activeTopKey = "devices";
            activeDeviceSubKey = extKey;
            SubNavItem[] allItems =
            [
                .. GetDeviceSubItems(),
                .. (ShowDevicePage ? Array.Empty<SubNavItem>() :
                [
                    new(null, string.Empty, IsSeparator: true),
                    new("usb", L10n.Get("DevicePage_Usb"), "\uECF0"),
                    new("camera", L10n.Get("DevicePage_Camera"), "\uE714")
                ])
            ];
            ConfigureSubNavigation(allItems, extKey);
            PageTabs.Select(Array.IndexOf(topTabKeys, "devices"));
            OverviewArea.Visibility = Visibility.Collapsed;
            SettingsArea.Visibility = Visibility.Visible;
            if (current != null)
            {
                OpenViewForKey(current, extKey);
                await Task.Delay(120);
                if (UnwrapSettingsView<VmDeviceOperationsView>() is { } devOp)
                    await devOp.ApplyDebugSnapshotStageAsync(key);
            }
            return;
        }

        // Checkpoints stages + confirm dialogs
        if (key is "vm-tab-checkpoints" or "vm-checkpoints-menu" or "vm-checkpoints-disabled" or "vm-checkpoints-fullscreen"
            or "vm-checkpoints-delete-confirm" or "vm-checkpoints-recheck-confirm")
        {
            await ShowTabForSnapshotAsync("checkpoints");
            if (UnwrapSettingsView<VmCheckpointSettingsView>() is { } cpView)
            {
                string sub = key is "vm-checkpoints-delete-confirm" or "vm-checkpoints-recheck-confirm" ? "vm-tab-checkpoints" : key;
                await cpView.ApplyDebugSnapshotStageAsync(sub);
            }
            if (key == "vm-checkpoints-delete-confirm" && XamlRoot != null)
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get("Cp_MenuDelete"),
                    Content = new TextBlock
                    {
                        Text = L10n.Format("Cp_DeleteLeafBody", "CUDA 12.8 / WSL2"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = L10n.Get("Cp_MenuDelete"),
                    PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                    CloseButtonText = L10n.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.None
                };
                _ = dlg.ShowAsync();
                await Task.Delay(180);
            }
            else if (key == "vm-checkpoints-recheck-confirm" && XamlRoot != null)
            {
                var dlg = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    RequestedTheme = ActualTheme,
                    Title = L10n.Get("Cp_Recheck"),
                    Content = new TextBlock
                    {
                        Text = L10n.Get("Err_UncertainLock"),
                        TextWrapping = TextWrapping.Wrap
                    },
                    PrimaryButtonText = L10n.Get("Cp_Verified"),
                    PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                    CloseButtonText = L10n.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.None
                };
                _ = dlg.ShowAsync();
                await Task.Delay(180);
            }
            return;
        }

        // Advanced Console Basic / Enhanced / Extreme sub-tabs
        if (key is "vm-adv-console-basic" or "vm-adv-console-enhanced" or "vm-adv-console-extreme")
        {
            await ShowTabForSnapshotAsync("advanced", "console");
            if (UnwrapSettingsView<VmAdvancedSettingsView>() is { } advView)
                await advView.ApplyDebugSnapshotStageAsync(key);
            return;
        }
    }

    internal void ShowDebugFeedbackForSnapshot(string kind, string text, bool openDetails, bool hidePower = false)
    {
        DashboardNoticeBanner.Hide();
        HideSuccessToast();
        if (hidePower)
        {
            PowerButton.Visibility = Visibility.Collapsed;
            PowerMenu.Visibility = Visibility.Collapsed;
        }
        if (kind == "toast")
        {
            ShowSuccessToast(text);
            return;
        }
        var severity = kind switch
        {
            "banner-warning" => InfoBarSeverity.Warning,
            "banner-info" => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Error
        };
        if (openDetails)
            DashboardNoticeBanner.ShowDebugDetailsDialog(text, severity);
        else
            ShowError(text, severity);
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        DashboardNoticeBanner.Hide();
        HideSuccessToast();
        PowerButton.Visibility = Visibility.Visible;
        PowerMenu.Visibility = state == VmState.Running ? Visibility.Visible : Visibility.Collapsed;
    }

    private T? UnwrapSettingsView<T>() where T : class =>
        SettingsHost.Content as T ?? (SettingsHost.Content as ScrollViewer)?.Content as T;

    private static T? FindDebugDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) return null;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var nested = FindDebugDescendant<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }
}
#endif
