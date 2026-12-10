using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmImportBatch(VmImportBatchSession batch) : IVmImportBatch
{
    public IReadOnlyList<IVmImportSession> VirtualMachines { get; } =
        Array.AsReadOnly(batch.VirtualMachines.Select(session => new LocalVmImportSession(session)).ToArray());

    public VmImportCleanupState CleanupState => batch.CleanupState;
    public IReadOnlyList<string> RetainedPaths => batch.RetainedPaths;
    public string? CleanupError => batch.CleanupError;

    public Task<BackendResult> PrepareAsync(CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => VmImportService.PrepareBatchImportAsync(batch, cancellationToken));

    public ValueTask DisposeAsync() => batch.DisposeAsync();
}

internal sealed class LocalVmImportSession(VmImportSession session) : IVmImportSession
{
    public VmImportPreview Preview => session.Preview;
    public VmImportCleanupState CleanupState => session.CleanupState;
    public IReadOnlyList<string> RetainedPaths => session.RetainedPaths;
    public string? CleanupError => session.CleanupError;

    public Task<VmImportOutcome> ImportAsync(VmImportOptions options, IProgress<int>? progress = null,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => VmImportService.ImportAsync(session, options, progress, cancellationToken), BackendMapping.FromCore);

    public ValueTask DisposeAsync() => session.DisposeAsync();
}
