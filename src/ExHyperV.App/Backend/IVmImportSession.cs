using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal sealed record VmImportPreparation(BackendResult Result, IVmImportBatch? Batch);

internal interface IVmImportBatch : IAsyncDisposable
{
    IReadOnlyList<IVmImportSession> VirtualMachines { get; }
    VmImportCleanupState CleanupState { get; }
    IReadOnlyList<string> RetainedPaths { get; }
    string? CleanupError { get; }

    Task<BackendResult> PrepareAsync(CancellationToken cancellationToken = default);
}

internal interface IVmImportSession : IAsyncDisposable
{
    VmImportPreview Preview { get; }
    VmImportCleanupState CleanupState { get; }
    IReadOnlyList<string> RetainedPaths { get; }
    string? CleanupError { get; }

    Task<VmImportOutcome> ImportAsync(VmImportOptions options, IProgress<int>? progress = null, CancellationToken cancellationToken = default);
}

internal sealed record VmImportOutcome(
    bool Success,
    Guid? VmId,
    bool IsRealized,
    bool OperationStateUnknown,
    VmImportCleanupState CleanupState,
    IReadOnlyList<string> RetainedPaths,
    string? Error,
    string? CleanupError,
    VmImportArchiveFailure? ArchiveFailure,
    BackendFailure? Failure,
    BackendFailure? CleanupFailure);
