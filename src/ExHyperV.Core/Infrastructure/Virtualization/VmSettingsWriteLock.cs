using ExHyperV.Tools;

namespace ExHyperV.Services;

// 覆盖读取、联动修改和最终提交；按 VM 协调不同 Core 进程，避免整份 WMI 配置交错写回。
internal static class VmSettingsWriteLock
{
    internal static string Resource(Guid vmId) => "vm:settings:" + vmId.ToString("D");

    internal static async Task<ApiResponse> RunAsync(Guid vmId, Func<Task<ApiResponse>> action)
    {
        try { return await HostResourceLock.RunAsync(Resource(vmId), action).ConfigureAwait(false); }
        catch (CoreOperationException error) { return error.Result; }
        catch (AbandonedMutexException error)
        {
            return ApiResponse.Fail(SR.Infra_VmSettingsPreviousOperationAbnormal,
                exception: error, kind: ApiErrorKind.Conflict);
        }
        catch (Exception error)
        {
            var failure = ApiFailure.From(error);
            return ApiResponse.Fail(failure.Message, failure.Code, failure.Source, error, failure.Kind);
        }
    }

    internal static async Task<ApiResponse<T>> RunAsync<T>(Guid vmId, Func<Task<ApiResponse<T>>> action)
    {
        try { return await HostResourceLock.RunAsync(Resource(vmId), action).ConfigureAwait(false); }
        catch (CoreOperationException error)
        {
            var r = error.Result;
            return ApiResponse<T>.Fail(r.Error, r.Code, r.ErrorSource, r.Exception, r.ErrorKind);
        }
        catch (AbandonedMutexException error)
        {
            return ApiResponse<T>.Fail(SR.Infra_VmSettingsPreviousOperationAbnormal,
                exception: error, kind: ApiErrorKind.Conflict);
        }
        catch (Exception error)
        {
            var failure = ApiFailure.From(error);
            return ApiResponse<T>.Fail(failure.Message, failure.Code, failure.Source, error, failure.Kind);
        }
    }
}
