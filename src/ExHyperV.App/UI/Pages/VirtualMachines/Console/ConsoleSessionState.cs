using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal static class ConsoleTransitionPolicy
{
    internal static bool IsTransitionalState(VmState? state) => state is
        VmState.Starting or VmState.WaitingToStart or VmState.Resuming or VmState.ForceRestarting or
        VmState.ShuttingDown or VmState.ForceShuttingDown or VmState.Stopping or
        VmState.Saving or VmState.FastSaving or VmState.Suspending;

    internal static bool IsResumeFromState(VmState? state) => state is
        VmState.Saved or VmState.FastSaved or VmState.Suspended or VmState.Hibernated;

    internal static bool IsActionableStartState(VmState? state) => state is
        VmState.PoweredOff or VmState.Saved or VmState.FastSaved or VmState.Suspended or VmState.Hibernated;

    internal static bool IsPendingTransition(VmState? state, VmPowerAction? pendingAction) => pendingAction switch
    {
        VmPowerAction.Start => state != VmState.Running,
        VmPowerAction.Restart => true,
        VmPowerAction.Save => state is not (VmState.Saved or VmState.FastSaved),
        VmPowerAction.Suspend => state != VmState.Suspended,
        VmPowerAction.Stop or VmPowerAction.TurnOff => state != VmState.PoweredOff,
        _ => false
    };

    internal static bool ShouldShowSpinnerWhenNotRunning(VmState? state, VmPowerAction? pendingAction) =>
        IsTransitionalState(state) || IsPendingTransition(state, pendingAction);

    internal static string ResolveConnectingTextKey(VmState? state, VmPowerAction? pendingAction, VmState? pendingFromState) => state switch
    {
        VmState.Starting or VmState.WaitingToStart => "Console_Starting",
        VmState.Resuming => "Console_Resuming",
        VmState.ForceRestarting => "Console_Restarting",
        VmState.ShuttingDown or VmState.ForceShuttingDown or VmState.Stopping => "Console_ShuttingDown",
        VmState.Saving or VmState.FastSaving => "Console_Saving",
        VmState.Suspending => "Console_Suspending",
        _ => pendingAction switch
        {
            VmPowerAction.Start when state != VmState.Running =>
                IsResumeFromState(pendingFromState ?? state) ? "Console_Resuming" : "Console_Starting",
            VmPowerAction.Restart => "Console_Restarting",
            VmPowerAction.Save when state is not (VmState.Saved or VmState.FastSaved) => "Console_Saving",
            VmPowerAction.Suspend when state != VmState.Suspended => "Console_Suspending",
            VmPowerAction.Stop or VmPowerAction.TurnOff when state != VmState.PoweredOff => "Console_ShuttingDown",
            _ => "Console_Connecting"
        }
    };

    internal static string ResolveStoppedTitleKey(VmState? state) => state switch
    {
        VmState.PoweredOff => "Console_PoweredOff",
        VmState.Saved or VmState.FastSaved => "Console_Saved",
        VmState.Hibernated => "Console_Hibernated",
        VmState.Suspended => "Console_Paused",
        _ => "Console_Stopped"
    };
}

// Public disconnect categories for the local connector. HvRDP codes are interpreted separately.
internal enum ConsoleBackendFailure : uint
{
    Unknown, BackendUnavailable = 0xEC000001, ProtocolIncompatible, ViewDenied
}

internal sealed class ConsoleSessionState
{
    private volatile string? activeBackend;
    private volatile ConsoleControlState control = new(false, false, 0);
    private int policyBits, capabilityBits, transportState;
    private volatile bool accepting;

    internal ConsoleSessionMode Preference { get; set; }
    internal ConsoleSessionMode? Fallback { get; private set; }
    internal string? ActiveBackend { get => activeBackend; private set => activeBackend = value; }
    internal ConsoleSessionMode Target => Fallback ?? Preference;
    internal ConsoleCapabilities Policy
    {
        get => (ConsoleCapabilities)Volatile.Read(ref policyBits);
        private set => Volatile.Write(ref policyBits, (int)value);
    }
    internal ConsoleCapabilities Capabilities
    {
        get => (ConsoleCapabilities)Volatile.Read(ref capabilityBits);
        private set => Volatile.Write(ref capabilityBits, (int)value);
    }
    internal ConsoleControlState Control { get => control; private set => control = value; }
    internal ConsoleTransportKind Transport
    {
        get => (ConsoleTransportKind)Volatile.Read(ref transportState);
        private set => Volatile.Write(ref transportState, (int)value);
    }

    internal void Activate(string backend, ConsoleCapabilities policy, ConsoleCapabilities supported, ConsoleControlState control)
    {
        ActiveBackend = backend;
        Policy = policy;
        Capabilities = supported;
        Control = control;
        Transport = backend switch
        {
            "RdpEnhanced" => ConsoleTransportKind.RdpEnhanced, "RdpBasic" => ConsoleTransportKind.RdpBasic, _ => ConsoleTransportKind.Unknown
        };
        accepting = true;
    }

    internal bool Allows(ConsoleCapabilities capability) => accepting && Control.CanView &&
        (Policy & Capabilities & capability) == capability;
    internal bool CanInput => Control.HasControl && Allows(ConsoleCapabilities.Input);
    internal void UpdateGrant(ConsoleExtensionSnapshot s)
    {
        Control = s.Control;
        Capabilities = ConsoleBackendIds.IsExtensionReady(s) ? s.Granted & s.Supported : ConsoleCapabilities.None;
    }
    internal void SetTransport(ConsoleTransportKind path) => Transport = path;
    internal bool StopInputs()
    {
        bool release = CanInput;
        accepting = false;
        return release;
    }
    internal void Clear()
    {
        accepting = false;
        ActiveBackend = null;
        Control = new(false, false, 0);
        Policy = Capabilities = ConsoleCapabilities.None;
        Transport = ConsoleTransportKind.Unknown;
    }
    internal ConsoleCapabilities FallbackLimit { get; private set; } = ~ConsoleCapabilities.None;

    internal void ResetFallback()
    {
        Fallback = null;
        FallbackLimit = ~ConsoleCapabilities.None;
    }

    internal static ConsoleBackendFailure Classify(string backend, uint code) => backend switch
    {
        ConsoleBackendIds.External when Enum.IsDefined((ConsoleBackendFailure)code) => (ConsoleBackendFailure)code,
        // HvRDP CONNECT_TRANSPORT_FAILED, ERRINFO_LICENSE_NO_REMOTE_CONNECTIONS during boot/restart, and Core handshake timeout.
        "RdpEnhanced" when code is 0x00010019 or 0x0002000D or 0xFFFFFFFE => ConsoleBackendFailure.BackendUnavailable,
        _ => ConsoleBackendFailure.Unknown
    };

    internal bool TryFallback(ConsoleBackendFailure failure, bool allowed)
    {
        if (!allowed || !CanInput ||
            failure is not (ConsoleBackendFailure.BackendUnavailable or ConsoleBackendFailure.ProtocolIncompatible)) return false;
        Fallback = ActiveBackend switch
        {
            ConsoleBackendIds.External => ConsoleSessionMode.RdpEnhanced,
            "RdpEnhanced" => ConsoleSessionMode.RdpBasic,
            _ => null
        };
        if (Fallback.HasValue) FallbackLimit &= Policy & Capabilities;
        return Fallback.HasValue;
    }
}
