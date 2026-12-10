using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IVmQueryScope : IAsyncDisposable
{
    Task<BackendResult<VmQueryResult>> QueryAsync(VmQueryRequest request, CancellationToken cancellationToken = default);
}
