using ExHyperV.ConsoleIpc;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal enum CatalogState { Disabled, Loading, Ready, Failed }

internal sealed record ExtensionOffer(string SlotId, string Name, string Description, string Version, string Icon, Uri Page);

internal sealed record ExtensionOffers(CatalogState State, ExtensionOffer[] Items)
{
    internal IEnumerable<ExtensionOffer> Available(ExtensionModule[] installed)
    {
        if (State != CatalogState.Ready) return [];
        var local = installed.Select(m => m.SlotId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Items.Where(m => !local.Contains(m.SlotId));
    }
}

internal interface IExtensionBackend : IDisposable
{
    ExtensionSnapshot? Current { get; }
    bool Failed { get; }
    event Action? Changed;
    void Start();
    void Refresh();
    Task<ExtensionOffers> GetOffersAsync(CancellationToken token);
    Task<byte[]?> IconAsync(string slot, string hash, CancellationToken token);
    Task<ConsoleDeviceList> DeviceAsync(Guid vm, IpcMessage operation, string? selection, CancellationToken token, FileStream? media = null);
    Task<VmPartitionScanResult> ScanVmPartitionsForGpuQuotaAsync(Guid vmId, CancellationToken token);
    Task<BackendResult<GpuQuotaExecutionResult>> ApplyGpuQuotaAsync(Guid vmId, string? partitionId, IReadOnlyList<GpuQuotaItem> quotas, CancellationToken token);
    Task<BackendResult<GpuQuotaExecutionResult>> RemoveGpuQuotaAsync(Guid vmId, string? partitionId, CancellationToken token);
    Task<BackendResult<GpuCountersExecutionResult>> ApplyGpuCountersAsync(Guid vmId, string? partitionId, CancellationToken token);
    Task<BackendResult<GpuCountersExecutionResult>> RemoveGpuCountersAsync(Guid vmId, string? partitionId, CancellationToken token);
    Task<BackendResult<GpuCountersExecutionResult>> InspectGpuCountersAsync(Guid vmId, string? partitionId, CancellationToken token);
    bool HasConsoleGuestToolsIso { get; }
    Task<BackendResult<ConsoleGuestToolsStatus>> GetConsoleGuestToolsStatusAsync(Guid vmId, CancellationToken token);
    Task<BackendResult> MountConsoleGuestToolsIsoAsync(Guid vmId, CancellationToken token);
    Task<BackendResult> EjectConsoleGuestToolsIsoAsync(Guid vmId, CancellationToken token);
}
