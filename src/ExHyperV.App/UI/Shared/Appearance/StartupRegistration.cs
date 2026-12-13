using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using Microsoft.Win32;

namespace ExHyperV.App.UI.Shared.Appearance;

internal static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyKey = @"Software\ExHyperV";
    private const string Entry = "ExHyperV";
    internal const string LoginArgument = "--login";

    private static string ApplicationPath =>
        Environment.GetEnvironmentVariable("EXHYPERV_PORTABLE_LAUNCHER") ?? Environment.ProcessPath ?? "";

    internal static string? Save(bool enabled, Func<string?> saveSettings) =>
        Update(Registry.CurrentUser, ApplicationPath, enabled, saveSettings);

    internal static void MigrateLegacy(bool enabled)
    {
        try { Update(Registry.CurrentUser, ApplicationPath, enabled, null); }
        catch (Exception error) { AppDiagnostics.Failure("Settings", "StartupMigrationFailed", error); }
    }

    // A null save callback means migration. Never recreate a missing or externally disabled entry.
    internal static string? Update(RegistryKey user, string path, bool enabled, Func<string?>? saveSettings)
    {
        using var existing = user.OpenSubKey(RunKey);
        string? previous = existing?.GetValue(Entry, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        using var legacy = user.OpenSubKey(LegacyKey);
        bool ownsLegacyPath = string.Equals(legacy?.GetValue("StartupPath") as string, path, StringComparison.OrdinalIgnoreCase);
        bool migrating = ownsLegacyPath && IsLegacyEntry(previous);
        if (saveSettings == null && !migrating) return null;

        string launcher = Path.ChangeExtension(path, ".Startup.exe");
        string command = $"\"{launcher}\" {LoginArgument}";
        if (previous != null && !migrating && !string.Equals(previous, command, StringComparison.OrdinalIgnoreCase))
        {
            // The shared setting can also belong to another installed or portable copy.
            if (!enabled) return saveSettings?.Invoke();
            throw new IOException(L10n.Get("Settings_StartupConflict"));
        }
        if (enabled) EnsureLauncher(path, launcher);
        using var run = user.CreateSubKey(RunKey);
        void Write(string? value)
        {
            if (value == null) run.DeleteValue(Entry, throwOnMissingValue: false);
            else run.SetValue(Entry, value, RegistryValueKind.String);
        }

        Write(enabled ? command : null);
        bool saved = false;
        try
        {
            string? error = saveSettings?.Invoke();
            saved = error == null;
            if (!saved) return error;
        }
        finally
        {
            if (!saved) Write(previous);
        }
        if (ownsLegacyPath)
        {
            try
            {
                using var writable = user.OpenSubKey(LegacyKey, writable: true);
                writable?.DeleteValue("StartupPath", throwOnMissingValue: false);
            }
            catch (Exception error) { AppDiagnostics.Failure("Settings", "LegacyStartupCleanupFailed", error); }
        }
        return null;
    }

    private static void EnsureLauncher(string path, string launcher)
    {
        string bundled = Path.Combine(AppContext.BaseDirectory, "ExHyperV.Startup.exe");
        if (!Path.IsPathFullyQualified(path) || !File.Exists(path) || !File.Exists(bundled)
            || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            throw new IOException(L10n.Get("Settings_StartupPathUnavailable"));

        // Portable builds unpack into a transient directory. Keep a visible companion next
        // to the original portable executable and never overwrite another file.
        if (string.Equals(launcher, bundled, StringComparison.OrdinalIgnoreCase)) return;
        if (!File.Exists(launcher)) File.Copy(bundled, launcher, overwrite: false);
        else if (new FileInfo(launcher).Length != new FileInfo(bundled).Length ||
            !File.ReadAllBytes(launcher).AsSpan().SequenceEqual(File.ReadAllBytes(bundled)))
            throw new IOException(L10n.Get("Settings_StartupConflict"));
    }

    // Match only the exact previous release's value. Never execute registry content.
    private static bool IsLegacyEntry(string? value)
    {
        string powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        return value == $"\"{powershell}\" -NoProfile -NonInteractive -WindowStyle Hidden -Command " +
            $"\"Start-Process -Verb RunAs -FilePath (Get-ItemPropertyValue HKCU:\\Software\\ExHyperV StartupPath) -ArgumentList '{LoginArgument}'\"";
    }
}
