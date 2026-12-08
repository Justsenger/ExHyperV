using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Vm;

// Convenience tools and generic API calls share ownership and shutdown cleanup.
public sealed class GpuSessions(ApiObjects objects)
{
    private readonly object gate = new();

    public GpuDeploymentSnapshot Add(GpuDeploymentSession session)
    {
        lock (gate)
        {
            objects.RequireCapacity();
            if (objects.CountOf<GpuDeploymentSession>() >= 64)
                throw new InvalidOperationException(L.Get("Gpu_MaxSessions"));
            objects.Add(session);
            return session.GetStatus();
        }
    }

    public GpuDeploymentSession Get(Guid id) => objects.Get(id) as GpuDeploymentSession
        ?? throw new ArgumentException(L.Get("Gpu_InvalidSessionId"));

    public ApiObjects.Lease Use(Guid id) => objects.Use(id);

    public async Task<bool> ReleaseAsync(Guid id)
    {
        var status = Get(id).GetStatus();
        if (status.State is not (GpuDeploymentState.Completed or GpuDeploymentState.Failed or GpuDeploymentState.Cancelled)
            || status.State == GpuDeploymentState.CleanupRequired
            || status.HasPendingCleanup
            || status.OutcomeUnknown
            || !string.IsNullOrEmpty(status.CleanupError))
            throw new InvalidOperationException(L.Get("Gpu_ReleasePending"));
        await objects.ReleaseAsync(id);
        return true;
    }
}
