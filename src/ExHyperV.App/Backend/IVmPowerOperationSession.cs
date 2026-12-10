using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IVmPowerOperationSession
{
    Task AdvanceAsync();
    VmPowerOperationStage Stage { get; }
    VmPowerRepairConfirmation? Confirmation { get; }
    Task SubmitDecisionAsync(Guid requestId, bool approve, IReadOnlyDictionary<Guid, string>? gpuSelections = null);
    string RepairNotice { get; }
    BackendResult? Failure { get; }
    string Error { get; }
}
