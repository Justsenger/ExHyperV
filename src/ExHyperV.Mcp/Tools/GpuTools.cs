using System.Collections.Concurrent;
using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class GpuTools(GpuSessions sessions, VmGpuService gpu, VmQueryService query, VmScopeGuard? scopeGuard = null, McpLaunchOptions? launch = null)
{
    private readonly VmScopeGuard scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
    private readonly ConcurrentDictionary<Guid, Guid> sessionVmIds = new();

    private static CallToolResult Snapshot(GpuDeploymentSnapshot status) => ToolReply.Result(status,
        status.State is GpuDeploymentState.Failed or GpuDeploymentState.CleanupRequired || status.OutcomeUnknown);

    private async Task DemandSessionVmScopeAsync(Guid sessionId, GpuDeploymentSession session, CancellationToken cancellationToken)
    {
        if (!scopeGuard.IsRestricted) return;
        if (sessionVmIds.TryGetValue(sessionId, out Guid vmId)
            || (session.GetStatus().Recovery?.VmId is Guid recoveryVmId && (vmId = recoveryVmId) != Guid.Empty))
        {
            await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
            return;
        }
        throw new UnauthorizedAccessException(L.Get("Scope_VmNotAllowed"));
    }

    private Task<CallToolResult> Change(Guid sessionId, Func<GpuDeploymentSession, Task<GpuDeploymentSnapshot>> operation,
        CancellationToken cancellationToken, bool linkCancellation = true) => ToolReply.Run(async () =>
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var lease = sessions.Use(sessionId);
        var session = sessions.Get(sessionId);
        await DemandSessionVmScopeAsync(sessionId, session, cancellationToken);
        using var registration = linkCancellation ? cancellationToken.Register(session.RequestCancellation) : default;
        return Snapshot(await operation(session));
    });

    [CoreBinding(typeof(VmGpuService), nameof(VmGpuService.GetVmGpuAssignmentsAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_gpu_assignments", Title = "Get VM GPU Assignments", ReadOnly = true, OpenWorld = false)]
    [Description("Read current GPU-P partition assignments on the target VM.")]
    public Task<CallToolResult> Assignments(Guid vmId) => ToolReply.Run(async () =>
    {
        Guid valid = ToolReply.VmId(vmId);
        await scopeGuard.DemandVmIdAsync(valid);
        return ToolReply.From(await gpu.GetVmGpuAssignmentsAsync(valid));
    });

    [CoreBinding(typeof(VmGpuService), nameof(VmGpuService.RemoveGpuPartitionAsync), typeof(Guid), typeof(VmGpuAssignment))]
    [McpServerTool(Name = "vm_gpu_remove", Title = "Remove VM GPU Partition", Destructive = true, OpenWorld = false)]
    [Description("Remove a GPU-P partition assignment from the target VM by adapterId.")]
    public Task<CallToolResult> Remove(Guid vmId,
        [Description("AdapterId from vm_gpu_assignments to remove.")] string adapterId,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        Guid valid = ToolReply.VmId(vmId);
        await scopeGuard.DemandVmIdAsync(valid, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        string requested = adapterId?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(requested))
            return ToolReply.Error(L.Get("Gpu_AdapterNotFound"), ApiErrorKind.InvalidArgument);
        var current = await gpu.GetVmGpuAssignmentsAsync(valid);
        if (!current.HasData) return ToolReply.From(current);
        var matches = current.Data.Where(a => string.Equals(a.AdapterId, requested, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (matches.Length == 0)
            return ToolReply.Error(L.Get("Gpu_AdapterNotFound"), ApiErrorKind.NotFound);
        if (matches.Length > 1)
            return ToolReply.Error(L.Get("Gpu_AdapterNotFound"), ApiErrorKind.AmbiguousTarget);
        cancellationToken.ThrowIfCancellationRequested();
        return ToolReply.From(await gpu.RemoveGpuPartitionAsync(valid, matches[0]));
    });

    [McpServerTool(Name = "gpu_deployment_create", Title = "Create GPU Deployment Session", Destructive = false, OpenWorld = false)]
    [Description("Create an in-process GPU-PV deployment session for a VM and one or more host GPUs from host_gpus. Call gpu_deployment_start to begin.")]
    public Task<CallToolResult> Create(Guid vmId,
        [Description("Host GPU InstanceId returned by host_gpus.")] string gpuInstanceId,
        [Description("AddWithDrivers assigns and injects drivers, AddWithoutDrivers only assigns, UpdateDrivers refreshes drivers.")] GpuDeploymentMode mode,
        [Description("Optional additional host GPU InstanceIds merged with gpuInstanceId.")] string[]? gpuInstanceIds = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        ToolReply.VmId(vmId);
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var devices = await HostGpuService.GetHostGpusAsync();
        if (!devices.HasData) return ToolReply.From(devices);

        var requestedIds = new List<string>();
        if (!string.IsNullOrWhiteSpace(gpuInstanceId)) requestedIds.Add(gpuInstanceId.Trim());
        if (gpuInstanceIds != null)
            foreach (string id in gpuInstanceIds)
                if (!string.IsNullOrWhiteSpace(id)) requestedIds.Add(id.Trim());

        var selectedList = new List<HostGpuInfo>();
        foreach (string id in requestedIds.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var match = devices.Data.SingleOrDefault(device => string.Equals(device.InstanceId, id, StringComparison.OrdinalIgnoreCase));
            if (match == null) return ToolReply.Error(L.Get("Gpu_SelectFromHostGpus"), ApiErrorKind.NotFound);
            selectedList.Add(match);
        }
        if (selectedList.Count == 0) return ToolReply.Error(L.Get("Gpu_SelectFromHostGpus"), ApiErrorKind.NotFound);

        var target = await query.QueryAsync(new VmQueryRequest([VmIdentityFields.Name], [vmId]), cancellationToken);
        if (!target.HasData) return ToolReply.From(target);
        var name = target.Data.VirtualMachines.SingleOrDefault()?.Get(VmIdentityFields.Name);
        if (name?.HasValue != true) return ToolReply.Error(L.Get("Gpu_VmNameReadFailed"), ApiErrorKind.NotFound);
        cancellationToken.ThrowIfCancellationRequested();
        var created = sessions.Add(new GpuDeploymentSession(vmId, name.Value!, selectedList, gpu, query, mode));
        sessionVmIds[created.SessionId] = vmId;
        return Snapshot(created);
    });

    [McpServerTool(Name = "gpu_deployment_status", Title = "Get GPU Deployment Status", ReadOnly = true, OpenWorld = false)]
    [Description("Read deployment session status, PendingDecision prompt, and AllowedActions.")]
    public Task<CallToolResult> Status(Guid sessionId, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var session = sessions.Get(sessionId);
        await DemandSessionVmScopeAsync(sessionId, session, cancellationToken);
        return Snapshot(session.GetStatus());
    });

    [McpServerTool(Name = "gpu_deployment_start", Title = "Start GPU Deployment", Destructive = true, OpenWorld = false)]
    [Description("Advance the Core GPU deployment state machine until a decision is required or deployment finishes.")]
    public Task<CallToolResult> Start(Guid sessionId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.StartAsync(), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_confirm", Title = "Confirm GPU Deployment Decision", Destructive = true, OpenWorld = false)]
    [Description("Submit the user confirmation for the active PendingDecision.Id. Note that PowerOff turns off the VM immediately.")]
    public Task<CallToolResult> Confirm(Guid sessionId, Guid requestId, bool accepted, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.SubmitDecisionAsync(new GpuConfirmation(requestId, accepted)), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_partition", Title = "Select GPU Driver Target Partition", Destructive = true, OpenWorld = false)]
    [Description("Select a guest OS partition ID from PendingDecision.Partitions for driver injection.")]
    public Task<CallToolResult> Partition(Guid sessionId, Guid requestId, string partitionId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.SubmitDecisionAsync(new GpuPartitionSelection(requestId, partitionId)), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_fallback", Title = "Submit GPU Driver Fallback", Destructive = true, OpenWorld = false)]
    [Description("Submit SkipDriver or FullRepositoryFallback when waiting on SelectPartition or DriverFallback.")]
    public Task<CallToolResult> Fallback(Guid sessionId, Guid requestId, GpuDriverFallbackAction action, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.SubmitDecisionAsync(new GpuDriverFallbackSelection(requestId, action)), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_back", Title = "Return to GPU Partition Selection", Destructive = true, OpenWorld = false)]
    [Description("Return to partition selection when PendingDecision.CanGoBack is true.")]
    public Task<CallToolResult> Back(Guid sessionId, Guid requestId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.SubmitDecisionAsync(new GpuBackToPartitions(requestId)), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_linux_bundle", Title = "Select Linux GPU-PV Bundle", Destructive = true, OpenWorld = true)]
    [Description("Select online download or a local .zip bundle when waiting on SelectLinuxBundle.")]
    public Task<CallToolResult> LinuxBundle(Guid sessionId, Guid requestId, GpuLinuxBundleSource source,
        [Description("Local .zip bundle path when source is LocalFile, or null when Online.")] string? localBundlePath = null,
        CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.SubmitDecisionAsync(
            (GpuLinuxBundleSelection)LocalFilePaths.NormalizeModel(
                new GpuLinuxBundleSelection(requestId, source, localBundlePath),
                launch?.AllowedIsoPaths)!), cancellationToken);

    [CoreBinding(typeof(VmGpuService), nameof(VmGpuService.InspectLinuxGpuPvBundleAsync), typeof(string), typeof(CancellationToken))]
    [McpServerTool(Name = "gpu_linux_bundle_inspect", Title = "Inspect Local Linux GPU-PV Bundle", ReadOnly = true, OpenWorld = false)]
    [Description("Validate manifest, architecture, ELF64 binaries, and SHA-256 checksums of a local Linux GPU-PV .zip bundle.")]
    public Task<CallToolResult> InspectLinuxBundle(string bundlePath, CancellationToken cancellationToken = default) =>
        ToolReply.Run(async () => ToolReply.From(await VmGpuService.InspectLinuxGpuPvBundleAsync(
            launch?.AllowedIsoPaths is { Count: > 0 } roots
                ? LocalFilePaths.ValidateIsoSource(bundlePath, roots)
                : LocalFilePaths.Normalize(bundlePath),
            cancellationToken)));

    [McpServerTool(Name = "gpu_deployment_cancel", Title = "Cancel GPU Deployment", Destructive = true, OpenWorld = false)]
    [Description("Request cancellation and wait for Core cleanup to settle.")]
    public Task<CallToolResult> Cancel(Guid sessionId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.CancelAsync(), cancellationToken);

    [McpServerTool(Name = "gpu_deployment_retry_cleanup", Title = "Retry GPU Deployment Cleanup", Destructive = true, OpenWorld = false)]
    [Description("Retry cleanup when AllowedActions includes RetryCleanup.")]
    public Task<CallToolResult> RetryCleanup(Guid sessionId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.RetryCleanupAsync(), cancellationToken, linkCancellation: false);

    [McpServerTool(Name = "gpu_deployment_reconcile", Title = "Reconcile GPU Deployment State", Destructive = false, OpenWorld = false)]
    [Description("Verify live VM GPU state against the deployment journal when AllowedActions includes Reconcile.")]
    public Task<CallToolResult> Reconcile(Guid sessionId, CancellationToken cancellationToken = default) =>
        Change(sessionId, session => session.ReconcileAsync(), cancellationToken, linkCancellation: false);

    [McpServerTool(Name = "gpu_deployment_release", Title = "Release GPU Deployment Session", Destructive = false, OpenWorld = false)]
    [Description("Release a finished GPU deployment session handle once cleanup state is resolved.")]
    public Task<CallToolResult> Release(Guid sessionId, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var session = sessions.Get(sessionId);
        await DemandSessionVmScopeAsync(sessionId, session, cancellationToken);
        await sessions.ReleaseAsync(sessionId);
        sessionVmIds.TryRemove(sessionId, out _);
        return ToolReply.Result(new { released = true, sessionId });
    });
}
