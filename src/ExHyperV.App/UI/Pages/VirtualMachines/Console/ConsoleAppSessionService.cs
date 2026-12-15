using System.Runtime.InteropServices;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal sealed record HostedAppSessionCallbacks(
    DispatcherQueue Dispatcher,
    Action Render,
    Action<string> Notify,
    Action UserWindowPresented,
    Action<ConsoleDisconnectInfo, bool, bool> Disconnected);

/// <summary>
/// Owns per-VM live RAIL sessions at the application level so guest app windows
/// survive closing ConsoleWindow and can be launched silently from host shortcuts.
/// </summary>
internal sealed class ConsoleAppSessionService
{
    static ConsoleAppSessionService()
    {
        Backend.Local.LocalConsoleAppCatalog.PrewarmFailed += static (vmId, error) =>
            Diagnostics.AppDiagnostics.Write("Rail", "CatalogPrewarmFailed",
                $"vmId={vmId:D} error={error?.GetType().Name ?? "Unknown"}");
    }

    private const string RailPrewarmProbeProgram = @"%windir%\System32\rundll32.exe";
    private const int DetachedIdleCloseDelayMs = 15_000;
    private const int DetachedLaunchGraceMs = 30_000;
    private const int DetachedSignInPollMs = 2_000;

    private readonly object gate = new();
    private readonly Dictionary<Guid, HostedAppSession> sessions = [];
    private readonly Dictionary<Guid, SemaphoreSlim> shortcutLocks = [];
    private readonly HashSet<string> inFlightShortcutKeys = new(StringComparer.OrdinalIgnoreCase);
    private int inFlightShortcutCount;

    internal event Action? AllSessionsEnded;

    internal int ActiveCount
    {
        get { lock (gate) return sessions.Count; }
    }

    internal bool HasInFlightShortcutLaunches => Volatile.Read(ref inFlightShortcutCount) > 0;

    internal HostedAppSession? TryGetActive(Guid vmId)
    {
        lock (gate)
        {
            return sessions.TryGetValue(vmId, out var entry) && entry.IsLive ? entry : null;
        }
    }

    internal bool HasRunningSession(Guid vmId) => TryGetActive(vmId) != null;

    internal HostedAppSession StartSession(
        Guid vmId,
        string vmName,
        ConsoleAppSessionCredentials.Credentials credentials,
        VmConsoleFeatures enhancedFeatures,
        nint launcherHwnd,
        object? owner,
        HostedAppSessionCallbacks? callbacks,
        DispatcherQueue audioDispatcher,
        bool muted,
        bool microphoneEnabled,
        ConsoleGuestApp? initialApp,
        RailAppIdentity? initialIdentity,
        bool saveCredentialsOnSignIn = false,
        AppShortcutLaunchRequest? shortcutRetryRequest = null)
    {
        credentials.Split(out string? domain, out string user);
        var (deskW, deskH, deskScale) = ConsoleRailWindowManager.GetHostWorkDesktopMetrics();
        var appearance = ((App)Application.Current).Appearance;
        var options = new ConsoleConnectionOptions
        {
            VmId = vmId,
            Width = deskW,
            Height = deskH,
            DesktopScale = deskScale,
            ConnectTimeout = TimeSpan.FromSeconds(10),
            HostCursor = true,
            RedirectClipboard = enhancedFeatures.Clipboard,
            RedirectAudioOutput = enhancedFeatures.AudioOutput,
            RedirectAudioInput = enhancedFeatures.AudioInput,
            EnhancedQuality = appearance.Settings.GetEnhancedQuality(vmId)
        };

        // Always attach with a zero-window probe so rdpinit flushes any pre-existing guest
        // desktop windows for silent minimization before launching the user's selected app.
        IConsoleAppSession? session = null;
        ConsoleRailWindowManager? manager = null;
        HostedAppSession entry;
        try
        {
            session = AppBackend.Current.Console.CreateAppSession(
                options, domain, user, credentials.Password, RailPrewarmProbeProgram, null);
            manager = new ConsoleRailWindowManager(
                session, vmId, vmName, deskW, deskH, launcherHwnd,
                () => AppBackend.Current.Console.TryGetAnyCachedAppsForVm(vmId, out var cached) ? cached : null);
            session.EnableGpuPresentation(true);
            entry = new HostedAppSession(
                this,
                vmId,
                vmName,
                credentials,
                session,
                manager,
                audioDispatcher,
                muted,
                microphoneEnabled,
                owner,
                callbacks,
                initialApp,
                initialIdentity,
                saveCredentialsOnSignIn ? credentials : null,
                shortcutRetryRequest);
        }
        catch
        {
            manager?.Dispose();
            session?.Dispose();
            throw;
        }

        HostedAppSession? previous;
        lock (gate)
        {
            sessions.TryGetValue(vmId, out previous);
            sessions[vmId] = entry;
        }
        previous?.DisposeImmediate();

        entry.Start();
        return entry;
    }

    internal void AttachOwner(HostedAppSession entry, object owner, nint launcherHwnd, HostedAppSessionCallbacks callbacks) =>
        entry.AttachOwner(owner, launcherHwnd, callbacks);

    internal void DetachOwner(Guid vmId, object owner, bool stopIfNoUserWindows)
    {
        HostedAppSession? toStop = null;
        bool becameEmpty = false;
        lock (gate)
        {
            if (!sessions.TryGetValue(vmId, out var entry)) return;
            bool shouldStop = entry.DetachOwner(owner, stopIfNoUserWindows);
            if (shouldStop)
            {
                sessions.Remove(vmId);
                toStop = entry;
                becameEmpty = sessions.Count == 0;
            }
        }
        if (toStop != null)
        {
            _ = UiEvent.WaitBoundedAsync(toStop.DisconnectAndDisposeAsync(), UiEvent.ShutdownDrainTimeout, "AppSessions.DetachStop");
            if (becameEmpty) NotifyAllSessionsEnded();
        }
    }

    internal void StopImmediate(Guid vmId, bool releaseCatalogSession = false)
    {
        if (releaseCatalogSession)
            AppBackend.Current.Console.ReleaseAppCatalogSession(vmId);
        HostedAppSession? removed;
        bool becameEmpty;
        lock (gate)
        {
            sessions.Remove(vmId, out removed);
            becameEmpty = removed != null && sessions.Count == 0;
        }
        removed?.DisposeImmediate();
        if (becameEmpty) NotifyAllSessionsEnded();
    }

    internal async Task StopAsync(Guid vmId, bool releaseCatalogSession = false)
    {
        if (releaseCatalogSession)
            AppBackend.Current.Console.ReleaseAppCatalogSession(vmId);
        HostedAppSession? removed;
        bool becameEmpty;
        lock (gate)
        {
            sessions.Remove(vmId, out removed);
            becameEmpty = removed != null && sessions.Count == 0;
        }
        if (removed != null)
            await UiEvent.WaitBoundedAsync(removed.DisconnectAndDisposeAsync(), UiEvent.ShutdownDrainTimeout, "AppSessions.Stop");
        if (becameEmpty) NotifyAllSessionsEnded();
    }

    internal async Task StopAllAsync()
    {
        HostedAppSession[] all;
        lock (gate)
        {
            all = sessions.Values.ToArray();
            sessions.Clear();
        }
        foreach (var entry in all)
            AppBackend.Current.Console.ReleaseAppCatalogSession(entry.VmId);
        await Task.WhenAll(all.Select(entry =>
            UiEvent.WaitBoundedAsync(entry.DisconnectAndDisposeAsync(), UiEvent.ShutdownDrainTimeout, "AppSessions.StopAll")));
    }

    internal void StopAllImmediate()
    {
        HostedAppSession[] all;
        lock (gate)
        {
            all = sessions.Values.ToArray();
            sessions.Clear();
        }
        foreach (var entry in all)
            entry.DisposeImmediate();
    }

    internal void RemoveIfSame(Guid vmId, HostedAppSession entry, bool suppressIdleEvent = false)
    {
        bool becameEmpty = false;
        lock (gate)
        {
            if (sessions.TryGetValue(vmId, out var current) && ReferenceEquals(current, entry))
            {
                sessions.Remove(vmId);
                becameEmpty = sessions.Count == 0;
            }
        }
        if (becameEmpty && !suppressIdleEvent)
            NotifyAllSessionsEnded();
    }

    internal async Task StopIfSameAsync(Guid vmId, HostedAppSession entry)
    {
        bool removed = false;
        bool becameEmpty = false;
        lock (gate)
        {
            if (sessions.TryGetValue(vmId, out var current) && ReferenceEquals(current, entry))
            {
                sessions.Remove(vmId);
                removed = true;
                becameEmpty = sessions.Count == 0;
            }
        }
        if (removed)
        {
            await UiEvent.WaitBoundedAsync(entry.DisconnectAndDisposeAsync(), UiEvent.ShutdownDrainTimeout, "AppSessions.IdleStop");
            if (becameEmpty) NotifyAllSessionsEnded();
        }
    }

    internal Task LaunchFromShortcutAsync(AppShortcutLaunchRequest request, DispatcherQueue uiDispatcher, nint fallbackOwnerHwnd) =>
        LaunchFromShortcutCoreAsync(request, uiDispatcher, forcePromptCredentials: false, rejectedHint: false, prefillAccount: null);

    internal async Task RetryShortcutWithCredPromptAsync(
        AppShortcutLaunchRequest request,
        string? prefillAccount,
        DispatcherQueue uiDispatcher)
    {
        await LaunchFromShortcutCoreAsync(request, uiDispatcher, forcePromptCredentials: true, rejectedHint: true, prefillAccount);
    }

    private async Task LaunchFromShortcutCoreAsync(
        AppShortcutLaunchRequest request,
        DispatcherQueue uiDispatcher,
        bool forcePromptCredentials,
        bool rejectedHint,
        string? prefillAccount)
    {
        string dedupKey = $"{request.VmId:N}|{request.AppId}";
        SemaphoreSlim vmLock;
        lock (gate)
        {
            if (!forcePromptCredentials && !inFlightShortcutKeys.Add(dedupKey))
            {
                Diagnostics.AppDiagnostics.Write("Rail", "ShortcutDedupSkipped", $"vmId={request.VmId:D} app={request.AppId}");
                return;
            }
            if (forcePromptCredentials)
                inFlightShortcutKeys.Add(dedupKey);
            if (!shortcutLocks.TryGetValue(request.VmId, out vmLock!))
                shortcutLocks[request.VmId] = vmLock = new SemaphoreSlim(1, 1);
            Interlocked.Increment(ref inFlightShortcutCount);
        }

        try
        {
            await vmLock.WaitAsync();
            try
            {
                var guestApp = new ConsoleGuestApp(request.AppId, request.DisplayName ?? request.AppId, null);
                var identity = ConsoleAppShortcutService.BuildIdentity(request.VmId, request.AppId, request.DisplayName);

                if (!forcePromptCredentials && TryGetActive(request.VmId) is { } existing)
                {
                    Diagnostics.AppDiagnostics.Write("Rail", "ShortcutWarmLaunch", $"vmId={request.VmId:D} app={request.AppId}");
                    existing.LaunchApp(guestApp, identity);
                    return;
                }

                Diagnostics.AppDiagnostics.Write("Rail", "ShortcutColdLaunch", $"vmId={request.VmId:D} app={request.AppId} retry={forcePromptCredentials}");
                var vmInfo = await QueryVmForShortcutAsync(request.VmId);
                if (vmInfo == null)
                {
                    ShowShortcutError(L10n.Get("Console_AppShortcutVmNotFound"));
                    return;
                }
                if (vmInfo.Disabled)
                {
                    ShowShortcutError(L10n.Get("Console_Disabled"));
                    return;
                }

                if (vmInfo.State is VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.FastSaved or VmState.Hibernated)
                {
                    var startResult = await Task.Run(() =>
                        AppBackend.Current.Lifecycle.ExecuteControlActionAsync(request.VmId, VmPowerAction.Start));
                    if (!startResult.Success)
                    {
                        ShowShortcutError(CoreMessageResolver.ResolveError(startResult));
                        return;
                    }
                    vmInfo = await WaitForVmEnhancedReadyAsync(request.VmId, TimeSpan.FromSeconds(45));
                }
                else if (vmInfo.State is VmState.Starting or VmState.Resuming or VmState.WaitingToStart)
                {
                    vmInfo = await WaitForVmEnhancedReadyAsync(request.VmId, TimeSpan.FromSeconds(45));
                }
                else if (vmInfo.State == VmState.Running && !vmInfo.EnhancedAvailable)
                {
                    vmInfo = await WaitForVmEnhancedReadyAsync(request.VmId, TimeSpan.FromSeconds(15));
                }

                if (vmInfo == null || vmInfo.State != VmState.Running || !vmInfo.EnhancedAvailable)
                {
                    ShowShortcutError(L10n.Get("Console_AppShortcutNotReady"));
                    return;
                }

                // Drop any active desktop ConsoleWindow on the same VM so single-session RDP does not conflict.
                await ConsoleWindow.PrepareForExternalAppLaunchAsync(request.VmId, uiDispatcher);

                // Another launch might have started a session while we waited for boot/desktop drop.
                if (!forcePromptCredentials && TryGetActive(request.VmId) is { } concurrent)
                {
                    concurrent.LaunchApp(guestApp, identity);
                    return;
                }

                bool hasSaved = ConsoleAppSessionCredentials.TryLoad(request.VmId, allowSaved: !forcePromptCredentials,
                    out var savedAccount, out var credentials);
                bool saveCreds = false;
                if (credentials == null)
                {
                    string caption = L10n.GetSystem("Console_AppSessionCredTitle");
                    string message = string.Format(L10n.GetSystem("Console_AppSessionCredPrompt"), vmInfo.Name);
                    string? initialUser = prefillAccount ?? savedAccount;
                    var prompt = await Task.Run(() =>
                        ConsoleAppSessionCredentials.PromptNative(0, caption, message, initialUser, hasSaved, rejected: rejectedHint));
                    if (prompt.Credentials == null)
                        return;
                    credentials = prompt.Credentials;
                    saveCreds = prompt.Remember;
                }

                try
                {
                    var appearanceSettings = ((App)Application.Current).Appearance.Settings;
                    StartSession(
                        request.VmId,
                        vmInfo.Name,
                        credentials,
                        vmInfo.Features,
                        launcherHwnd: 0,
                        owner: null,
                        callbacks: null,
                        audioDispatcher: uiDispatcher,
                        muted: appearanceSettings.GetConsoleAudioMuted(request.VmId),
                        microphoneEnabled: appearanceSettings.GetConsoleMicrophoneEnabled(request.VmId),
                        initialApp: guestApp,
                        initialIdentity: identity,
                        saveCredentialsOnSignIn: saveCreds,
                        shortcutRetryRequest: request);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    ShowShortcutError(L10n.Format("Console_AppSessionLaunchFailed", ex.Message));
                }
            }
            finally
            {
                vmLock.Release();
            }
        }
        finally
        {
            bool idleNow;
            lock (gate)
            {
                inFlightShortcutKeys.Remove(dedupKey);
                int remaining = Interlocked.Decrement(ref inFlightShortcutCount);
                idleNow = remaining == 0 && sessions.Count == 0;
            }
            if (idleNow) NotifyAllSessionsEnded();
        }
    }

    private void NotifyAllSessionsEnded()
    {
        if (HasInFlightShortcutLaunches || ActiveCount > 0) return;
        try { AllSessionsEnded?.Invoke(); }
        catch { }
    }

    private sealed record ShortcutVmInfo(string Name, VmState State, bool EnhancedAvailable, bool Disabled, VmConsoleFeatures Features);

    private static async Task<ShortcutVmInfo?> QueryVmForShortcutAsync(Guid vmId)
    {
        var request = new VmQueryRequest((VmQueryField[])[
            VmIdentityFields.Name,
            VmIdentityFields.State,
            VmIdentityFields.Generation,
            VmConsoleFields.BasicEnabled,
            VmConsoleFields.EnhancedAvailable,
            VmSecurityFields.Shielded,
            VmConsoleFields.EnhancedClipboard,
            VmConsoleFields.EnhancedAudioOutput,
            VmConsoleFields.EnhancedAudioInput
        ], (Guid[])[vmId]);

        var query = AppBackend.Current.Query.CreateScope();
        var queryTask = Task.Run(() => query.QueryAsync(request, CancellationToken.None));
        BackendResult<VmQueryResult> result;
        try
        {
            result = await queryTask.ConfigureAwait(false);
        }
        finally
        {
            UiEvent.DisposeAfter(queryTask, query);
        }
        if (!result.HasData) return null;
        var row = result.Data!.VirtualMachines.FirstOrDefault();
        if (row == null) return null;
        string name = row.Get(VmIdentityFields.Name) is { HasValue: true, Value: { } n } ? n : vmId.ToString("D");
        var state = row.Get(VmIdentityFields.State) is { HasValue: true } st ? st.Value : VmState.Unknown;
        bool firstGen = row.Get(VmIdentityFields.Generation) is { HasValue: true, Value: 1 };
        var support = row.Get(VmConsoleFields.BasicEnabled);
        var shielded = row.Get(VmSecurityFields.Shielded);
        bool disabled = shielded is { HasValue: true, Value: true } ||
            !firstGen && (support is not { HasValue: true, Value: true } || !shielded.HasValue);
        bool enhanced = row.Get(VmConsoleFields.EnhancedAvailable) is { HasValue: true, Value: true };
        var features = new VmConsoleFeatures(
            row.Get(VmConsoleFields.EnhancedClipboard) is not { HasValue: true, Value: false },
            row.Get(VmConsoleFields.EnhancedAudioOutput) is not { HasValue: true, Value: false },
            row.Get(VmConsoleFields.EnhancedAudioInput) is not { HasValue: true, Value: false });
        return new ShortcutVmInfo(name, state, enhanced, disabled, features);
    }

    private static async Task<ShortcutVmInfo?> WaitForVmEnhancedReadyAsync(Guid vmId, TimeSpan timeout)
    {
        long deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        ShortcutVmInfo? last = null;
        while (Environment.TickCount64 < deadline)
        {
            last = await QueryVmForShortcutAsync(vmId);
            if (last == null || last.Disabled) return last;
            if (last.State == VmState.Running && last.EnhancedAvailable) return last;
            if (last.State is VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.ShuttingDown or VmState.Stopping)
                return last;
            await Task.Delay(1000).ConfigureAwait(false);
        }
        return last;
    }

    internal static void ShowShortcutError(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        _ = ShowShortcutErrorAsync(message);
    }

    internal static Task ShowShortcutErrorAsync(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return Task.CompletedTask;
        return Task.Run(() => MessageBoxW(0, message, "ExHyperV", 0x00000030u | 0x00010000u)); // MB_ICONWARNING | MB_SETFOREGROUND
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(nint hwnd, string text, string caption, uint type);

    internal sealed class HostedAppSession
    {
        private readonly ConsoleAppSessionService service;
        private readonly object stateGate = new();
        private readonly CancellationTokenSource lifetimeCts = new();
        private readonly ConsoleAppLaunchQueue launchQueue = new();
        private readonly Dictionary<string, RailAppIdentity> queuedIdentities = new(StringComparer.OrdinalIgnoreCase);
        private readonly DispatcherQueue uiDispatcher;
        private readonly AppShortcutLaunchRequest? shortcutRetryRequest;

        private object? attachedOwner;
        private HostedAppSessionCallbacks? callbacks;
        private ConsolePlayback? playback;
        private ConsoleCapture? capture;
        private ConsoleClipboardBridge? clipboard;
        private ConsoleAppSessionCredentials.Credentials? activeCredentials;
        private ConsoleAppSessionCredentials.Credentials? pendingCredentialsToSave;
        private Timer? idleTimer;
        private Timer? signInWatchdog;
        private long idleGraceUntil;
        private long? connectedAt;
        private long? loginCompletedAt;
        private bool signInConfirmed;
        private bool signInRejected;
        private bool initialSweepDone;
        private bool sweepReleaseInFlight;
        private bool userLaunched;
        private bool presentedAnyUserWindow;
        private bool compositorBoostHeld;
        private bool audioMuted;
        private bool droppingFiles;
        private Task dropWork = Task.CompletedTask;
        private int disposed;

        internal Guid VmId { get; }
        internal string VmName { get; }
        internal string Account { get; }
        internal IConsoleAppSession Session { get; }
        internal ConsoleRailWindowManager Windows { get; }
        internal bool IsDisposed => Volatile.Read(ref disposed) != 0;
        internal bool IsLive => !IsDisposed;

        internal bool HasAudioPlayback { get { lock (stateGate) return playback != null; } }
        internal bool IsAudioMuted { get { lock (stateGate) return audioMuted; } }
        internal bool HasMicrophone { get { lock (stateGate) return capture != null; } }
        internal bool IsMicrophoneEnabled { get { lock (stateGate) return capture?.IsEnabled == true; } }
        internal ConsoleAppSessionCredentials.Credentials? ActiveCredentials { get { lock (stateGate) return activeCredentials; } }
        internal long? ConnectedAt { get { lock (stateGate) return connectedAt; } }
        internal long? LoginCompletedAt { get { lock (stateGate) return loginCompletedAt; } }
        internal bool SignInConfirmed { get { lock (stateGate) return signInConfirmed; } }
        internal bool SignInRejected { get { lock (stateGate) return signInRejected; } }
        internal bool InitialSweepDone { get { lock (stateGate) return initialSweepDone; } }
        internal bool UserLaunched { get { lock (stateGate) return userLaunched; } }

        internal HostedAppSession(
            ConsoleAppSessionService service,
            Guid vmId,
            string vmName,
            ConsoleAppSessionCredentials.Credentials credentials,
            IConsoleAppSession session,
            ConsoleRailWindowManager windows,
            DispatcherQueue uiDispatcher,
            bool muted,
            bool microphoneEnabled,
            object? owner,
            HostedAppSessionCallbacks? callbacks,
            ConsoleGuestApp? initialApp,
            RailAppIdentity? initialIdentity,
            ConsoleAppSessionCredentials.Credentials? pendingCredentialsToSave,
            AppShortcutLaunchRequest? shortcutRetryRequest)
        {
            this.service = service;
            VmId = vmId;
            VmName = vmName;
            Account = credentials.Username;
            activeCredentials = credentials;
            Session = session;
            Windows = windows;
            this.uiDispatcher = uiDispatcher;
            attachedOwner = owner;
            this.callbacks = callbacks;
            this.pendingCredentialsToSave = pendingCredentialsToSave;
            this.shortcutRetryRequest = shortcutRetryRequest;
            audioMuted = muted;

            if (initialApp != null)
            {
                userLaunched = true;
                launchQueue.Enqueue(initialApp);
                if (initialIdentity is { } id)
                    queuedIdentities[initialApp.Id] = id;
            }

            if (session.AudioOutput is { } audioOut)
                playback = new ConsolePlayback(audioOut, uiDispatcher, muted, ForwardRender, msg => _ = ForwardNotify(msg));
            if (session.AudioInput is { } audioIn)
                capture = new ConsoleCapture(audioIn, uiDispatcher, ForwardRender, msg => _ = ForwardNotify(msg), microphoneEnabled);

            void BindClipboard()
            {
                if (IsDisposed || session.Clipboard is not { } clipChannel) return;
                nint ownerHwnd = ((App)Application.Current).MainWindowHwnd;
                var bridge = new ConsoleClipboardBridge(
                    clipChannel,
                    uiDispatcher,
                    ownerHwnd,
                    vmId,
                    () => !IsDisposed && (Windows.HasActiveProxyWindow || Volatile.Read(ref droppingFiles)),
                    msg => _ = ForwardNotify(msg));
                lock (stateGate)
                {
                    if (IsDisposed) { bridge.Dispose(); return; }
                    clipboard = bridge;
                }
            }
            if (uiDispatcher.HasThreadAccess) BindClipboard();
            else uiDispatcher.TryEnqueue(BindClipboard);

            windows.UserWindowPresented += OnUserWindowPresented;
            windows.ActiveUserWindowCountChanged += OnActiveUserWindowCountChanged;
            windows.VisibleWindowStateChanged += OnVisibleWindowStateChanged;
            windows.ProxyActivationChanged += OnProxyActivationChanged;
            windows.FilesDropped += OnProxyFilesDropped;
            session.Connected += OnConnected;
            session.RailReady += OnRailReady;
            session.LoginCompleted += OnLoginCompleted;
            session.ExecuteResultReceived += OnExecuteResult;
            session.Disconnected += OnDisconnected;
            AppBackend.Current.Console.AppCatalogUpdated += OnCatalogUpdated;
            if (!AppBackend.Current.Console.TryGetAnyCachedAppsForVm(vmId, out _))
                AppBackend.Current.Console.PrewarmApps(vmId, credentials.Username, credentials.Password);
        }

        private void OnCatalogUpdated(Guid updatedVmId)
        {
            if (!IsDisposed && updatedVmId == VmId)
                Windows.RefreshFallbackIdentities();
        }

        internal void Start()
        {
            string? password;
            CancellationToken token;
            lock (stateGate)
            {
                if (IsDisposed) return;
                password = activeCredentials?.Password;
                token = lifetimeCts.Token;
            }
            _ = StartAfterClearingConflictingSessionsAsync(password, token);
        }

        private async Task StartAfterClearingConflictingSessionsAsync(string? password, CancellationToken token)
        {
            if (!string.IsNullOrEmpty(password))
            {
                long clearStart = Environment.TickCount64;
                try
                {
                    int cleared = await AppBackend.Current.Console
                        .ClearConflictingDesktopSessionsAsync(VmId, Account, password, token)
                        .ConfigureAwait(false);
                    Diagnostics.AppDiagnostics.Write("Rail", "ConflictingDesktopSessionsChecked",
                        $"vmId={VmId:D} count={cleared} elapsedMs={Environment.TickCount64 - clearStart}");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Diagnostics.AppDiagnostics.Write("Rail", "ConflictingDesktopSessionsSkip",
                        $"vmId={VmId:D} error={ex.GetType().Name} elapsedMs={Environment.TickCount64 - clearStart}");
                }
            }

            lock (stateGate)
            {
                if (IsDisposed || token.IsCancellationRequested) return;
                if (attachedOwner == null)
                    signInWatchdog = new Timer(OnSignInWatchdogTick, null, DetachedSignInPollMs, DetachedSignInPollMs);
            }
            try
            {
                Session.Start();
            }
            catch (InvalidOperationException)
            {
                // Session was stopped concurrently while clearing conflicting desktop sessions.
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Diagnostics.AppDiagnostics.Failure("Rail", "SessionStartFailed", ex);
                _ = service.StopIfSameAsync(VmId, this);
            }
        }

        internal void SetAudioMuted(bool value)
        {
            ConsolePlayback? pb;
            lock (stateGate)
            {
                audioMuted = value;
                pb = playback;
            }
            pb?.SetMuted(value);
            ForwardRender();
        }

        internal bool ToggleMicrophone()
        {
            ConsoleCapture? cap;
            lock (stateGate) cap = capture;
            if (cap == null) return false;
            cap.SetEnabled(!cap.IsEnabled);
            bool nextEnabled = cap.IsEnabled;
            ForwardRender();
            return nextEnabled;
        }

        private void OnProxyActivationChanged(bool active)
        {
            if (!active || IsDisposed) return;
            uiDispatcher.TryEnqueue(() =>
            {
                if (IsDisposed || Volatile.Read(ref droppingFiles)) return;
                ConsoleClipboardBridge? bridge;
                lock (stateGate) bridge = clipboard;
                bridge?.Activated();
            });
        }

        private void OnProxyFilesDropped(nint hwnd, uint windowId, string[] paths)
        {
            if (IsDisposed || paths.Length == 0) return;
            uiDispatcher.TryEnqueue(() =>
            {
                if (IsDisposed || !dropWork.IsCompleted) return;
                dropWork = UiEvent.RunAsync(
                    () => DropFilesAsync(hwnd, windowId, paths),
                    _ => ForwardNotify(L10n.Get("Console_ClipboardFailed")));
            });
        }

        private async Task DropFilesAsync(nint hwnd, uint windowId, string[] paths)
        {
            ConsoleClipboardBridge? bridge;
            lock (stateGate) bridge = clipboard;
            if (IsDisposed || bridge == null || Session is not IConsoleFileClipboard fileClip) return;
            Volatile.Write(ref droppingFiles, true);
            try
            {
                if (!await Windows.FocusWindowForDropAsync(hwnd, windowId)) return;
                if (!fileClip.IsFileClipboardReady)
                {
                    long waitUntil = Environment.TickCount64 + 1500;
                    while (!fileClip.IsFileClipboardReady && Environment.TickCount64 < waitUntil)
                    {
                        if (IsDisposed) return;
                        await Task.Delay(25);
                    }
                }
                if (IsDisposed || !fileClip.IsFileClipboardReady) return;
                await Task.Delay(60);
                if (IsDisposed) return;
                bool pasted = await bridge.DropAsync(paths, () => !IsDisposed && (Windows.HasActiveProxyWindow || Volatile.Read(ref droppingFiles)));
                if (!pasted && !IsDisposed)
                {
                    string msg = L10n.Get("Console_ClipboardFailed");
                    if (!ForwardNotify(msg)) ShowShortcutError(msg);
                }
            }
            finally
            {
                Volatile.Write(ref droppingFiles, false);
            }
        }

        internal void AttachOwner(object owner, nint launcherHwnd, HostedAppSessionCallbacks nextCallbacks)
        {
            lock (stateGate)
            {
                if (IsDisposed) return;
                attachedOwner = owner;
                callbacks = nextCallbacks;
                CancelIdleTimerLocked();
                CancelSignInWatchdogLocked();
            }
            Windows.SetLauncherHwnd(launcherHwnd);
        }

        internal bool DetachOwner(object owner, bool stopIfNoUserWindows)
        {
            bool shouldStop = false;
            lock (stateGate)
            {
                if (!ReferenceEquals(attachedOwner, owner)) return false;
                attachedOwner = null;
                callbacks = null;
                if (stopIfNoUserWindows && !userLaunched && Windows.ActiveUserWindowCount == 0)
                {
                    shouldStop = true;
                }
                else
                {
                    ScheduleIdleDisconnectIfNeededLocked(DetachedIdleCloseDelayMs);
                    if (!signInConfirmed && signInWatchdog == null)
                        signInWatchdog = new Timer(OnSignInWatchdogTick, null, DetachedSignInPollMs, DetachedSignInPollMs);
                }
            }
            if (!shouldStop)
                Windows.SetLauncherHwnd(0);
            return shouldStop;
        }

        internal bool IsInitialWindowSweepSettled()
        {
            long? loginAt;
            lock (stateGate) loginAt = loginCompletedAt;
            return loginAt is { } at &&
                ConsoleRailInitialWindowFilter.IsSweepSettled(
                    Environment.TickCount64,
                    at,
                    Windows.HasReceivedInitialWindowSnapshot,
                    Windows.HasPendingMinimizes,
                    Windows.LastInitialSurfaceTick,
                    Windows.LastWindowCreateTick,
                    Windows.LastSuppressedActivityTick,
                    Windows.LastMinimizeSentTick);
        }

        internal bool TryMarkInitialSweepDone()
        {
            bool justDone = false;
            lock (stateGate)
            {
                if (IsDisposed) return false;
                if (!initialSweepDone && Session.IsReady && IsInitialWindowSweepSettled())
                {
                    initialSweepDone = true;
                    justDone = true;
                }
            }
            if (justDone)
            {
                Windows.BeginUserAppPresentation();
                FlushPendingLaunches();
            }
            return justDone || InitialSweepDone;
        }

        internal bool LaunchApp(ConsoleGuestApp app, RailAppIdentity identity)
        {
            bool executeNow = false;
            bool triggerSweepRelease = false;
            bool shouldBeginPresentation = false;
            lock (stateGate)
            {
                if (IsDisposed) return false;
                userLaunched = true;
                CancelIdleTimerLocked();
                if (Session.IsReady && !initialSweepDone && IsInitialWindowSweepSettled())
                {
                    initialSweepDone = true;
                    shouldBeginPresentation = true;
                }
                if (Session.IsReady && initialSweepDone)
                {
                    executeNow = true;
                }
                else
                {
                    launchQueue.Enqueue(app);
                    queuedIdentities[app.Id] = identity;
                    if (!initialSweepDone && !sweepReleaseInFlight && loginCompletedAt != null)
                    {
                        sweepReleaseInFlight = true;
                        triggerSweepRelease = true;
                    }
                }
            }
            if (shouldBeginPresentation)
                Windows.BeginUserAppPresentation();
            if (triggerSweepRelease)
                _ = ReleaseUserPresentationWhenSettledAsync();
            if (executeNow)
                return ExecuteNow(app, identity);
            return true;
        }

        private bool ExecuteNow(ConsoleGuestApp app, RailAppIdentity identity)
        {
            if (IsDisposed) return false;
            Windows.RegisterPendingLaunch(identity);
            bool ok = Session.Execute(ConsoleGuestApp.Program, app.Arguments);
            lock (stateGate)
            {
                if (attachedOwner == null && Windows.ActiveUserWindowCount == 0)
                    ScheduleIdleDisconnectIfNeededLocked(DetachedLaunchGraceMs);
            }
            if (!ok)
            {
                string msg = L10n.Get("Console_AppSessionLaunchFailedGeneric");
                if (!ForwardNotify(msg)) ShowShortcutError(msg);
            }
            return ok;
        }

        private void FlushPendingLaunches()
        {
            (ConsoleGuestApp App, RailAppIdentity Identity)[] batch;
            lock (stateGate)
            {
                if (IsDisposed || !Session.IsReady || !initialSweepDone) return;
                var apps = launchQueue.Drain();
                if (apps.Length == 0) return;
                batch = new (ConsoleGuestApp, RailAppIdentity)[apps.Length];
                for (int i = 0; i < apps.Length; i++)
                {
                    var app = apps[i];
                    var identity = queuedIdentities.Remove(app.Id, out var queued)
                        ? queued
                        : ConsoleAppShortcutService.BuildIdentity(VmId, app);
                    batch[i] = (app, identity);
                }
            }
            foreach (var (app, identity) in batch)
                ExecuteNow(app, identity);
        }

        private async Task ReleaseUserPresentationWhenSettledAsync()
        {
            try
            {
                while (!IsDisposed && !lifetimeCts.IsCancellationRequested &&
                    (!Session.IsReady || !IsInitialWindowSweepSettled()))
                    await Task.Delay(50, lifetimeCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            finally
            {
                lock (stateGate) sweepReleaseInFlight = false;
            }

            bool justDone = false;
            lock (stateGate)
            {
                if (IsDisposed || initialSweepDone) return;
                initialSweepDone = true;
                justDone = true;
            }
            if (justDone)
            {
                Diagnostics.AppDiagnostics.Write("Rail", "AppSessionReady",
                    $"gpu={Session.GpuPresentationEnabled} codecs=0x{Session.GfxCodecMask:X2}");
                Windows.BeginUserAppPresentation();
                FlushPendingLaunches();
                ForwardRender();
            }
        }

        private void OnSignInWatchdogTick(object? state)
        {
            bool timedOut = false;
            lock (stateGate)
            {
                if (IsDisposed || attachedOwner != null || signInConfirmed)
                {
                    CancelSignInWatchdogLocked();
                    return;
                }
                if (ConsoleSessionState.AppSignInTimedOut(
                    Windows.ReceivedPreRailDesktop,
                    signInConfirmed,
                    Session.IsReady,
                    Environment.TickCount64 - connectedAt))
                {
                    CancelSignInWatchdogLocked();
                    timedOut = true;
                }
            }
            if (timedOut)
            {
                Diagnostics.AppDiagnostics.Write("Rail", "DetachedSignInTimeout", $"vmId={VmId:D}");
                ShowShortcutError(L10n.Get("Console_AppSessionSignInTimeout"));
                _ = service.StopIfSameAsync(VmId, this);
            }
        }

        private void OnConnected()
        {
            lock (stateGate)
            {
                if (IsDisposed) return;
                connectedAt = Environment.TickCount64;
            }
            FlushPendingLaunches();
        }

        private void OnRailReady(bool hiDef)
        {
            if (IsDisposed) return;
            FlushPendingLaunches();
        }

        private void OnLoginCompleted()
        {
            ConsoleAppSessionCredentials.Credentials? credsToSave = null;
            bool triggerSweepRelease = false;
            lock (stateGate)
            {
                if (IsDisposed) return;
                signInConfirmed = true;
                signInRejected = false;
                loginCompletedAt = Environment.TickCount64;
                CancelSignInWatchdogLocked();
                credsToSave = pendingCredentialsToSave;
                pendingCredentialsToSave = null;
                if (!initialSweepDone && !sweepReleaseInFlight)
                {
                    sweepReleaseInFlight = true;
                    triggerSweepRelease = true;
                }
            }
            if (credsToSave != null)
                ConsoleAppSessionCredentials.TrySave(VmId, credsToSave);
            ForwardRender();
            if (triggerSweepRelease)
                _ = ReleaseUserPresentationWhenSettledAsync();
        }

        private void OnExecuteResult(uint execResult, uint rawResult)
        {
            if (execResult == 0) return;
            bool sweepDone;
            lock (stateGate) sweepDone = initialSweepDone;
            if (!sweepDone || IsDisposed) return;
            ForwardUserWindowPresented();
            string msg = L10n.Format("Console_AppSessionExecDenied", execResult);
            if (!ForwardNotify(msg))
                ShowShortcutError(msg);
        }

        private void OnUserWindowPresented(uint windowId)
        {
            if (IsDisposed) return;
            lock (stateGate) presentedAnyUserWindow = true;
            ForwardUserWindowPresented();
        }

        private void OnActiveUserWindowCountChanged(int count)
        {
            lock (stateGate)
            {
                if (IsDisposed) return;
                if (count > 0)
                    CancelIdleTimerLocked();
                else if (attachedOwner == null && initialSweepDone)
                    ScheduleIdleDisconnectIfNeededLocked(DetachedIdleCloseDelayMs);
            }
        }

        private void OnVisibleWindowStateChanged(bool hasVisible)
        {
            bool acquire = false;
            bool release = false;
            lock (stateGate)
            {
                bool want = !IsDisposed && hasVisible;
                if (want && !compositorBoostHeld)
                {
                    compositorBoostHeld = true;
                    acquire = true;
                }
                else if (!want && compositorBoostHeld)
                {
                    compositorBoostHeld = false;
                    release = true;
                }
            }
            if (acquire)
            {
                if (!ConsoleCompositorBoost.Acquire((name, detail) => Diagnostics.AppDiagnostics.Write("Rail", name, detail)))
                    lock (stateGate) compositorBoostHeld = false;
            }
            else if (release)
            {
                ConsoleCompositorBoost.Release((name, detail) => Diagnostics.AppDiagnostics.Write("Rail", name, detail));
            }
        }

        private void ReleaseCompositorBoost()
        {
            bool release;
            lock (stateGate)
            {
                release = compositorBoostHeld;
                compositorBoostHeld = false;
            }
            if (release)
                ConsoleCompositorBoost.Release((name, detail) => Diagnostics.AppDiagnostics.Write("Rail", name, detail));
        }

        private void OnDisconnected(ConsoleDisconnectInfo info)
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;

            HostedAppSessionCallbacks? ownerCb;
            bool wasConfirmed;
            bool wasUserLaunched;
            bool hadPresentedWindow;
            lock (stateGate)
            {
                ownerCb = callbacks;
                callbacks = null;
                attachedOwner = null;
                wasConfirmed = signInConfirmed;
                wasUserLaunched = userLaunched;
                hadPresentedWindow = presentedAnyUserWindow;
                if (!wasConfirmed && ConsoleSessionState.CredentialsRejected(info.ErrorCode))
                    signInRejected = true;
                CancelIdleTimerLocked();
                CancelSignInWatchdogLocked();
                launchQueue.Clear();
                queuedIdentities.Clear();
            }

            bool willRetryShortcutAuth = ownerCb == null && wasUserLaunched && !wasConfirmed &&
                ConsoleSessionState.CredentialsRejected(info.ErrorCode) && shortcutRetryRequest != null;

            service.RemoveIfSame(VmId, this, suppressIdleEvent: willRetryShortcutAuth);

            Diagnostics.AppDiagnostics.Write("Rail", "Disconnected",
                $"vmId={VmId:D} error=0x{info.ErrorCode:X8} login={wasConfirmed} launched={wasUserLaunched} presented={hadPresentedWindow} attached={ownerCb != null} codecs=0x{Session.GfxCodecMask:X2}");

            CleanupResources(disconnectSession: false);

            if (ownerCb != null)
            {
                ownerCb.Dispatcher.TryEnqueue(() => ownerCb.Disconnected(info, wasConfirmed, wasUserLaunched));
                return;
            }

            if (willRetryShortcutAuth)
            {
                var retry = shortcutRetryRequest!.Value;
                _ = UiEvent.RunAsync(() => service.RetryShortcutWithCredPromptAsync(retry, Account, uiDispatcher));
                return;
            }

            if (wasUserLaunched && !hadPresentedWindow)
            {
                if (!wasConfirmed && ConsoleSessionState.CredentialsRejected(info.ErrorCode))
                    ShowShortcutError(L10n.Get("Console_AppSessionSignInHint"));
                else if (ConsoleSessionState.NeedsInteractiveSignIn(info.ErrorCode))
                    ShowShortcutError(L10n.Get("Console_AppSessionInteractiveRequired"));
                else if (info.ErrorCode != 0)
                    ShowShortcutError(L10n.Format("Console_AppSessionLaunchFailed", $"0x{info.ErrorCode:X8}"));
            }
        }

        private void ScheduleIdleDisconnectIfNeededLocked(int delayMs)
        {
            if (IsDisposed || attachedOwner != null || Windows.ActiveUserWindowCount > 0 || !initialSweepDone)
                return;
            long target = Environment.TickCount64 + delayMs;
            if (target > idleGraceUntil) idleGraceUntil = target;
            int waitMs = (int)Math.Clamp(idleGraceUntil - Environment.TickCount64, 500, 60_000);
            if (idleTimer == null)
                idleTimer = new Timer(OnIdleTimerTick, null, waitMs, Timeout.Infinite);
            else
                idleTimer.Change(waitMs, Timeout.Infinite);
        }

        private void CancelIdleTimerLocked()
        {
            idleTimer?.Dispose();
            idleTimer = null;
            idleGraceUntil = 0;
        }

        private void CancelSignInWatchdogLocked()
        {
            signInWatchdog?.Dispose();
            signInWatchdog = null;
        }

        private void OnIdleTimerTick(object? state)
        {
            bool shouldStop = false;
            lock (stateGate)
            {
                if (IsDisposed || attachedOwner != null || Windows.ActiveUserWindowCount > 0)
                {
                    CancelIdleTimerLocked();
                    return;
                }
                long remaining = idleGraceUntil - Environment.TickCount64;
                if (remaining > 200)
                {
                    idleTimer?.Change((int)Math.Clamp(remaining, 200, 60_000), Timeout.Infinite);
                    return;
                }
                CancelIdleTimerLocked();
                shouldStop = true;
            }
            if (shouldStop)
            {
                Diagnostics.AppDiagnostics.Write("Rail", "IdleDisconnect", $"vmId={VmId:D}");
                _ = service.StopIfSameAsync(VmId, this);
            }
        }

        private void ForwardRender()
        {
            HostedAppSessionCallbacks? cb;
            lock (stateGate) cb = callbacks;
            cb?.Dispatcher.TryEnqueue(() => cb.Render());
        }

        private bool ForwardNotify(string message)
        {
            HostedAppSessionCallbacks? cb;
            lock (stateGate) cb = callbacks;
            if (cb == null) return false;
            cb.Dispatcher.TryEnqueue(() => cb.Notify(message));
            return true;
        }

        private void ForwardUserWindowPresented()
        {
            HostedAppSessionCallbacks? cb;
            lock (stateGate) cb = callbacks;
            cb?.Dispatcher.TryEnqueue(() => cb.UserWindowPresented());
        }

        internal void DisposeImmediate()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            CleanupResources(disconnectSession: true);
        }

        internal async Task DisconnectAndDisposeAsync()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            var (pb, cap, clip) = DetachEventsAndTakeResources();
            DisposeClipboard(clip);
            await Task.Run(async () =>
            {
                ReleaseCompositorBoost();
                cap?.Dispose();
                pb?.Dispose();
                Windows.Dispose();
                await Session.DisconnectAsync().ConfigureAwait(false);
                Session.Dispose();
            }).ConfigureAwait(false);
        }

        private void CleanupResources(bool disconnectSession)
        {
            var (pb, cap, clip) = DetachEventsAndTakeResources();
            DisposeClipboard(clip);
            ReleaseCompositorBoost();
            cap?.Dispose();
            pb?.Dispose();
            Windows.Dispose();
            if (disconnectSession)
                Session.Dispose();
        }

        private void DisposeClipboard(ConsoleClipboardBridge? clip)
        {
            if (clip == null) return;
            if (uiDispatcher.HasThreadAccess) clip.Dispose();
            else uiDispatcher.TryEnqueue(clip.Dispose);
        }

        private (ConsolePlayback? Playback, ConsoleCapture? Capture, ConsoleClipboardBridge? Clipboard) DetachEventsAndTakeResources()
        {
            ConsolePlayback? pb;
            ConsoleCapture? cap;
            ConsoleClipboardBridge? clip;
            lock (stateGate)
            {
                attachedOwner = null;
                callbacks = null;
                activeCredentials = null;
                pendingCredentialsToSave = null;
                CancelIdleTimerLocked();
                CancelSignInWatchdogLocked();
                launchQueue.Clear();
                queuedIdentities.Clear();
                pb = playback;
                playback = null;
                cap = capture;
                capture = null;
                clip = clipboard;
                clipboard = null;
            }
            try { lifetimeCts.Cancel(); } catch { }
            lifetimeCts.Dispose();
            Windows.UserWindowPresented -= OnUserWindowPresented;
            Windows.ActiveUserWindowCountChanged -= OnActiveUserWindowCountChanged;
            Windows.VisibleWindowStateChanged -= OnVisibleWindowStateChanged;
            Windows.ProxyActivationChanged -= OnProxyActivationChanged;
            Windows.FilesDropped -= OnProxyFilesDropped;
            Session.Connected -= OnConnected;
            Session.RailReady -= OnRailReady;
            Session.LoginCompleted -= OnLoginCompleted;
            Session.ExecuteResultReceived -= OnExecuteResult;
            Session.Disconnected -= OnDisconnected;
            AppBackend.Current.Console.AppCatalogUpdated -= OnCatalogUpdated;
            return (pb, cap, clip);
        }
    }
}
