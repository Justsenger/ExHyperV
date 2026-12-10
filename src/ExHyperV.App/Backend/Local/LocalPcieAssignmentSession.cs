using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalPcieAssignmentSession(PcieAssignmentSession service) : IPcieAssignmentSession
{
    public Task<PcieAssignmentState> AdvanceAsync(PcieAssignmentDecision? decision = null) =>
        BackendMapping.RunAsync(() => service.AdvanceAsync(decision));

    public PcieAssignmentState State =>
        service.State;
}
