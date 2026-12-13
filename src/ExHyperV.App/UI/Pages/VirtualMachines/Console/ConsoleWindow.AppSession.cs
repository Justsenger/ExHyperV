using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private static ConsoleAppSessionService AppSessions => ((App)Application.Current).AppSessions;

    private ConsoleAppSessionService.HostedAppSession? hostedAppSession;
    private bool appSignInRejected;
    private bool appHasSavedCredentials;
    private string? appAccount;
    private bool appDelayReported;
    private bool appSessionLaunching;
    private long appSessionGeneration;
#if DEBUG
    private readonly ConsoleAppLaunchQueue appLaunchQueue = new();
#endif

    private IConsoleAppSession? railSession => hostedAppSession is { IsLive: true } s ? s.Session : null;
    private ConsoleRailWindowManager? railWindows => hostedAppSession is { IsLive: true } s ? s.Windows : null;
    private bool appSignInConfirmed => hostedAppSession?.SignInConfirmed == true;
    private bool appUserLaunched => hostedAppSession?.UserLaunched == true;
    private long? appSessionConnectedAt => hostedAppSession?.ConnectedAt;

    private bool IsAppSession => view == View.AppSession;
    private ConsoleAppPhase AppPhase => ConsoleSessionState.AppPhase(
        railSession != null, railSession?.IsReady == true, appSignInRejected,
        Environment.TickCount64 - appSessionConnectedAt);

    private void EnterAppSession(bool forcePrompt = false, bool refresh = false, ConsoleGuestApp? retryApp = null)
    {
        if (closing || !switchWork.IsCompleted || appSessionLaunching || powerState != VmState.Running || view == View.Disabled || !enhancedAvailable)
            return;
        if (!forcePrompt && !refresh && IsAppSession && retryApp == null)
        {
            AppsSearch.Focus(FocusState.Programmatic);
            return;
        }
        // Keep the current session's callbacks live if the replacement prompt is dismissed.
        appListWork = UiEvent.RunAsync(() => EnterAppSessionAsync(vm.Id, appSessionGeneration, forcePrompt, refresh, retryApp), Notify);
    }

    private void LaunchInAppSession(ConsoleGuestApp app)
    {
        var hosted = hostedAppSession is { IsLive: true } current ? current : AppSessions.TryGetActive(vm.Id);
        if (hosted == null)
        {
            EnterAppSession(forcePrompt: appSignInRejected, retryApp: app);
            return;
        }
        if (!ReferenceEquals(hostedAppSession, hosted))
            AttachToHostedSession(vm.Id, appSessionGeneration, hosted);
        var identity = ConsoleAppShortcutService.BuildIdentity(vm.Id, app);
        if (!hosted.LaunchApp(app, identity))
            ClearLaunchingTile(app.Id);
    }

    private async Task EnterAppSessionAsync(Guid targetVmId, long generation, bool forcePrompt, bool refresh, ConsoleGuestApp? retryApp)
    {
        bool IsCurrent() => !closing && vm.Id == targetVmId && generation == appSessionGeneration;
        appSessionLaunching = true;
        try
        {
            bool useSaved = !forcePrompt && !appSignInRejected;
            appHasSavedCredentials = ConsoleAppSessionCredentials.TryLoad(targetVmId, useSaved,
                out var savedAccount, out var credentials);
            if (credentials == null && useSaved && AppSessions.TryGetActive(targetVmId)?.ActiveCredentials is { } liveCredentials)
                credentials = liveCredentials;
            ConsoleAppSessionCredentials.PromptResult? pending = null;
            if (credentials == null)
            {
                nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
                string caption = L10n.GetSystem("Console_AppSessionCredTitle");
                string message = string.Format(L10n.GetSystem("Console_AppSessionCredPrompt"), vm.Name);
                string? existingUser = appAccount ?? savedAccount;
                bool rejected = appSignInRejected;
                bool remember = appHasSavedCredentials;
                var prompt = await Task.Run(() =>
                    ConsoleAppSessionCredentials.PromptNative(hwnd, caption, message, existingUser, remember, rejected));
                if (!IsCurrent()) return;
                if (prompt.PasswordRequired) Notify(L10n.Get("Console_AppSessionPasswordRequired"));
                if (prompt.Credentials == null)
                {
                    ClearLaunchingTiles();
                    if (view == View.Connecting) SetView(View.Disconnected);
                    return;
                }
                credentials = prompt.Credentials;
                pending = prompt;
            }

            if (!IsCurrent() || powerState != VmState.Running || view == View.Disabled || !enhancedAvailable)
                return;

            var activeHosted = AppSessions.TryGetActive(targetVmId);
            bool sameAccount = string.Equals(appAccount, credentials.Username, StringComparison.OrdinalIgnoreCase);
            bool reuseHosted = activeHosted != null &&
                string.Equals(activeHosted.Account, credentials.Username, StringComparison.OrdinalIgnoreCase);

            // A disconnected app session does not invalidate the displayed catalog.
            // A different account must load its own catalog before launching anything.
            if (retryApp != null && sameAccount && pending == null && IsAppSession && activeHosted == null)
            {
                StartAppSession(targetVmId, generation, credentials, retryApp);
                return;
            }

            bool keepLauncherVisible = reuseHosted && refresh && IsAppSession;
            if (reuseHosted)
            {
                AttachToHostedSession(targetVmId, generation, activeHosted!);
                appAccount = credentials.Username;
            }

            if (!keepLauncherVisible)
            {
                if (fullscreen) SetFullscreen(false);
                ++switchVersion;
                opening?.Cancel();
                manualHandshake.Stop();
                reconnect = false;
                retryPending = false;
                fastModeSwitch = false;
                if (!reuseHosted)
                {
                    await StopAppSessionWatchAsync(releaseCatalogSession: !sameAccount);
                    if (!IsCurrent() || powerState != VmState.Running || !enhancedAvailable) return;
                }

                // Capture only the outgoing desktop, after CredUI is dismissed and
                // before DropConnectionAsync releases the video and GPU surfaces.
                ClearSwitchFreeze();
                long captureToken = switchFreezeToken;
                bool captured = await CaptureSwitchFreezeAsync(connection, captureToken);
                if (!IsCurrent() || captureToken != switchFreezeToken ||
                    powerState != VmState.Running || !enhancedAvailable) return;
                if (!captured) ShowSwitchFreeze(null);
            }

            using var request = CancellationTokenSource.CreateLinkedTokenSource(closingToken);
            appListRequest?.Cancel();
            appListRequest = request;
            appCatalogBusy = !keepLauncherVisible;
            appsRefresh.IsEnabled = false;
            var closingDesktop = keepLauncherVisible ? Task.CompletedTask : DropConnectionAsync();
            SetView(View.AppSession);

            Task? railStartTask = null;

            bool CanPublish() => IsCurrent() && appListRequest == request && !request.IsCancellationRequested &&
                IsAppSession && powerState == VmState.Running;

            void ConfirmCatalogAuth()
            {
                appSignInRejected = false;
                appAccount = credentials.Username;
                if (pending == null) return;
                if (pending.Remember)
                {
                    if (ConsoleAppSessionCredentials.TrySave(targetVmId, credentials))
                        appHasSavedCredentials = true;
                    else Notify(L10n.Get("Console_AppSessionCredsSaveFailed"));
                }
                else if (appHasSavedCredentials) DeleteAppCredentials(targetVmId);
                pending = null;
            }

            async Task StartRailAfterDesktopDropAsync()
            {
                try
                {
                    await closingDesktop.WaitAsync(request.Token);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                if (!CanPublish() || railSession != null || appSignInRejected) return;
                StartAppSession(targetVmId, generation, credentials, initialApp: null);
            }

            void EnsureRailStarted()
            {
                if (railStartTask != null || reuseHosted || railSession != null || appSignInRejected) return;
                railStartTask = StartRailAfterDesktopDropAsync();
            }

            try
            {
                // Catalog reads run over AF_HYPERV (vmicvmsession), independent of RDP port 2179,
                // so do not serialize behind DropConnectionAsync. Once guest auth and fInheritAutoLogon=1
                // succeed (first batch), start RAIL in parallel with icon extraction while keeping the
                // blocking connect overlay up until both catalog icons and RAIL initial sweep complete.
                var names = new Progress<IReadOnlyList<ConsoleGuestApp>>(_ =>
                {
                    if (!CanPublish()) return;
                    ConfirmCatalogAuth();
                    if (!reuseHosted) EnsureRailStarted();
                });
                var apps = await ConsoleBackend.ListAppsAsync(targetVmId, credentials.Username, credentials.Password, request.Token, names)
                    .WaitAsync(request.Token);
                if (!CanPublish()) return;
                ConfirmCatalogAuth();
                if (keepLauncherVisible)
                {
                    UpdateAppsInPlace(apps);
                }
                else
                {
                    if (apps.Count > 0)
                    {
                        EnsureRailStarted();
                        if (railStartTask != null) await railStartTask;
                        if (!CanPublish()) return;
                        await WaitForInitialRailReadyAsync(targetVmId, generation, apps.Count, request.Token);
                        if (!CanPublish()) return;
                        if (appSignInRejected)
                        {
                            DisplayApps([], failed: true);
                            return;
                        }
                    }
                    DisplayApps(apps);
                    if (sameAccount && retryApp != null &&
                        apps.FirstOrDefault(a => string.Equals(a.Id, retryApp.Id, StringComparison.OrdinalIgnoreCase)) is { } selected)
                        LaunchApp(selected);
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (UnauthorizedAccessException)
            {
                if (!CanPublish()) return;
                Diagnostics.AppDiagnostics.Write("Rail", "CatalogAuthRejected", "");
                appSignInRejected = true;
                if (keepLauncherVisible)
                {
                    appCatalogBusy = false;
                    FilterApps();
                    Notify(L10n.Get("Console_AppSessionSignInHint"));
                }
                else
                {
                    await StopAppSessionWatchAsync(keepLauncher: true, releaseCatalogSession: true);
                    if (!CanPublish()) return;
                    DisplayApps([], failed: true);
                    Notify(L10n.Get("Console_AppSessionSignInHint"));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!CanPublish()) return;
                Diagnostics.AppDiagnostics.Write("Rail", "CatalogUnavailable", $"error={ex.GetType().Name}");
                if (keepLauncherVisible)
                {
                    appCatalogBusy = false;
                    FilterApps();
                    Notify(L10n.Get("Console_AppsFailed"));
                }
                else
                {
                    if (!reuseHosted)
                        await StopAppSessionWatchAsync(keepLauncher: true, releaseCatalogSession: false);
                    if (!CanPublish()) return;
                    DisplayApps([], failed: true);
                }
            }
            finally
            {
                if (appListRequest == request)
                {
                    appListRequest = null;
                    if (IsCurrent()) appsRefresh.IsEnabled = true;
                }
            }
        }
        finally
        {
            if (generation == appSessionGeneration)
            {
                appSessionLaunching = false;
                if (!closing) Render();
            }
        }
    }

    private bool DeleteAppCredentials(Guid targetVmId)
    {
        if (!ConsoleAppSessionCredentials.Delete(targetVmId))
        {
            Notify(L10n.Get("Console_AppSessionCredsForgetFailed"));
            return false;
        }
        appHasSavedCredentials = false;
        return true;
    }

    private HostedAppSessionCallbacks CreateHostedCallbacks(
        Guid targetVmId,
        long generation,
        Func<ConsoleAppSessionService.HostedAppSession?> getExpected) =>
        new(
            DispatcherQueue,
            () =>
            {
                if (closing || vm.Id != targetVmId || generation != appSessionGeneration || !ReferenceEquals(hostedAppSession, getExpected()))
                    return;
                Render();
            },
            message =>
            {
                if (closing || vm.Id != targetVmId || generation != appSessionGeneration || !ReferenceEquals(hostedAppSession, getExpected()))
                    return;
                Notify(message);
            },
            () =>
            {
                if (closing || vm.Id != targetVmId || generation != appSessionGeneration || !ReferenceEquals(hostedAppSession, getExpected()))
                    return;
                ClearLaunchingTiles();
            },
            (info, confirmed, userHadLaunched) =>
            {
                if (closing || vm.Id != targetVmId || generation != appSessionGeneration || !ReferenceEquals(hostedAppSession, getExpected()))
                    return;
                ClearLaunchingTiles();
                hostedAppSession = null;
                appDelayReported = false;
                if (!confirmed && ConsoleSessionState.CredentialsRejected(info.ErrorCode))
                {
                    appSignInRejected = true;
                    Notify(L10n.Get("Console_AppSessionSignInHint"));
                    return;
                }
                if (!userHadLaunched && info.ErrorCode == 0)
                {
                    if (view == View.AppSession) Render();
                    return;
                }
                if (ConsoleSessionState.NeedsInteractiveSignIn(info.ErrorCode))
                    Notify(L10n.Get("Console_AppSessionInteractiveRequired"));
                else if (info.ErrorCode != 0)
                    Notify(L10n.Format("Console_AppSessionLaunchFailed", $"0x{info.ErrorCode:X8}"));
                else Notify(L10n.Get("Console_AppSessionEnded"));
                if (view == View.AppSession) Render();
            });

    private void AttachToHostedSession(Guid targetVmId, long generation, ConsoleAppSessionService.HostedAppSession hosted)
    {
        hostedAppSession = hosted;
        appDelayReported = false;
        AppSessions.AttachOwner(
            hosted,
            this,
            WinRT.Interop.WindowNative.GetWindowHandle(this),
            CreateHostedCallbacks(targetVmId, generation, () => hosted));
    }

    private void StartAppSession(Guid targetVmId, long generation,
        ConsoleAppSessionCredentials.Credentials credentials, ConsoleGuestApp? initialApp)
    {
        bool IsCurrent() => !closing && vm.Id == targetVmId && generation == appSessionGeneration;
        if (!IsCurrent() || !IsAppSession || powerState != VmState.Running) return;

        appAccount = credentials.Username;
        appDelayReported = false;
        ConsoleAppSessionService.HostedAppSession? created = null;
        var callbacks = CreateHostedCallbacks(targetVmId, generation, () => created);
        RailAppIdentity? initialIdentity = initialApp != null
            ? ConsoleAppShortcutService.BuildIdentity(targetVmId, initialApp)
            : null;
        try
        {
            created = AppSessions.StartSession(
                targetVmId,
                vm.Name,
                credentials,
                enhancedFeatures,
                WinRT.Interop.WindowNative.GetWindowHandle(this),
                this,
                callbacks,
                DispatcherQueue,
                muted,
                initialApp,
                initialIdentity);
            hostedAppSession = created;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ClearLaunchingTiles();
            if (initialApp != null)
                Notify(L10n.Format("Console_AppSessionLaunchFailed", ex.Message));
        }
    }

    private async Task WaitForInitialRailReadyAsync(Guid targetVmId, long generation, int appCount, CancellationToken token)
    {
        long deadline = Environment.TickCount64 + 18_000;
        while (!closing && vm.Id == targetVmId && generation == appSessionGeneration &&
               IsAppSession && powerState == VmState.Running && !token.IsCancellationRequested)
        {
            if (hostedAppSession is not { IsLive: true } hosted) return;
            if (hosted.InitialSweepDone) return;
            if (hosted.TryMarkInitialSweepDone())
            {
                Diagnostics.AppDiagnostics.Write("Rail", "AppSessionReady",
                    $"gpu={hosted.Session.GpuPresentationEnabled} apps={appCount}");
                return;
            }
            if (Environment.TickCount64 >= deadline)
            {
                Diagnostics.AppDiagnostics.Write("Rail", "AppSessionReadyTimeout",
                    $"ready={hosted.Session.IsReady} login={hosted.LoginCompletedAt != null}");
                return;
            }
            try { await Task.Delay(50, token); }
            catch (OperationCanceledException) { return; }
        }
    }

    private void DetachAppSessionKeepRunning()
    {
#if DEBUG
        appLaunchQueue.Clear();
#endif
        ClearLauncher();
        ++appSessionGeneration;
        appSessionLaunching = false;
        appDelayReported = false;
        var current = hostedAppSession;
        hostedAppSession = null;
        if (current != null)
            AppSessions.DetachOwner(current.VmId, this, stopIfNoUserWindows: true);
    }

    private void CancelAppSessionWatchImmediate()
    {
#if DEBUG
        appLaunchQueue.Clear();
#endif
        ClearLauncher();
        ++appSessionGeneration;
        appSessionLaunching = false;
        appDelayReported = false;
        hostedAppSession = null;
        AppSessions.StopImmediate(vm.Id, releaseCatalogSession: true);
    }

    private async Task StopAppSessionWatchAsync(bool keepLauncher = false, bool releaseCatalogSession = true)
    {
#if DEBUG
        appLaunchQueue.Clear();
#endif
        if (!keepLauncher) ClearLauncher();
        appDelayReported = false;
        hostedAppSession = null;
        await AppSessions.StopAsync(vm.Id, releaseCatalogSession);
    }
}
