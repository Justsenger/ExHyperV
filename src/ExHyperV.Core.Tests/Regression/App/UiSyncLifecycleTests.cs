using ExHyperV.App.UI.Pages.VirtualMachines;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class UiSyncLifecycleTests
{
    private static string FindSrcRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "ExHyperV.App")))
                return Path.Combine(dir.FullName, "src");
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src directory.");
    }

    [TestMethod]
    public void SidebarReconcileMovesAndTrimsWithoutRecreatingRetainedEntries()
    {
        var a = new object();
        var b = new object();
        var c = new object();
        var d = new object();
        var current = new List<object> { a, b, c };
        var desired = new List<object> { c, d, a };

        VmSidebarSyncRules.ReconcileOrderedCollection(
            current,
            desired,
            (from, to) =>
            {
                var item = current[from];
                current.RemoveAt(from);
                current.Insert(to, item);
            });

        Assert.HasCount(3, current);
        Assert.AreSame(c, current[0]);
        Assert.AreSame(d, current[1]);
        Assert.AreSame(a, current[2]);
    }

    [TestMethod]
    public void SidebarSelectionPreservesExistingSelectionAndFallsBackCleanly()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();

        Assert.AreEqual(id2, VmSidebarSyncRules.ResolveSelectedId([id1, id2, id3], id2));
        Assert.AreEqual(id3, VmSidebarSyncRules.ResolveSelectedId([id1, id3], id2, preferredFallbackIndex: 1));
        Assert.AreEqual(id1, VmSidebarSyncRules.ResolveSelectedId([id1, id3], id2));
        Assert.IsNull(VmSidebarSyncRules.ResolveSelectedId([], id2));
    }

    [TestMethod]
    public void EmptyHostRemainsFalseWhenPopulatedListEncountersTransientFailure()
    {
        Assert.IsFalse(VmSidebarSyncRules.ComputeIsEmptyHost(hasLoadedOnce: false, lastLoadSucceeded: false, totalVmCount: 0));
        Assert.IsFalse(VmSidebarSyncRules.ComputeIsEmptyHost(hasLoadedOnce: true, lastLoadSucceeded: false, totalVmCount: 0));
        Assert.IsFalse(VmSidebarSyncRules.ComputeIsEmptyHost(hasLoadedOnce: true, lastLoadSucceeded: true, totalVmCount: 2));
        Assert.IsTrue(VmSidebarSyncRules.ComputeIsEmptyHost(hasLoadedOnce: true, lastLoadSucceeded: true, totalVmCount: 0));
    }

    [TestMethod]
    public void AppSyncLifecycleInvariantsHoldAcrossShellAndPages()
    {
        string appRoot = Path.Combine(FindSrcRoot(), "ExHyperV.App");
        string mainWindow = File.ReadAllText(Path.Combine(appRoot, "UI", "Shell", "MainWindow.xaml.cs"));
        string vmPage = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "VirtualMachinesPage.xaml.cs"));
        string vmVm = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "VirtualMachinesPageViewModel.cs"));
        string hostPage = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "Host", "HostPage.xaml.cs"));
        string dashboard = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Dashboard", "VmDashboardView.xaml.cs"));
        string settingsBase = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "VmSettingsView.cs"));
        string pcieView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "Pcie", "VmPcieSettingsView.cs"));
        string checkpointView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "VmCheckpointSettingsView.cs"));

        // Window focus & visibility notifications with cooldown
        Assert.Contains("NotifyWindowFocused()", mainWindow);
        Assert.Contains("FocusSyncCooldown", mainWindow);

        // VM sidebar 5s periodic sync + decoupled background query + non-blocked clicks + clean disposal
        Assert.Contains("SidebarSyncInterval", vmPage);
        Assert.DoesNotContain("ViewModel.RefreshCommand.IsRunning", vmPage.Split("OnVmListSelectionChanged")[1].Split('\n')[1]);
        Assert.Contains("await ViewModel.DisposeAsync()", vmPage);
        Assert.Contains("SilentRefreshAsync", vmVm);
        Assert.Contains("SetSidebarRebuildDeferred", vmVm);

        // HostPage lifecycle: zero bare fire-and-forget _ = EnsureRequiredSlicesAsync
        Assert.DoesNotContain("_ = EnsureRequiredSlicesAsync", hostPage);
        Assert.Contains("SlowSliceSyncInterval", hostPage);
        Assert.Contains("sliceSyncTimer.Stop()", hostPage);
        Assert.Contains("InvalidateHostSwitchInventory()", hostPage);

        // Dashboard + Settings + PCIe + Checkpoint guards
        Assert.Contains("ConfigurationRevalidateInterval", dashboard);
        Assert.Contains("PeriodicRevalidateInterval", settingsBase);
        Assert.Contains("HasFocusedInputOrPopup", settingsBase);
        Assert.Contains("TimeSpan.FromSeconds(30)", pcieView);
        Assert.Contains("isContextMenuOpen", checkpointView);
        Assert.Contains("PendingWrites.ContainsKey(vmId)", checkpointView);
    }
}
