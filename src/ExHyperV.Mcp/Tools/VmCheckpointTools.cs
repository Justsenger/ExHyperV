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
public sealed class VmCheckpointTools
{
    private readonly VmCheckpointCoordinator coordinator;
    private readonly Action requireAdministrator;
    private readonly VmScopeGuard scopeGuard;
    private readonly VmQueryService query;

    public VmCheckpointTools(VmCheckpointCoordinator coordinator, VmScopeGuard scopeGuard, VmQueryService query)
        : this(coordinator, ToolReply.RequireAdministrator, scopeGuard, query)
    { }

    internal VmCheckpointTools(VmCheckpointCoordinator coordinator, Action requireAdministrator, VmScopeGuard? scopeGuard = null, VmQueryService? query = null)
    {
        this.coordinator = coordinator;
        this.requireAdministrator = requireAdministrator;
        this.scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
        this.query = query ?? new VmQueryService();
    }

    [CoreBinding(typeof(VmCheckpointService), nameof(VmCheckpointService.GetCheckpointNodesAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_checkpoint_list", Title = "List VM Checkpoints", ReadOnly = true, OpenWorld = false)]
    [Description("Query the VM checkpoint tree and enabled state to inspect snapshot hierarchy or locate a rollback target.")]
    public Task<CallToolResult> ListVisible(string vmId, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (Guid.TryParse(vmId, out var id)) return await List(id);
        if (string.IsNullOrWhiteSpace(vmId)) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        var response = await query.QueryAsync(new VmQueryRequest([VmIdentityFields.Name], null), cancellationToken);
        if (!response.Success || response.Data == null) return ToolReply.From(response);
        var matches = scopeGuard.FilterRows(response.Data.VirtualMachines)
            .Where(row => string.Equals(row.Get(VmIdentityFields.Name)?.Value, vmId.Trim(), StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        if (matches.Length != 1) return ToolReply.Error(L.Get("Cp_RequireUniqueName"));
        return await List(Guid.Parse(matches[0].Key));
    });

    internal Task<CallToolResult> List(Guid vmId) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId);

        var reply = await coordinator.ListAsync(vmId);
        if (!reply.Success || reply.Data is null)
            return reply.Success ? ToolReply.Error(L.Get("Cp_NodesQueryFailed"), ApiErrorKind.OperationFailed) : ToolReply.From(reply);

        return ToolReply.Result(new
        {
            vmId = reply.Data.VmId,
            checkpointsEnabled = reply.Data.CheckpointsEnabled,
            snapshotCount = reply.Data.SnapshotCount,
            nodes = reply.Data.Nodes
        });
    });

    [CoreBinding(typeof(VmCheckpointService), nameof(VmCheckpointService.CreateSnapshotAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_checkpoint_create", Title = "Create VM Checkpoint", Destructive = true, OpenWorld = false)]
    [Description("Create a VM checkpoint before risky guest changes, optionally renaming it immediately and returning checkpointId.")]
    public Task<CallToolResult> Create(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Optional custom checkpoint name (up to 100 chars), omit to keep the Hyper-V default name.")] string? checkpointName = null) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandWriteAsync(vmId);

        return await CreateVerifiedAsync(coordinator, vmId, checkpointName);
    });

    internal static async Task<CallToolResult> CreateVerifiedAsync(VmCheckpointCoordinator coordinator,
        Guid vmId, string? checkpointName, bool requireUniqueName = false)
    {
        var reply = await coordinator.CreateAsync(vmId, checkpointName, requireUniqueName);
        if (!reply.Success || reply.Data is null)
            return reply.Success ? ToolReply.Error(L.Get("Cp_CreateFailed"), ApiErrorKind.OperationFailed) : ToolReply.From(reply);

        return ToolReply.Result(new
        {
            vmId = reply.Data.VmId,
            checkpointId = reply.Data.CheckpointId,
            name = reply.Data.Name,
            checkpointName = reply.Data.Name,
            writeApplied = true,
            verified = reply.Data.Verified,
            facts = reply.Data.Verified ? L.Get("Flow_Checkpoint") : null,
            next = L.Get(reply.Data.Verified ? "Flow_Done" : "Named_Verify"),
            createdDate = reply.Data.CreatedDate,
            renamed = reply.Data.Renamed,
            renameError = reply.Data.RenameError
        });
    }

    [CoreBinding(typeof(VmCheckpointService), nameof(VmCheckpointService.ApplySnapshotAsync), typeof(CheckpointNode), typeof(Guid), typeof(IEnumerable<CheckpointNode>))]
    [McpServerTool(Name = "vm_checkpoint_apply", Title = "Apply VM Checkpoint", Destructive = true, OpenWorld = false)]
    [Description("Restore the virtual machine to the specified checkpointId. Call console_reconnect afterward if a console session is open.")]
    public Task<CallToolResult> Apply(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Target checkpoint ID from vm_checkpoint_list or vm_checkpoint_create.")] string checkpointId) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandWriteAsync(vmId);

        var reply = await coordinator.ApplyAsync(vmId, checkpointId);
        if (!reply.Success || reply.Data is null)
            return reply.Success ? ToolReply.Error(L.Get("Cp_ApplyFailed"), ApiErrorKind.OperationFailed) : ToolReply.From(reply);

        return ToolReply.Result(new
        {
            vmId = reply.Data.VmId,
            checkpointId = reply.Data.CheckpointId,
            name = reply.Data.Name
        });
    });

    [CoreBinding(typeof(VmCheckpointService), nameof(VmCheckpointService.DeleteSnapshotAsync), typeof(Guid), typeof(CheckpointNode))]
    [McpServerTool(Name = "vm_checkpoint_delete", Title = "Delete VM Checkpoint (Cascades Children)", Destructive = true, OpenWorld = false)]
    [Description("Delete a checkpoint and merge differencing disks. Note: Hyper-V deletes all descendant checkpoints beneath the target node, inspect vm_checkpoint_list first.")]
    public Task<CallToolResult> Delete(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Checkpoint ID to delete from vm_checkpoint_list or vm_checkpoint_create.")] string checkpointId) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandWriteAsync(vmId);

        var reply = await coordinator.DeleteAsync(vmId, checkpointId);
        if (!reply.Success || reply.Data is null)
            return reply.Success ? ToolReply.Error(L.Get("Cp_DeleteFailed"), ApiErrorKind.OperationFailed) : ToolReply.From(reply);

        return ToolReply.Result(new
        {
            vmId = reply.Data.VmId,
            checkpointId = reply.Data.CheckpointId,
            name = reply.Data.Name
        });
    });
}
