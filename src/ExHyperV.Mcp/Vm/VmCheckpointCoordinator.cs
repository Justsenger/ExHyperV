using System.Diagnostics;
using System.Collections.Concurrent;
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
    string? RenameError,
    bool Verified = false);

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
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> vmCreateLocks = new();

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
            return PropagateFailure<bool, VmCheckpointListResult>(enabledReply, L.Get("Cp_EnabledQueryFailed"));

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success)
            return PropagateFailure<List<CheckpointNode>, VmCheckpointListResult>(nodesReply, L.Get("Cp_NodesQueryFailed"));
        if (nodesReply.Data is null)
            return ApiResponse<VmCheckpointListResult>.Fail(L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);

        var nodes = nodesReply.Data.Select(DescribeNode).ToArray();
        int snapshotCount = nodesReply.Data.Count(n => n.NodeType == CheckpointNodeType.Snapshot);
        return ApiResponse<VmCheckpointListResult>.Ok(new(vmId, enabledReply.Data, snapshotCount, nodes));
    }

    public async Task<ApiResponse<VmCheckpointCreateResult>> CreateAsync(Guid vmId, string? name = null, bool requireUniqueName = false)
        => (await CreateCoreAsync(vmId, name, requireUniqueName)).Typed;

    private async Task<(ApiResponse<VmCheckpointCreateResult> Typed, ApiResponse? RawFailure)> CreateCoreAsync(Guid vmId, string? name, bool requireUniqueName = false)
    {
        if (name is not null)
        {
            name = name.Trim();
            if (name.Length is 0 or > 100)
                throw new ArgumentException(L.Get("Cp_NameLengthRange"));
        }

        var vmLock = vmCreateLocks.GetOrAdd(vmId, _ => new SemaphoreSlim(1, 1));
        await vmLock.WaitAsync();
        try
        {
            var beforeReply = await getCheckpointNodes(vmId);
            if (!beforeReply.Success)
                return (PropagateFailure<List<CheckpointNode>, VmCheckpointCreateResult>(beforeReply, L.Get("Cp_NodesQueryFailed")),
                    ToNonGenericFailure(beforeReply, L.Get("Cp_NodesQueryFailed")));

            // Check and create under the same per-VM lock, including calls from other MCP tools.
            if (requireUniqueName && (beforeReply.Data == null || beforeReply.Data.Any(n =>
                n.NodeType == CheckpointNodeType.Snapshot && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase))))
                throw new ArgumentException(L.Get("Named_Duplicate"));

            var beforeIds = new HashSet<string>(
                (beforeReply.Data ?? []).Where(n => n.NodeType == CheckpointNodeType.Snapshot).Select(n => n.Id),
                StringComparer.OrdinalIgnoreCase);

            var createReply = await createSnapshot(vmId);
            if (!createReply.Success)
                return (PropagateFailure<VmCheckpointCreateResult>(createReply, L.Get("Cp_CreateFailed")),
                    NormalizeRawFailure(createReply, L.Get("Cp_CreateFailed")));

            var afterReply = await getCheckpointNodes(vmId);
            if (!afterReply.Success || afterReply.Data is null)
            {
                var uncertainTyped = ApiResponse<VmCheckpointCreateResult>.Fail(
                    L.Get("Con_CheckpointIdentifyUncertain"),
                    afterReply.Code,
                    afterReply.ErrorSource,
                    afterReply.Exception,
                    ApiErrorKind.OutcomeUnknown);
                if (afterReply.DiagnosticCode != CoreErrorCode.None)
                    uncertainTyped = uncertainTyped.WithDiagnostic(afterReply.DiagnosticCode, afterReply.DiagnosticArgs.ToArray());
                return (uncertainTyped, ToNonGenericFailure(uncertainTyped, L.Get("Con_CheckpointIdentifyUncertain")));
            }

            var newNodes = afterReply.Data
                .Where(n => n.NodeType == CheckpointNodeType.Snapshot && !beforeIds.Contains(n.Id))
                .ToArray();
            if (newNodes.Length != 1)
            {
                var uncertain = ApiResponse<VmCheckpointCreateResult>.Fail(
                    L.Get("Con_CheckpointIdentifyUncertain"),
                    kind: ApiErrorKind.OutcomeUnknown);
                return (uncertain, ApiResponse.Fail(L.Get("Con_CheckpointIdentifyUncertain"), kind: ApiErrorKind.OutcomeUnknown));
            }

            var created = newNodes[0];
            bool renamed = false;
            string? observedName = created.Name;
            bool verified = !string.IsNullOrEmpty(created.Id);
            string? renameError = null;
            if (!string.IsNullOrEmpty(name) && !string.Equals(created.Name, name, StringComparison.Ordinal))
            {
                ApiResponse? renameReply;
                try { renameReply = await renameSnapshot(vmId, created, name); }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    if (e is not OperationCanceledException) CoreDiagnostics.Report("McpCheckpointRenameFailed", TraceEventType.Warning, error: e);
                    renameReply = null;
                }
                if (renameReply?.Success == true)
                {
                    // A successful rename request is not a readback. Preserve the checkpoint ID
                    // if confirmation fails, so callers can reconcile without creating a second one.
                    observedName = null;
                    try
                    {
                        var readback = await getCheckpointNodes(vmId);
                        if (readback.Success)
                            observedName = readback.Data?.SingleOrDefault(n => n.NodeType == CheckpointNodeType.Snapshot &&
                                string.Equals(n.Id, created.Id, StringComparison.OrdinalIgnoreCase))?.Name;
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        if (e is not OperationCanceledException) CoreDiagnostics.Report("McpCheckpointNameReadbackFailed", TraceEventType.Warning, error: e);
                    }
                    renamed = verified && string.Equals(observedName, name, StringComparison.Ordinal);
                    verified = renamed;
                    if (!verified) renameError = L.Get("Named_Verify");
                }
                else
                {
                    verified = false;
                    observedName = null;
                    renameError = renameReply == null ? L.Get("Named_Verify") : renameReply.Error ?? L.Get("Cp_RenameFailed");
                }
            }

            return (ApiResponse<VmCheckpointCreateResult>.Ok(new(
                vmId,
                created.Id,
                observedName,
                created.CreatedDate,
                renamed,
                renameError, verified)), null);
        }
        finally
        {
            vmLock.Release();
        }
    }

    public async Task<(string CheckpointId, string Name)> CreateRequiredAsync(Guid vmId, string? name = null)
    {
        var (result, rawFailure) = await CreateCoreAsync(vmId, name);
        if (!result.Success || result.Data is null)
            throw new CoreOperationException(rawFailure ?? ToNonGenericFailure(result, L.Get("Cp_BaselineCreateFailed")));
        if (string.IsNullOrEmpty(result.Data.CheckpointId))
            throw new CoreOperationException(ApiResponse.Fail(L.Get("Cp_BaselineNodeMissing"), kind: ApiErrorKind.OutcomeUnknown));
        return (result.Data.CheckpointId, result.Data.Name ?? string.Empty);
    }

    public async Task<ApiResponse<VmCheckpointMutationResult>> ApplyAsync(Guid vmId, string checkpointId)
        => (await ApplyCoreAsync(vmId, checkpointId)).Typed;

    private async Task<(ApiResponse<VmCheckpointMutationResult> Typed, ApiResponse? RawFailure)> ApplyCoreAsync(Guid vmId, string checkpointId)
    {
        if (string.IsNullOrWhiteSpace(checkpointId))
            throw new ArgumentException(L.Get("Cp_InvalidCheckpointId"));

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success)
            return (PropagateFailure<List<CheckpointNode>, VmCheckpointMutationResult>(nodesReply, L.Get("Cp_NodesQueryFailed")),
                ToNonGenericFailure(nodesReply, L.Get("Cp_NodesQueryFailed")));
        if (nodesReply.Data is null)
        {
            var missing = ApiResponse<VmCheckpointMutationResult>.Fail(L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);
            return (missing, ToNonGenericFailure(missing, L.Get("Cp_NodesQueryFailed")));
        }

        var target = FindSnapshotNode(nodesReply.Data, checkpointId);
        var reply = await applySnapshot(target, vmId, nodesReply.Data);
        if (!reply.Success)
            return (PropagateFailure<VmCheckpointMutationResult>(reply, L.Get("Cp_ApplyFailed")),
                NormalizeRawFailure(reply, L.Get("Cp_ApplyFailed")));

        return (ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, target.Id, target.Name)), null);
    }

    public async Task<string> ApplyRequiredAsync(Guid vmId, string checkpointId)
    {
        var (result, rawFailure) = await ApplyCoreAsync(vmId, checkpointId);
        if (!result.Success || result.Data is null)
            throw new CoreOperationException(rawFailure ?? ToNonGenericFailure(result, L.Get("Cp_ApplyFailed")));
        return result.Data.Name;
    }

    public async Task<ApiResponse<VmCheckpointMutationResult>> DeleteAsync(Guid vmId, string checkpointId, bool ignoreMissing = false)
        => (await DeleteCoreAsync(vmId, checkpointId, ignoreMissing)).Typed;

    private async Task<(ApiResponse<VmCheckpointMutationResult> Typed, ApiResponse? RawFailure)> DeleteCoreAsync(Guid vmId, string checkpointId, bool ignoreMissing)
    {
        if (string.IsNullOrWhiteSpace(checkpointId))
            throw new ArgumentException(L.Get("Cp_InvalidCheckpointId"));

        var nodesReply = await getCheckpointNodes(vmId);
        if (!nodesReply.Success)
            return (PropagateFailure<List<CheckpointNode>, VmCheckpointMutationResult>(nodesReply, L.Get("Cp_NodesQueryFailed")),
                ToNonGenericFailure(nodesReply, L.Get("Cp_NodesQueryFailed")));
        if (nodesReply.Data is null)
        {
            var missing = ApiResponse<VmCheckpointMutationResult>.Fail(L.Get("Cp_NodesQueryFailed"), kind: ApiErrorKind.OperationFailed);
            return (missing, ToNonGenericFailure(missing, L.Get("Cp_NodesQueryFailed")));
        }

        string normalized = checkpointId.Trim();
        var target = nodesReply.Data.FirstOrDefault(n =>
            n.NodeType == CheckpointNodeType.Snapshot
            && string.Equals(n.Id, normalized, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            if (ignoreMissing)
                return (ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, normalized, string.Empty)), null);
            throw new ArgumentException(L.Format("Cp_NodeNotFound", normalized));
        }

        var reply = await deleteSnapshot(vmId, target);
        if (!reply.Success)
            return (PropagateFailure<VmCheckpointMutationResult>(reply, L.Get("Cp_DeleteFailed")),
                NormalizeRawFailure(reply, L.Get("Cp_DeleteFailed")));

        return (ApiResponse<VmCheckpointMutationResult>.Ok(new(vmId, target.Id, target.Name)), null);
    }

    public async Task DeleteOrphanAsync(Guid vmId, string checkpointId)
    {
        var (result, rawFailure) = await DeleteCoreAsync(vmId, checkpointId, ignoreMissing: true);
        if (!result.Success)
            throw new CoreOperationException(rawFailure ?? ToNonGenericFailure(result, L.Get("Cp_DeleteTempFailed")));
    }

    private static ApiResponse<TTarget> PropagateFailure<TSource, TTarget>(ApiResponse<TSource> source, string fallbackError)
    {
        string error = string.IsNullOrWhiteSpace(source.Error) ? fallbackError : source.Error;
        var kind = source.ErrorKind != ApiErrorKind.None ? source.ErrorKind : ApiErrorKind.OperationFailed;
        var failed = ApiResponse<TTarget>.Fail(error, source.Code, source.ErrorSource, source.Exception, kind);
        return source.DiagnosticCode == CoreErrorCode.None
            ? failed
            : failed.WithDiagnostic(source.DiagnosticCode, source.DiagnosticArgs.ToArray());
    }

    private static ApiResponse<TTarget> PropagateFailure<TTarget>(ApiResponse source, string fallbackError)
    {
        string error = string.IsNullOrWhiteSpace(source.Error) ? fallbackError : source.Error;
        var kind = source.ErrorKind != ApiErrorKind.None ? source.ErrorKind : ApiErrorKind.OperationFailed;
        var failed = ApiResponse<TTarget>.Fail(error, source.Code, source.ErrorSource, source.Exception, kind);
        return source.DiagnosticCode == CoreErrorCode.None
            ? failed
            : failed.WithDiagnostic(source.DiagnosticCode, source.DiagnosticArgs.ToArray());
    }

    private static ApiResponse ToNonGenericFailure<T>(ApiResponse<T> failure, string fallbackError)
    {
        string error = string.IsNullOrWhiteSpace(failure.Error) ? fallbackError : failure.Error;
        var kind = failure.ErrorKind != ApiErrorKind.None ? failure.ErrorKind : ApiErrorKind.OperationFailed;
        var result = ApiResponse.Fail(error, failure.Code, failure.ErrorSource, failure.Exception, kind);
        return failure.DiagnosticCode == CoreErrorCode.None
            ? result
            : result.WithDiagnostic(failure.DiagnosticCode, failure.DiagnosticArgs.ToArray());
    }

    private static ApiResponse NormalizeRawFailure(ApiResponse failure, string fallbackError)
        => string.IsNullOrWhiteSpace(failure.Error) ? failure.WithError(fallbackError) : failure;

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
