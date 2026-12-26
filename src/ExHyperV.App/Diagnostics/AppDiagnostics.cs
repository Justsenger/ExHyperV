using System.Diagnostics;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Tools;

namespace ExHyperV.App.Diagnostics;

internal static partial class AppDiagnostics
{
    internal static string DataDirectory => DiagnosticHost.Root;
    internal static string DirectoryPath => DiagnosticHost.DirectoryPath;
    private static int shutdownOnce;

    private static DiagnosticMode Mode(AppearanceSettings settings) => !settings.LoggingEnabled
        ? DiagnosticMode.Off : settings.VerboseDiagnostics ? DiagnosticMode.Detailed : DiagnosticMode.Basic;

    internal static void Start(AppearanceSettings settings)
    {
        KernelSession.CleanupOrphan();
        log = new DiagnosticHost(DirectoryPath, Mode(settings), recorder => new KernelSession(recorder), trace: true);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Crash("UnhandledException", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => Crash("UnobservedTaskException", args.Exception);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Shutdown();
    }

    internal static void Shutdown()
    {
        if (Interlocked.Exchange(ref shutdownOnce, 1) != 0) return;
        Write("App", "ProcessExit");
        log?.Dispose();
    }

    internal static void Configure(AppearanceSettings settings) => log?.Configure(Mode(settings));

    internal static void StartupHeader(AppearanceSettings settings)
    {
        if (settings.LoggingEnabled) Write("App", "Startup", $"mode={(int)Mode(settings)}");
    }

    internal static void Write(string category, string name, string? fields = null, TraceEventType level = TraceEventType.Information) =>
        log?.Write(category, name, fields, level);

    internal static void Crash(string name, Exception? error) => Failure("App", name, error, TraceEventType.Critical);

    internal static Task ExportAsync(string destination, AppearanceSettings settings) =>
        Task.Run(() => DiagnosticBundle.Export(log!.Log, Path.Combine(DataDirectory, "Config.xml"), destination,
            DiagnosticBundle.Collect, log.Flight));

    internal static Task ClearAsync() => Task.Run(() => log!.Clear());
}
