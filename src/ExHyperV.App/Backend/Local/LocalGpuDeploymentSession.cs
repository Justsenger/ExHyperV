using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalGpuDeploymentSession(GpuDeploymentSession service) : IGpuDeploymentSession
{
    public GpuQuotaExecutionResult? LastGpuQuotaResult => service.LastGpuQuotaResult;

    public GpuDeploymentSnapshot GetStatus() =>
        BackendMapping.Run(() => service.GetStatus());

    public Task<GpuDeploymentSnapshot> SubmitDecisionAsync(GpuDeploymentDecision decision) =>
        BackendMapping.RunAsync(() => service.SubmitDecisionAsync(decision));

    public Task<GpuDeploymentSnapshot> ReconcileAsync() =>
        BackendMapping.RunAsync(() => service.ReconcileAsync());

    public Task<GpuDeploymentSnapshot> RetryCleanupAsync() =>
        BackendMapping.RunAsync(() => service.RetryCleanupAsync());

    public Task<GpuDeploymentSnapshot> StartAsync(System.Action<GpuDeploymentSnapshot>? progress = null) =>
        BackendMapping.RunAsync(() => service.StartAsync(progress));

    public void RequestCancellation() =>
        service.RequestCancellation();

    public Task<GpuDeploymentSnapshot> CancelAsync() =>
        BackendMapping.RunAsync(() => service.CancelAsync());
}
