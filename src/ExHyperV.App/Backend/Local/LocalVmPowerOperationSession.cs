using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmPowerOperationSession(VmPowerOperationSession service) : IVmPowerOperationSession
{
    private BackendResult? serviceFailure;

    public async Task AdvanceAsync()
    {
        if (serviceFailure != null) return;
        if (service.Action is (VmPowerAction.Start or VmPowerAction.Restart) &&
            service.Stage is (VmPowerOperationStage.Created or VmPowerOperationStage.ReadyToRetry))
        {
            var (check, _) = await HyperVEnvironmentInspector.GetVmmsAsync().ConfigureAwait(false);
            if (check.State == HyperVCheckState.NotReady)
            {
                serviceFailure = new BackendResult
                {
                    Error = check.Message,
                    ErrorKind = BackendErrorKind.InvalidState,
                    // Preserve the specific VMMS message on start. Restart also needs the
                    // service diagnostic to prevent automatic escalation to a forced reset.
                    DiagnosticCode = service.Action == VmPowerAction.Restart
                        ? BackendDiagnosticCodes.VmmsUnavailableOrShuttingDown : null
                };
                return;
            }
        }
        await BackendMapping.RunAsync(() => service.AdvanceAsync()).ConfigureAwait(false);
    }

    public VmPowerOperationStage Stage =>
        serviceFailure == null ? service.Stage : VmPowerOperationStage.Failed;

    public VmPowerRepairConfirmation? Confirmation =>
        service.Confirmation;

    public Task SubmitDecisionAsync(Guid requestId, bool approve, IReadOnlyDictionary<Guid, string>? gpuSelections = null) =>
        BackendMapping.RunAsync(() => service.SubmitDecisionAsync(requestId, approve, gpuSelections));

    public string RepairNotice =>
        service.RepairNotice;

    public BackendResult? Failure =>
        serviceFailure ?? service.Failure?.FromCore();

    public string Error =>
        serviceFailure?.Error ?? service.Error;
}
