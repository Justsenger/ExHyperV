using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IVmLifecycleBackend
{
    Task<VmCreationResult> CreateVirtualMachineAsync(
        VmCreationParameters p,
        System.IProgress<VmCreationProgress>? progress, CancellationToken cancellationToken);
    string? GetCreationError(VmCreationParameters p);
    Task<BackendResult<VmCreationOptions>> GetCreationOptionsAsync();
    bool SupportsGeneration1 { get; }
    Task<VmDeletionResult> DeleteVmAsync(string vmName, Guid vmId, System.Action? onUnregistered);
    Task<BackendResult<VmDeleteService.PurgePreview>> PreviewPurgeAsync(Guid vmId);
    Task<VmDeletionResult> PurgeVmAsync(string vmName, Guid vmId, System.Action? onUnregistered);
    string? GetResolutionError(int resolutionType, int width, int height);
    Task<BackendResult> SetResolutionAsync(Guid vmId, int resolutionType, int width, int height);
    Task<BackendResult> RenameVmAsync(Guid vmId, string newName);
    Task<Guid> CreateGroupAsync(string name, VmGroupKind kind, Guid? parentId);
    Task DeleteGroupAsync(Guid id);
    Task<VmGroupMoveResult> MoveGroupMembersAsync(IReadOnlyList<VmGroupMove> moves, Guid? targetId);
    Task<VmGroupSnapshot> ReadGroupsAsync();
    Task RenameGroupAsync(Guid id, string name);
    Task<BackendResult> SetMetadataAsync(Guid vmId, string key, string value);
    IVmPowerOperationSession CreatePowerSession(Guid vmId, VmPowerAction action, string? displayName = null);
    Task<BackendResult> ExecuteControlActionAsync(Guid vmId, VmPowerAction action);
    Task<BackendResult> SetBatteryEnabledAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetHibernationEnabledAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetTurnOffOnGuestRestartAsync(Guid vmId, bool enabled);
    VmWorkspaceConditionsSnapshot EvaluateConditions(VmWorkspaceConditionInput input);
    Task<BackendResult<VmWorkspaceConditionsSnapshot>> GetConditionsSnapshotAsync(Guid vmId, CancellationToken cancellationToken = default);
    Task<VmImportPreparation> PrepareImportPreviewsAsync(string sourcePath, VmImportArchiveOptions archiveOptions,
        VmImportPlacementMode placementMode, IProgress<(int Current, int Total)>? progress = null, CancellationToken cancellationToken = default);
    Task<WindowsInstallMediaProbe> ProbeWindowsInstallationMediaAsync(
        string isoPath,
        int generation,
        CancellationToken cancellationToken = default);
    bool IsValidAdministratorName(Guid vmId, string computerName, string administrator);
    Task<WindowsInstallStatus> StartInstallAsync(
        VmCreationResult creation,
        string isoPath,
        int generation,
        int imageIndex,
        string language,
        string computerName,
        string administrator,
        string? password,
        bool autoLogon,
        bool labConfig,
        bool bypassNro,
        CancellationToken cancellationToken = default);
    WindowsInstallStatus? GetInstallStatus(Guid vmId);
    Task<WindowsInstallStatus> RecoverInstallAsync(Guid vmId);
    Task<WindowsInstallStatus> RetryInstallCleanupAsync(Guid vmId);
    Task<WindowsInstallStatus> ExitInstallAsync(Guid vmId);
}
