using ExHyperV.Models;

namespace ExHyperV.App.Backend;

internal interface IGpuDeploymentSession
{
    GpuDeploymentSnapshot GetStatus();
    Task<GpuDeploymentSnapshot> SubmitDecisionAsync(GpuDeploymentDecision decision);
    Task<GpuDeploymentSnapshot> ReconcileAsync();
    Task<GpuDeploymentSnapshot> RetryCleanupAsync();
    Task<GpuDeploymentSnapshot> StartAsync(System.Action<GpuDeploymentSnapshot>? progress = null);
    void RequestCancellation();
    Task<GpuDeploymentSnapshot> CancelAsync();
}
