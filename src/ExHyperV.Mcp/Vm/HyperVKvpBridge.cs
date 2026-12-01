using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Vm;

public sealed record VmKvpSnapshot(
    Guid VmId,
    bool Enabled,
    Dictionary<string, string> Intrinsic,
    Dictionary<string, string> Guest,
    Dictionary<string, string> Host);

public interface IHyperVKvpBridge
{
    Task<VmKvpSnapshot> ReadAsync(Guid vmId, CancellationToken cancellationToken = default);
    Task<int> SetHostItemsAsync(Guid vmId, IReadOnlyDictionary<string, string> items, CancellationToken cancellationToken = default);
    Task<int> RemoveHostItemsAsync(Guid vmId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default);
}

internal sealed class CoreHyperVKvpBridge : IHyperVKvpBridge
{
    public async Task<VmKvpSnapshot> ReadAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        var response = await VmKvpService.ReadAsync(vmId, cancellationToken);
        if (!response.HasData)
            throw new CoreOperationException(ApiResponse.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind));
        var data = response.Data;
        return new VmKvpSnapshot(data.VmId, data.Enabled, data.Intrinsic, data.Guest, data.Host);
    }

    public async Task<int> SetHostItemsAsync(Guid vmId, IReadOnlyDictionary<string, string> items, CancellationToken cancellationToken = default)
    {
        var response = await VmKvpService.SetHostItemsAsync(vmId, items, cancellationToken);
        if (!response.Success)
            throw new CoreOperationException(ApiResponse.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind));
        return response.Data;
    }

    public async Task<int> RemoveHostItemsAsync(Guid vmId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
    {
        var response = await VmKvpService.RemoveHostItemsAsync(vmId, keys, cancellationToken);
        if (!response.Success)
            throw new CoreOperationException(ApiResponse.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind));
        return response.Data;
    }
}
