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
    private readonly Func<Guid, CancellationToken, Task<ApiResponse<VmKvpExchangeSnapshot>>> readAsync;
    private readonly Func<Guid, IReadOnlyDictionary<string, string>, CancellationToken, Task<ApiResponse<int>>> setHostItemsAsync;
    private readonly Func<Guid, IReadOnlyList<string>, CancellationToken, Task<ApiResponse<int>>> removeHostItemsAsync;

    public CoreHyperVKvpBridge()
        : this(VmKvpService.ReadAsync, VmKvpService.SetHostItemsAsync, VmKvpService.RemoveHostItemsAsync)
    { }

    internal CoreHyperVKvpBridge(
        Func<Guid, CancellationToken, Task<ApiResponse<VmKvpExchangeSnapshot>>> readAsync,
        Func<Guid, IReadOnlyDictionary<string, string>, CancellationToken, Task<ApiResponse<int>>> setHostItemsAsync,
        Func<Guid, IReadOnlyList<string>, CancellationToken, Task<ApiResponse<int>>> removeHostItemsAsync)
    {
        this.readAsync = readAsync;
        this.setHostItemsAsync = setHostItemsAsync;
        this.removeHostItemsAsync = removeHostItemsAsync;
    }

    public async Task<VmKvpSnapshot> ReadAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        var response = await readAsync(vmId, cancellationToken);
        if (!response.HasData)
            throw new CoreOperationException(ToFailure(response));
        var data = response.Data;
        return new VmKvpSnapshot(data.VmId, data.Enabled, data.Intrinsic, data.Guest, data.Host);
    }

    public async Task<int> SetHostItemsAsync(Guid vmId, IReadOnlyDictionary<string, string> items, CancellationToken cancellationToken = default)
    {
        var response = await setHostItemsAsync(vmId, items, cancellationToken);
        if (!response.Success)
            throw new CoreOperationException(ApiResponse.FromFailure(response));
        return response.Data;
    }

    public async Task<int> RemoveHostItemsAsync(Guid vmId, IReadOnlyList<string> keys, CancellationToken cancellationToken = default)
    {
        var response = await removeHostItemsAsync(vmId, keys, cancellationToken);
        if (!response.Success)
            throw new CoreOperationException(ApiResponse.FromFailure(response));
        return response.Data;
    }

    private static ApiResponse ToFailure<T>(ApiResponse<T> response) =>
        !response.Success
            ? ApiResponse.FromFailure(response)
            : ApiResponse.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, ApiErrorKind.NotFound);
}
