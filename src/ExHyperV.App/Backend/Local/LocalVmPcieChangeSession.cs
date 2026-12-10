using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmPcieChangeSession(VmPcieChangeSession service) : IVmPcieChangeSession
{
    public bool RequiresConfirmation =>
        service.RequiresConfirmation;

    public Task<VmPcieChangeOutcome> ApplyAsync(bool permanentEmulationConfirmed = false) =>
        BackendMapping.MapAsync(() => service.ApplyAsync(permanentEmulationConfirmed), BackendMapping.FromCore);
}
