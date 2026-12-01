using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Vm;

public sealed record VmCheckpointNodeInfo(
    string Id,
    string? ParentId,
    string Name,
    string NodeType,
    bool IsLogicalNode,
    bool IsCurrent,
    DateTime? CreatedDate,
    bool IsHistoricalDiskMounted);

public sealed record VmCheckpointListResult(
    Guid VmId,
    bool CheckpointsEnabled,
    int SnapshotCount,
    IReadOnlyList<VmCheckpointNodeInfo> Nodes);

public sealed record VmCheckpointCreateResult(
    Guid VmId,
    string? CheckpointId,
    string? Name,
    DateTime? CreatedDate,
    bool Renamed,
    string? RenameError);

public sealed record VmCheckpointMutationResult(
    Guid VmId,
    string CheckpointId,
    string Name);

public sealed class VmCheckpointCoordinator
{
    private readonly Func<Guid, Task<ApiResponse<bool>>> getCheckpointsEnabled;
    private readonly Func<Guid, Task<ApiResponse<List<CheckpointNode>>>> getCheckpointNodes;
    private readonly Func<Guid, Task<ApiResponse>> createSnapshot;
    private readonly Func<Guid, CheckpointNode, string, Task<ApiResponse>> renameSnapshot;
    private readonly Func<CheckpointNode, Guid, IEnumerable<CheckpointNode>?, Task<ApiResponse>> applySnapshot;
    private readonly Func<Guid, CheckpointNode, Task<ApiResponse>> deleteSnapshot;

    public VmCheckpointCoordinator()
        : this(
            VmCheckpointService.GetCheckpointsEnabledAsync,
            VmCheckpointService.GetCheckpointNodesAsync,
            VmCheckpointService.CreateSnapshotAsync,
            VmCheckpointService.RenameSnapshotAsync,
            VmCheckpointService.ApplySnapshotAsync,
            VmCheckpointService.DeleteSnapshotAsync)
    { }

    internal VmCheckpointCoordinator(
        Func<Guid, Task<ApiResponse<bool>>> getCheckpointsEnabled,
        Func<Guid, Task<ApiResponse<List<CheckpointNode>>>> getCheckpointNodes,
        Func<Guid, Task<ApiResponse>> createSnapshot,
        Func<Guid, CheckpointNode, string, Task<ApiResponse>> renameSnapshot,
        Func<CheckpointNode, Guid, IEnumerable<CheckpointNode>?, Task<ApiResponse>> applySnapshot,
        Func<Guid, CheckpointNode, Task<ApiResponse>> deleteSnapshot)
    {
        this.getCheckpointsEnabled = getCheckpointsEnabled;
        this.getCheckpointNodes = getCheckpointNodes;
        this.createSnapshot = createSnapshot;
        this.renameSnapshot = renameSnapshot;
        this.applySnapshot = applySnapshot;
        this.deleteSnapshot = deleteSnapshot;
    }

    public async Task<ApiResponse<VmCheckpointListResult>> ListAsync(Guid vmId)
    {
        var enabledReply = await getCheckpointsEnabled(vmId);
        if (!enabledReply.Success)
            return ApiResponse<VmCheckpointListResult>.Fail(enabledReply.Error ?? L.Get("Cp_EnabledQueryFailed"), kind: ApiErrorKind.OperationFailed);

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success || nodesReply.Data is null)
            return ApiResponse<VmCheckpointListResult>.Fail(nodesReply.Error ?? L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);

        var nodes = nodesReply.Data.Select(DescribeNode).ToArray();
        int snapshotCount = nodesReply.Data.Count(n => n.NodeType == CheckpointNodeType.Snapshot);
        return ApiResponse<VmCheckpointListResult>.Ok(new(vmId, enabledReply.Data, snapshotCount, nodes));
    }

    public async Task<ApiResponse<VmCheckpointCreateResult>> CreateAsync(Guid vmId, string? name = null)
    {
        if (name is not null)
        {
            name = name.Trim();
            if (name.Length is 0 or > 100)
                throw new ArgumentException(L.Get("Cp_NameLengthRange"));
        }

        var beforeReply = await getCheckpointNodes(vmId);
        var beforeIds = beforeReply.Success && beforeReply.Data is not null
            ? new HashSet<string>(beforeReply.Data.Where(n => n.NodeType == CheckpointNodeType.Snapshot).Select(n => n.Id), StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var createReply = await createSnapshot(vmId);
        if (!createReply.Success)
            return ApiResponse<VmCheckpointCreateResult>.Fail(createReply.Error ?? L.Get("Cp_CreateFailed"), kind: ApiErrorKind.OperationFailed);

        var afterReply = await getCheckpointNodes(vmId);
        CheckpointNode? created = null;
        if (afterReply.Success && afterReply.Data is not null)
        {
            created = afterReply.Data
                .Where(n => n.NodeType == CheckpointNodeType.Snapshot && !beforeIds.Contains(n.Id))
                .OrderByDescending(n => n.CreatedDate)
                .FirstOrDefault()
                ?? afterReply.Data
                    .Where(n => n.NodeType == CheckpointNodeType.Snapshot)
                    .OrderByDescending(n => n.CreatedDate)
                    .FirstOrDefault();
        }

        bool renamed = false;
        string? renameError = null;
        if (created is not null && !string.IsNullOrEmpty(name) && !string.Equals(created.Name, name, StringComparison.Ordinal))
        {
            var renameReply = await renameSnapshot(vmId, created, name);
            if (renameReply.Success)
            {
                created.Name = name;
                renamed = true;
            }
            else
            {
                renameError = renameReply.Error ?? L.Get("Cp_RenameFailed");
            }
        }

        return ApiResponse<VmCheckpointCreateResult>.Ok(new(
            vmId,
            created?.Id,
            created?.Name,
            created?.CreatedDate,
            renamed,
            renameError));
    }

    public async Task<(string CheckpointId, string Name)> CreateRequiredAsync(Guid vmId, string? name = null)
    {
        var result = await CreateAsync(vmId, name);
        if (!result.Success || result.Data is null)
            throw new InvalidOperationException(result.Error ?? L.Get("Cp_BaselineCreateFailed"));
        if (string.IsNullOrEmpty(result.Data.CheckpointId))
            throw new InvalidOperationException(L.Get("Cp_BaselineNodeMissing"));
        return (result.Data.CheckpointId, result.Data.Name ?? string.Empty);
    }

    public async Task<ApiResponse<VmCheckpointMutationResult>> ApplyAsync(Guid vmId, string checkpointId)
    {
        if (string.IsNullOrWhiteSpace(checkpointId))
            throw new ArgumentException(L.Get("Cp_InvalidCheckpointId"));

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success || nodesReply.Data is null)
            return ApiResponse<VmCheckpointMutationResult>.Fail(nodesReply.Error ?? L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);

        var target = FindSnapshotNode(nodesReply.Data, checkpointId);
        var reply = await applySnapshot(target, vmId, nodesReply.Data);
        if (!reply.Success)
            return ApiResponse<VmCheckpointMutationResult>.Fail(reply.Error ?? L.Get("Cp_ApplyFailed"), kind: ApiErrorKind.OperationFailed);

        return ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, target.Id, target.Name));
    }

    public async Task<string> ApplyRequiredAsync(Guid vmId, string checkpointId)
    {
        var result = await ApplyAsync(vmId, checkpointId);
        if (!result.Success || result.Data is null)
            throw new InvalidOperationException(result.Error ?? L.Get("Cp_ApplyFailed"));
        return result.Data.Name;
    }

    public async Task<ApiResponse<VmCheckpointMutationResult>> DeleteAsync(Guid vmId, string checkpointId, bool ignoreMissing = false)
    {
        if (string.IsNullOrWhiteSpace(checkpointId))
            throw new ArgumentException(L.Get("Cp_InvalidCheckpointId"));

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success || nodesReply.Data is null)
            return ApiResponse<VmCheckpointMutationResult>.Fail(nodesReply.Error ?? L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);

        string normalized = checkpointId.Trim();
        var target = nodesReply.Data.FirstOrDefault(n =>
            n.NodeType == CheckpointNodeType.Snapshot
            && string.Equals(n.Id, normalized, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            if (ignoreMissing)
                return ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, normalized, string.Empty));
            throw new ArgumentException(L.Format("Cp_NodeNotFound", normalized));
        }

        var reply = await deleteSnapshot(vmId, target);
        if (!reply.Success)
            return ApiResponse<VmCheckpointMutationResult>.Fail(reply.Error ?? L.Get("Cp_DeleteFailed"), kind: ApiErrorKind.OperationFailed);

        return ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, target.Id, target.Name));
    }

    public async Task DeleteOrphanAsync(Guid vmId, string checkpointId)
    {
        var result = await DeleteAsync(vmId, checkpointId, ignoreMissing: true);
        if (!result.Success)
            throw new InvalidOperationException(result.Error ?? L.Get("Cp_DeleteTempFailed"));
    }

    private static CheckpointNode FindSnapshotNode(List<CheckpointNode> nodes, string checkpointId)
    {
        string normalized = checkpointId.Trim();
        var match = nodes.FirstOrDefault(n =>
            n.NodeType == CheckpointNodeType.Snapshot
            && string.Equals(n.Id, normalized, StringComparison.OrdinalIgnoreCase));
        return match ?? throw new ArgumentException(L.Format("Cp_NodeNotFound", normalized));
    }

    private static VmCheckpointNodeInfo DescribeNode(CheckpointNode node) => new(
        node.Id,
        node.ParentId,
        node.Name,
        node.NodeType.ToString(),
        node.IsLogicalNode,
        node.IsCurrent,
        node.CreatedDate,
        node.IsHistoricalDiskMounted);
}
