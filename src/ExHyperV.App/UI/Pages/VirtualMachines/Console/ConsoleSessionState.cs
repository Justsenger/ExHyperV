using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

// Public disconnect categories for the local connector. FreeRDP codes are interpreted separately.
internal enum ConsoleBackendFailure : uint
{
    Unknown, BackendUnavailable = 0xEC000001, ProtocolIncompatible, ViewDenied
}

internal enum ConsoleAppPhase { Ended, Connecting, Waiting, SignIn, Delayed, Ready }

// Accessed on the console dispatcher. RAIL sends the first launch as part of
// its handshake, so only other distinct selections need an Execute request.
internal sealed class ConsoleAppLaunchQueue
{
    private readonly HashSet<string> selected = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ConsoleGuestApp> pending = [];

    internal void Begin(ConsoleGuestApp first)
    {
        Clear();
        selected.Add(first.Id);
    }

    internal void Enqueue(ConsoleGuestApp app)
    {
        if (selected.Add(app.Id)) pending.Add(app);
    }

    internal ConsoleGuestApp[] Drain()
    {
        var apps = pending.ToArray();
        Clear();
        return apps;
    }

    internal void Clear()
    {
        selected.Clear();
        pending.Clear();
    }
}

internal sealed class ConsoleSessionState
{
    internal static bool CredentialsRejected(uint errorCode) => errorCode is
        0x00020014 or 0x00020015 or 0x0002001B; // FreeRDP logon failure, wrong password, missing credentials.

    internal static bool NeedsInteractiveSignIn(uint errorCode) => errorCode is
        0x0002000E or 0x0002000F or 0x00020012 or 0x00020013 or >= 0x00020016 and <= 0x0002001A;

    internal static bool AppSignInTimedOut(bool receivedDesktop, bool signedIn, bool ready, long? connectedMs) =>
        receivedDesktop && !signedIn && !ready && connectedMs >= 20_000;

    // A timeout alone is not a failed logon. Keep accepting a late handshake.
    internal static ConsoleAppPhase AppPhase(bool hasSession, bool ready, bool rejected, long? connectedMs)
    {
        if (!hasSession) return rejected ? ConsoleAppPhase.SignIn : ConsoleAppPhase.Ended;
        if (ready) return ConsoleAppPhase.Ready;
        if (connectedMs is null) return ConsoleAppPhase.Connecting;
        return connectedMs >= 10000 ? ConsoleAppPhase.Delayed : ConsoleAppPhase.Waiting;
    }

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
        // FreeRDP CONNECT_TRANSPORT_FAILED and the Core handshake timeout.
        "RdpEnhanced" when code is 0x0002000D or 0xFFFFFFFE => ConsoleBackendFailure.BackendUnavailable,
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
