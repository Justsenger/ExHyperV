namespace ExHyperV.Extensions;

internal enum GpuQuotaFlow
{
    Install,
    Update,
    Adjust
}

internal enum GpuQuotaOutcome
{
    None,
    Completed,
    Skipped,
    Unconfirmed,
    Failed,
    Unknown,
    Blocked
}

internal sealed record GpuQuotaTargetAdapter(
    string DeviceRef,
    string Vendor,
    string DriverVersion,
    IReadOnlyList<string> PackageNames);

internal sealed record GpuQuotaItem(
    string DeviceRef,
    string Vendor,
    int? ComputePercent,
    long? MemoryMiB,
    long? SharedMemoryMiB = null,
    int? MaxNvencSessions = null,
    string? UtilDisplayMode = null,
    int? MaxEncodeSessions = null,
    int? MaxDecodeSessions = null)
{
    internal int? EffectiveMaxEncodeSessions => MaxEncodeSessions ?? MaxNvencSessions;
}

// Strictly internal handoff inside Core's mounted disk lease; never populated from external/Web paths.
internal sealed record GpuQuotaRequest(
    string OperationId,
    Guid VmId,
    GpuQuotaFlow Flow,
    IReadOnlyList<GpuQuotaTargetAdapter> Adapters,
    IReadOnlyList<GpuQuotaItem> Quotas,
    string Action = "apply",
    string? GuestVolumeRoot = null);

internal sealed record GpuQuotaExecutionResult(
    GpuQuotaOutcome Outcome,
    string Authorization,
    bool PreviousQuotaDetected = false,
    int DeployedCount = 0,
    int RestoredCount = 0,
    bool VerifiedSha256 = false,
    string? DiagnosticId = null,
    string? Message = null);
