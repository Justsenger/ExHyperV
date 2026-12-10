namespace ExHyperV.App.Backend;

internal interface IVmPcieChangeSession
{
    bool RequiresConfirmation { get; }
    Task<VmPcieChangeOutcome> ApplyAsync(bool permanentEmulationConfirmed = false);
}
