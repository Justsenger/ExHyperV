using System.Diagnostics;

using System.Runtime.InteropServices;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.App.Backend.Local;
using ExHyperV.App.Backend;
using ExHyperV.ConsoleIpc;
using ExHyperV.App.UI.Shell;
using ExHyperV.App.UI.Pages.Host;
using ExHyperV.App.UI.Pages.VirtualMachines;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;

namespace ExHyperV.App;

public partial class App : Microsoft.UI.Xaml.Application
{
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void SetResourceDirectory()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763))
        {
            ShowUnsupportedOsAndExit();
        }
        // MRT must resolve resources.pri and ms-appx URIs in the extracted bundle.
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY", AppContext.BaseDirectory);
        Environment.SetEnvironmentVariable("MICROSOFT_WINDOWSAPPRUNTIME_BASE_DIRECTORY_PID",
            Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ConsoleAppShortcutService.InitializeHostProcessAppUserModelId();
    }

    private static void ShowUnsupportedOsAndExit()
    {
        bool isZh = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
            .Equals("zh", StringComparison.OrdinalIgnoreCase);
        string message = isZh
            ? "ExHyperV 桌面端需要 Windows 10 1809（内部版本 17763）或更高版本，当前系统版本不受支持。"
            : "ExHyperV requires Windows 10 version 1809 (Build 17763) or later. The current Windows version is not supported.";
        if (Environment.UserInteractive)
        {
            _ = MessageBoxW(0, message, "ExHyperV", 0x00000010u);
        }
        _ = TerminateProcess((nint)(-1), 1);
    }

    private MainWindow? window;
    private SingleInstanceCoordinator? singleInstance;
    private readonly CancellationTokenSource lifetimeCts = new();
    private AppearanceSettings settings;
    private readonly ConsoleIpcClient ipcClient;
    private int shutdownRequested;
    private int earlyShutdownWatchdogArmed;
    private bool launchedSilentlyForShortcut;
    private bool mainWindowEverShown;
    private bool shortcutTrayAvailable;
    private int inFlightConsoleShortcutCount;
    internal Microsoft.UI.WindowId MainWindowId => window?.AppWindow.Id
        ?? throw new InvalidOperationException(L10n.Get("Main_WindowNotCreated"));
    internal nint MainWindowHwnd => window != null ? WinRT.Interop.WindowNative.GetWindowHandle(window) : 0;

    internal HostInventoryCache HostInventory { get; } = new();
    internal AppAppearance Appearance { get; private set; } = null!;

    internal void InvalidateHostSwitchInventory()
    {
        HostInventory.InvalidateSwitches();
        HostInventory.InvalidateSwitchIovCapacities();
    }

    public App()
    {
        ipcClient = new ConsoleIpcClient(new ConsoleIpcDiscovery(), 1);
        ConsoleExtensionCatalog.Local.Register(new ConsoleIpcHostConnector(ipcClient));
        settings = AppearanceSettings.Load(out var loadError);
        L10n.ApplyLanguage(settings.Language);
        AppDiagnostics.Start(settings);
        if (loadError != null)
            AppDiagnostics.Failure("Appearance", "SettingsReadFailed", loadError, TraceEventType.Warning);
        SyncWinUiLanguageOverride();
        UnhandledException += (_, args) => AppDiagnostics.Crash("WinUIUnhandledException", args.Exception);
        AppDiagnostics.StartupHeader(settings);
        if (settings.Theme is ElementTheme.Light or ElementTheme.Dark)
        {
            RequestedTheme = settings.Theme == ElementTheme.Light ? ApplicationTheme.Light : ApplicationTheme.Dark;
        }
#if DEBUG
        // Detached popups also resolve application resources, outside the window theme.
        if (DebugUiSnapshot.TryParse(Environment.GetCommandLineArgs(), out var capture)
            && capture.Theme is ElementTheme.Light or ElementTheme.Dark)
        {
            RequestedTheme = capture.Theme == ElementTheme.Light ? ApplicationTheme.Light : ApplicationTheme.Dark;
            settings = settings with { Theme = capture.Theme.Value };
        }
#endif
        InitializeComponent();
    }

    internal static void SyncWinUiLanguageOverride()
    {
        try
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride =
                L10n.CurrentPreference == "system" ? string.Empty : L10n.UiCulture.Name;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Appearance", "LanguageOverrideFailed", ex, TraceEventType.Warning);
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Application.Current's resource projection is available once application construction has finished.
        string[] commandLineArgs = Environment.GetCommandLineArgs();
        bool login = commandLineArgs.Contains(StartupRegistration.LoginArgument, StringComparer.Ordinal);
        bool isConsoleLaunch = ConsoleAppShortcutService.TryParseConsoleLaunchArguments(commandLineArgs, out var consoleLaunchRequest);
        if (login && !isConsoleLaunch && settings.AutoStart == StartupMode.Off) { Shutdown(); return; }
        bool silentLogin = (login && settings.AutoStart == StartupMode.Silent) || isConsoleLaunch;
#if DEBUG
        bool isDebugSnapshot = DebugUiSnapshot.TryParse(commandLineArgs, out var snapshotOptions) && !isConsoleLaunch;
        if (isDebugSnapshot && !string.IsNullOrWhiteSpace(snapshotOptions.Language))
        {
            string normalizedLang = L10n.NormalizePreference(snapshotOptions.Language);
            settings = settings with { Language = normalizedLang };
            L10n.ApplyLanguage(normalizedLang);
            SyncWinUiLanguageOverride();
        }
        if (!isDebugSnapshot)
        {
            if (!TryAcquirePrimaryInstance(silentLogin, isConsoleLaunch ? consoleLaunchRequest : null)) { Shutdown(); return; }
            if (!silentLogin)
            {
                PerfCounterWarmup.Start();
                StartHostEnvironmentWarmup();
            }
        }
#else
        if (!TryAcquirePrimaryInstance(silentLogin, isConsoleLaunch ? consoleLaunchRequest : null)) { Shutdown(); return; }
        if (!silentLogin)
        {
            PerfCounterWarmup.Start();
            StartHostEnvironmentWarmup();
        }
#endif
        Appearance = new AppAppearance(settings);
#if DEBUG
        if (!isDebugSnapshot)
#endif
            AppBackend.Current.Extensions.Start();
        NativeTheme.Sync(0, settings.Theme);
        window = new MainWindow();
#if DEBUG
        if (isDebugSnapshot && snapshotOptions != null)
        {
            window.PrepareDebugSnapshotViewport(snapshotOptions.Width, snapshotOptions.Height, snapshotOptions.Theme);
            window.Activate();
            _ = DebugUiSnapshot.RunAsync(window, snapshotOptions);
            return;
        }
#endif
        _ = WindowsInstallCoordinator.RecoverOnLaunchAsync();
        StartupRegistration.MigrateLegacy(settings.AutoStart != StartupMode.Off,
            error => AppDiagnostics.Failure("Settings", "StartupMigrationFailed", error));
        ConsoleWindow.AllWindowsClosed += OnShortcutHostIdleCheck;
        if (isConsoleLaunch)
        {
            launchedSilentlyForShortcut = true;
            shortcutTrayAvailable = window.TryHideToTray();
            if (!shortcutTrayAvailable) window.AppWindow.Hide();
            AttachSingleInstanceListener();
            var launchDispatcher = window.DispatcherQueue;
            _ = UiEvent.RunAsync(() => LaunchConsoleFromShortcutAsync(consoleLaunchRequest, launchDispatcher));
            return;
        }
        if (!silentLogin || !window.TryHideToTray())
        {
            mainWindowEverShown = true;
            window.Activate();
        }
        AttachSingleInstanceListener();
        if (Appearance.Settings.AutoCheckUpdate) window.CheckForStartupUpdate();
    }

    internal void MarkMainWindowShown() => mainWindowEverShown = true;

    internal void StartHostEnvironmentWarmup() =>
        HostTelemetrySampler.PrewarmEnvironment(lifetimeCts.Token);

    internal void ShowMainWindow() => window?.RestoreFromActivation();

    private void OnShortcutHostIdleCheck()
    {
        if (!launchedSilentlyForShortcut || mainWindowEverShown || Volatile.Read(ref shutdownRequested) != 0)
            return;
        var currentWindow = window;
        if (currentWindow == null) return;
        currentWindow.DispatcherQueue.TryEnqueue(() =>
        {
            if (mainWindowEverShown || Volatile.Read(ref shutdownRequested) != 0) return;
            if (ConsoleWindow.HasOpenWindows || Volatile.Read(ref inFlightConsoleShortcutCount) > 0)
                return;
            if (shortcutTrayAvailable && Appearance.Settings.CloseBehavior == WindowCloseBehavior.Tray)
                return;
            AppDiagnostics.Write("Lifecycle", "ShortcutHostIdleExit", $"tray={shortcutTrayAvailable}");
            _ = UiEvent.RunAsync(currentWindow.CloseFromShortcutIdleAsync);
        });
    }

    private async Task LaunchConsoleFromShortcutAsync(ConsoleShortcutLaunchRequest request, Microsoft.UI.Dispatching.DispatcherQueue dispatcher)
    {
        Interlocked.Increment(ref inFlightConsoleShortcutCount);
        try
        {
            var activatedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (dispatcher.TryEnqueue(() => activatedTcs.TrySetResult(ConsoleWindow.TryActivateOpenWindow(request.VmId, autoStartIfStopped: true))))
            {
                if (await activatedTcs.Task)
                {
                    AppDiagnostics.Write("Console", "ShortcutWarmActivate", $"vmId={request.VmId:D}");
                    return;
                }
            }

            AppDiagnostics.Write("Console", "ShortcutLaunch", $"vmId={request.VmId:D}");
            var queryRequest = new VmQueryRequest((VmQueryField[])[
                VmIdentityFields.Name,
                VmIdentityFields.State,
                VmMetadataFields.Key,
                VmMetadataFields.Value
            ], (Guid[])[request.VmId]);

            var query = AppBackend.Current.Query.CreateScope();
            var queryTask = Task.Run(() => query.QueryAsync(queryRequest, CancellationToken.None));
            BackendResult<VmQueryResult> result;
            try
            {
                result = await queryTask;
            }
            finally
            {
                UiEvent.DisposeAfter(queryTask, query);
            }

            var row = result.HasData ? result.Data!.VirtualMachines.FirstOrDefault() : null;
            if (row == null)
            {
                AppDiagnostics.Write("Console", "ShortcutVmNotFound", $"vmId={request.VmId:D}");
                await ConsoleAppShortcutService.ShowShortcutErrorAsync(L10n.Get("Console_AppShortcutVmNotFound"));
                return;
            }

            string name = row.Get(VmIdentityFields.Name) is { HasValue: true, Value: { Length: > 0 } vmName }
                ? vmName
                : (request.DisplayName ?? request.VmId.ToString("D"));
            VmState? vmState = row.Get(VmIdentityFields.State) is { HasValue: true } st ? st.Value : null;
            var target = new VmListItem(request.VmId, name, vmState, "")
            {
                OsIconName = OsIconSource.ReadName(row)
            };

            var openTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(() =>
            {
                try
                {
                    ConsoleWindow.Open(target, autoStartIfStopped: true);
                }
                finally
                {
                    openTcs.TrySetResult();
                }
            }))
            {
                openTcs.TrySetResult();
            }
            await openTcs.Task;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppDiagnostics.Failure("Console", "ShortcutLaunchFailed", ex);
            await ConsoleAppShortcutService.ShowShortcutErrorAsync(L10n.Format("Dash_ConnectFailed", CoreMessageResolver.ResolveException(ex)));
        }
        finally
        {
            if (Interlocked.Decrement(ref inFlightConsoleShortcutCount) == 0)
                OnShortcutHostIdleCheck();
        }
    }

    private bool TryAcquirePrimaryInstance(
        bool silentLogin,
        ConsoleShortcutLaunchRequest? consoleLaunchRequest = null)
    {
        var acquisition = SingleInstanceCoordinator.TryAcquire(
            activateExisting: !silentLogin && consoleLaunchRequest == null);
        if (acquisition.Coordinator is not { } coordinator)
        {
            bool forwarded = false;
            if (consoleLaunchRequest is { } consoleRequest)
            {
                string cmd = ConsoleAppShortcutService.BuildConsoleLaunchArguments(consoleRequest.VmId, consoleRequest.DisplayName);
                forwarded = SingleInstanceCoordinator.TrySendCommand(cmd);
            }
            AppDiagnostics.Write("Lifecycle", "SecondaryInstanceExited",
                $"signaled={acquisition.SignaledExisting} silentLogin={silentLogin} consoleLaunch={consoleLaunchRequest != null} forwarded={forwarded}");
            return false;
        }
        Interlocked.Exchange(ref singleInstance, coordinator)?.Dispose();
        return true;
    }

    private void AttachSingleInstanceListener()
    {
        var coordinator = Volatile.Read(ref singleInstance);
        var currentWindow = window;
        if (coordinator == null || currentWindow == null) return;
        // Capture the agile DispatcherQueue on the UI thread; Window itself is thread-affine.
        var dispatcher = currentWindow.DispatcherQueue;
        coordinator.StartListening(
            () => dispatcher.TryEnqueue(currentWindow.RestoreFromActivation),
            error => AppDiagnostics.Failure("Lifecycle", "SingleInstanceActivateFailed", error));
        coordinator.StartCommandListening(
            command =>
            {
                if (ConsoleAppShortcutService.TryParseConsoleLaunchCommandLine(command, out var consoleRequest))
                {
                    dispatcher.TryEnqueue(() =>
                        _ = UiEvent.RunAsync(() => LaunchConsoleFromShortcutAsync(consoleRequest, dispatcher)));
                }
            },
            error => AppDiagnostics.Failure("Lifecycle", "SingleInstanceCommandFailed", error));
    }

    internal void ReleaseSingleInstance() =>
        Interlocked.Exchange(ref singleInstance, null)?.Dispose();

    internal void ResumeSingleInstanceAfterCancelledClose()
    {
        if (Volatile.Read(ref shutdownRequested) != 0 || Volatile.Read(ref singleInstance) != null || window == null)
            return;
        var acquisition = SingleInstanceCoordinator.TryAcquire(activateExisting: false);
        if (acquisition.Coordinator is not { } coordinator)
            return;
        if (Interlocked.CompareExchange(ref singleInstance, coordinator, null) != null)
        {
            coordinator.Dispose();
            return;
        }
        AttachSingleInstanceListener();
    }

    internal void ArmEarlyShutdownWatchdog()
    {
        if (Interlocked.Exchange(ref earlyShutdownWatchdogArmed, 1) != 0) return;
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(2500);
            TerminateProcess((nint)(-1), 0);
        })
        {
            IsBackground = true,
            Name = "ExHyperV early shutdown guard"
        };
        watchdog.Start();
    }

    internal void Shutdown()
    {
        if (Interlocked.Exchange(ref shutdownRequested, 1) != 0) return;
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(2500);
            // Bypass ProcessExit handlers if normal shutdown is stuck flushing diagnostics.
            TerminateProcess((nint)(-1), 0); // -1 is the current process pseudohandle.
        })
        {
            IsBackground = true,
            Name = "ExHyperV shutdown guard"
        };
        watchdog.Start();
        ConsoleWindow.AllWindowsClosed -= OnShortcutHostIdleCheck;
        try { lifetimeCts.Cancel(); lifetimeCts.Dispose(); } catch (Exception) { }
        ReleaseSingleInstance();
        WindowsInstallCoordinator.Shutdown();
        try { AppBackend.Current.Extensions.Dispose(); } catch (Exception) { }
        try { ipcClient.Dispose(); } catch (Exception) { }
        try { SharedBackgroundServices.ShutdownAsync().GetAwaiter().GetResult(); } catch (Exception) { }
        try { Exit(); } catch (Exception) { }
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll")]
    private static partial int TerminateProcess(nint process, uint exitCode);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint hwnd, string text, string caption, uint type);
}
