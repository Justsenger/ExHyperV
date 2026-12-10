using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IPcieAssignmentSession
{
    Task<PcieAssignmentState> AdvanceAsync(PcieAssignmentDecision? decision = null);
    PcieAssignmentState State { get; }
}
