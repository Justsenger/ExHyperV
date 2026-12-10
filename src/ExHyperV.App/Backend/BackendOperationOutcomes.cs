using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal sealed record NetworkAdapterCreationOutcome(
    bool Success,
    Guid? DeviceId,
    VmNetworkAdapterCreationState AdapterState,
    VmNetworkAdapterInitializationState InitializationState,
    IReadOnlyList<Guid> RetainedDeviceIds,
    string? Error,
    string? CleanupError,
    BackendErrorKind ErrorKind);

internal sealed record NetworkSettingsOutcome(
    bool Success,
    string Message,
    bool SecurityApplied,
    bool OffloadApplied,
    BackendFailure? Failure,
    BackendStep Security,
    BackendStep Offload);

internal sealed record CpuAffinitySaveOutcome(
    CpuAffinityService.SaveStatus Status,
    bool MetadataSaved,
    string? Error,
    BackendErrorKind ErrorKind,
    int ErrorCode,
    BackendErrorSource ErrorSource,
    string? CleanupError,
    BackendErrorKind CleanupErrorKind,
    Guid? CurrentGroupId,
    Guid? RetainedGroupId,
    CpuAffinityService.PreferenceStatus SavedPreferenceStatus,
    string? SavedPreferenceIssue);

internal sealed record HostProductTypeSwitchOutcome(
    HostProductTypeSwitchState State,
    BackendResult Response,
    string TargetType,
    IReadOnlyList<string> RecoveryPaths,
    string? MountedHiveKey,
    bool ReplacementSubmitted)
{
    internal bool Success => Response.Success && State is HostProductTypeSwitchState.SubmittedAwaitingRestart or HostProductTypeSwitchState.AlreadyPending;
    internal bool RequiresRestart => ReplacementSubmitted || State == HostProductTypeSwitchState.AlreadyPending;
}

internal sealed record VmPcieChangeOutcome(bool Cancelled, BackendResult Response)
{
    internal bool Success => !Cancelled && Response.Success;
    internal string Error => Response.Error;
}
