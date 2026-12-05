#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines;

#if DEBUG
public sealed partial class VirtualMachinesPage
{
    private List<VmSidebarEntry>? savedDebugEntries;
    private bool seededSyntheticSidebar;

    private void EnsureSyntheticSidebarForSnapshot()
    {
        if (savedDebugEntries != null)
        {
            ViewModel.SidebarEntries.Clear();
            foreach (var entry in savedDebugEntries)
                ViewModel.SidebarEntries.Add(entry);
            savedDebugEntries = null;
        }

        if (!string.IsNullOrEmpty(SearchBox.Text))
        {
            SearchBox.Text = "";
            ViewModel.Filter = "";
        }

        if (ViewModel.SidebarEntries.Count == 0 && !seededSyntheticSidebar)
        {
            seededSyntheticSidebar = true;
            var vm1 = new VmListItem(new Guid("b3880814-dc25-4902-81a6-cd583543441b"), "Windows 11 Dev", VmState.Running, "02:18:45") { OsIconName = "Windows" };
            var vm2 = new VmListItem(new Guid("62a190c4-4108-4f3b-99d1-8a11c0284e10"), "Ubuntu 24.04 LTS", VmState.Running, "14:05:12") { OsIconName = "Ubuntu" };
            var vm3 = new VmListItem(new Guid("91e4f002-77c1-4e92-801a-3c5519a0b422"), "Debian 12 Lab", VmState.PoweredOff, "00:00:00") { OsIconName = "Debian" };
            ViewModel.SidebarEntries.Add(new VmItemSidebarEntry(vm1, null));
            ViewModel.SidebarEntries.Add(new VmItemSidebarEntry(vm2, null));
            ViewModel.SidebarEntries.Add(new VmItemSidebarEntry(vm3, null));
            restoringSelection = true;
            try { ViewModel.Selected = vm1; }
            finally { restoringSelection = false; }
        }

        EmptyVmView.Visibility = Visibility.Collapsed;
        Dashboard.Visibility = Visibility.Visible;
        SyncListSelectionToViewModel();
    }

    internal async Task ApplyDebugTopologyTargetAsync(string target)
    {
        await EnsureReadyForSnapshotAsync();
        CloseAddVmView();
        ListNoticeBanner.Hide();
        SetImmersiveMode(false);

        string key = target.ToLowerInvariant();
        if (key == "vm-empty")
        {
            if (savedDebugEntries == null)
                savedDebugEntries = ViewModel.SidebarEntries.ToList();
            Dashboard.Stop();
            ViewModel.SidebarEntries.Clear();
            Dashboard.Visibility = Visibility.Collapsed;
            EmptyVmView.Visibility = Visibility.Visible;
            await Task.Delay(80);
            return;
        }

        EnsureSyntheticSidebarForSnapshot();

        if (key == "vm-search-empty")
        {
            if (savedDebugEntries == null)
                savedDebugEntries = ViewModel.SidebarEntries.ToList();
            SearchBox.Text = "MacOS";
            ViewModel.Filter = "MacOS";
            ViewModel.SidebarEntries.Clear();
            Dashboard.EnsureDebugOverviewBaseline();
            await Task.Delay(80);
            return;
        }

        if (ViewModel.Selected != null && Dashboard.SelectedVm == null)
        {
            await Dashboard.SelectAsync(ViewModel.Selected);
            await Task.Delay(250);
        }

        if (key == "vm-gpu-select")
        {
            await ShowGpuSelectSnapshotAsync();
            return;
        }
        if (key.StartsWith("vm-gpu-", StringComparison.Ordinal))
        {
            await ShowGpuDeploymentSnapshotAsync(key);
            return;
        }
        if (key == "vm-tab-processor" || key.StartsWith("vm-proc-", StringComparison.Ordinal))
        {
            string? procSub = key == "vm-tab-processor" ? "0" : key["vm-proc-".Length..] switch
            {
                "compute" => "0",
                "affinity" => "1",
                "isa" => "2",
                "topology" => "3",
                "interrupt" => "4",
                "perfmon" => "5",
                "freq" => "6",
                "addressing" => "7",
                "security" => "8",
                _ => "0"
            };
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ShowTabForSnapshotAsync("processor", procSub);
            return;
        }
        if (key == "vm-tab-memory")
        {
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ShowTabForSnapshotAsync("memory", "0");
            return;
        }
        if (key.StartsWith("vm-adv-", StringComparison.Ordinal) && key is not ("vm-adv-console-basic" or "vm-adv-console-enhanced" or "vm-adv-console-extreme"))
        {
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ShowTabForSnapshotAsync("advanced", key["vm-adv-".Length..]);
            return;
        }
        if (key == "vm-dev-gpu")
        {
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ShowTabForSnapshotAsync("devices", "gpu");
            return;
        }

        if (key == "vm-list-create-group" && XamlRoot != null)
        {
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ApplyDebugTopologyTargetAsync("virtual-machines");
            var input = new TextBox
            {
                PlaceholderText = L10n.Get("VmList_GroupName"),
                Text = L10n.Format("VmList_DefaultGroup", ViewModel.Groups.Count + 1)
            };
            var dlg = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("VmList_CreateGroup"),
                Content = input,
                PrimaryButtonText = L10n.Get("Host_Switches_CreateConfirm"),
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.Primary
            };
            _ = dlg.ShowAsync();
            await Task.Delay(180);
            return;
        }

        if (key is "vm-list-delete-confirm" or "vm-list-purge-confirm" && XamlRoot != null)
        {
            Dashboard.EnsureDebugOverviewBaseline();
            await Dashboard.ApplyDebugTopologyTargetAsync("virtual-machines");
            bool purge = key == "vm-list-purge-confirm";
            string vmName = ViewModel.Selected?.Name ?? "test";
            var deleteDisksCheck = new CheckBox
            {
                Content = L10n.Get("VmList_DeleteFiles"),
                IsChecked = purge
            };
            var body = new StackPanel { Spacing = 12, MinWidth = 380 };
            body.Children.Add(deleteDisksCheck);
            if (purge)
            {
                var list = new StackPanel { Spacing = 4 };
                list.Children.Add(new TextBlock { Text = @"C:\ProgramData\Microsoft\Windows\Hyper-V\test.vhdx", FontSize = 12, Opacity = 0.85 });
                list.Children.Add(new TextBlock { Text = @"C:\ProgramData\Microsoft\Windows\Hyper-V\Virtual Machines\3B92533F.vmcx", FontSize = 12, Opacity = 0.85 });
                var border = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Child = list
                };
                if (Application.Current.Resources.TryGetValue("VmStrokeBrush", out var stroke) && stroke is Brush sb)
                    border.BorderBrush = sb;
                if (Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg) && bg is Brush bgb)
                    border.Background = bgb;
                body.Children.Add(border);
            }
            var dlg = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Format("VmList_DeleteVmTitle", vmName),
                Content = body,
                PrimaryButtonText = L10n.Get(purge ? "VmList_ConfirmPurge" : "VmList_ConfirmDelete"),
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            _ = dlg.ShowAsync();
            await Task.Delay(180);
            return;
        }

        await Dashboard.ApplyDebugTopologyTargetAsync(key);
    }

    internal void ShowDebugFeedbackForSnapshot(string kind, string text, bool openDetails, bool hidePower)
    {
        Dashboard.ShowDebugFeedbackForSnapshot(kind, text, openDetails, hidePower);
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        ListNoticeBanner.Hide();
        Dashboard.ClearDebugFeedbackForSnapshot();
    }
}
#endif
