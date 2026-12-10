using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmPowerOperationSession(VmPowerOperationSession service) : IVmPowerOperationSession
{
    public Task AdvanceAsync() =>
        BackendMapping.RunAsync(() => service.AdvanceAsync());

    public VmPowerOperationStage Stage =>
        service.Stage;

    public VmPowerRepairConfirmation? Confirmation =>
        service.Confirmation;

    public Task SubmitDecisionAsync(Guid requestId, bool approve, IReadOnlyDictionary<Guid, string>? gpuSelections = null) =>
        BackendMapping.RunAsync(() => service.SubmitDecisionAsync(requestId, approve, gpuSelections));

    public string RepairNotice =>
        service.RepairNotice;

    public BackendResult? Failure =>
        service.Failure?.FromCore();

    public string Error =>
        service.Error;
}
