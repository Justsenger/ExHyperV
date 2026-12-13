using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmLifecycleBackend : IVmLifecycleBackend
{
    public WindowsInstallStatus? GetInstallStatus(Guid vmId) =>
        BackendMapping.Run(() => WindowsUnattendedInstallService.GetStatus(vmId));

    public Task<WindowsInstallStatus> RecoverInstallAsync(Guid vmId) =>
        BackendMapping.RunAsync(() => WindowsUnattendedInstallService.AttachOrRecoverAsync(vmId));

    public Task<WindowsInstallStatus> RetryInstallCleanupAsync(Guid vmId) =>
        BackendMapping.RunAsync(() => WindowsUnattendedInstallService.RetryCleanupAsync(vmId));

    public Task<WindowsInstallStatus> ExitInstallAsync(Guid vmId) =>
        BackendMapping.RunAsync(() => WindowsUnattendedInstallService.ExitInstallAsync(vmId));

    public Task<BackendResult<VmWorkspaceConditionsSnapshot>> GetConditionsSnapshotAsync(Guid vmId,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => VmWorkspaceService.GetConditionsSnapshotAsync(vmId, cancellationToken));

    public Task<VmImportPreparation> PrepareImportPreviewsAsync(string sourcePath, VmImportArchiveOptions archiveOptions,
        VmImportPlacementMode placementMode, IProgress<(int Current, int Total)>? progress = null, CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => VmImportService.PreparePreviewsAsync(sourcePath, archiveOptions, placementMode, progress, cancellationToken),
            result => new VmImportPreparation(result.Result.FromCore(), result.Batch is { } batch ? new LocalVmImportBatch(batch) : null));

    public Task<VmCreationResult> CreateVirtualMachineAsync(
        VmCreationParameters p,
        System.IProgress<VmCreationProgress>? progress, CancellationToken cancellationToken) =>
        BackendMapping.RunAsync(() => VmCreateService.CreateCancellableAsync(p, progress, cancellationToken));

    public string? GetCreationError(VmCreationParameters p) =>
        BackendMapping.Run(() => VmCreateService.GetCreationError(p));

    public Task<BackendResult<VmCreationOptions>> GetCreationOptionsAsync() =>
        BackendMapping.MapAsync(() => VmCreateService.GetCreationOptionsAsync());

    public bool SupportsGeneration1 =>
        VmCreateService.SupportsGeneration1;

    public Task<VmDeletionResult> DeleteVmAsync(string vmName, Guid vmId, System.Action? onUnregistered) =>
        BackendMapping.RunAsync(() => VmDeleteService.DeleteVmAsync(vmName, vmId, onUnregistered));

    public Task<BackendResult<VmDeleteService.PurgePreview>> PreviewPurgeAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmDeleteService.PreviewPurgeAsync(vmId));

    public Task<VmDeletionResult> PurgeVmAsync(string vmName, Guid vmId, System.Action? onUnregistered) =>
        BackendMapping.RunAsync(() => VmDeleteService.PurgeVmAsync(vmName, vmId, onUnregistered));

    public string? GetResolutionError(int resolutionType, int width, int height) =>
        BackendMapping.Run(() => VmDisplaySettingsService.GetResolutionError(resolutionType, width, height));

    public Task<BackendResult> SetResolutionAsync(Guid vmId, int resolutionType, int width, int height) =>
        BackendMapping.MapAsync(() => VmDisplaySettingsService.SetResolutionAsync(vmId, resolutionType, width, height));

    public Task<BackendResult> RenameVmAsync(Guid vmId, string newName) =>
        BackendMapping.MapAsync(() => VmEditService.RenameVmAsync(vmId, newName));

    public Task<Guid> CreateGroupAsync(string name, VmGroupKind kind, Guid? parentId) =>
        BackendMapping.RunAsync(() => VmGroupService.CreateAsync(name, kind, parentId));

    public Task DeleteGroupAsync(Guid id) =>
        BackendMapping.RunAsync(() => VmGroupService.DeleteAsync(id));

    public Task<VmGroupMoveResult> MoveGroupMembersAsync(IReadOnlyList<VmGroupMove> moves, Guid? targetId) =>
        BackendMapping.RunAsync(() => VmGroupService.MoveAsync(moves, targetId));

    public Task<VmGroupSnapshot> ReadGroupsAsync() =>
        BackendMapping.RunAsync(() => VmGroupService.ReadAsync());

    public Task RenameGroupAsync(Guid id, string name) =>
        BackendMapping.RunAsync(() => VmGroupService.RenameAsync(id, name));

    public Task<BackendResult> SetMetadataAsync(Guid vmId, string key, string value) =>
        BackendMapping.MapAsync(() => VmMetadataService.SetAsync(vmId, key, value));

    public IVmPowerOperationSession CreatePowerSession(Guid vmId, VmPowerAction action, string? displayName = null) =>
        BackendMapping.Run(() => new LocalVmPowerOperationSession(new VmPowerOperationSession(vmId, action, displayName)));

    public Task<BackendResult> ExecuteControlActionAsync(Guid vmId, VmPowerAction action) =>
        BackendMapping.MapAsync(() => VmPowerService.ExecuteControlActionAsync(vmId, action));

    public Task<BackendResult> SetBatteryEnabledAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmPowerService.SetBatteryEnabledAsync(vmId, enabled));

    public Task<BackendResult> SetHibernationEnabledAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmPowerService.SetHibernationEnabledAsync(vmId, enabled));

    public Task<BackendResult> SetTurnOffOnGuestRestartAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmPowerService.SetTurnOffOnGuestRestartAsync(vmId, enabled));

    public VmWorkspaceConditionsSnapshot EvaluateConditions(VmWorkspaceConditionInput input) =>
        BackendMapping.Run(() => VmWorkspaceService.EvaluateConditions(input));

    public Task<WindowsInstallMediaProbe> ProbeWindowsInstallationMediaAsync(
        string isoPath,
        int generation,
        CancellationToken cancellationToken = default) =>
        BackendMapping.RunAsync(() => WindowsInstallationMedia.ProbeAsync(isoPath, generation, cancellationToken));

    public bool IsValidAdministratorName(Guid vmId, string computerName, string administrator) =>
        BackendMapping.Run(() => WindowsUnattendedInstallService.IsValidAdministratorName(vmId, computerName, administrator));

    public Task<WindowsInstallStatus> StartInstallAsync(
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
        CancellationToken cancellationToken = default) =>
        BackendMapping.RunAsync(() => WindowsUnattendedInstallService.StartInstallAsync(creation, isoPath, generation, imageIndex, language, computerName, administrator, password, autoLogon, labConfig, bypassNro, cancellationToken));
}
