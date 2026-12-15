namespace ExHyperV.Extensions;

internal enum GpuCountersOutcome
{
    None,
    Completed,
    Skipped,
    Failed,
    Unknown,
    Blocked
}

// Strictly internal handoff inside Core's mounted disk lease; never populated from external/Web paths.
internal sealed record GpuCountersRequest(
    string OperationId,
    Guid VmId,
    string Action = "apply",
    string? GuestVolumeRoot = null);

internal sealed record GpuCountersExecutionResult(
    GpuCountersOutcome Outcome,
    string Authorization,
    int GuestBuild = 0,
    string GuestArch = "",
    bool Installed = false,
    bool OriginalBackedUp = false,
    string? DiagnosticId = null,
    string? Message = null);
