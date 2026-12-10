using System.Security.Principal;
using ExHyperV.ConsoleIpc;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Shared.ConsoleHost;

internal sealed class ConsoleIpcHostConnector(ConsoleIpcClient client) : IConsoleHostExtensionConnector
{
    private static readonly Lazy<string> Subject = new(() =>
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User?.Value ?? throw new UnauthorizedAccessException();
    });

    public string BackendId => ConsoleBackendIds.External;
    public event Action<Guid>? SnapshotChanged { add => client.SnapshotChanged += value; remove => client.SnapshotChanged -= value; }
    public ConsoleExtensionSnapshot Inspect(Guid vmId) => client.Inspect(vmId, Subject.Value).Snapshot;
    public async Task<ConsoleExtensionSnapshot> InspectForConnectionAsync(Guid vmId, CancellationToken token) =>
        (await client.InspectForConnectionAsync(vmId, Subject.Value, token).ConfigureAwait(false)).Snapshot;
    public IReadOnlyList<ConsoleDisplayMode> GetModes(Guid vmId) => client.Inspect(vmId, Subject.Value).Modes;
    public bool AllowsFallback(Guid vmId, string targetBackend) => client.AllowsFallback(vmId, targetBackend, Subject.Value);
    public Task<bool> AllowsFallbackAsync(Guid vmId, string targetBackend, CancellationToken token) =>
        client.AllowsFallbackAsync(vmId, targetBackend, Subject.Value, token);
    public IConsoleConnection Connect(ConsoleConnectionOptions options) => client.Session(options, client.Inspect(options.VmId, Subject.Value, wait: true, fresh: true));
    public async Task<IConsoleConnection> ConnectAsync(ConsoleConnectionOptions options, CancellationToken token) =>
        client.Session(options, await client.InspectForConnectionAsync(options.VmId, Subject.Value, token).ConfigureAwait(false));
}
