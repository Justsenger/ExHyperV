using System.Security.Principal;
using System.Xml.Linq;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.Win32;

namespace ExHyperV.Core.Tests.Regression.App;

[TestClass]
[TestCategory("Regression")]
public sealed class StartupRegistrationTests
{
    private sealed class MemoryTaskStore : StartupRegistration.ITaskStore
    {
        public Dictionary<string, string> Tasks { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? ReadXml(string taskName) => Tasks.TryGetValue(taskName, out string? xml) ? xml : null;
        public void RegisterXml(string taskName, string xml) => Tasks[taskName] = xml;
        public void Delete(string taskName) => Tasks.Remove(taskName);
    }

    private static string CreateTempExe(out string dir, string fileName = "ExHyperV.exe")
    {
        dir = Path.Combine(Path.GetTempPath(), "ExHyperV-StartupTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string exe = Path.Combine(dir, fileName);
        File.WriteAllBytes(exe, [0x4D, 0x5A]);
        return exe;
    }

    private static RegistryKey CreateIsolatedUserRoot(out string subKeyPath)
    {
        subKeyPath = @"Software\ExHyperV-Test-" + Guid.NewGuid().ToString("N");
        return Registry.CurrentUser.CreateSubKey(subKeyPath);
    }

    [TestMethod]
    public void BuildTaskXml_SetsHighestAvailableBatterySafeUnlimitedNormalPriorityAndQuotesSpaces()
    {
        const string sid = "S-1-5-21-100-200-300-1001";
        string path = @"C:\Program Files\ExHyperV 测试\ExHyperV.exe";
        string xml = StartupRegistration.BuildTaskXml(path, sid);

        var doc = XDocument.Parse(xml);
        var ns = doc.Root!.Name.Namespace;
        Assert.AreEqual("1.2", doc.Root.Attribute("version")?.Value);
        Assert.AreEqual(sid, doc.Root.Element(ns + "Triggers")?.Element(ns + "LogonTrigger")?.Element(ns + "UserId")?.Value);
        var principal = doc.Root.Element(ns + "Principals")?.Element(ns + "Principal");
        Assert.AreEqual(sid, principal?.Element(ns + "UserId")?.Value);
        Assert.AreEqual("InteractiveToken", principal?.Element(ns + "LogonType")?.Value);
        Assert.AreEqual("HighestAvailable", principal?.Element(ns + "RunLevel")?.Value);

        var settings = doc.Root.Element(ns + "Settings");
        Assert.AreEqual("false", settings?.Element(ns + "DisallowStartIfOnBatteries")?.Value);
        Assert.AreEqual("false", settings?.Element(ns + "StopIfGoingOnBatteries")?.Value);
        Assert.AreEqual("PT0S", settings?.Element(ns + "ExecutionTimeLimit")?.Value);
        Assert.AreEqual("5", settings?.Element(ns + "Priority")?.Value);

        var exec = doc.Root.Element(ns + "Actions")?.Element(ns + "Exec");
        Assert.AreEqual($"\"{path}\"", exec?.Element(ns + "Command")?.Value);
        Assert.AreEqual("--login", exec?.Element(ns + "Arguments")?.Value);
        Assert.AreEqual(@"C:\Program Files\ExHyperV 测试", exec?.Element(ns + "WorkingDirectory")?.Value);

        Assert.IsTrue(StartupRegistration.IsTaskOwnedBy(xml, path, sid));
        Assert.IsFalse(StartupRegistration.IsTaskOwnedBy(xml, @"D:\Other\ExHyperV.exe", sid));
        Assert.IsFalse(StartupRegistration.IsTaskOwnedBy(xml, path, "S-1-5-21-999-999-999-1002"));
    }

    [TestMethod]
    public void Update_RegistersDeletesRollsBackAndDetectsConflictWithoutCompanionFiles()
    {
        const string sid = "S-1-5-21-100-200-300-1001";
        string exe = CreateTempExe(out string dir, "ExHyperV_V2.0.0-Beta1216_x64.exe");
        using var userRoot = CreateIsolatedUserRoot(out string regSubKey);
        try
        {
            var store = new MemoryTaskStore();
            // Enable creates scheduled task and leaves zero companion .Startup.exe files next to portable EXE.
            Assert.IsNull(StartupRegistration.Update(userRoot, store, exe, sid, enabled: true, saveSettings: () => null));
            Assert.IsTrue(store.Tasks.ContainsKey(StartupRegistration.TaskName));
            Assert.IsTrue(StartupRegistration.IsTaskOwnedBy(store.Tasks[StartupRegistration.TaskName], exe, sid));
            Assert.HasCount(1, Directory.GetFiles(dir), "Task Scheduler startup must not create companion .Startup.exe files.");

            // Rollback on settings save error restores previous task XML.
            string originalXml = store.Tasks[StartupRegistration.TaskName];
            Assert.AreEqual("disk full", StartupRegistration.Update(userRoot, store, exe, sid, enabled: false, saveSettings: () => "disk full"));
            Assert.AreEqual(originalXml, store.Tasks[StartupRegistration.TaskName]);

            // Disable deletes task cleanly.
            Assert.IsNull(StartupRegistration.Update(userRoot, store, exe, sid, enabled: false, saveSettings: () => null));
            Assert.IsFalse(store.Tasks.ContainsKey(StartupRegistration.TaskName));

            // Foreign copy's task blocks enable with conflict, while disable leaves foreign task untouched.
            string otherXml = StartupRegistration.BuildTaskXml(@"D:\OtherCopy\ExHyperV.exe", sid);
            store.Tasks[StartupRegistration.TaskName] = otherXml;
            var conflict = Assert.ThrowsExactly<IOException>(() =>
                StartupRegistration.Update(userRoot, store, exe, sid, enabled: true, saveSettings: () => null, localize: key => key));
            Assert.AreEqual("Settings_StartupConflict", conflict.Message);
            Assert.AreEqual(otherXml, store.Tasks[StartupRegistration.TaskName]);

            Assert.IsNull(StartupRegistration.Update(userRoot, store, exe, sid, enabled: false, saveSettings: () => null, localize: key => key));
            Assert.AreEqual(otherXml, store.Tasks[StartupRegistration.TaskName]);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(regSubKey, throwOnMissingSubKey: false);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void MigrateLegacy_ConvertsCompanionStartupRunEntryAndRemovesLegacyRegistryValue()
    {
        const string sid = "S-1-5-21-100-200-300-1001";
        string exe = CreateTempExe(out string dir);
        using var userRoot = CreateIsolatedUserRoot(out string regSubKey);
        try
        {
            string companion = Path.ChangeExtension(exe, ".Startup.exe");
            using (var run = userRoot.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                run.SetValue("ExHyperV", $"\"{companion}\" --login");

            var store = new MemoryTaskStore();
            Assert.IsNull(StartupRegistration.Update(userRoot, store, exe, sid, enabled: true, saveSettings: null));

            Assert.IsTrue(store.Tasks.ContainsKey(StartupRegistration.TaskName));
            Assert.IsTrue(StartupRegistration.IsTaskOwnedBy(store.Tasks[StartupRegistration.TaskName], exe, sid));
            using var verifyRun = userRoot.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            Assert.IsNull(verifyRun?.GetValue("ExHyperV"), "Legacy HKCU Run entry must be removed after migration.");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(regSubKey, throwOnMissingSubKey: false);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [TestMethod]
    public void StartupState_RequiresEnabledTaskAndMatchingLogonTrigger()
    {
        const string sid = "S-1-5-21-100-200-300-1001";
        string exe = CreateTempExe(out string dir);
        try
        {
            string xml = StartupRegistration.BuildTaskXml(exe, sid);
            Assert.IsTrue(StartupRegistration.IsEnabled(xml, exe, sid));
            Assert.IsFalse(StartupRegistration.IsEnabled(null, exe, sid));
            Assert.IsFalse(StartupRegistration.IsEnabled(xml, exe, sid + "2"));
            Assert.IsFalse(StartupRegistration.IsEnabled(xml, exe + ".other", sid));
            Assert.ThrowsExactly<System.Xml.XmlException>(() => StartupRegistration.IsEnabled("<", exe, sid));
            var root = XElement.Parse(xml);
            var ns = root.Name.Namespace;
            var enabled = root.Element(ns + "Settings")!.Element(ns + "Enabled")!;
            enabled.SetValue(false);
            Assert.IsFalse(StartupRegistration.IsEnabled(root.ToString(), exe, sid));
            enabled.SetValue(true);
            var trigger = root.Descendants(ns + "LogonTrigger").Single();
            trigger.Element(ns + "Enabled")!.SetValue(false);
            Assert.IsFalse(StartupRegistration.IsEnabled(root.ToString(), exe, sid));
            trigger.Element(ns + "Enabled")!.SetValue(true);
            trigger.Element(ns + "UserId")!.SetValue(sid + "2");
            Assert.IsFalse(StartupRegistration.IsEnabled(root.ToString(), exe, sid));
            trigger.Remove();
            Assert.IsFalse(StartupRegistration.IsEnabled(root.ToString(), exe, sid));
            File.Delete(exe);
            Assert.IsFalse(StartupRegistration.IsEnabled(xml, exe, sid));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void StartupRepair_ProtectsExistingCopyAndRollsBackFailedSave(bool moveFolder)
    {
        const string sid = "S-1-5-21-100-200-300-1001";
        string exe = CreateTempExe(out string dir);
        using var userRoot = CreateIsolatedUserRoot(out string key);
        try
        {
            string oldDir = Directory.CreateDirectory(Path.Combine(dir, "Original")).FullName;
            string old = Path.Combine(oldDir, "ExHyperV.exe");
            File.Copy(exe, old);
            string xml = StartupRegistration.BuildTaskXml(old, sid);
            var store = new MemoryTaskStore();
            store.RegisterXml(StartupRegistration.TaskName, xml);
            string? Repair(string? error) => StartupRegistration.Update(userRoot, store, exe, sid, true, () => error, k => k, old);
            Assert.ThrowsExactly<IOException>(() => Repair(null));
            File.Delete(old);
            if (moveFolder) Directory.Delete(oldDir);
            Assert.AreEqual("disk full", Repair("disk full"));
            Assert.AreEqual(xml, store.ReadXml(StartupRegistration.TaskName));
            Assert.IsNull(Repair(null));
            Assert.IsTrue(StartupRegistration.IsEnabled(store.ReadXml(StartupRegistration.TaskName), exe, sid));
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
            Directory.Delete(dir, recursive: true);
        }
    }

    [TestMethod]
    public void WindowsTaskSchedulerStore_LiveComRoundTripWhenElevated()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var identity = WindowsIdentity.GetCurrent();
        bool elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        if (!elevated) return;

        string sid = identity.User!.Value;
        string exe = CreateTempExe(out string dir, "ExHyperV 测试.exe");
        string taskName = "ExHyperV-UnitTest-" + Guid.NewGuid().ToString("N");
        var store = StartupRegistration.WindowsTaskSchedulerStore.Instance;
        try
        {
            Assert.IsNull(store.ReadXml(taskName));
            string xml = StartupRegistration.BuildTaskXml(exe, sid);
            store.RegisterXml(taskName, xml);

            string? roundTripped = store.ReadXml(taskName);
            Assert.IsNotNull(roundTripped);
            Assert.IsTrue(StartupRegistration.IsTaskOwnedBy(roundTripped, exe, sid),
                $"Round-tripped XML did not match owner:{Environment.NewLine}{roundTripped}");

            store.Delete(taskName);
            Assert.IsNull(store.ReadXml(taskName));
        }
        finally
        {
            try { store.Delete(taskName); } catch { }
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
