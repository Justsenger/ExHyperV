using ExHyperV.Services;

namespace ExHyperV.App.UI.Shared.ConsoleHost;

// Statically supplied by the local host. Inspect reads the connector's current public snapshot.
// Guid.Empty requests host status only. Input and cleanup must be bound to the connection's grant.
internal interface IConsoleHostExtensionConnector
{
    string BackendId { get; }
    event Action<Guid>? SnapshotChanged;
    ConsoleExtensionSnapshot Inspect(Guid vmId);
    Task<ConsoleExtensionSnapshot> InspectForConnectionAsync(Guid vmId, CancellationToken token) => Task.FromResult(Inspect(vmId));
    IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId);
    IConsoleConnection Connect(ConsoleConnectionOptions options);
    // Simple connectors construct an unstarted connection immediately. A connector with an
    // asynchronous factory can also cancel negotiation before publishing a connection.
    Task<IConsoleConnection> ConnectAsync(ConsoleConnectionOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(Connect(options));
    }

    // A connector must positively confirm the same guest session and equivalent rights.
    bool AllowsFallback(Guid vmId, string targetBackend) => false;
    Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token) =>
        Task.FromResult(AllowsFallback(vmId, targetBackend));
}

internal sealed class ConsoleExtensionCatalog
{
    internal const string External = "External";
    internal static ConsoleExtensionCatalog Local { get; } = new();
    private IConsoleHostExtensionConnector? connector;
    internal event Action<Guid>? Changed;
    internal bool Registered => connector != null;
    internal IEnumerable<string> Backends => ConsoleService.GetBackends().Select(b => b.BackendId).Append(External);

    internal void Register(IConsoleHostExtensionConnector value)
    {
        if (value.BackendId != External || Interlocked.CompareExchange(ref connector, value, null) != null)
            throw new ArgumentException("Invalid or duplicate console backend.", nameof(value));
        value.SnapshotChanged += id => Changed?.Invoke(id);
        Changed?.Invoke(Guid.Empty);
    }

    private static ConsoleExtensionSnapshot Offline(ConsoleExtensionStateCode code)
    {
        var unknown = new ConsoleExtensionStage((int)ConsoleExtensionStateCode.Unverified);
        return new(0, new((int)code), unknown, unknown, unknown, ConsoleTransportKind.Unknown, 0,
            ConsoleCapabilities.None, ConsoleCapabilities.None, new(false, false, 0), [], null,
            code == ConsoleExtensionStateCode.AccessDenied ? "EXT-403" : "EXT-001");
    }

    internal ConsoleExtensionSnapshot Inspect(Guid vmId)
    {
        try { return connector?.Inspect(vmId) ?? Offline(ConsoleExtensionStateCode.Unreachable); }
        catch (UnauthorizedAccessException) { return Offline(ConsoleExtensionStateCode.AccessDenied); }
        catch (Exception) { return Offline(ConsoleExtensionStateCode.Unreachable); }
    }

    internal static string? Diagnostic(string? id) => id is { Length: > 0 and <= 32 }
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? id : null;

    internal async Task<ConsoleExtensionSnapshot> InspectForConnectionAsync(Guid vmId, CancellationToken token)
    {
        var provider = connector;
        if (provider == null) return Offline(ConsoleExtensionStateCode.Unreachable);
        try { return await provider.InspectForConnectionAsync(vmId, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { return Offline(ConsoleExtensionStateCode.AccessDenied); }
        catch (Exception) { return Offline(ConsoleExtensionStateCode.Unreachable); }
    }

    internal static bool Ready(ConsoleExtensionSnapshot s) => s.Control.CanView &&
        (s.Granted & s.Supported).HasFlag(ConsoleCapabilities.Video) &&
        s.Host.Code == ConsoleExtensionStateCode.Ready && s.Authorization.Code == ConsoleExtensionStateCode.Ready &&
        s.Guest.Code == ConsoleExtensionStateCode.Ready;

    internal static bool CanSelect(bool registered, ConsoleExtensionSnapshot snapshot, out string? reasonKey)
    {
        if (!registered)
        {
            reasonKey = "Console_ExternalExtensionRequired";
            return false;
        }
        if (snapshot.Host.Code != ConsoleExtensionStateCode.Ready)
        {
            reasonKey = snapshot.Host.Code switch
            {
                ConsoleExtensionStateCode.AccessDenied => "Console_ExternalViewDenied",
                ConsoleExtensionStateCode.Incompatible => "Extreme_ExtensionIncompatible",
                _ => "Console_ExternalExtensionRequired"
            };
            return false;
        }
        if (snapshot.Authorization.Code != ConsoleExtensionStateCode.Ready)
        {
            reasonKey = "Console_ExternalViewDenied";
            return false;
        }
        reasonKey = null;
        return true;
    }

    internal IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId)
    {
        try { return connector?.GetModes(vmId) ?? []; }
        catch (Exception) { return []; }
    }

    internal bool AllowsFallback(Guid vmId, string targetBackend)
    {
        try { return connector?.AllowsFallback(vmId, targetBackend) == true; }
        catch (Exception) { return false; }
    }

    internal async Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token)
    {
        var provider = connector;
        if (provider == null) return false;
        try { return await provider.AllowsFallbackAsync(vmId, targetBackend, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { return false; }
    }

    internal Task<IConsoleConnection> ConnectAsync(string backend, ConsoleConnectionOptions options, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (backend != External) return ConsoleService.CreateConnection(options, backend);
            var provider = connector;
            if (provider == null || !Ready(Inspect(options.VmId))) throw new UnauthorizedAccessException();
            return await provider.ConnectAsync(options, token).ConfigureAwait(false);
        }, token);
}
