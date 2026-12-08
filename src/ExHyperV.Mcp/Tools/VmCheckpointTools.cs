using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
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

    public VmCheckpointTools(VmCheckpointCoordinator coordinator, VmScopeGuard scopeGuard)
        : this(coordinator, ToolReply.RequireAdministrator, scopeGuard)
    { }

    internal VmCheckpointTools(VmCheckpointCoordinator coordinator, Action requireAdministrator, VmScopeGuard? scopeGuard = null)
    {
        this.coordinator = coordinator;
        this.requireAdministrator = requireAdministrator;
        this.scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
    }

    [McpServerTool(Name = "vm_checkpoint_list", Title = "List VM Checkpoints", ReadOnly = true, OpenWorld = false)]
    [Description("Query the VM checkpoint tree and enabled state to inspect snapshot hierarchy or locate a rollback target.")]
    public Task<CallToolResult> List([Description("Target virtual machine GUID.")] Guid vmId) => ToolReply.Run(async () =>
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

    [McpServerTool(Name = "vm_checkpoint_create", Title = "Create VM Checkpoint", Destructive = true, OpenWorld = false)]
    [Description("Create a VM checkpoint before risky guest changes, optionally renaming it immediately and returning checkpointId.")]
    public Task<CallToolResult> Create(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Optional custom checkpoint name (up to 100 chars), omit to keep the Hyper-V default name.")] string? name = null) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId);

        var reply = await coordinator.CreateAsync(vmId, name);
        if (!reply.Success || reply.Data is null)
            return reply.Success ? ToolReply.Error(L.Get("Cp_CreateFailed"), ApiErrorKind.OperationFailed) : ToolReply.From(reply);

        return ToolReply.Result(new
        {
            vmId = reply.Data.VmId,
            checkpointId = reply.Data.CheckpointId,
            name = reply.Data.Name,
            createdDate = reply.Data.CreatedDate,
            renamed = reply.Data.Renamed,
            renameError = reply.Data.RenameError
        });
    });

    [McpServerTool(Name = "vm_checkpoint_apply", Title = "Apply VM Checkpoint", Destructive = true, OpenWorld = false)]
    [Description("Restore the virtual machine to the specified checkpointId. Call console_reconnect afterward if a console session is open.")]
    public Task<CallToolResult> Apply(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Target checkpoint ID from vm_checkpoint_list or vm_checkpoint_create.")] string checkpointId) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId);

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

    [McpServerTool(Name = "vm_checkpoint_delete", Title = "Delete VM Checkpoint (Cascades Children)", Destructive = true, OpenWorld = false)]
    [Description("Delete a checkpoint and merge differencing disks. Note: Hyper-V deletes all descendant checkpoints beneath the target node, inspect vm_checkpoint_list first.")]
    public Task<CallToolResult> Delete(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Checkpoint ID to delete from vm_checkpoint_list or vm_checkpoint_create.")] string checkpointId) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId);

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
