using ExHyperV.Tools;

namespace ExHyperV.Services;

public static partial class VmGpuRepairService
{
    internal static IReadOnlyList<RebindCandidate> FindRebindCandidates(string source, IReadOnlyList<string> pool)
    {
        string identity = GpuIdentity(source);
        if (string.IsNullOrEmpty(identity))
            return Array.Empty<RebindCandidate>();
        // 同一物理卡同时暴露裸 SR-IOV 与 \GPUPARAV 接口时，按物理卡去重并优先保留 \GPUPARAV，避免制造假多候选冲突。
        var preferredPool = GpuDeviceId.IndexPartitionablePool(pool).Values;
        return Array.AsReadOnly(preferredPool
            .Where(path => GpuIdentity(path) == identity)
            .Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => new RebindCandidate(path))
            .ToArray());
    }

    internal static ApiResponse ValidateRepairSnapshot(IReadOnlyList<StaleGpuPartition> targets,
        IReadOnlyList<StaleGpuPartition> current)
    {
        foreach (var target in targets)
        {
            if (target.RequiresSelection)
                return ApiResponse.Fail(SR.Gpu_RepairCandidateSelectionIncomplete, kind: ApiErrorKind.AmbiguousTarget);
            var matches = current.Where(item => string.Equals(item.Instance, target.Instance, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1 || matches[0].HostResource != target.HostResource
                || matches[0].IsStructurallyIncomplete != target.IsStructurallyIncomplete)
                return ApiResponse.Fail(SR.Gpu_ConfigChangedRescanRequired, kind: ApiErrorKind.Conflict);
            var fresh = matches[0];
            // 没有明确选卡时，保留原先零/单候选的决定；不能把新出现的多候选当成删除或任选。
            if (!target.HasExplicitSelection)
            {
                if (fresh.Candidates.Count != target.Candidates.Count
                    || !string.Equals(fresh.RebindPath, target.RebindPath, StringComparison.OrdinalIgnoreCase))
                    return ApiResponse.Fail(SR.Gpu_RepairCandidatesChangedRescan, kind: ApiErrorKind.Conflict);
            }
            else if (!fresh.Candidates.Any(c => string.Equals(c.Id, target.RebindPath, StringComparison.OrdinalIgnoreCase)))
                return ApiResponse.Fail(SR.Gpu_RepairSelectedCandidateStale, kind: ApiErrorKind.Conflict);
        }
        return ApiResponse.Ok();
    }

    internal static ApiResponse<IReadOnlyList<StaleGpuPartition>> SelectRepairTargets(Guid vmId,
        IReadOnlyList<StaleGpuPartition> targets, IReadOnlyDictionary<Guid, string>? selections)
    {
        var validation = ValidateRepairTargets(vmId, targets);
        if (!validation.Success)
            return ApiResponse<IReadOnlyList<StaleGpuPartition>>.Fail(validation.Error, kind: validation.ErrorKind);
        var byInstance = targets.ToDictionary(t => Guid.Parse(t.Instance.Trim('{', '}', '_', ' ')));
        if (selections != null && selections.Keys.Any(id => !byInstance.ContainsKey(id)))
            return ApiResponse<IReadOnlyList<StaleGpuPartition>>.Fail(SR.Gpu_RepairSelectionHasUnlistedDevices, kind: ApiErrorKind.InvalidArgument);
        try
        {
            var chosen = targets.Select(target => selections != null
                    && selections.TryGetValue(Guid.Parse(target.Instance.Trim('{', '}', '_', ' ')), out string? candidate)
                    ? target.SelectCandidate(candidate) : target).ToArray();
            if (chosen.Any(t => t.RequiresSelection))
                return ApiResponse<IReadOnlyList<StaleGpuPartition>>.Fail(SR.Gpu_RepairSelectCandidatePerAmbiguousDevice, kind: ApiErrorKind.AmbiguousTarget);
            return ApiResponse<IReadOnlyList<StaleGpuPartition>>.Ok(Array.AsReadOnly(chosen));
        }
        catch (ArgumentException error)
        {
            return ApiResponse<IReadOnlyList<StaleGpuPartition>>.Fail(error.Message, kind: ApiErrorKind.InvalidArgument);
        }
    }
}
