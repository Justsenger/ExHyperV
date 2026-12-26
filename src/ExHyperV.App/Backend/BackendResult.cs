using System.Diagnostics.CodeAnalysis;
using ExHyperV.App.Backend.Local;

namespace ExHyperV.App.Backend;

internal enum BackendErrorKind
{
    None,
    Unspecified,
    InvalidArgument,
    AmbiguousTarget,
    NotFound,
    Conflict,
    InvalidState,
    AccessDenied,
    Unsupported,
    CleanupRequired,
    OperationFailed,
    Cancelled,
    OutcomeUnknown
}

internal enum BackendErrorSource
{
    None,
    Wmi,
    Win32,
    Hcs,
    Com
}

internal enum BackendStepState { NotStarted, Succeeded, Failed, OutcomeUnknown }

internal enum BackendRestartReason { PackageRegistration, WindowsFeatureChange, BootConfiguration }

internal static class BackendDiagnosticCodes
{
    internal const string AccessDenied = "AccessDenied";
    internal const string NotFound = "NotFound";
    internal const string VmmsUnavailableOrShuttingDown = "VmmsUnavailableOrShuttingDown";
    internal const string GuardianMetadataRequired = "GuardianMetadataRequired";
}

internal sealed record BackendFailure(BackendErrorKind Kind, int Code, BackendErrorSource Source, string Message)
{
    internal static bool IsUnsupported(ExHyperV.Services.HyperVCheckResult? issue) => BackendMapping.IsUnsupported(issue);
}

internal sealed record BackendStep(
    string Name,
    BackendStepState State,
    BackendFailure? Failure,
    string? ResourceId,
    bool RequiresRestart,
    IReadOnlyList<BackendRestartReason> RestartReasons);

internal class BackendResult
{
    internal bool Success { get; init; }
    internal string Error { get; init; } = string.Empty;
    internal int Code { get; init; }
    internal BackendErrorSource ErrorSource { get; init; }
    internal BackendErrorKind ErrorKind { get; init; }
    internal Exception? Exception { get; init; }
    internal string? DiagnosticCode { get; init; }
    internal IReadOnlyList<string> DiagnosticArgs { get; init; } = [];
    internal IReadOnlyList<BackendStep> Steps { get; init; } = [];
    internal bool RequiresRestart { get; init; }
    internal IReadOnlyList<BackendRestartReason> RestartReasons { get; init; } = [];

    internal static BackendResult Ok() => new() { Success = true };

    internal static BackendResult Fail(string error, int code = -1, BackendErrorSource source = BackendErrorSource.None,
        Exception? exception = null, BackendErrorKind kind = BackendErrorKind.Unspecified) =>
        BackendMapping.CreateFailure(error, code, source, exception, kind);

    internal static BackendResult FromFailure<T>(BackendResult<T> failure) =>
        BackendMapping.CopyFailure(failure);
}

internal sealed class BackendResult<T> : BackendResult
{
    internal bool IsEmpty { get; init; }
    internal T? Data { get; init; }

    [MemberNotNullWhen(true, nameof(Data))]
    internal bool HasData => Success && !IsEmpty && Data is not null;

    internal static BackendResult<T> Ok(T? data) => new() { Success = true, IsEmpty = data is null, Data = data };
}

internal sealed class BackendOperationException(BackendResult result)
    : InvalidOperationException(result.Error, result.Exception)
{
    internal BackendResult Result { get; } = result;
}
