using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend.Local;

internal sealed class LocalVmSettingsBackend : IVmSettingsBackend
{
    public Task<BackendResult<IReadOnlyList<VmGpuAssignment>>> GetVmGpuAssignmentsAsync(IVmQueryScope scope, Guid vmId) =>
        BackendMapping.MapAsync(() => ((LocalVmQueryScope)scope).Gpu.GetVmGpuAssignmentsAsync(vmId));

    public Task<BackendResult<bool>> CheckVmForGpuAsync(IVmQueryScope scope, Guid vmId) =>
        BackendMapping.MapAsync(() => ((LocalVmQueryScope)scope).Gpu.CheckVmForGpuAsync(vmId));

    public Task<BackendResult> RemoveGpuPartitionAsync(IVmQueryScope scope, Guid vmId, VmGpuAssignment assignment) =>
        BackendMapping.MapAsync(() => ((LocalVmQueryScope)scope).Gpu.RemoveGpuPartitionAsync(vmId, assignment));

    public IGpuDeploymentSession CreateGpuDeploymentSession(Guid vmId, string vmName, IReadOnlyList<HostGpuInfo> gpus,
        IVmQueryScope scope, GpuDeploymentMode mode, IReadOnlyList<GpuQuotaItem>? requestedQuotas = null)
    {
        var localScope = (LocalVmQueryScope)scope;
        var session = new GpuDeploymentSession(vmId, vmName, gpus, localScope.Gpu, localScope.Query, mode);
        if (requestedQuotas is { Count: > 0 })
            session.SetRequestedGpuQuotas(requestedQuotas);
        return new LocalGpuDeploymentSession(session);
    }

    public Task<CpuAffinityService.StartupApplyStatus> ApplySavedAffinityAfterStartAsync(
        Guid vmId,
        CancellationToken cancellationToken = default) =>
        BackendMapping.RunAsync(() => CpuAffinityService.ApplySavedAffinityAfterStartAsync(vmId, cancellationToken));

    public Task<BackendResult<CpuAffinityService.AffinityState>> ReadCpuAffinityAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => CpuAffinityService.ReadStateAsync(vmId));

    public Task<CpuAffinitySaveOutcome> SaveCpuAffinityAsync(Guid vmId, List<int> coreIndices) =>
        BackendMapping.MapAsync(() => CpuAffinityService.SaveAsync(vmId, coreIndices), BackendMapping.FromCore);

    public IPcieAssignmentSession CreatePcieAssignmentSession(
        PcieDeviceInfo device,
        IEnumerable<PcieDeviceInfo> devices,
        PcieAssignmentTarget target) =>
        BackendMapping.Run(() => new LocalPcieAssignmentSession(new PcieAssignmentSession(device, devices, target)));

    public IVmPcieChangeSession CreateVmPcieChangeSession(VmPcieChangeKind kind, Guid vmId, bool emulationEnabled,
        ushort topology, VmPcieDeviceSetting? device = null, VmPcieGuestMode deviceMode = VmPcieGuestMode.Paravirtualized) =>
        BackendMapping.Run(() => new LocalVmPcieChangeSession(new VmPcieChangeSession(kind, vmId, emulationEnabled, topology, device, deviceMode)));

    public Task<BackendResult<List<BootOrderItem>>> GetBootOrderAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmBootService.GetBootOrderAsync(vmId));

    public VmModificationCondition GetBootOrderModificationCondition(int generation, VmState state) =>
        BackendMapping.Run(() => VmBootService.GetBootOrderModificationCondition(generation, state));

    public Task<BackendResult> SetBootNumLockAsync(Guid vmId, bool enable) =>
        BackendMapping.MapAsync(() => VmBootService.SetBootNumLockAsync(vmId, enable));

    public Task<BackendResult> SetBootOrderAsync(Guid vmId, List<BootOrderItem> items) =>
        BackendMapping.MapAsync(() => VmBootService.SetBootOrderAsync(vmId, items));

    public Task<BackendResult> ApplySnapshotAsync(CheckpointNode node, Guid vmId, IEnumerable<CheckpointNode>? nodes = null) =>
        BackendMapping.MapAsync(() => VmCheckpointService.ApplySnapshotAsync(node, vmId, nodes));

    public bool CanCreateSnapshot(bool checkpointsEnabled, IEnumerable<CheckpointNode>? nodes) =>
        BackendMapping.Run(() => VmCheckpointService.CanCreateSnapshot(checkpointsEnabled, nodes));

    public bool CanMergeHistoricalNode(CheckpointNode? node, IEnumerable<CheckpointNode>? nodes) =>
        BackendMapping.Run(() => VmCheckpointService.CanMergeHistoricalNode(node, nodes));

    public bool CanMutateHistoricalNode(CheckpointNode? node, IEnumerable<CheckpointNode>? nodes) =>
        BackendMapping.Run(() => VmCheckpointService.CanMutateHistoricalNode(node, nodes));

    public bool CanOperateHistoricalNode(CheckpointNode? node) =>
        BackendMapping.Run(() => VmCheckpointService.CanOperateHistoricalNode(node));

    public Task<BackendResult> CreateSnapshotAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmCheckpointService.CreateSnapshotAsync(vmId));

    public Task<BackendResult> DeleteSnapshotAsync(Guid vmId, CheckpointNode node) =>
        BackendMapping.MapAsync(() => VmCheckpointService.DeleteSnapshotAsync(vmId, node));

    public Task<BackendResult> DismountHistoricalDiskAsync(Guid vmId, CheckpointNode node) =>
        BackendMapping.MapAsync(() => VmCheckpointService.DismountHistoricalDiskAsync(vmId, node));

    public Task<BackendResult<List<CheckpointNode>>> GetCheckpointNodesAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmCheckpointService.GetCheckpointNodesAsync(vmId));

    public Task<BackendResult<bool>> GetCheckpointsEnabledAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmCheckpointService.GetCheckpointsEnabledAsync(vmId));

    public Task<BackendResult> MergeSnapshotAsync(Guid vmId, CheckpointNode node) =>
        BackendMapping.MapAsync(() => VmCheckpointService.MergeSnapshotAsync(vmId, node));

    public Task<BackendResult> RenameSnapshotAsync(Guid vmId, CheckpointNode node, string newName) =>
        BackendMapping.MapAsync(() => VmCheckpointService.RenameSnapshotAsync(vmId, node, newName));

    public Task<BackendResult> SetCheckpointsEnabledAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmCheckpointService.SetCheckpointsEnabledAsync(vmId, enabled));

    public Task<BackendResult<VmConfigurationState>> ReadConfigurationStateAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmConfigurationState.ReadAsync(vmId));

    public VmModificationCondition GetConsoleSupportModificationCondition(int generation, VmState state, bool shielded = false) =>
        BackendMapping.Run(() => VmConsoleSupportService.GetModificationCondition(generation, state, shielded));

    public Task<BackendResult> SetConsoleSupportAsync(Guid vmId, bool enable) =>
        BackendMapping.MapAsync(() => VmConsoleSupportService.SetConsoleSupportAsync(vmId, enable));

    public Task<BackendResult> SetEnhancedFeaturesAsync(Guid vmId, bool clipboard, bool audioOutput, bool audioInput) =>
        BackendMapping.MapAsync(() => VmConsoleSupportService.SetEnhancedFeaturesAsync(vmId, clipboard, audioOutput, audioInput));

    public Task<BackendResult> SetLockOnDisconnectAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmConsoleSupportService.SetLockOnDisconnectAsync(vmId, enabled));

    public Task<BackendResult<LinuxGpuPvBundleInfo>> InspectLinuxGpuPvBundleAsync(
        string bundlePath,
        CancellationToken cancellationToken = default) =>
        BackendMapping.MapAsync(() => VmGpuService.InspectLinuxGpuPvBundleAsync(bundlePath, cancellationToken));

    public VmModificationCondition GetMemoryModificationCondition(
        VmMemorySettings settings,
        string propertyName,
        VmState state,
        string? vmVersion,
        int generation = 2,
        bool? isIntelHost = null) =>
        BackendMapping.Run(() => VmMemoryService.GetModificationCondition(settings, propertyName, state, vmVersion, generation, isIntelHost));

    public Task<BackendResult<VmSettingsSnapshot<VmMemorySettings>>> GetVmMemorySettingsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmMemoryService.GetVmMemorySettingsAsync(vmId));

    public Task<BackendResult> SetVmMemorySettingsAsync(
        Guid vmId,
        VmMemorySettings newSettings,
        IReadOnlyCollection<string> changedProperties) =>
        BackendMapping.MapAsync(() => VmMemoryService.SetVmMemorySettingsAsync(vmId, newSettings, changedProperties));

    public Task<BackendResult<MmioCheckResultType>> CheckMmioSpaceAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmMmioService.CheckMmioSpaceAsync(vmId));

    public VmModificationCondition GetMmioModificationCondition(VmState state) =>
        BackendMapping.Run(() => VmMmioService.GetModificationCondition(state));

    public Task<BackendResult<VmMmioSettings>> GetMmioSettingsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmMmioService.GetSettingsAsync(vmId));

    public Task<BackendResult> SetMmioSettingAsync(Guid vmId, VmMmioSettings settings, string propertyName) =>
        BackendMapping.MapAsync(() => VmMmioService.SetSettingAsync(vmId, settings, propertyName));

    public Task<BackendResult> UpdateMmioSpaceAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmMmioService.UpdateMmioSpaceAsync(vmId));

    public Task<NetworkAdapterCreationOutcome> AddNetworkAdapterAsync(
        Guid vmId,
        Guid? switchId,
        bool isConnected = true,
        string? staticMacAddress = null,
        bool isLegacy = false) =>
        BackendMapping.MapAsync(() => VmNetworkService.AddNetworkAdapterAsync(vmId, switchId, isConnected, staticMacAddress, isLegacy),
            BackendMapping.FromCore);

    public Task<BackendResult> ApplyBandwidthSettingsAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) =>
        BackendMapping.MapAsync(() => VmNetworkService.ApplyBandwidthSettingsAsync(vmId, adapter, changedProperties));

    public Task<NetworkSettingsOutcome> ApplySecurityAndOffloadSettingsWithResultAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) =>
        BackendMapping.MapAsync(() => VmNetworkService.ApplySecurityAndOffloadSettingsWithResultAsync(vmId, adapter, changedProperties),
            BackendMapping.FromCore);

    public Task<BackendResult> ApplyVlanSettingsAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties) =>
        BackendMapping.MapAsync(() => VmNetworkService.ApplyVlanSettingsAsync(vmId, adapter, changedProperties));

    public Task<BackendResult> FillDynamicIpsAsync(Guid vmId, IEnumerable<VmNetworkAdapter> adapters) =>
        BackendMapping.MapAsync(() => VmNetworkService.FillDynamicIpsAsync(vmId, adapters));

    public VmModificationCondition GetAddAdapterModificationCondition(
        int generation,
        bool isLegacy,
        bool hasStaticMac,
        VmState state) =>
        BackendMapping.Run(() => VmNetworkService.GetAddAdapterModificationCondition(generation, isLegacy, hasStaticMac, state));

    public VmModificationCondition GetFeatureModificationCondition(bool isLegacy, string propertyName, VmState state) =>
        BackendMapping.Run(() => VmNetworkService.GetFeatureModificationCondition(isLegacy, propertyName, state));

    public VmModificationCondition GetMacModificationCondition(VmState state) =>
        BackendMapping.Run(() => VmNetworkService.GetMacModificationCondition(state));

    public Task<BackendResult<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmNetworkService.GetNetworkAdaptersAsync(vmId));

    public Task<BackendResult<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId, bool includeDynamicIps) =>
        BackendMapping.MapAsync(() => VmNetworkService.GetNetworkAdaptersAsync(vmId, includeDynamicIps));

    public VmModificationCondition GetRemoveAdapterModificationCondition(int generation, bool isLegacy, VmState state) =>
        BackendMapping.Run(() => VmNetworkService.GetRemoveAdapterModificationCondition(generation, isLegacy, state));

    public Task<BackendResult> RemoveNetworkAdapterAsync(Guid vmId, VmNetworkAdapter adapter) =>
        BackendMapping.MapAsync(() => VmNetworkService.RemoveNetworkAdapterAsync(vmId, adapter));

    public Task<BackendResult> SetMacAddressAsync(Guid vmId, VmNetworkAdapter adapter, string newMac) =>
        BackendMapping.MapAsync(() => VmNetworkService.SetMacAddressAsync(vmId, adapter, newMac));

    public Task<BackendResult> UpdateConnectionAsync(Guid vmId, VmNetworkAdapter adapter, Guid? switchId) =>
        BackendMapping.MapAsync(() => VmNetworkService.UpdateConnectionAsync(vmId, adapter, switchId));

    public Task<BackendResult<VmPcieSettings>> GetPcieSettingsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmPcieService.GetSettingsAsync(vmId));

    public Task<BackendResult> SetBootPciExpressAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmPcieService.SetBootPciExpressAsync(vmId, enabled));

    public Task<BackendResult<VmProcessorService.HostCapabilities>> GetHostCapabilitiesAsync() =>
        BackendMapping.MapAsync(() => VmProcessorService.GetHostCapabilitiesAsync());

    public Task<int?> GetHostMaxVirtualCpuCountAsync(Guid vmId) =>
        BackendMapping.RunAsync(() => VmProcessorService.GetHostMaxVirtualCpuCountAsync(vmId));

    public VmModificationCondition GetProcessorModificationCondition(
        VmProcessorSettings settings,
        string propertyName,
        VmState state,
        VmProcessorService.HostCapabilities host,
        string? vmVersion) =>
        BackendMapping.Run(() => VmProcessorService.GetModificationCondition(settings, propertyName, state, host, vmVersion));

    public Task<BackendResult<VmSettingsSnapshot<VmProcessorSettings>>> GetVmProcessorAsync(
        Guid vmId,
        bool includePreviewSettings) =>
        BackendMapping.MapAsync(() => VmProcessorService.GetVmProcessorAsync(vmId, includePreviewSettings));

    public Task<BackendResult> SetVmProcessorAsync(
        Guid vmId,
        VmProcessorSettings newSettings,
        IReadOnlyCollection<string> changedProperties) =>
        BackendMapping.MapAsync(() => VmProcessorService.SetVmProcessorAsync(vmId, newSettings, changedProperties));

    public Task<BackendResult> ExportLocalGuardianAsync(Guid vmId, string path) =>
        BackendMapping.MapAsync(() => VmSecurityService.ExportLocalGuardianAsync(vmId, path));

    public Task<BackendResult<IReadOnlyList<VmSecurityService.SecureBootTemplate>>> GetSecureBootTemplatesAsync() =>
        BackendMapping.MapAsync(() => VmSecurityService.GetSecureBootTemplatesAsync());

    public Task<BackendResult<VmSecurityInfo>> GetSecuritySettingsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmSecurityService.GetSecuritySettingsAsync(vmId));

    public Task<BackendResult<VmVtpmInfo>> GetVtpmStateAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmSecurityService.GetVtpmStateAsync(vmId));

    public Task<BackendResult> GrantHostAccessAsync(
        Guid vmId,
        string path,
        string? password = null,
        string? metadataPath = null) =>
        BackendMapping.MapAsync(() => VmSecurityService.GrantHostAccessAsync(vmId, path, password, metadataPath));

    public Task<BackendResult> ReissueLocalKeyProtectorAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmSecurityService.ReissueLocalKeyProtectorAsync(vmId));

    public Task<BackendResult> RestorePreviousKeyProtectorAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmSecurityService.RestorePreviousKeyProtectorAsync(vmId));

    public Task<BackendResult> RevokeHostAccessAsync(Guid vmId, string signingThumbprint, string encryptionThumbprint) =>
        BackendMapping.MapAsync(() => VmSecurityService.RevokeHostAccessAsync(vmId, signingThumbprint, encryptionThumbprint));

    public Task<BackendResult> SetEncryptionAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetEncryptionAsync(vmId, enabled));

    public Task<BackendResult> SetSecureBootAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetSecureBootAsync(vmId, enabled));

    public Task<BackendResult> SetSecureBootTemplateAsync(Guid vmId, Guid templateId) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetSecureBootTemplateAsync(vmId, templateId));

    public Task<BackendResult> SetShieldingAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetShieldingAsync(vmId, enabled));

    public Task<BackendResult> SetTpmAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetTpmAsync(vmId, enabled));

    public Task<BackendResult> SetVtpmPolicyAsync(Guid vmId, VtpmPolicy policy, bool enabled) =>
        BackendMapping.MapAsync(() => VmSecurityService.SetVtpmPolicyAsync(vmId, policy, enabled));

    public string? GetPipePathError(string? pipePath) =>
        BackendMapping.Run(() => VmSerialPortService.GetPipePathError(pipePath));

    public VmModificationCondition GetSerialPortModificationCondition(VmState state) =>
        BackendMapping.Run(() => VmSerialPortService.GetModificationCondition(state));

    public Task<BackendResult<List<VmSerialPort>>> GetSerialPortsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmSerialPortService.GetSerialPortsAsync(vmId));

    public string NormalizePipePath(string? input) =>
        BackendMapping.Run(() => VmSerialPortService.NormalizePipePath(input));

    public Task<BackendResult> SetDebuggerModeAsync(Guid vmId, int portNumber, bool enabled) =>
        BackendMapping.MapAsync(() => VmSerialPortService.SetDebuggerModeAsync(vmId, portNumber, enabled));

    public Task<BackendResult> SetPipePathAsync(Guid vmId, int portNumber, string? pipePath) =>
        BackendMapping.MapAsync(() => VmSerialPortService.SetPipePathAsync(vmId, portNumber, pipePath));

    public Task<BackendResult> SetPortSettingsAsync(Guid vmId, int portNumber, string? pipePath, bool? debuggerMode) =>
        BackendMapping.MapAsync(() => VmSerialPortService.SetPortSettingsAsync(vmId, portNumber, pipePath, debuggerMode));

    public Task<BackendResult<VmStorageSlot>> AddDriveAsync(Guid vmId, VmStorageAddRequest request) =>
        BackendMapping.MapAsync(() => VmStorageService.AddDriveAsync(vmId, request));

    public Task<BackendResult> CompactDiskAsync(Guid vmId, VmStorageAttachment drive) =>
        BackendMapping.MapAsync(() => VmStorageService.CompactDiskAsync(vmId, drive));

    public Task<BackendResult> ConvertVirtualDiskTypeAsync(Guid vmId, VmStorageAttachment drive, string targetVhdType) =>
        BackendMapping.MapAsync(() => VmStorageService.ConvertVirtualDiskTypeAsync(vmId, drive, targetVhdType));

    public Task<BackendResult> DeleteAttachedMediaFileAsync(Guid vmId, VmStorageAttachment drive) =>
        BackendMapping.MapAsync(() => VmStorageService.DeleteAttachedMediaFileAsync(vmId, drive));

    public Task<BackendResult> ExportDifferencingDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string destinationPath,
        System.IProgress<(int StepIndex, int Percent, string Message)>? progress = null) =>
        BackendMapping.MapAsync(() => VmStorageService.ExportDifferencingDiskAsync(vmId, drive, destinationPath, progress));

    public string? GetAddSlotError(
        int generation,
        bool isRunning,
        VmStorageAddRequest request,
        IEnumerable<VmStorageAttachment> items) =>
        BackendMapping.Run(() => VmStorageService.GetAddSlotError(generation, isRunning, request, items));

    public IReadOnlyList<int> GetAvailableLocations(string type, int number, IEnumerable<VmStorageAttachment> items) =>
        BackendMapping.Run(() => VmStorageService.GetAvailableLocations(type, number, items));

    public VmStorageSlotPlan GetBestSlot(
        int generation,
        bool isRunning,
        string driveType,
        IEnumerable<VmStorageAttachment> items) =>
        BackendMapping.Run(() => VmStorageService.GetBestSlot(generation, isRunning, driveType, items));

    public IReadOnlyList<int> GetControllerNumbers(string type) =>
        BackendMapping.Run(() => VmStorageService.GetControllerNumbers(type));

    public IReadOnlyList<string> GetControllerTypes(int generation, bool isRunning, string driveType) =>
        BackendMapping.Run(() => VmStorageService.GetControllerTypes(generation, isRunning, driveType));

    public VmModificationCondition GetMediaModificationCondition(VmStorageAttachment item, VmState state) =>
        BackendMapping.Run(() => VmStorageService.GetMediaModificationCondition(item, state));

    public Task<BackendResult<IReadOnlyList<VmPassthroughCandidate>>> GetPassthroughCandidatesAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmStorageService.GetPassthroughCandidatesAsync(vmId));

    public VmModificationCondition GetRemovalCondition(VmStorageAttachment item, VmState state) =>
        BackendMapping.Run(() => VmStorageService.GetRemovalCondition(item, state));

    public Task<BackendResult<List<VmStorageAttachment>>> GetVmStorageItemsAsync(Guid vmId) =>
        BackendMapping.MapAsync(() => VmStorageService.GetVmStorageItemsAsync(vmId));

    public Task<BackendResult<VmDiskChainInspection>> InspectDifferencingChainAsync(
        string diskPath,
        string? overrideParentPath = null,
        bool ignoreParentIdMismatch = false) =>
        BackendMapping.MapAsync(() => VmStorageService.InspectDifferencingChainAsync(diskPath, overrideParentPath, ignoreParentIdMismatch));

    public Task<BackendResult<VmDiskInspection>> InspectDiskAsync(Guid vmId, VmStorageAttachment drive) =>
        BackendMapping.MapAsync(() => VmStorageService.InspectDiskAsync(vmId, drive));

    public Task<BackendResult<VmResizeSafety>> InspectResizeSafetyAsync(Guid vmId, VmStorageAttachment drive) =>
        BackendMapping.MapAsync(() => VmStorageService.InspectResizeSafetyAsync(vmId, drive));

    public Task<BackendResult> MergeDifferencingDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string targetAncestorPath,
        System.IProgress<(int StepIndex, int Percent, string Message)>? progress = null) =>
        BackendMapping.MapAsync(() => VmStorageService.MergeDifferencingDiskAsync(vmId, drive, targetAncestorPath, progress));

    public Task<BackendResult> ModifyDriveSlotAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string targetControllerType,
        int targetControllerNumber,
        int targetControllerLocation) =>
        BackendMapping.MapAsync(() => VmStorageService.ModifyDriveSlotAsync(vmId, drive, targetControllerType, targetControllerNumber, targetControllerLocation));

    public Task<BackendResult> ModifyDvdDrivePathAsync(Guid vmId, VmStorageAttachment drive, string newIsoPath) =>
        BackendMapping.MapAsync(() => VmStorageService.ModifyDvdDrivePathAsync(vmId, drive, newIsoPath));

    public Task<BackendResult> ModifyHardDrivePathAsync(Guid vmId, VmStorageAttachment drive, string newPath) =>
        BackendMapping.MapAsync(() => VmStorageService.ModifyHardDrivePathAsync(vmId, drive, newPath));

    public VmStorageAddPreparation PrepareAddRequest(
        VmStorageAddRequest request,
        int generation,
        bool isRunning,
        IEnumerable<VmStorageAttachment> items) =>
        BackendMapping.Run(() => VmStorageService.PrepareAddRequest(request, generation, isRunning, items));

    public Task<BackendResult> ReconnectParentDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string newParentPath,
        bool ignoreIdMismatch) =>
        BackendMapping.MapAsync(() => VmStorageService.ReconnectParentDiskAsync(vmId, drive, newParentPath, ignoreIdMismatch));

    public Task<BackendResult> RemoveDriveAsync(Guid vmId, VmStorageAttachment drive) =>
        BackendMapping.MapAsync(() => VmStorageService.RemoveDriveAsync(vmId, drive));

    public Task<BackendResult> ResizeVirtualDiskAsync(Guid vmId, VmStorageAttachment drive, long newSizeGiB) =>
        BackendMapping.MapAsync(() => VmStorageService.ResizeVirtualDiskAsync(vmId, drive, newSizeGiB));

    public Task<BackendResult> SetFullScsiCommandSetEnabledAsync(Guid vmId, bool enabled) =>
        BackendMapping.MapAsync(() => VmStorageService.SetFullScsiCommandSetEnabledAsync(vmId, enabled));

    public Task<BackendResult> UpgradeVhdToVhdxAsync(
        Guid vmId,
        VmStorageAttachment drive,
        System.IProgress<int>? progress = null) =>
        BackendMapping.MapAsync(() => VmStorageService.UpgradeVhdToVhdxAsync(vmId, drive, progress));
}
