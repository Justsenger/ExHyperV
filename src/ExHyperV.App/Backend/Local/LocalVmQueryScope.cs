using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmQueryScope(VmQueryService service) : IVmQueryScope
{
    private VmGpuService? gpu;

    internal VmQueryService Query => service;
    internal VmGpuService Gpu => LazyInitializer.EnsureInitialized(ref gpu, () => new VmGpuService(service));

    public Task<BackendResult<VmQueryResult>> QueryAsync(VmQueryRequest request, CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => service.QueryAsync(request, cancellationToken));

    public ValueTask DisposeAsync() => service.DisposeAsync();
}
