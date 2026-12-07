using ExHyperV.Tools;
using System.ComponentModel;

namespace ExHyperV.Services;

internal sealed record RootProcessorTopology(ushort Group, ulong ActiveMask, IReadOnlyList<int> Indices);
internal sealed record RootProcessAffinity(int ProcessId, long CreationTime, ulong Mask, ulong AllowedMask);

// 内部平台边界用于验证流程，不向调用方暴露进程句柄或任意进程操作。
internal interface IRootAffinityProcess : IDisposable
{
    int ProcessId { get; }
    long CreationTime { get; }
    ApiResponse VerifyIdentity();
    ApiResponse<RootProcessAffinity> Read();
    ApiResponse Set(ulong mask);
}

internal sealed record RootAffinityOperations(
    Func<ApiResponse<RootProcessorTopology>> GetTopology,
    Func<Guid, bool, ApiResponse<IRootAffinityProcess>> OpenProcess);

/// <summary>使用同一个已核验的 vmmem 进程句柄读取和设置单处理器组硬亲和性。</summary>
internal static class ProcessAffinityService
{
    private static readonly RootAffinityOperations WindowsOperations = new(
        WindowsRootAffinityPlatform.GetTopology, WindowsRootAffinityPlatform.OpenProcess);

    internal static ApiResponse<RootProcessorTopology> GetTopology()
        => WindowsRootAffinityPlatform.GetTopology();

    internal static ApiResponse<RootProcessAffinity> Read(Guid vmId)
        => Read(vmId, WindowsOperations);

    internal static ApiResponse<RootProcessAffinity> Apply(Guid vmId, IReadOnlyList<int> indices)
        => Apply(vmId, indices, WindowsOperations);

    internal static ApiResponse<RootProcessAffinity> Read(Guid vmId, RootAffinityOperations operations)
        => Execute(vmId, null, operations);

    internal static ApiResponse<RootProcessAffinity> Apply(
        Guid vmId, IReadOnlyList<int> indices, RootAffinityOperations operations)
    {
        if (indices is null)
            return Failure(SR.Processor_CpuListRequired, ApiErrorKind.InvalidArgument);
        int[] selection = indices.ToArray();
        if (selection.Any(index => index is < 0 or > 63))
            return Failure(SR.Processor_SingleGroupBitIndexOutOfRange, ApiErrorKind.InvalidArgument);
        return Execute(vmId, selection, operations);
    }

    private static ApiResponse<RootProcessAffinity> Execute(
        Guid vmId, int[]? indices, RootAffinityOperations operations)
    {
        if (vmId == Guid.Empty || operations is null)
            return Failure(SR.Processor_VmGuidOrPlatformOperationInvalid, ApiErrorKind.InvalidArgument);

        // vmmem 属于虚拟机账户。管理员令牌持有 SeDebugPrivilege，并不表示已启用。
        // 打开、身份核验（包括进程令牌）、读写及句柄释放必须在同一个临时范围内完成。
        return ReferenceEquals(operations, WindowsOperations)
            ? RunWindows(() => ExecuteCore(vmId, indices, operations), indices is not null)
            : ExecuteCore(vmId, indices, operations);
    }

    private static ApiResponse<RootProcessAffinity> RunWindows(
        Func<ApiResponse<RootProcessAffinity>> action, bool write)
    {
        bool entered = false;
        ApiResponse<RootProcessAffinity>? completed = null;
        try
        {
            return TemporaryPrivileges.Run(["SeDebugPrivilege"], () =>
            {
                entered = true;
                return completed = action();
            });
        }
        catch (Exception error)
        {
            if (completed is { Success: false })
            {
                // 业务结果已经明确时，收尾失败不能覆盖它的错误类别与原始错误码。
                var combined = completed.Exception is { } original
                    ? new AggregateException(original, error) : error;
                return ApiResponse<RootProcessAffinity>.Fail(
                    SR.Processor_TemporaryPrivilegeCleanupFailedFormat(completed.Error,error.Message),
                    completed.Code, completed.ErrorSource, combined, completed.ErrorKind);
            }

            int code = error is Win32Exception native ? native.NativeErrorCode : error.HResult;
            var source = error is Win32Exception ? ApiErrorSource.Win32 : ApiErrorSource.None;
            var kind = write && entered && completed is null ? ApiErrorKind.OutcomeUnknown
                : completed is not null ? ApiErrorKind.OperationFailed
                : error is Win32Exception { NativeErrorCode: 5 or 1300 } || error is UnauthorizedAccessException
                    ? ApiErrorKind.AccessDenied : ApiErrorKind.OperationFailed;
            string message = completed is not null
                ? SR.Processor_PostConfirmPrivilegeCleanupFailed(error.Message)
                : SR.Processor_TemporaryPrivilegeOperationFailed(error.Message);
            return ApiResponse<RootProcessAffinity>.Fail(message, code, source, error, kind);
        }
    }

    private static ApiResponse<RootProcessAffinity> ExecuteCore(
        Guid vmId, int[]? indices, RootAffinityOperations operations)
    {
        bool submitted = false;
        try
        {
            var topology = operations.GetTopology();
            var validTopology = ValidateTopology(topology);
            if (!validTopology.Success) return CopyFailure(validTopology);
            var opened = operations.OpenProcess(vmId, indices is not null);
            if (!opened.HasData) return CopyFailure(opened, SR.Processor_VmmemProcessMissing);
            using var process = opened.Data;
            var before = ReadVerified(process, topology.Data!);
            if (!before.HasData) return before;

            ulong requested = before.Data.Mask;
            if (indices is not null)
            {
                var selection = BuildMask(indices, before.Data.AllowedMask);
                if (!selection.HasData) return CopyFailure(selection, SR.Processor_CpuSelectionMaskInvalid);
                requested = selection.Data;
            }

            // WMI 定位过程中可能发生 CPU 热添加；不能继续使用过期的单组编号。
            var currentTopology = operations.GetTopology();
            validTopology = ValidateTopology(currentTopology);
            if (!validTopology.Success) return CopyFailure(validTopology);
            if (!SameTopology(topology.Data!, currentTopology.Data!))
                return Failure(SR.Processor_HostTopologyChangedOnRead, ApiErrorKind.Conflict);

            if (indices is not null && requested != before.Data.Mask)
            {
                var identity = process.VerifyIdentity();
                if (!identity.Success) return CopyFailure(identity);
                submitted = true;
                var changed = process.Set(requested);
                if (!changed.Success) return CopyFailure(changed);
            }

            // 包括无操作请求在内，都读取实际结果；保存偏好不能替代运行状态确认。
            var after = ReadVerified(process, topology.Data!);
            if (!after.HasData)
                return submitted ? Unknown(after, SR.Processor_PostWriteMaskUnconfirmed) : after;
            var finalTopology = operations.GetTopology();
            validTopology = ValidateTopology(finalTopology);
            if (!validTopology.Success)
                return submitted ? Unknown(validTopology, SR.Processor_PostWriteTopologyUnconfirmed) : CopyFailure(validTopology);
            if (!SameTopology(topology.Data!, finalTopology.Data!) || after.Data.AllowedMask != before.Data.AllowedMask)
                return Failure(SR.Processor_AllowedCpusChangedDuringOperation, ApiErrorKind.Conflict);
            if (indices is not null && after.Data.Mask != requested)
                return Failure(SR.Processor_AffinityReadBackMismatch, ApiErrorKind.Conflict);
            return after;
        }
        catch (Exception error)
        {
            return ApiResponse<RootProcessAffinity>.Fail(error.Message, error.HResult,
                ApiErrorSource.None, error, submitted ? ApiErrorKind.OutcomeUnknown
                    : error is UnauthorizedAccessException ? ApiErrorKind.AccessDenied : ApiErrorKind.OperationFailed);
        }
    }

    private static ApiResponse<RootProcessAffinity> ReadVerified(
        IRootAffinityProcess process, RootProcessorTopology topology)
    {
        var identity = process.VerifyIdentity();
        if (!identity.Success) return CopyFailure(identity);
        var result = process.Read();
        if (!result.HasData) return CopyFailure(result, SR.Processor_ProcessAffinityMissing);
        var actual = result.Data;
        if (actual.ProcessId <= 0 || actual.CreationTime <= 0
            || actual.ProcessId != process.ProcessId || actual.CreationTime != process.CreationTime)
            return Failure(SR.Processor_ProcessIdentityOrTimeChanged, ApiErrorKind.Conflict);
        if (actual.Mask == 0 || actual.AllowedMask == 0
            || (actual.AllowedMask & ~topology.ActiveMask) != 0 || (actual.Mask & ~actual.AllowedMask) != 0)
            return Failure(SR.Processor_ProcessAffinityTopologyMismatch, ApiErrorKind.InvalidState);
        return result;
    }

    internal static ApiResponse<ulong> BuildMask(IReadOnlyList<int> indices, ulong allowedMask)
    {
        if (indices is null)
            return ApiResponse<ulong>.Fail(SR.Processor_CpuListRequired, kind: ApiErrorKind.InvalidArgument);
        if (allowedMask == 0)
            return ApiResponse<ulong>.Fail(SR.Processor_SystemCpuMaskUnavailable, kind: ApiErrorKind.InvalidState);
        if (indices.Count == 0) return ApiResponse<ulong>.Ok(allowedMask);
        ulong mask = 0;
        foreach (int index in indices)
        {
            if (index is < 0 or > 63)
                return ApiResponse<ulong>.Fail(SR.Processor_SingleGroupBitIndexOutOfRange, kind: ApiErrorKind.InvalidArgument);
            ulong bit = 1UL << index;
            if ((allowedMask & bit) == 0)
                return ApiResponse<ulong>.Fail(SR.Processor_SelectedCpusNotAllowed, kind: ApiErrorKind.InvalidArgument);
            mask |= bit;
        }
        return ApiResponse<ulong>.Ok(mask);
    }

    internal static ApiResponse<RootProcessorTopology> ParseTopology(ReadOnlySpan<byte> bytes, int pointerSize)
        => WindowsRootAffinityPlatform.ParseTopology(bytes, pointerSize);

    private static ApiResponse ValidateTopology(ApiResponse<RootProcessorTopology> response)
    {
        if (!response.HasData)
            return ApiResponse.Fail(response.Success ? SR.Processor_SystemTopologyMissing : response.Error,
                response.Code, response.ErrorSource, response.Exception,
                response.Success ? ApiErrorKind.InvalidState : response.ErrorKind);
        var topology = response.Data;
        if (topology.Group != 0)
            return ApiResponse.Fail(SR.Processor_RootAffinitySingleGroupOnly, kind: ApiErrorKind.Unsupported);
        if (topology.ActiveMask == 0 || topology.Indices is null
            || !topology.Indices.SequenceEqual(Enumerable.Range(0, 64).Where(index => (topology.ActiveMask & (1UL << index)) != 0)))
            return ApiResponse.Fail(SR.Processor_CpuIndexActiveMaskMismatch, kind: ApiErrorKind.InvalidState);
        return ApiResponse.Ok();
    }

    private static bool SameTopology(RootProcessorTopology first, RootProcessorTopology second)
        => first.Group == second.Group && first.ActiveMask == second.ActiveMask;

    private static ApiResponse<RootProcessAffinity> Failure(string message, ApiErrorKind kind)
        => ApiResponse<RootProcessAffinity>.Fail(message, kind: kind);

    private static ApiResponse<RootProcessAffinity> CopyFailure(ApiResponse response)
        => ApiResponse<RootProcessAffinity>.Fail(response.Error, response.Code, response.ErrorSource, response.Exception, response.ErrorKind);

    private static ApiResponse<RootProcessAffinity> CopyFailure<T>(ApiResponse<T> response, string emptyMessage)
        => ApiResponse<RootProcessAffinity>.Fail(response.Success ? emptyMessage : response.Error,
            response.Code, response.ErrorSource, response.Exception,
            response.Success ? ApiErrorKind.InvalidState : response.ErrorKind);

    private static ApiResponse<RootProcessAffinity> Unknown<T>(ApiResponse<T> response, string message)
        => ApiResponse<RootProcessAffinity>.Fail(message + response.Error, response.Code,
            response.ErrorSource, response.Exception, ApiErrorKind.OutcomeUnknown);

    private static ApiResponse<RootProcessAffinity> Unknown(ApiResponse response, string message)
        => ApiResponse<RootProcessAffinity>.Fail(message + response.Error, response.Code,
            response.ErrorSource, response.Exception, ApiErrorKind.OutcomeUnknown);
}
