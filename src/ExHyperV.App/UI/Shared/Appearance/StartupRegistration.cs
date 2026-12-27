using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Xml.Linq;
using ExHyperV.App.Localization;
using Microsoft.Win32;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static unsafe partial class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyKey = @"Software\ExHyperV";
    private const string Entry = "ExHyperV";
    internal const string TaskName = "ExHyperV";
    internal const string LoginArgument = "--login";
    private static readonly XNamespace TaskNs = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal interface ITaskStore
    {
        string? ReadXml(string taskName);
        void RegisterXml(string taskName, string xml);
        void Delete(string taskName);
    }

    internal static string ApplicationPath =>
        Environment.GetEnvironmentVariable("EXHYPERV_PORTABLE_LAUNCHER") ?? Environment.ProcessPath ?? "";

    private static string CurrentUserSid =>
        WindowsIdentity.GetCurrent().User?.Value
        ?? throw new InvalidOperationException("Current user SID is unavailable.");

    internal static bool IsEnabled() =>
        IsEnabled(WindowsTaskSchedulerStore.Instance.ReadXml(TaskName), ApplicationPath, CurrentUserSid);

    internal static bool IsEnabled(string? xml, string path, string userSid)
    {
        if (xml == null) return false;
        var root = XElement.Parse(xml);
        var ns = root.Name.Namespace;
        if (!IsTaskOwnedBy(xml, path, userSid) || !File.Exists(path)) return false;
        if ((bool?)root.Element(ns + "Settings")?.Element(ns + "Enabled") == false) return false;
        return root.Element(ns + "Triggers")?.Elements(ns + "LogonTrigger").Any(trigger =>
            (bool?)trigger.Element(ns + "Enabled") != false &&
            (trigger.Element(ns + "UserId")?.Value.Trim() is not { Length: > 0 } id ||
             MatchesUser(id, userSid))) == true;
    }

    private static bool MatchesUser(string userId, string userSid)
    {
        if (string.Equals(userId, userSid, StringComparison.OrdinalIgnoreCase)) return true;
        if (userId.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return false;

        // Task Scheduler can round-trip the same SID as a qualified account name.
        try
        {
            var sid = (SecurityIdentifier)new NTAccount(userId).Translate(typeof(SecurityIdentifier));
            return string.Equals(sid.Value, userSid, StringComparison.OrdinalIgnoreCase);
        }
        catch (SystemException)
        {
            // An invalid or unmapped account must never establish ownership.
            return false;
        }
    }

    internal static string? Save(bool enabled, Func<string?> saveSettings, string? registeredPath) =>
        Update(Registry.CurrentUser, WindowsTaskSchedulerStore.Instance, ApplicationPath, CurrentUserSid,
            enabled, saveSettings, registeredPath: registeredPath);

    internal static void MigrateLegacy(bool enabled, Action<Exception>? onError = null)
    {
        try
        {
            Update(Registry.CurrentUser, WindowsTaskSchedulerStore.Instance, ApplicationPath, CurrentUserSid, enabled, saveSettings: null);
        }
        catch (Exception error)
        {
            onError?.Invoke(error);
        }
    }

    // A null save callback means migration: only convert legacy Run entries owned by this copy.
    internal static string? Update(
        RegistryKey user,
        ITaskStore store,
        string path,
        string userSid,
        bool enabled,
        Func<string?>? saveSettings,
        Func<string, string>? localize = null,
        string? registeredPath = null)
    {
        localize ??= L10n.Get;
        using var existingRunKey = user.OpenSubKey(RunKey);
        string? previousRun = existingRunKey?.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        using var legacyKey = user.OpenSubKey(LegacyKey);
        bool ownsLegacyPath = string.Equals(legacyKey?.GetValue("StartupPath") as string, path, StringComparison.OrdinalIgnoreCase);
        bool ownsLegacyRun = IsLegacyEntryForPath(previousRun, path, ownsLegacyPath);

        if (saveSettings == null)
        {
            if (!ownsLegacyRun) return null;
            if (enabled)
            {
                ValidateExecutablePath(path, localize);
                string? existingTaskXml = store.ReadXml(TaskName);
                if (existingTaskXml == null)
                    store.RegisterXml(TaskName, BuildTaskXml(path, userSid));
            }
            CleanupLegacyRunEntry(user, ownsLegacyRun, ownsLegacyPath);
            return null;
        }

        string? previousTaskXml = store.ReadXml(TaskName);
        bool taskBelongsToOther = previousTaskXml != null && !IsTaskOwnedBy(previousTaskXml, path, userSid);
        if (taskBelongsToOther)
        {
            if (!enabled) return saveSettings();
            // Only repair a moved installation on an explicit enable, never on launch.
            if (string.IsNullOrEmpty(registeredPath) || !IsTaskOwnedBy(previousTaskXml!, registeredPath, userSid)
                || !IsMissingExecutable(registeredPath))
                throw new IOException(localize("Settings_StartupConflict"));
        }

        if (enabled)
        {
            ValidateExecutablePath(path, localize);
            store.RegisterXml(TaskName, BuildTaskXml(path, userSid));
        }
        else if (previousTaskXml != null)
        {
            store.Delete(TaskName);
        }

        bool saved = false;
        try
        {
            string? error = saveSettings();
            saved = error == null;
            if (!saved) return error;
        }
        finally
        {
            if (!saved)
            {
                try
                {
                    if (previousTaskXml != null) store.RegisterXml(TaskName, previousTaskXml);
                    else if (enabled) store.Delete(TaskName);
                }
                catch (Exception ex) { AppDiagnostics.Failure("Startup", "RegistrationRollbackFailed", ex, TraceEventType.Warning); }
            }
        }

        CleanupLegacyRunEntry(user, ownsLegacyRun, ownsLegacyPath);
        return null;
    }

    internal static string BuildTaskXml(string executablePath, string userSid)
    {
        string command = executablePath.Contains(' ') ? $"\"{executablePath}\"" : executablePath;
        string? workingDir = Path.GetDirectoryName(executablePath);
        var exec = new XElement(TaskNs + "Exec",
            new XElement(TaskNs + "Command", command),
            new XElement(TaskNs + "Arguments", LoginArgument));
        if (!string.IsNullOrWhiteSpace(workingDir))
            exec.Add(new XElement(TaskNs + "WorkingDirectory", workingDir));

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-16", null),
            new XElement(TaskNs + "Task",
                new XAttribute("version", "1.2"),
                new XElement(TaskNs + "RegistrationInfo",
                    new XElement(TaskNs + "Description", "Start ExHyperV automatically at user sign-in.")),
                new XElement(TaskNs + "Triggers",
                    new XElement(TaskNs + "LogonTrigger",
                        new XElement(TaskNs + "Enabled", "true"),
                        new XElement(TaskNs + "UserId", userSid))),
                new XElement(TaskNs + "Principals",
                    new XElement(TaskNs + "Principal",
                        new XAttribute("id", "Author"),
                        new XElement(TaskNs + "UserId", userSid),
                        new XElement(TaskNs + "LogonType", "InteractiveToken"),
                        new XElement(TaskNs + "RunLevel", "HighestAvailable"))),
                new XElement(TaskNs + "Settings",
                    new XElement(TaskNs + "MultipleInstancesPolicy", "IgnoreNew"),
                    new XElement(TaskNs + "DisallowStartIfOnBatteries", "false"),
                    new XElement(TaskNs + "StopIfGoingOnBatteries", "false"),
                    new XElement(TaskNs + "AllowHardTerminate", "false"),
                    new XElement(TaskNs + "StartWhenAvailable", "false"),
                    new XElement(TaskNs + "RunOnlyIfNetworkAvailable", "false"),
                    new XElement(TaskNs + "IdleSettings",
                        new XElement(TaskNs + "StopOnIdleEnd", "false"),
                        new XElement(TaskNs + "RestartOnIdle", "false")),
                    new XElement(TaskNs + "AllowStartOnDemand", "true"),
                    new XElement(TaskNs + "Enabled", "true"),
                    new XElement(TaskNs + "Hidden", "false"),
                    new XElement(TaskNs + "RunOnlyIfIdle", "false"),
                    new XElement(TaskNs + "WakeToRun", "false"),
                    new XElement(TaskNs + "ExecutionTimeLimit", "PT0S"),
                    new XElement(TaskNs + "Priority", "5")),
                new XElement(TaskNs + "Actions",
                    new XAttribute("Context", "Author"),
                    exec)));
        return doc.Declaration + Environment.NewLine + doc.Root;
    }

    internal static bool IsTaskOwnedBy(string xml, string executablePath, string userSid)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var root = doc.Root;
            if (root == null) return false;
            var ns = root.Name.Namespace;
            var actions = root.Element(ns + "Actions");
            if (actions == null || actions.Elements().Count() != 1) return false;
            var exec = actions.Element(ns + "Exec");
            string? command = exec?.Element(ns + "Command")?.Value?.Trim();
            string? args = exec?.Element(ns + "Arguments")?.Value?.Trim();
            string? principalSid = root.Element(ns + "Principals")?.Element(ns + "Principal")?.Element(ns + "UserId")?.Value?.Trim();
            if (string.IsNullOrWhiteSpace(command)) return false;
            string normalizedCommand = command.Trim('"');
            if (!string.Equals(normalizedCommand, executablePath, StringComparison.OrdinalIgnoreCase)) return false;
            if (!string.Equals(args, LoginArgument, StringComparison.Ordinal)) return false;
            return string.IsNullOrEmpty(principalSid) || MatchesUser(principalSid, userSid);
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Startup", "TaskInspectionFailed", ex, TraceEventType.Warning);
            return false;
        }
    }

    private static bool IsMissingExecutable(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return false;
        try { _ = File.GetAttributes(path); }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException)
        {
            // A missing volume must not be mistaken for a moved folder.
            string? root = Path.GetPathRoot(path);
            return root != null && Directory.Exists(root) && new DriveInfo(root).DriveType == DriveType.Fixed;
        }
        return false;
    }

    private static void ValidateExecutablePath(string path, Func<string, string> localize)
    {
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException(localize("Settings_StartupPathUnavailable"));
    }

    private static void CleanupLegacyRunEntry(RegistryKey user, bool ownsLegacyRun, bool ownsLegacyPath)
    {
        if (ownsLegacyRun)
        {
            try
            {
                using var run = user.OpenSubKey(RunKey, writable: true);
                run?.DeleteValue(Entry, throwOnMissingValue: false);
            }
            catch { }
        }
        if (ownsLegacyPath)
        {
            try
            {
                using var writable = user.OpenSubKey(LegacyKey, writable: true);
                writable?.DeleteValue("StartupPath", throwOnMissingValue: false);
            }
            catch { }
        }
    }

    // Match previous releases' Run entries owned by this copy: either the former *.Startup.exe
    // companion launcher or the earlier PowerShell RunAs command referencing StartupPath.
    internal static bool IsLegacyEntryForPath(string? value, string path, bool ownsLegacyPath)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            string companion = Path.ChangeExtension(path, ".Startup.exe");
            if (string.Equals(value, $"\"{companion}\" {LoginArgument}", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        if (!ownsLegacyPath) return false;
        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return value == $"\"{powershell}\" -NoProfile -NonInteractive -WindowStyle Hidden -Command " +
            $"\"Start-Process -Verb RunAs -FilePath (Get-ItemPropertyValue HKCU:\\Software\\ExHyperV StartupPath) -ArgumentList '{LoginArgument}'\"";
    }

    // Native Task Scheduler 2.0 COM client (zero external process, zero temp XML file, NativeAOT-safe).
    internal sealed partial class WindowsTaskSchedulerStore : ITaskStore
    {
        internal static readonly WindowsTaskSchedulerStore Instance = new();

        private static readonly Guid ClsidTaskScheduler = new("0f87369f-a4e5-4cfc-bd3e-73e6154572dd");
        private static readonly Guid IidITaskService = new("2faba4c7-4da9-4013-9697-20cc3fd40f85");
        private const uint ClsctxInprocServer = 1;
        private const uint CoinitMultithreaded = 0;
        private const int RpcEChangedMode = unchecked((int)0x80010106);
        private const int HResultFileNotFound = unchecked((int)0x80070002);
        private const int HResultPathNotFound = unchecked((int)0x80070003);
        private const int TaskCreateOrUpdate = 6;
        private const int TaskLogonInteractiveToken = 3;

        [StructLayout(LayoutKind.Sequential, Size = 24)]
        private struct Variant
        {
            public ushort Vt;
        }

        public string? ReadXml(string taskName) => WithRootFolder(folder =>
        {
            nint bstrName = Marshal.StringToBSTR(taskName);
            nint task = 0;
            try
            {
                int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(folder, 13))(folder, bstrName, &task);
                if (hr is HResultFileNotFound or HResultPathNotFound) return null;
                ThrowIfFailed(hr);
                nint bstrXml = 0;
                try
                {
                    ThrowIfFailed(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(task, 20))(task, &bstrXml));
                    return bstrXml == 0 ? null : Marshal.PtrToStringBSTR(bstrXml);
                }
                finally
                {
                    if (bstrXml != 0) Marshal.FreeBSTR(bstrXml);
                }
            }
            finally
            {
                if (task != 0) Release(task);
                Marshal.FreeBSTR(bstrName);
            }
        });

        public void RegisterXml(string taskName, string xml) => WithRootFolder(folder =>
        {
            nint bstrName = Marshal.StringToBSTR(taskName);
            nint bstrXml = Marshal.StringToBSTR(xml);
            nint registered = 0;
            try
            {
                Variant empty = default;
                int hr = ((delegate* unmanaged[Stdcall]<nint, nint, nint, int, Variant, Variant, int, Variant, nint*, int>)Slot(folder, 16))(
                    folder, bstrName, bstrXml, TaskCreateOrUpdate, empty, empty, TaskLogonInteractiveToken, empty, &registered);
                ThrowIfFailed(hr);
                return 0;
            }
            finally
            {
                if (registered != 0) Release(registered);
                Marshal.FreeBSTR(bstrXml);
                Marshal.FreeBSTR(bstrName);
            }
        });

        public void Delete(string taskName) => WithRootFolder(folder =>
        {
            nint bstrName = Marshal.StringToBSTR(taskName);
            try
            {
                int hr = ((delegate* unmanaged[Stdcall]<nint, nint, int, int>)Slot(folder, 15))(folder, bstrName, 0);
                if (hr is HResultFileNotFound or HResultPathNotFound) return 0;
                ThrowIfFailed(hr);
                return 0;
            }
            finally
            {
                Marshal.FreeBSTR(bstrName);
            }
        });

        private static T WithRootFolder<T>(Func<nint, T> action)
        {
            int initHr = CoInitializeEx(0, CoinitMultithreaded);
            bool uninit = initHr is 0 or 1;
            if (!uninit && initHr != RpcEChangedMode) ThrowIfFailed(initHr);

            nint service = 0;
            nint folder = 0;
            nint bstrRoot = 0;
            try
            {
                Guid clsid = ClsidTaskScheduler;
                Guid iid = IidITaskService;
                ThrowIfFailed(CoCreateInstance(&clsid, 0, ClsctxInprocServer, &iid, &service));
                Variant empty = default;
                ThrowIfFailed(((delegate* unmanaged[Stdcall]<nint, Variant, Variant, Variant, Variant, int>)Slot(service, 10))(
                    service, empty, empty, empty, empty));
                bstrRoot = Marshal.StringToBSTR("\\");
                ThrowIfFailed(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(service, 7))(service, bstrRoot, &folder));
                return action(folder);
            }
            finally
            {
                if (bstrRoot != 0) Marshal.FreeBSTR(bstrRoot);
                if (folder != 0) Release(folder);
                if (service != 0) Release(service);
                if (uninit) CoUninitialize();
            }
        }

        private static nint Slot(nint comObject, int index) => (*((nint**)comObject))[index];

        private static void Release(nint comObject) =>
            ((delegate* unmanaged[Stdcall]<nint, uint>)Slot(comObject, 2))(comObject);

        private static void ThrowIfFailed(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        [LibraryImport("ole32.dll")]
        private static partial int CoInitializeEx(nint reserved, uint coInit);

        [LibraryImport("ole32.dll")]
        private static partial void CoUninitialize();

        [LibraryImport("ole32.dll")]
        private static partial int CoCreateInstance(Guid* rclsid, nint pUnkOuter, uint dwClsContext, Guid* riid, nint* ppv);
    }
}
