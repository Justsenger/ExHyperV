using ExHyperV.Mcp.Vm;

namespace ExHyperV.Mcp.Tests.Fakes;

internal sealed class FakeKvpBridge(
    Guid vmId,
    Dictionary<string, string> intrinsic,
    Dictionary<string, string> guest,
    Dictionary<string, string> host) : IHyperVKvpBridge
{
    public Task<VmKvpSnapshot> ReadAsync(Guid id, CancellationToken ct = default)
        => Task.FromResult(new VmKvpSnapshot(id == Guid.Empty ? vmId : id, true, new(intrinsic), new(guest), new(host)));

    public Task<int> SetHostItemsAsync(Guid id, IReadOnlyDictionary<string, string> items, CancellationToken ct = default)
    {
        foreach (var (k, v) in items) host[k] = v;
        return Task.FromResult(items.Count);
    }

    public Task<int> RemoveHostItemsAsync(Guid id, IReadOnlyList<string> keys, CancellationToken ct = default)
    {
        int count = 0;
        foreach (string k in keys)
        {
            if (host.Remove(k)) count++;
        }
        return Task.FromResult(count);
    }
}
