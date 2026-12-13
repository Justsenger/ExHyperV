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
    public void ReenteringConfigurationResetsDiskChoicesOnlyForChangedMedia()
    {
        string directory = Path.Combine(FindSrcRoot(), "ExHyperV.App", "UI", "Pages", "VirtualMachines");
        string view = File.ReadAllText(Path.Combine(directory, "VmAddView.cs"));
        int start = view.IndexOf("private void MoveToConfiguration(", StringComparison.Ordinal);
        string transition = view[start..view.IndexOf("private void CancelProbe()", start, StringComparison.Ordinal)];
        Assert.Contains("!string.Equals(mediaPath, path, StringComparison.OrdinalIgnoreCase)", transition);
        int guard = transition.IndexOf("if (mediaChanged)", StringComparison.Ordinal);
        int end = transition.IndexOf('}', guard);
        Assert.Contains("diskMode.SelectedIndex = 0;", transition[guard..end]);
        Assert.Contains("diffDisk.IsOn = false;", transition[guard..end]);
        Assert.DoesNotContain("ResetConfiguration()", transition);
    }

    [TestMethod]
    public void AddVmOpensWithoutHostDiagnosticsAndCoreChecksBeforeProvisioning()
    {
        string src = FindSrcRoot();
        string directory = Path.Combine(src, "ExHyperV.App", "UI", "Pages", "VirtualMachines");
        string page = File.ReadAllText(Path.Combine(directory, "VirtualMachinesPage.xaml.cs"));
        Assert.DoesNotContain("GetHyperVDiagnosticsAsync", page);
        Assert.DoesNotContain("AddVmButton.IsEnabled", page);
        Assert.Contains("await AddVmView.ActivateAsync()", page);
        string create = File.ReadAllText(Path.Combine(src, "ExHyperV.Core", "Management", "VirtualMachines",
            "Instances", "Creation", "VmCreateService.cs"));
        int check = create.IndexOf("await HyperVHostService.GetHyperVDiagnosticsAsync()", StringComparison.Ordinal);
        int provision = create.IndexOf("HostOpenHclService.GrantFirmwareReadAccess", StringComparison.Ordinal);
        Assert.IsTrue(check >= 0 && provision > check);
        Assert.Contains("hvStatus.StatusText", create[check..provision]);
    }

    [TestMethod]
    public void SidebarSearchIgnoresOuterWhitespaceAndPreservesSpacesInsideNames()
    {
        var id = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Assert.IsTrue(VmSidebarSyncRules.MatchesSearch("SampleVm11", id, ""));
        Assert.IsTrue(VmSidebarSyncRules.MatchesSearch("SampleVm11", id, "   "));
        Assert.IsTrue(VmSidebarSyncRules.MatchesSearch("SampleVm11", id, "\t samplevm11 \u3000"));
        Assert.IsTrue(VmSidebarSyncRules.MatchesSearch("SampleVm11", id, " 11111111-2222 "));
        Assert.IsTrue(VmSidebarSyncRules.MatchesSearch("NewVM (2)", id, " NewVM (2) "));
        Assert.IsFalse(VmSidebarSyncRules.MatchesSearch("NewVM (2)", id, "NewVM(2)"));
        Assert.IsFalse(VmSidebarSyncRules.MatchesSearch("SampleVm11", id, " SampleVm10 "));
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
        string hostSampler = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "Host", "HostTelemetrySampler.cs"));
        string dashboard = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Dashboard", "VmDashboardView.xaml.cs"));
        string dashboardSettings = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Dashboard", "VmDashboardView.Settings.cs"));
        string vmInfoCache = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "VmInfoCache.cs"));
        string vmAddView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "VmAddView.cs"));
        string settingsBase = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "VmSettingsView.cs"));
        string pcieView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "Pcie", "VmPcieSettingsView.cs"));
        string checkpointView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "VmCheckpointSettingsView.cs"));
        string gpuView = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Settings", "Gpu", "VmGpuSettingsView.cs"));
        string consoleWindow = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Console", "ConsoleWindow.xaml.cs"));
        string consoleConnection = File.ReadAllText(Path.Combine(appRoot, "UI", "Pages", "VirtualMachines", "Console", "ConsoleWindow.Connection.cs"));
        string consoleCatalog = File.ReadAllText(Path.Combine(appRoot, "Backend", "Local", "ConsoleExtensionCatalog.cs"));
        string consoleConnector = File.ReadAllText(Path.Combine(appRoot, "UI", "Shared", "ConsoleHost", "ConsoleIpcHostConnector.cs"));
        string coreClient = File.ReadAllText(Path.Combine(FindSrcRoot(), "ExHyperV.Core", "Business", "Backends", "ConsoleIpc", "ConsoleIpcClient.cs"));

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
        Assert.Contains("r.Slot == slot", settingsBase);
        Assert.Contains("AreAssignmentsEqual", gpuView);
        Assert.Contains("AreHostGpusEqual", gpuView);
        Assert.Contains("TimeSpan.FromSeconds(30)", pcieView);
        Assert.Contains("isContextMenuOpen", checkpointView);
        Assert.Contains("PendingWrites.ContainsKey(vmId)", checkpointView);

        // Bounded WMI/Query cancellation (.WaitAsync) + bounded StopAsync drains + async console IPC
        Assert.Contains("Task.WhenAll(tasks).WaitAsync(cancellationToken)", hostSampler);
        Assert.Contains("queryTask.WaitAsync(cancellationToken)", hostSampler);
        Assert.Contains("sampler.LoadSlicesAsync(baseSnapshot, remaining, token), token).WaitAsync(token)", hostPage);
        Assert.Contains("currentSampleTask.WaitAsync(token)", hostPage);
        Assert.Contains("SampleDevicesAsync(currentInv, devices, network, scope, refreshVms, token, vmQuery), token).WaitAsync(token)", hostPage);
        Assert.Contains("UiEvent.WaitBoundedAsync(", hostPage);
        Assert.Contains("UiEvent.WaitBoundedAsync(", dashboard);
        Assert.Contains("first = await read.WaitAsync(token)", dashboard);
        Assert.Contains("Task.WhenAny(firstWork, detailWork).WaitAsync(token)", dashboard);
        Assert.Contains("sampleTask.WaitAsync(token)", dashboard);
        Assert.Contains("responseTask.WaitAsync(token)", dashboard);
        Assert.Contains("queryTask.WaitAsync(token)", dashboard);
        Assert.Contains("queryTask.WaitAsync(token)", dashboardSettings);
        Assert.Contains("queryTask.WaitAsync(token)", vmInfoCache);
        Assert.Contains("Task.WhenAll(responseTask, groupTask).WaitAsync(cancellationToken)", vmVm);
        Assert.Contains("UiEvent.WaitBoundedAsync(", vmPage);
        Assert.Contains("UiEvent.WaitBoundedAsync(", vmAddView);
        Assert.Contains("UiEvent.WaitBoundedAsync(", settingsBase);
        Assert.Contains("UiEvent.WaitBoundedAsync(", checkpointView);
        Assert.Contains("Task.WhenAll(stateTask, assignTask).WaitAsync(CancellationToken)", gpuView);
        Assert.Contains("UiEvent.WaitBoundedAsync(", consoleWindow);
        Assert.Contains("UiEvent.WaitBoundedAsync(", consoleConnection);
        Assert.Contains("queryTask.WaitAsync(token)", consoleConnection);
        Assert.DoesNotContain("ConsoleBackend.AllowsFallback(", consoleConnection);
        Assert.Contains("ConsoleBackend.AllowsFallbackAsync(", consoleConnection);
        Assert.Contains("AllowsFallbackAsync(", consoleCatalog);
        Assert.Contains("AllowsFallbackAsync(", consoleConnector);
        Assert.Contains("AllowsFallbackAsync(", coreClient);
    }
}
