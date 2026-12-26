using System.Runtime.CompilerServices;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.App.Backend.Local;

internal static class BackendMapping
{
    internal static BackendResult FromCore(this ApiResponse result) => new()
    {
        Success = result.Success,
        Error = result.Error,
        Code = result.Code,
        ErrorSource = (BackendErrorSource)result.ErrorSource,
        ErrorKind = (BackendErrorKind)result.ErrorKind,
        Exception = result.Exception,
        DiagnosticCode = DiagnosticName(result.DiagnosticCode),
        DiagnosticArgs = result.DiagnosticArgs,
        Steps = Array.AsReadOnly(result.Steps.Select(FromCore).ToArray()),
        RequiresRestart = result.RequiresRestart,
        RestartReasons = Array.AsReadOnly(result.RestartReasons.Select(reason => (BackendRestartReason)reason).ToArray())
    };

    internal static BackendResult<T> FromCore<T>(this ApiResponse<T> result) => new()
    {
        Success = result.Success,
        IsEmpty = result.IsEmpty,
        Data = result.Data,
        Error = result.Error,
        Code = result.Code,
        ErrorSource = (BackendErrorSource)result.ErrorSource,
        ErrorKind = (BackendErrorKind)result.ErrorKind,
        Exception = result.Exception,
        DiagnosticCode = DiagnosticName(result.DiagnosticCode),
        DiagnosticArgs = result.DiagnosticArgs
    };

    private static BackendStep FromCore(OperationStepResult step) => new(
        step.Name, (BackendStepState)step.State, FromCore(step.Failure),
        step.ResourceId, step.RequiresRestart,
        Array.AsReadOnly(step.RestartReasons.Select(reason => (BackendRestartReason)reason).ToArray()));

    internal static NetworkAdapterCreationOutcome FromCore(VmNetworkAdapterCreationResult result) =>
        new(result.Success, result.DeviceId, result.AdapterState, result.InitializationState,
            result.RetainedDeviceIds, result.Error, result.CleanupError, (BackendErrorKind)result.ErrorKind);

    internal static NetworkSettingsOutcome FromCore(VmNetworkSettingsApplyResult result) =>
        new(result.Success, result.Message, result.SecurityApplied, result.OffloadApplied,
            FromCore(result.Failure), FromCore(result.Security), FromCore(result.Offload));

    internal static CpuAffinitySaveOutcome FromCore(CpuAffinityService.SaveResult result) =>
        new(result.Status, result.MetadataSaved, result.Error, (BackendErrorKind)result.ErrorKind,
            result.ErrorCode, (BackendErrorSource)result.ErrorSource, result.CleanupError,
            (BackendErrorKind)result.CleanupErrorKind, result.CurrentGroupId, result.RetainedGroupId,
            result.SavedPreferenceStatus, result.SavedPreferenceIssue);

    internal static VmPcieChangeOutcome FromCore(VmPcieChangeResult result) =>
        new(result.Cancelled, result.Response.FromCore());

    internal static VmImportOutcome FromCore(VmImportResult result) =>
        new(result.Success, result.VmId, result.IsRealized, result.OperationStateUnknown,
            result.CleanupState, result.RetainedPaths, result.Error, result.CleanupError,
            result.ArchiveFailure, FromCore(result.Failure), FromCore(result.CleanupFailure));

    private static BackendFailure? FromCore(ApiFailure? failure) => failure is null
        ? null : new((BackendErrorKind)failure.Kind, failure.Code, (BackendErrorSource)failure.Source, failure.Message);

    internal static bool IsUnsupported(HyperVCheckResult? issue) => issue?.Failure?.Kind == ApiErrorKind.Unsupported;

    private static string? DiagnosticName(CoreErrorCode code) => code == CoreErrorCode.None ? null : code.ToString();

    internal static CoreErrorCode DiagnosticCode(string? code) =>
        Enum.TryParse<CoreErrorCode>(code, out var value) ? value : CoreErrorCode.None;

    internal static BackendResult CreateFailure(string error, int code, BackendErrorSource source,
        Exception? exception, BackendErrorKind kind) =>
        ApiResponse.Fail(error, code, (ApiErrorSource)source, ToCoreException(exception), (ApiErrorKind)kind).FromCore();

    internal static BackendResult CopyFailure<T>(BackendResult<T> failure)
    {
        var result = ApiResponse.Fail(failure.Error, failure.Code, (ApiErrorSource)failure.ErrorSource,
            ToCoreException(failure.Exception), (ApiErrorKind)failure.ErrorKind);
        return failure.DiagnosticCode is null ? result.FromCore() : result.WithDiagnostic(
            DiagnosticCode(failure.DiagnosticCode), failure.DiagnosticArgs.ToArray()).FromCore();
    }

    internal static BackendOperationException FromCore(CoreOperationException exception)
    {
        var mapped = new BackendOperationException(exception.Result.FromCore());
        if (exception.StackTrace is { } stack)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.SetRemoteStackTrace(mapped, stack);
        return mapped;
    }

    private static Exception? ToCoreException(Exception? exception) =>
        exception is BackendOperationException operation ? new CoreOperationException(ToCore(operation.Result)) : exception;

    internal static ApiResponse ToCore(BackendResult result) =>
        ApiResponse.Restore(result.Success, result.Error, result.Code, (ApiErrorSource)result.ErrorSource,
            (ApiErrorKind)result.ErrorKind, ToCoreException(result.Exception), DiagnosticCode(result.DiagnosticCode), result.DiagnosticArgs,
            Array.AsReadOnly(result.Steps.Select(ToCore).ToArray()), result.RequiresRestart,
            Array.AsReadOnly(result.RestartReasons.Select(reason => (RestartReason)reason).ToArray()));

    internal static ApiResponse<T> ToCore<T>(BackendResult<T> result) => ApiResponse<T>.Restore(
        result.Success, result.IsEmpty, result.Data, result.Error, result.Code, (ApiErrorSource)result.ErrorSource,
        (ApiErrorKind)result.ErrorKind, ToCoreException(result.Exception), DiagnosticCode(result.DiagnosticCode), result.DiagnosticArgs);

    private static OperationStepResult ToCore(BackendStep step) => new(
        step.Name, (OperationStepState)step.State, step.Failure is { } failure
            ? new((ApiErrorKind)failure.Kind, failure.Code, (ApiErrorSource)failure.Source, failure.Message)
            : null)
    {
        ResourceId = step.ResourceId,
        RequiresRestart = step.RequiresRestart,
        RestartReasons = Array.AsReadOnly(step.RestartReasons.Select(reason => (RestartReason)reason).ToArray())
    };

    internal static Task<BackendResult<T>> MapAsync<T>(Func<Task<ApiResponse<T>>> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        MapAsync(call, FromCore, caller, file);

    internal static Task<BackendResult> MapAsync(Func<Task<ApiResponse>> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        MapAsync(call, FromCore, caller, file);

    internal static Task<TOutput> MapAsync<TInput, TOutput>(Func<Task<TInput>> call, Func<TInput, TOutput> map,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        MapResultAsync(RunAsync(call, caller, file), map);

    private static async Task<TOutput> MapResultAsync<TInput, TOutput>(Task<TInput> task, Func<TInput, TOutput> map) =>
        map(await task.ConfigureAwait(false));

    internal static BackendResult<T> Map<T>(Func<ApiResponse<T>> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") => Run(call, caller, file).FromCore();

    internal static BackendResult Map(Func<ApiResponse> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") => Run(call, caller, file).FromCore();

    internal static Task<T> RunAsync<T>(Func<Task<T>> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        AwaitCoreAsync(Run(call, caller, file));

    private static async Task<T> AwaitCoreAsync<T>(Task<T> task)
    {
        try { return await task.ConfigureAwait(false); }
        catch (CoreOperationException exception) { throw FromCore(exception); }
    }

    internal static Task RunAsync(Func<Task> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "") =>
        AwaitCoreAsync(Run(call, caller, file));

    private static async Task AwaitCoreAsync(Task task)
    {
        try { await task.ConfigureAwait(false); }
        catch (CoreOperationException exception) { throw FromCore(exception); }
    }

    internal static T Run<T>(Func<T> call,
        [CallerMemberName] string caller = "", [CallerFilePath] string file = "")
    {
        // Capture the caller before the delegate starts. Async continuations inherit this context.
        using var entry = DiagnosticScope.Context(caller, file);
        try { return call(); }
        catch (CoreOperationException exception) { throw FromCore(exception); }
    }
}
