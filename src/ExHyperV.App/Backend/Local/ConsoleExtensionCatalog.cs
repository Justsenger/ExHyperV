using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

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
    Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token) => Task.FromResult(false);
}

internal sealed class ConsoleExtensionCatalog
{
    internal static ConsoleExtensionCatalog Local { get; } = new();
    private IConsoleHostExtensionConnector? connector;
    internal event Action<Guid>? Changed;
    internal bool Registered => connector != null;
    internal IEnumerable<string> Backends => ConsoleService.GetBackends().Select(b => b.BackendId).Append(ConsoleBackendIds.External);

    internal void Register(IConsoleHostExtensionConnector value)
    {
        if (value.BackendId != ConsoleBackendIds.External || Interlocked.CompareExchange(ref connector, value, null) != null)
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
        catch (Exception ex)
        {
            AppDiagnostics.FailureOnce("Extensions", "InspectionFailed", ex, TraceEventType.Warning);
            return Offline(ConsoleExtensionStateCode.Unreachable);
        }
    }

    internal async Task<ConsoleExtensionSnapshot> InspectForConnectionAsync(Guid vmId, CancellationToken token)
    {
        var provider = connector;
        if (provider == null) return Offline(ConsoleExtensionStateCode.Unreachable);
        try { return await provider.InspectForConnectionAsync(vmId, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { return Offline(ConsoleExtensionStateCode.AccessDenied); }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.Failure("Extensions", "ConnectionInspectionFailed", ex, TraceEventType.Warning);
            return Offline(ConsoleExtensionStateCode.Unreachable);
        }
    }

    internal IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId)
    {
        try { return connector?.GetModes(vmId) ?? []; }
        catch (Exception ex)
        {
            AppDiagnostics.FailureOnce("Extensions", "ModesReadFailed", ex, TraceEventType.Warning);
            return [];
        }
    }

    internal async Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token)
    {
        var provider = connector;
        if (provider == null) return false;
        try { return await provider.AllowsFallbackAsync(vmId, targetBackend, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.Failure("Extensions", "FallbackProbeFailed", ex, TraceEventType.Warning);
            return false;
        }
    }

    internal Task<IConsoleConnection> ConnectAsync(string backend, ConsoleConnectionOptions options, CancellationToken token) =>
        Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (backend != ConsoleBackendIds.External) return ConsoleService.CreateConnection(options, backend);
            var provider = connector;
            if (provider == null || !ConsoleBackendIds.IsExtensionReady(Inspect(options.VmId))) throw new UnauthorizedAccessException();
            return await provider.ConnectAsync(options, token).ConfigureAwait(false);
        }, token);
}
