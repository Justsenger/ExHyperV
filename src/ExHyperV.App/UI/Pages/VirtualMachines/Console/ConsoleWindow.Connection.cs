using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private enum View { Connecting, WaitingForFrame, Connected, Stopped, Disconnected, Disabled }
    private int viewState = (int)View.Connecting;
    private View view { get => (View)Volatile.Read(ref viewState); set => Volatile.Write(ref viewState, (int)value); }
    private volatile IConsoleConnection? connection;
    private volatile FramePresenter? frames;
    private ConsoleClipboardBridge? clipboard;
    private ConsolePlayback? playback;
    private ConsoleCapture? capture;
    private CancellationTokenSource? pollLifetime;
    private readonly SemaphoreSlim refresh = new(0, 1);
    private Task monitor = Task.CompletedTask;
    private const int StartupRetryLimit = 6;
    private VmState? powerState;
    private VmPowerAction? activePowerAction;
    private VmState? activePowerFromState;
    private long powerGeneration;
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, (VmPowerAction Action, VmState? FromState)> ExternalPowerActions = new();

    internal static void NotifyExternalPowerAction(Guid vmId, VmPowerAction? action, VmState? fromState = null)
    {
        if (action is { } active) ExternalPowerActions[vmId] = (active, fromState);
        else ExternalPowerActions.TryRemove(vmId, out _);
        if (WindowsByVm.TryGetValue(vmId, out var window))
        {
            window.DispatcherQueue.TryEnqueue(() =>
            {
                if (window.closing || window.closed || window.vm.Id != vmId) return;
                window.Render();
                window.RefreshSoon();
            });
        }
    }

    private (VmPowerAction? Action, VmState? FromState) GetPendingPowerTransition(Guid id, VmState? currentState)
    {
        if (busyPower && activePowerAction is { } localAction)
            return (localAction, activePowerFromState);
        if (ExternalPowerActions.TryGetValue(id, out var external))
            return (external.Action, external.FromState);
        if (autoStartWhenStopped && ConsoleTransitionPolicy.IsActionableStartState(currentState))
            return (VmPowerAction.Start, currentState);
        return (null, null);
    }

    private string ResolveConnectingTextKey()
    {
        var effectiveState = powerState ?? vm.PowerState;
        var (pendingAction, pendingFromState) = GetPendingPowerTransition(vm.Id, effectiveState);
        return ConsoleTransitionPolicy.ResolveConnectingTextKey(effectiveState, pendingAction, pendingFromState);
    }
    private readonly ConsoleSessionState sessionState = new();
    private readonly IHyperVBackend backend = AppBackend.Current;
    private Backend.IConsoleBackend ConsoleBackend => backend.Console;
    private bool IsEnhanced => sessionState.ActiveBackend == ConsoleBackendIds.RdpEnhanced;
    private bool enhancedAvailable, reconnect, busyPower, busyEnableConsole, consoleEnablePending, muted, retryPending, userResizePending, fastModeSwitch;
    private bool? firstGenKnown;
    private bool? shieldedKnown;
    private bool? hostEnhancedEnabled;
    private VmQueryRow? cachedSettingsRow;
    private bool extensionStatus;
    private bool extensionGuestNotReady;
    private string? extensionFailureReason;
    private readonly DispatcherTimer firstFrameTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private long externalRecoveryUntil;
    private ulong? lastExtensionAttempt;
    private bool retriedExtension;
    private void ExtensionChanged(Guid changedVm) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!closing && extensionStatus && (changedVm == Guid.Empty || changedVm == vm.Id)) RefreshSoon();
    });
    private Guid connectedVmId;
    private readonly ConsoleSessionLifetime sessions = new();
    private CancellationTokenSource? opening;
    private Action? detachSessionEvents;
    private Action? rebindSessionChannels;
    private int retryBudget;
    private static readonly TimeSpan EnhancedHandshakeLimit = TimeSpan.FromSeconds(3);
    private readonly DispatcherTimer manualHandshake = new() { Interval = EnhancedHandshakeLimit };
    private volatile int switchVersion;
    private string? disconnectHint;
    private (int Width, int Height) requestedSize = (1280, 720);
    private (int Width, int Height)? fixedSize;
    private (int Width, int Height)? liveSize;
    private int zoom;
    private int desktopScale;
    private uint appliedGuestScale = 100;
    private bool externalMuted;
    private (Guid Vm, bool Muted)? pendingExternalMute;
    private Task externalMuteSave = Task.CompletedTask;
    private bool microphoneEnabled;
    private bool PlaybackMuted => sessionState.ActiveBackend == ConsoleBackendIds.External ? externalMuted : muted;
    private VmConsoleFeatures enhancedFeatures = new();
    private sealed record DisplayPreferences((int Width, int Height)? FixedSize, (int Width, int Height) Size, int Zoom, int DesktopScale, bool Muted, bool MicrophoneEnabled, ConsoleSessionMode Mode);
    private static readonly Dictionary<Guid, DisplayPreferences> Preferences = [];

    private bool TargetEnhanced => sessionState.Target == ConsoleSessionMode.RdpEnhanced;

    private double HostScaleFactor()
    {
        if (Root.XamlRoot is { RasterizationScale: > 0 } root) return root.RasterizationScale;
        if (layoutScale > 0) return layoutScale;
        double hwndScale = ConsoleSurface.GetDpiScaleForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        return hwndScale > 0 ? hwndScale : 1.0;
    }

    private uint EffectiveDesktopScale(int? width = null) =>
        ConsoleDisplayPolicy.ResolveDesktopScale(width ?? requestedSize.Width, desktopScale, HostScaleFactor());

    private (int Width, int Height) ResolvePreferredEnhancedSize() =>
        fixedSize ?? (TryGetViewportPixelSize(out int vpW, out int vpH)
            ? (vpW, vpH)
            : ConsoleDisplayPolicy.ComputeDefaultAutoSize(HostScaleFactor(), requestedSize));

    private static long consolePreferenceRevision;
    private long openedPreferenceRevision;

    // Active sessions survive hiding the module. Their later size/zoom updates must not restore the old default.
    internal static void ResetExtensionDefaults()
    {
        consolePreferenceRevision++;
        foreach (var id in Preferences.Keys.ToArray())
            if (Preferences[id].Mode == ConsoleSessionMode.External)
                SyncPreferredMode(id, Appearance.Settings.GetDefaultConsoleSession(id));
    }

    private void RememberDisplay()
    {
        var mode = sessionState.Preference;
        if (mode == ConsoleSessionMode.External && (!Appearance.Settings.ShowsConsole || openedPreferenceRevision != consolePreferenceRevision))
            mode = Appearance.Settings.GetDefaultConsoleSession(vm.Id);
        Preferences[vm.Id] = new(fixedSize, requestedSize, zoom, desktopScale, muted, microphoneEnabled, mode);
    }

    private void ResetWindowFit(bool preserveManual = false)
    {
        externalResizeGeneration++;
        externalPendingResize = null;
        ResetWindowFitState(preserveManual);
    }

    private void ResetWindowFitState(bool preserveManual = false)
    {
        if (!preserveManual) manualWindowSize = false;
        userResizePending = false;
        autoResizeTimer.Stop();
        ClearResizeFreeze();
    }

    internal static void SyncPreferredMode(Guid id, ConsoleSessionMode mode)
    {
        if (Preferences.TryGetValue(id, out var remembered))
            Preferences[id] = remembered with { Mode = mode };
    }

    internal static bool IsEnhancedSessionActive(Guid id)
    {
        if (!WindowsByVm.TryGetValue(id, out var window)) return false;
        if (window.closing || window.closed || window.vm.Id != id || window.powerState != VmState.Running) return false;
        return window.view switch
        {
            View.Connected or View.WaitingForFrame => window.IsEnhanced,
            View.Connecting => window.IsEnhanced || window.sessionState.Target == ConsoleSessionMode.RdpEnhanced,
            _ => false
        };
    }

    private static bool HasDisplayGpuPartition(VmQueryRow settings)
    {
        var gpuAssignments = settings.GetCollection(VmQueryCollection.GpuAssignments);
        if (gpuAssignments.Rows.Count == 0) return false;
        foreach (var row in gpuAssignments.Rows)
        {
            if (row.Get(VmGpuFields.DeviceKind) is not { HasValue: true, Value: GpuDeviceKind.Npu })
                return true;
        }
        return false;
    }

    private static ConsoleSessionMode PreferredMode(Guid id)
    {
        if (Preferences.TryGetValue(id, out var remembered) &&
            (remembered.Mode != ConsoleSessionMode.External || Appearance.Settings.ShowsConsole)) return remembered.Mode;
        return Appearance.Settings.GetDefaultConsoleSession(id);
    }

    private void BeginMonitoring()
    {
        powerState = null;
        firstGenKnown = null;
        shieldedKnown = null;
        hostEnhancedEnabled = null;
        cachedSettingsRow = null;
        fastModeSwitch = false;
        busyEnableConsole = false;
        consoleEnablePending = false;
        ClearSwitchFreeze();
        sessionState.Clear();
        enhancedAvailable = false;
        liveSize = null;
        Preferences.TryGetValue(vm.Id, out var preferences);
        fixedSize = preferences?.FixedSize;
        requestedSize = preferences?.Size ?? (1280, 720);
        zoom = preferences?.Zoom ?? 0;
        desktopScale = preferences?.DesktopScale ?? 0;
        muted = preferences?.Muted ?? Appearance.Settings.GetConsoleAudioMuted(vm.Id);
        microphoneEnabled = preferences?.MicrophoneEnabled ?? Appearance.Settings.GetConsoleMicrophoneEnabled(vm.Id);
        openedPreferenceRevision = consolePreferenceRevision;
        sessionState.Preference = PreferredMode(vm.Id);
        extensionStatus = false;
        extensionGuestNotReady = false;
        guestToolsMountedHint = false;
        guestToolsBusy = false;
        reconnect = true;
        retryPending = false;
        sessionState.ResetFallback();
        ResetWindowFit();
        retryBudget = StartupRetryLimit;
        Notice.Hide();
        SetView(View.Connecting);
        if (viewportReady) FitWindowToAspect();
        else verifyFit = true;
        pollLifetime = new();
        lastExtensionAttempt = null;
        externalRecoveryUntil = 0;
        retriedExtension = false;
        ConsoleBackend.ExtensionChanged += ExtensionChanged;
        if (Appearance.Settings.ShowsConsole) _ = ConsoleBackend.InspectExtension(vm.Id);
        if (AppBackend.Current.Extensions.HasConsoleGuestToolsIso) _ = RefreshGuestToolsHintAsync(vm.Id, pollLifetime.Token);
        monitor = MonitorAsync(vm.Id, pollLifetime.Token);
    }

    private async Task StopMonitoringAsync()
    {
        manualHandshake.Stop();
        var lifetime = pollLifetime;
        if (lifetime == null) return;
        lifetime.Cancel();
        firstFrameTimer.Stop();
        ConsoleBackend.ExtensionChanged -= ExtensionChanged;
        await UiEvent.WaitBoundedAsync(monitor, UiEvent.ShutdownDrainTimeout, "Console.Monitor");
        UiEvent.DisposeAfter(monitor, lifetime);
        pollLifetime = null;
    }

    private async Task<IReadOnlyList<VmQueryRow>> ReadRowsAsync(VmQueryRequest request, CancellationToken token)
    {
        var query = backend.Query.CreateScope();
        var queryTask = Task.Run(() => query.QueryAsync(request, token), token);
        BackendResult<VmQueryResult> result;
        try
        {
            result = await queryTask.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            UiEvent.DisposeAfter(queryTask, query);
        }
        if (!result.HasData) throw new InvalidOperationException(CoreMessageResolver.ResolveError(result));
        return result.Data!.VirtualMachines;
    }

    private void RefreshSoon()
    {
        if (refresh.CurrentCount == 0) refresh.Release();
    }

    private async Task RefreshHostEnhancedPolicyAsync(CancellationToken token)
    {
        try
        {
            var settings = await Task.Run(() => backend.Host.GetHostSettingsAsync(), token).WaitAsync(token).ConfigureAwait(false);
            hostEnhancedEnabled = settings?.EnhancedSessionModeEnabled;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppDiagnostics.Failure("Console", "EnhancedSessionProbeFailed", ex, TraceEventType.Warning);
            hostEnhancedEnabled = null;
        }
    }

    private async Task MonitorAsync(Guid id, CancellationToken token)
    {
        var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.State, VmIdentityFields.Generation,
            VmConsoleFields.BasicEnabled, VmConsoleFields.EnhancedAvailable, VmSecurityFields.Shielded,
            VmConsoleFields.EnhancedClipboard, VmConsoleFields.EnhancedAudioOutput, VmConsoleFields.EnhancedAudioInput,
            VmGpuFields.DeviceKind,
            VmMetadataFields.Key, VmMetadataFields.Value], (Guid[])[id]);
        var stateOnly = new VmQueryRequest((VmQueryField[])[VmIdentityFields.State, VmConsoleFields.EnhancedAvailable], (Guid[])[id]);
        try
        {
            while (!token.IsCancellationRequested)
            {
                int version = switchVersion;
                try
                {
                    if (!reconnect && extensionStatus && view == View.Disconnected && sessionState.Target == ConsoleSessionMode.External)
                    {
                        var current = ConsoleBackend.InspectExtension(id);
                        if (!ConsoleBackendIds.IsExtensionReady(current))
                        {
                            lastExtensionAttempt = null;
                            retriedExtension = false;
                        }
                        else if (!retriedExtension && lastExtensionAttempt != current.Version)
                        {
                            retriedExtension = true;
                            reconnect = true;
                            SetView(View.Connecting);
                        }
                    }
                    if (reconnect && sessionState.Target == ConsoleSessionMode.External)
                        _ = ConsoleBackend.InspectExtension(id);
                    bool fastSwitch = reconnect && fastModeSwitch && cachedSettingsRow != null &&
                        powerState == VmState.Running && firstGenKnown != null;
                    if (fastSwitch) fastModeSwitch = false;
                    if (reconnect && connection != null)
                    {
                        await DropConnectionAsync();
                        token.ThrowIfCancellationRequested();
                    }
                    if (fastSwitch)
                    {
                        reconnect = false;
                        var mode = sessionState.Target;
                        if (version != switchVersion) continue;
                        if (mode == ConsoleSessionMode.RdpEnhanced && !enhancedAvailable)
                        {
                            if (manualHandshake.IsEnabled || sessionState.Preference != ConsoleSessionMode.RdpEnhanced || sessionState.Fallback != null)
                            {
                                SetView(View.Disconnected);
                                continue;
                            }
                            mode = ConsoleSessionMode.RdpBasic;
                        }
                        if (sessionState.Fallback != null && sessionState.Preference == ConsoleSessionMode.External &&
                            !await ConsoleBackend.AllowsFallbackAsync(id, mode.ToString(), token)) { SetView(View.Disconnected); continue; }
                        using var fastAttempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                        opening = fastAttempt;
                        try { await StartConnectionAsync(id, mode, token, fastAttempt.Token, cachedSettingsRow!); }
                        catch (OperationCanceledException) when (fastAttempt.IsCancellationRequested) { }
                        finally { opening = null; }
                        Render();
                        await refresh.WaitAsync(TimeSpan.FromSeconds(3), token);
                        continue;
                    }
                    // Console hardware cannot be changed on a running VM. Avoid re-reading
                    // configuration and security from WMI during a live connection.
                    bool live = view is View.Connected or View.WaitingForFrame && connection != null && !reconnect && !retryPending;
                    var row = (await ReadRowsAsync(live ? stateOnly : request, token)).FirstOrDefault();
                    token.ThrowIfCancellationRequested();
                    if (version != switchVersion) continue;
                    if (row == null || row.Get(VmIdentityFields.State) is not { HasValue: true } state)
                        throw new InvalidOperationException(L10n.Get("VmList_ReadFailed"));
                    if (live && (reconnect || view is not (View.Connected or View.WaitingForFrame))) continue;
                    if (live && state.Value == VmState.Running)
                    {
                        bool avail = row.Get(VmConsoleFields.EnhancedAvailable) is { HasValue: true, Value: true };
                        if (sessionState.ActiveBackend == ConsoleBackendIds.RdpBasic && TargetEnhanced && avail)
                        {
                            enhancedAvailable = true;
                            reconnect = true;
                            retryBudget = StartupRetryLimit;
                            DispatcherQueue.TryEnqueue(() => { if (!closing) ResetWindowFit(); });
                            await DropConnectionAsync();
                            token.ThrowIfCancellationRequested();
                            continue;
                        }
                        if (avail != enhancedAvailable)
                        {
                            enhancedAvailable = avail;
                            Render();
                        }
                        if (avail)
                        {
                            hostEnhancedEnabled = true;
                        }
                        else await RefreshHostEnhancedPolicyAsync(token);
                        await refresh.WaitAsync(TimeSpan.FromSeconds(3), token);
                        continue;
                    }
                    if (live)
                    {
                        await DropConnectionAsync();
                        token.ThrowIfCancellationRequested();
                        if (version != switchVersion) continue;

                        enhancedAvailable = false;
                        cachedSettingsRow = null;
                        fastModeSwitch = false;
                        retryPending = false;
                        retryBudget = StartupRetryLimit;
                        sessionState.ResetFallback();
                        powerState = state.Value;
                        reconnect = true;
                        var (livePendingAction, _) = GetPendingPowerTransition(id, state.Value);
                        SetView(ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(state.Value, livePendingAction)
                            ? View.Connecting
                            : View.Stopped);
                        continue;
                    }
                    if (row.Get(VmIdentityFields.Generation) is not { HasValue: true } generation)
                        throw new InvalidOperationException(L10n.Get("VmList_ReadFailed"));
                    if (OsIconSource.ReadName(row) is { } resolvedOs &&
                        !string.Equals(resolvedOs, vm.OsIconName, StringComparison.OrdinalIgnoreCase))
                    {
                        vm.OsIconName = resolvedOs;
                        ApplyTaskbarIdentity();
                    }
                    bool firstGen = generation.Value == 1;
                    firstGenKnown = firstGen;
                    enhancedAvailable = row.Get(VmConsoleFields.EnhancedAvailable) is { HasValue: true, Value: true };
                    if (enhancedAvailable) hostEnhancedEnabled = true;
                    else if (state.Value == VmState.Running) await RefreshHostEnhancedPolicyAsync(token);
                    if (!live)
                        enhancedFeatures = new(
                            row.Get(VmConsoleFields.EnhancedClipboard) is not { HasValue: true, Value: false },
                            row.Get(VmConsoleFields.EnhancedAudioOutput) is not { HasValue: true, Value: false },
                            row.Get(VmConsoleFields.EnhancedAudioInput) is not { HasValue: true, Value: false });
                    var support = row.Get(VmConsoleFields.BasicEnabled);
                    var shielded = row.Get(VmSecurityFields.Shielded);
                    shieldedKnown = shielded.HasValue ? shielded.Value : null;
                    consoleEnablePending = false;
                    bool disabled = shielded is { HasValue: true, Value: true } ||
                        !firstGen && (support is not { HasValue: true, Value: true } || !shielded.HasValue);
                    var previous = powerState;
                    powerState = state.Value;
                    cachedSettingsRow = !disabled && powerState == VmState.Running ? row : null;
                    if (!disabled && powerState == VmState.Running)
                        autoStartWhenStopped = false;
                    if (disabled || powerState != VmState.Running)
                    {
                        await DropConnectionAsync();
                        token.ThrowIfCancellationRequested();
                        if (version != switchVersion) continue;
                        reconnect = true;
                        retryPending = false;
                        retryBudget = StartupRetryLimit;

                        enhancedAvailable = false;
                        sessionState.ResetFallback();
                        if (disabled)
                        {
                            autoStartWhenStopped = false;
                            SetView(View.Disabled);
                        }
                        else if (autoStartWhenStopped)
                        {
                            if (ConsoleTransitionPolicy.IsActionableStartState(powerState))
                            {
                                autoStartWhenStopped = false;
                                SetView(View.Connecting);
                                if (!ExternalPowerActions.TryGetValue(id, out var ext) || ext.Action != VmPowerAction.Start)
                                    RunPower(VmPowerAction.Start);
                            }
                            else if (ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(powerState, GetPendingPowerTransition(id, powerState).Action))
                            {
                                SetView(View.Connecting);
                            }
                            else
                            {
                                autoStartWhenStopped = false;
                                SetView(View.Stopped);
                            }
                        }
                        else if (ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(powerState, GetPendingPowerTransition(id, powerState).Action))
                        {
                            SetView(View.Connecting);
                        }
                        else
                        {
                            SetView(View.Stopped);
                        }
                    }
                    else if (retryPending)
                    {
                        retryPending = false;
                        retryBudget = Math.Max(0, retryBudget - 1);
                        await DropConnectionAsync();
                        token.ThrowIfCancellationRequested();
                        await Task.Delay(700, token);
                        token.ThrowIfCancellationRequested();
                        if (version != switchVersion) continue;
                        reconnect = true;
                        continue;
                    }
                    else if (reconnect || previous is not (null or VmState.Running))
                    {
                        if (previous is not (null or VmState.Running))
                        {
                            retryBudget = StartupRetryLimit;
                            sessionState.ResetFallback();
                        }
                        reconnect = false;
                        await DropConnectionAsync();
                        token.ThrowIfCancellationRequested();
                        var mode = sessionState.Target;
                        if (version != switchVersion) continue;
                        if (mode == ConsoleSessionMode.RdpEnhanced && !enhancedAvailable)
                        {
                            // Only the initial native preference can use the basic boot console.
                            if (manualHandshake.IsEnabled || sessionState.Preference != ConsoleSessionMode.RdpEnhanced || sessionState.Fallback != null)
                            {
                                SetView(View.Disconnected);
                                continue;
                            }
                            mode = ConsoleSessionMode.RdpBasic;
                        }
                        if (sessionState.Fallback != null && sessionState.Preference == ConsoleSessionMode.External &&
                            !await ConsoleBackend.AllowsFallbackAsync(id, mode.ToString(), token)) { SetView(View.Disconnected); continue; }
                        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                        opening = attempt;
                        try { await StartConnectionAsync(id, mode, token, attempt.Token, row); }
                        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { }
                        finally { opening = null; }
                    }
                    else if (view == View.Disconnected) await DropConnectionAsync();
                    Render();
                }
                catch (Exception) when (token.IsCancellationRequested) { break; }
                catch (Exception ex) when (sessionState.ActiveBackend == ConsoleBackendIds.External)
                {
                    reconnect = retryPending = false;
                    Diagnostics.AppDiagnostics.Write("Console", "ExternalConnectionFailed", $"vmId={id:D} error={ex.GetType().Name}");
                    ShowExternalFailure(await ConsoleBackend.InspectExtensionForConnectionAsync(id, token));
                    await DropConnectionAsync();
                }
                catch (Exception ex)
                {
                    if (connection?.State != ConsoleConnectionState.Connected)
                    {
                        powerState = null;
                        await DropConnectionAsync();
                        if (!token.IsCancellationRequested && view != View.Disconnected)
                        {
                            retryPending = false;
                            SetView(View.Disconnected);
                            Notify(CoreMessageResolver.ResolveException(ex));
                        }
                    }
                }
                var (pollPendingAction, _) = GetPendingPowerTransition(id, powerState);
                bool fastPoll = ConsoleTransitionPolicy.ShouldShowSpinnerWhenNotRunning(powerState, pollPendingAction);
                await refresh.WaitAsync(fastPoll ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(3), token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) when (sessions.Drained.IsFaulted)
        {
            reconnect = retryPending = false;
            SetView(View.Disconnected);
        }
        finally
        {
            try { await DropConnectionAsync(); }
            catch (Exception) when (sessions.Drained.IsFaulted)
            {
                Diagnostics.AppDiagnostics.Write("Console", "DisconnectFailed", $"vmId={id:D}");
            }
        }
    }

    private async Task StartConnectionAsync(Guid id, ConsoleSessionMode mode, CancellationToken token, CancellationToken attempt, VmQueryRow settings)
    {
        Diagnostics.AppDiagnostics.Write("Console", "ConnectAttempt", $"vmId={id:D} mode={(int)mode}", System.Diagnostics.TraceEventType.Verbose);
        SetView(View.Connecting);
        var features = enhancedFeatures;
        int version = switchVersion;
        string backend = mode.ToString();
        var snapshot = mode == ConsoleSessionMode.External ? await ConsoleBackend.InspectExtensionForConnectionAsync(id, attempt) : null;
        attempt.ThrowIfCancellationRequested();
        if (version != switchVersion || reconnect || closing) return;
        extensionStatus = snapshot != null && !ConsoleBackendIds.IsExtensionReady(snapshot);
        lastExtensionAttempt = extensionStatus ? null : snapshot?.Version;
        if (extensionStatus) { ShowExternalFailure(snapshot!); return; }
        if (snapshot != null)
        {
            externalMuted = pendingExternalMute is { } saving && saving.Vm == id
                ? saving.Muted : !ExternalDesktopPreferences.PlaybackEnabled(settings);
            features = features with { AudioOutput = true, AudioInput = true };
        }
        var initialSize = mode == ConsoleSessionMode.RdpEnhanced ? ResolvePreferredEnhancedSize() : requestedSize;
        if (mode == ConsoleSessionMode.RdpEnhanced) requestedSize = initialSize;
        uint initialScale = mode == ConsoleSessionMode.RdpEnhanced ? EffectiveDesktopScale(initialSize.Width) : 100u;
        appliedGuestScale = initialScale;
        bool hasDisplayGpu = mode == ConsoleSessionMode.RdpEnhanced && HasDisplayGpuPartition(settings);
        var enhancedQualityPreference = mode == ConsoleSessionMode.RdpEnhanced
            ? Appearance.Settings.GetEnhancedQuality(id)
            : ConsoleEnhancedQuality.FrameRate;
        var enhancedQuality = mode == ConsoleSessionMode.RdpEnhanced
            ? ConsoleDisplayPolicy.ResolveEnhancedQuality(enhancedQualityPreference, hasDisplayGpu)
            : ConsoleEnhancedQuality.FrameRate;
        long preferredAdapterLuid = mode == ConsoleSessionMode.RdpEnhanced
            ? ExHyperV.ConsoleIpc.ConsoleGpuAdapter.TryGetAdapterLuidForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this))
            : 0;
        var options = new ConsoleConnectionOptions
        {
            VmId = id, Width = initialSize.Width, Height = initialSize.Height,
            DesktopScale = initialScale,
            HostCursor = true, RedirectClipboard = features.Clipboard && sessionState.FallbackLimit.HasFlag(ConsoleCapabilities.Clipboard),
            RedirectAudioOutput = features.AudioOutput && sessionState.FallbackLimit.HasFlag(ConsoleCapabilities.AudioOutput),
            RedirectAudioInput = features.AudioInput && sessionState.FallbackLimit.HasFlag(ConsoleCapabilities.AudioInput),
            EnhancedQuality = enhancedQuality,
            PreferredAdapterLuid = preferredAdapterLuid
        };
        if (mode == ConsoleSessionMode.RdpEnhanced)
            Diagnostics.AppDiagnostics.Write("Console", "EnhancedConnect",
                $"vmId={id:D} pref={enhancedQualityPreference} quality={enhancedQuality} hasGpu={hasDisplayGpu} adapterLuid=0x{preferredAdapterLuid:X}");
        if (mode == ConsoleSessionMode.RdpEnhanced) options = options with { ConnectTimeout = EnhancedHandshakeLimit };
        IConsoleConnection session;
        try { session = await sessions.OpenAsync(t => ConsoleBackend.ConnectAsync(backend, options, t), attempt); }
        catch (OperationCanceledException) when (attempt.IsCancellationRequested) { return; }
        catch (Exception ex) when (snapshot != null)
        {
            if (version != switchVersion || attempt.IsCancellationRequested || reconnect || closing) return;
            Diagnostics.AppDiagnostics.Write("Console", "ExternalOpenFailed", $"vmId={id:D} error={ex.GetType().Name}");
            ShowExternalFailure(await ConsoleBackend.InspectExtensionForConnectionAsync(id, attempt));
            return;
        }
        connection = session;
        connectedVmId = id;
        token.ThrowIfCancellationRequested();
        if (reconnect || version != switchVersion) return;
        if (session.BackendId != backend) throw new InvalidOperationException(L10n.Get("Console_Disconnected"));
        var policy = ConsoleCapabilities.Video | ConsoleCapabilities.Input | ConsoleCapabilities.DisplayResize;
        if (features.Clipboard) policy |= ConsoleCapabilities.Clipboard;
        if (features.AudioOutput) policy |= ConsoleCapabilities.AudioOutput;
        if (features.AudioInput) policy |= ConsoleCapabilities.AudioInput;
        var caps = snapshot == null ? ConsoleBackend.GetBackends().Single(b => b.BackendId == backend).Capabilities
            : snapshot.Granted & snapshot.Supported;
        policy &= sessionState.FallbackLimit;
        sessionState.Activate(backend, policy, caps, snapshot?.Control ?? new(true, true, 0));
        if (snapshot != null) SetPath(snapshot.TransportKind);
        void Post(Action action) => DispatcherQueue.TryEnqueue(() =>
        {
            if (!token.IsCancellationRequested && version == switchVersion && connection == session) action();
        });
        void PostAsync(Func<Task> action) => DispatcherQueue.TryEnqueue(async () =>
        {
            if (token.IsCancellationRequested || version != switchVersion || connection != session) return;
            try { await action(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested || closing) { }
            catch (Exception ex) { Diagnostics.AppDiagnostics.Write("Console", "PostAsyncFailed", $"vmId={id:D} error={ex.GetType().Name}"); }
        });
        bool guestEstablished = false;
        long connectedAt = 0;
        void GrantChanged(Guid change)
        {
            if (change == Guid.Empty || change == id) Post(() =>
            {
                if (closing || reconnect || view == View.Disconnected) return;
                var updated = ConsoleBackend.InspectExtension(id);
                bool wasCanInput = sessionState.CanInput;
                bool changedOwner = sessionState.Control.Generation != updated.Control.Generation;
                sessionState.UpdateGrant(updated);
                if (!sessionState.CanInput || wasCanInput && changedOwner)
                {
                    externalResizeGeneration++;
                    externalPendingResize = null;
                    autoResizeTimer.Stop();
                    ForgetInput();
                    capture?.Stop();
                }
                if (updated.TransportKind == ConsoleTransportKind.CpuShared && sessionState.Transport == ConsoleTransportKind.GpuShared &&
                    ConsoleBackend.GetDesktopControls(session)?.HasGpuUpgrade != true)
                    frames?.RequestCpu();
                if (updated.TransportKind == ConsoleTransportKind.GpuShared && sessionState.Transport == ConsoleTransportKind.CpuShared)
                    frames?.NotifyGpuAvailable();
                if (!sessionState.Allows(ConsoleCapabilities.Video))
                {
                    reconnect = retryPending = false;
                    ShowExternalFailure(updated);
                    RefreshSoon();
                }
                else { BindChannels(); UpdateCursor(); Render(); }
            });
        }
        void Connected() => Post(() =>
        {
            if (reconnect || extensionStatus || !Granted(ConsoleCapabilities.Video)) return;
            guestEstablished = true;
            guestLoggedIn = false;
            SuppressAutoRelativeMouse(2500);
            connectedAt = Environment.TickCount64;
            retriedExtension = false;
            retryBudget = 0;
            retryPending = false;
            if (snapshot != null) appliedGuestScale = 0;
            SetView(View.WaitingForFrame);
            frames?.Start();
            UpdateCursor();
            if (!FocusGuestSurface()) DispatcherQueue.TryEnqueue(() => FocusGuestSurface());
        });
        void Login() => Post(() =>
        {
            guestLoggedIn = true;
            SuppressAutoRelativeMouse(2500);
            if (UsesLocalDesktopScale) RestoreGuestSizeIfNeeded();
            else ScheduleAutoGuestResize();
            if (Surface.FocusState != FocusState.Unfocused) SyncLocks();
        });
        void Disconnected(ConsoleDisconnectInfo info) => PostAsync(async () =>
        {
            Diagnostics.AppDiagnostics.Write("Console", "Disconnected", $"vmId={id:D} backend={backend} code=0x{info.ErrorCode:X8}");
            if (reconnect || closing || view == View.Disconnected) return;
            var failure = ConsoleSessionState.Classify(backend, info.ErrorCode);
            // Core cannot prove that a live RDP logon and the basic console are the same guest session.
            bool allowed = snapshot == null ? !guestEstablished : await ConsoleBackend.AllowsFallbackAsync(id, "RdpEnhanced", token);
            ConsoleExtensionSnapshot? latest = null;
            if (snapshot != null)
            {
                latest = await ConsoleBackend.InspectExtensionForConnectionAsync(id, token);
                if (token.IsCancellationRequested || version != switchVersion || connection != session || reconnect || closing || view == View.Disconnected) return;
                allowed &= latest.Control.Generation == sessionState.Control.Generation;
                sessionState.UpdateGrant(latest);
            }
            else if (token.IsCancellationRequested || version != switchVersion || connection != session || reconnect || closing || view == View.Disconnected)
            {
                return;
            }
            bool manual = manualHandshake.IsEnabled;
            if (!manual && sessionState.TryFallback(failure, allowed))
            {
                retryPending = false;
                reconnect = true;
                ResetWindowFit();
                SetView(View.Connecting);
            }
            else
            {
                retryPending = !manual && view == View.Connecting && retryBudget > 0 && failure == ConsoleBackendFailure.BackendUnavailable;
                if (snapshot != null)
                {
                    if (!manual && failure == ConsoleBackendFailure.BackendUnavailable)
                    {
                        long now = Environment.TickCount64;
                        if (guestEstablished && (externalRecoveryUntil == 0 || now - connectedAt >= 3000))
                            externalRecoveryUntil = now + 3000;
                        // Each attempt obtains a new grant. Reaching Connected alone
                        // must not renew the budget on a source that immediately fails.
                        retryPending |= now < externalRecoveryUntil;
                    }
                }
                if (mode == ConsoleSessionMode.RdpEnhanced)
                    disconnectHint = info.ErrorCode == 0xfffffffe ? "Console_EnhancedTimeout" :
                        info.ErrorCode == 0x00010005 ? "Console_EnhancedTakenOver" :
                        guestEstablished ? "Console_EnhancedEnded" : null;
                var (disconnectPendingAction, _) = GetPendingPowerTransition(id, powerState);
                bool keepSpinnerForTransition = !manual && ConsoleTransitionPolicy.IsPendingTransition(powerState, disconnectPendingAction);
                extensionStatus = snapshot != null && !keepSpinnerForTransition;
                if (keepSpinnerForTransition)
                    SetView(View.Connecting);
                else if (snapshot != null && !retryPending)
                    ShowExternalFailure(latest ?? ConsoleBackend.InspectExtension(id), failure == ConsoleBackendFailure.ViewDenied ? "Console_ExternalViewDenied" : null);
                else SetView(snapshot != null ? View.Connecting : View.Disconnected);
            }
            RefreshSoon();
        });
        void BindChannels()
        {
            if (sessionState.Allows(ConsoleCapabilities.Clipboard) && (session.Clipboard ?? session as IConsoleClipboardProvider) is { } channel)
                clipboard ??= new(channel, DispatcherQueue, WinRT.Interop.WindowNative.GetWindowHandle(this), id,
                    () => active && !token.IsCancellationRequested && connection == session && Granted(ConsoleCapabilities.Clipboard), Notify);
            else { clipboard?.Dispose(); clipboard = null; }
            if (sessionState.Allows(ConsoleCapabilities.AudioOutput) && session.AudioOutput is { } output)
                playback ??= new(output, DispatcherQueue, PlaybackMuted, Render, Notify);
            else { playback?.Dispose(); playback = null; }
            if (sessionState.CanInput && sessionState.Allows(ConsoleCapabilities.AudioInput) && session.AudioInput is { } input)
                capture ??= new(input, DispatcherQueue, Render, Notify, microphoneEnabled);
            else { capture?.Dispose(); capture = null; }
        }

        var video = session.Video;
        var cursorSource = session as IConsoleCursorStateSource ?? video as IConsoleCursorStateSource;
        void CursorShape(ConsoleCursor? shape) => Post(() =>
        {
            if (receivedShape && SameCursorShape(cursorShape, shape)) return;
            cursorShape = shape;
            receivedShape = true;
            UpdateCursorShape();
        });
        void CursorPosition(ConsoleCursorState state) => Post(() => { cursorState = state; UpdateCursor(); });
        void Rejected(uint _) => Post(ResizeRejected);
        void InputReadiness() => Post(() =>
        {
            if (closing || reconnect || view == View.Disconnected) return;
            if (snapshot != null) sessionState.UpdateGrant(ConsoleBackend.InspectExtension(id));
            BindChannels();
            if (Surface.FocusState != FocusState.Unfocused && Input != null && !keyboardCaptured && confirmation == null)
            {
                keyboardCaptured = true;
                SyncLocks();
            }
            SyncKeyboardHook();
            UpdateCursor();
            Render();
        });
        void OnGpuDeliveryAvailable() => Post(() =>
        {
            if (!closing && !reconnect && connection == session) frames?.NotifyGpuAvailable();
        });
        var scaleSource = session.Video as IConsoleDesktopScaleSource;
        void ScaleModeChanged() => Post(() =>
        {
            if (closing || reconnect || connection != session) return;
            Diagnostics.AppDiagnostics.Write("Resize", "ScaleMode", $"local={UsesLocalDesktopScale}");
            RestoreGuestSizeIfNeeded();
        });
        if (scaleSource != null) scaleSource.DesktopScaleModeChanged += ScaleModeChanged;
        session.Connected += Connected;
        session.LoginCompleted += Login;
        session.Disconnected += Disconnected;
        var desktopControls = ConsoleBackend.GetDesktopControls(session);
        if (desktopControls != null)
        {
            desktopControls.InputReadinessChanged += InputReadiness;
            desktopControls.GpuDeliveryAvailable += OnGpuDeliveryAvailable;
        }
        if (snapshot != null) ConsoleBackend.ExtensionChanged += GrantChanged;
        rebindSessionChannels = BindChannels;
        detachSessionEvents = () =>
        {
            rebindSessionChannels = null;
            session.Connected -= Connected;
            if (scaleSource != null) scaleSource.DesktopScaleModeChanged -= ScaleModeChanged;
            session.LoginCompleted -= Login;
            session.Disconnected -= Disconnected;
            if (desktopControls != null)
            {
                desktopControls.InputReadinessChanged -= InputReadiness;
                desktopControls.GpuDeliveryAvailable -= OnGpuDeliveryAvailable;
            }
            ConsoleBackend.ExtensionChanged -= GrantChanged;
            if (cursorSource != null) cursorSource.CursorStateChanged -= CursorPosition;
            if (video != null)
            {
                if (frames != null) video.FrameReceived -= frames.Receive;
                video.CursorChanged -= CursorShape;
                video.ResizeRejected -= Rejected;
            }
        };
        renderWorker ??= new(ex => Diagnostics.AppDiagnostics.Failure("Console", "RenderWorkFailed", ex));
        renderWorker.Enqueue(() =>
        {
            if (connection != session || closing || gpuRenderer?.IsReadStalled != true) return;
            gpuRenderer.Dispose();
            gpuRenderer = null;
        });
        if (snapshot is { TransportKind: ConsoleTransportKind.GpuShared } &&
            lastGpuAdapterByVm.TryGetValue(id, out long knownAdapter) && knownAdapter != 0)
        {
            renderWorker.Enqueue(() =>
            {
                if (closing || version != switchVersion || connection != session) return;
                (gpuRenderer ??= CreateRenderer()).Prewarm(knownAdapter);
            });
        }
        frames = new(renderWorker.Enqueue, (frame, damage) => ShowFrame(session, frame, damage),
            ConsoleBackend.GetGpuSource(session, video), frame => ShowGpuFrame(id, session, frame), OnCpuRequested,
            allowGpuRecovery: snapshot != null);
        if (video != null)
        {
            video.FrameReceived += frames.Receive;
            video.CursorChanged += CursorShape;
            video.ResizeRejected += Rejected;
        }
        if (cursorSource != null)
        {
            cursorSource.CursorStateChanged += CursorPosition;
            cursorState = cursorSource.CursorState;
        }
        if (snapshot != null)
        {
            var latest = ConsoleBackend.InspectExtension(id);
            sessionState.UpdateGrant(latest);
            if (!ConsoleBackendIds.IsExtensionReady(latest))
            {
                ShowExternalFailure(latest);
                RefreshSoon();
                return;
            }
        }
        BindChannels();
        gateInitialBlankFrames = mode == ConsoleSessionMode.RdpEnhanced;
        if (snapshot != null) firstFrameTimer.Start();
        session.Start();
    }

    private bool Granted(ConsoleCapabilities capability)
    {
        if (!sessionState.Allows(capability)) return false;
        if (sessionState.ActiveBackend != ConsoleBackendIds.External) return true;
        if (capability is ConsoleCapabilities.Input or ConsoleCapabilities.AudioInput
            && ConsoleBackend.GetDesktopControls(connection) is { } controls)
            return controls.AllowsDesktopInput(capability, sessionState.Control.Generation);
        var current = ConsoleBackend.InspectExtension(connectedVmId);
        return ConsoleBackendIds.IsExtensionReady(current) && (current.Supported & current.Granted).HasFlag(capability) &&
            (capability != ConsoleCapabilities.Input || current.Control.HasControl && current.Control.Generation == sessionState.Control.Generation);
    }

    private Task DropConnectionAsync()
    {
        var session = connection;
        if (session == null) return sessions.Drained;
        StopInput();
        connection = null;
        SyncCompositorBoost();
        detachSessionEvents?.Invoke();
        detachSessionEvents = null;
        sessionState.Clear();
        frames?.Dispose();
        frames = null;
        clipboard?.Dispose();
        clipboard = null;
        playback?.Dispose();
        playback = null;
        capture?.Dispose();
        capture = null;
        cursorState = null;
        cursorShape = null;
        receivedShape = false;
#if DEBUG
        lastLoggedCursorVisible = null;
#endif
        UpdateCursorShape();
        ClearFrame();
        return sessions.CloseAsync(session);
    }

    private void SetView(View value)
    {
        if (value != View.Connecting) manualHandshake.Stop();
        if (value != View.WaitingForFrame) firstFrameTimer.Stop();
        if (value != View.Disconnected) { disconnectHint = null; extensionFailureReason = null; extensionGuestNotReady = false; }
        if (value is View.Disconnected or View.Stopped or View.Disabled) ClearSwitchFreeze();
        bool keepSurface = value is View.Connected or View.WaitingForFrame;
        if (!keepSurface) StopInput();
        if (closing) return;
        view = value;
        if (!keepSurface) { ClearFrame(); Surface.ResetCursor(); }
        SyncCompositorBoost();
        Render();
    }

    private void ShowExternalFailure(ConsoleExtensionSnapshot snapshot, string? hint = null)
    {
        extensionStatus = true;
        extensionGuestNotReady =
            snapshot.Host.Code == ConsoleExtensionStateCode.Ready &&
            snapshot.Authorization.Code == ConsoleExtensionStateCode.Ready &&
            snapshot.Guest.Code != ConsoleExtensionStateCode.Ready;
        extensionFailureReason = ConsoleBackendIds.IsExtensionReady(snapshot) ? null : snapshot.Reason;
        bool denied = snapshot.Authorization.Code == ConsoleExtensionStateCode.AccessDenied ||
            snapshot.Host.Code == ConsoleExtensionStateCode.AccessDenied;
        disconnectHint = hint ?? (denied ? "Console_ExternalViewDenied" : "Console_ExternalUnavailable");
        Diagnostics.AppDiagnostics.Write("Console", "ExternalStatus",
            $"vmId={vm.Id:D} host={snapshot.Host.Code} authorization={snapshot.Authorization.Code} guest={snapshot.Guest.Code} transport={snapshot.Transport.Code} diagnostic={ConsoleBackendIds.SanitizeDiagnostic(snapshot.DiagnosticId)}");
        SetView(View.Disconnected);
    }

    private void FirstFrameExpired(object? sender, object e)
    {
        firstFrameTimer.Stop();
        if (closing || reconnect || sessionState.ActiveBackend != ConsoleBackendIds.External ||
            view is not (View.Connecting or View.WaitingForFrame)) return;
        ShowExternalFailure(ConsoleBackend.InspectExtension(vm.Id), "Console_NoFrame");
        RefreshSoon();
    }

    private void SwitchSessionMode(ConsoleSessionMode mode, bool forceReconnect = false)
    {
        if (closing || !switchWork.IsCompleted) return;
        if (mode == ConsoleSessionMode.RdpEnhanced && !enhancedAvailable) return;
        if (mode == ConsoleSessionMode.External && sessionState.ActiveBackend != ConsoleBackendIds.External && !CanSelectExternalSession(out _)) return;
        if (mode == ConsoleSessionMode.External && Appearance.Settings.ShowsConsole) openedPreferenceRevision = consolePreferenceRevision;
        if (!forceReconnect && sessionState.ActiveBackend == mode.ToString() && view == View.Connected)
        {
            sessionState.ResetFallback();
            sessionState.Preference = mode;
            RememberDisplay();
            Render();
            FocusGuestSurface();
            return;
        }
        if (powerState == VmState.Running && view == View.Connected && CanDisplay && liveSize != null && connection is { } liveSession)
        {
            switchPreservedSize = liveSize;
            if (sessionState.Transport != ConsoleTransportKind.GpuShared)
            {
                using var frame = liveSession.Video?.CaptureFrame();
                if (frame != null) ShowSwitchFreeze(BuildFreezeBitmap(frame));
                CommitSessionModeSwitch(mode, forceReconnect);
                return;
            }
            long captureToken = ++switchFreezeToken;
            _ = UiEvent.RunAsync(async () =>
            {
                await CaptureSwitchFreezeAsync(liveSession, captureToken);
                if (!closing && captureToken == switchFreezeToken)
                    CommitSessionModeSwitch(mode, forceReconnect);
            }, Notify);
            return;
        }
        ClearSwitchFreeze();
        CommitSessionModeSwitch(mode, forceReconnect);
    }

    private void CommitSessionModeSwitch(ConsoleSessionMode mode, bool forceReconnect = false)
    {
        if (closing || !switchWork.IsCompleted) return;
        if (mode == ConsoleSessionMode.RdpEnhanced && !enhancedAvailable) return;
        if (mode == ConsoleSessionMode.External && sessionState.ActiveBackend != ConsoleBackendIds.External && !CanSelectExternalSession(out _)) return;
        opening?.Cancel();
        sessionState.ResetFallback();
        sessionState.Preference = mode;
        RememberDisplay();
        if (!forceReconnect && sessionState.ActiveBackend == mode.ToString() && view == View.Connected) { ClearSwitchFreeze(); Render(); FocusGuestSurface(); return; }
        BeginManualSwitch(mode);
        externalRecoveryUntil = 0;
        extensionStatus = false;
        ResetWindowFit();
        retryPending = false;
        retryBudget = StartupRetryLimit;
        fastModeSwitch = powerState == VmState.Running && view != View.Disabled && firstGenKnown != null && cachedSettingsRow != null;
        reconnect = true;
        if (powerState == VmState.Running && view != View.Disabled)
        {
            SetView(View.Connecting);
            RefreshSoon();
        }
        else
        {
            ClearSwitchFreeze();
            Render();
        }
    }

    private void BeginManualSwitch(ConsoleSessionMode mode)
    {
        connectRequestedAt = System.Diagnostics.Stopwatch.GetTimestamp();
        ++switchVersion;
        manualHandshake.Stop();
        if (mode == ConsoleSessionMode.RdpEnhanced) manualHandshake.Start();
    }

    private void ManualHandshakeExpired(object? sender, object e)
    {
        if (!manualHandshake.IsEnabled) return;
        ++switchVersion;
        opening?.Cancel();
        retryPending = reconnect = false;
        retryBudget = 0;
        disconnectHint = "Console_EnhancedTimeout";
        SetView(View.Disconnected);
        // The monitor owns disposal. Late callbacks cannot reopen this attempt.
        RefreshSoon();
    }

    private void ResizeRejected()
    {
        bool notifyUser = userResizePending;
        userResizePending = false;
        if (liveSize is { } size)
        {
            requestedSize = size;
            if (fixedSize != null) fixedSize = size;
        }
        RememberDisplay();
        if (notifyUser) Notify(L10n.Get("Console_ResizeRejected"), Microsoft.UI.Xaml.Controls.InfoBarSeverity.Warning);
        Render();
    }
}
