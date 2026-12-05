#if DEBUG
using ExHyperV.Models;
using Microsoft.UI.Xaml;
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

        await Dashboard.ApplyDebugTopologyTargetAsync(key);
    }
}
#endif
