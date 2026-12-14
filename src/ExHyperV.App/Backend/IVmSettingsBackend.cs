using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.Backend;

internal interface IVmSettingsBackend
{
    Task<BackendResult<IReadOnlyList<VmGpuAssignment>>> GetVmGpuAssignmentsAsync(IVmQueryScope scope, Guid vmId);
    Task<BackendResult<bool>> CheckVmForGpuAsync(IVmQueryScope scope, Guid vmId);
    Task<BackendResult> RemoveGpuPartitionAsync(IVmQueryScope scope, Guid vmId, VmGpuAssignment assignment);
    IGpuDeploymentSession CreateGpuDeploymentSession(Guid vmId, string vmName, IReadOnlyList<HostGpuInfo> gpus,
        IVmQueryScope scope, GpuDeploymentMode mode, IReadOnlyList<GpuQuotaItem>? requestedQuotas = null);

    Task<CpuAffinityService.StartupApplyStatus> ApplySavedAffinityAfterStartAsync(
        Guid vmId,
        CancellationToken cancellationToken = default);
    Task<BackendResult<CpuAffinityService.AffinityState>> ReadCpuAffinityAsync(Guid vmId);
    Task<CpuAffinitySaveOutcome> SaveCpuAffinityAsync(Guid vmId, List<int> coreIndices);
    IPcieAssignmentSession CreatePcieAssignmentSession(
        PcieDeviceInfo device,
        IEnumerable<PcieDeviceInfo> devices,
        PcieAssignmentTarget target);
    IVmPcieChangeSession CreateVmPcieChangeSession(VmPcieChangeKind kind, Guid vmId, bool emulationEnabled,
        ushort topology, VmPcieDeviceSetting? device = null, VmPcieGuestMode deviceMode = VmPcieGuestMode.Paravirtualized);
    Task<BackendResult<List<BootOrderItem>>> GetBootOrderAsync(Guid vmId);
    VmModificationCondition GetBootOrderModificationCondition(int generation, VmState state);
    Task<BackendResult> SetBootNumLockAsync(Guid vmId, bool enable);
    Task<BackendResult> SetBootOrderAsync(Guid vmId, List<BootOrderItem> items);
    Task<BackendResult> ApplySnapshotAsync(CheckpointNode node, Guid vmId, IEnumerable<CheckpointNode>? nodes = null);
    bool CanCreateSnapshot(bool checkpointsEnabled, IEnumerable<CheckpointNode>? nodes);
    bool CanMergeHistoricalNode(CheckpointNode? node, IEnumerable<CheckpointNode>? nodes);
    bool CanMutateHistoricalNode(CheckpointNode? node, IEnumerable<CheckpointNode>? nodes);
    bool CanOperateHistoricalNode(CheckpointNode? node);
    Task<BackendResult> CreateSnapshotAsync(Guid vmId);
    Task<BackendResult> DeleteSnapshotAsync(Guid vmId, CheckpointNode node);
    Task<BackendResult> DismountHistoricalDiskAsync(Guid vmId, CheckpointNode node);
    Task<BackendResult<List<CheckpointNode>>> GetCheckpointNodesAsync(Guid vmId);
    Task<BackendResult<bool>> GetCheckpointsEnabledAsync(Guid vmId);
    Task<BackendResult> MergeSnapshotAsync(Guid vmId, CheckpointNode node);
    Task<BackendResult> RenameSnapshotAsync(Guid vmId, CheckpointNode node, string newName);
    Task<BackendResult> SetCheckpointsEnabledAsync(Guid vmId, bool enabled);
    Task<BackendResult<VmConfigurationState>> ReadConfigurationStateAsync(Guid vmId);
    VmModificationCondition GetConsoleSupportModificationCondition(int generation, VmState state, bool shielded = false);
    Task<BackendResult> SetConsoleSupportAsync(Guid vmId, bool enable);
    Task<BackendResult> SetEnhancedFeaturesAsync(Guid vmId, bool clipboard, bool audioOutput, bool audioInput);
    Task<BackendResult> SetLockOnDisconnectAsync(Guid vmId, bool enabled);
    Task<BackendResult<LinuxGpuPvBundleInfo>> InspectLinuxGpuPvBundleAsync(
        string bundlePath,
        CancellationToken cancellationToken = default);
    VmModificationCondition GetMemoryModificationCondition(
        VmMemorySettings settings,
        string propertyName,
        VmState state,
        string? vmVersion,
        int generation = 2,
        bool? isIntelHost = null);
    Task<BackendResult<VmSettingsSnapshot<VmMemorySettings>>> GetVmMemorySettingsAsync(Guid vmId);
    Task<BackendResult> SetVmMemorySettingsAsync(
        Guid vmId,
        VmMemorySettings newSettings,
        IReadOnlyCollection<string> changedProperties);
    Task<BackendResult<MmioCheckResultType>> CheckMmioSpaceAsync(Guid vmId);
    VmModificationCondition GetMmioModificationCondition(VmState state);
    Task<BackendResult<VmMmioSettings>> GetMmioSettingsAsync(Guid vmId);
    Task<BackendResult> SetMmioSettingAsync(Guid vmId, VmMmioSettings settings, string propertyName);
    Task<BackendResult> UpdateMmioSpaceAsync(Guid vmId);
    Task<NetworkAdapterCreationOutcome> AddNetworkAdapterAsync(
        Guid vmId,
        Guid? switchId,
        bool isConnected = true,
        string? staticMacAddress = null,
        bool isLegacy = false);
    Task<BackendResult> ApplyBandwidthSettingsAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties);
    Task<NetworkSettingsOutcome> ApplySecurityAndOffloadSettingsWithResultAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties);
    Task<BackendResult> ApplyVlanSettingsAsync(
        Guid vmId,
        VmNetworkAdapter adapter,
        IReadOnlyCollection<string> changedProperties);
    Task<BackendResult> FillDynamicIpsAsync(Guid vmId, IEnumerable<VmNetworkAdapter> adapters);
    VmModificationCondition GetAddAdapterModificationCondition(
        int generation,
        bool isLegacy,
        bool hasStaticMac,
        VmState state);
    VmModificationCondition GetFeatureModificationCondition(bool isLegacy, string propertyName, VmState state);
    VmModificationCondition GetMacModificationCondition(VmState state);
    Task<BackendResult<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId);
    Task<BackendResult<List<VmNetworkAdapter>>> GetNetworkAdaptersAsync(Guid vmId, bool includeDynamicIps);
    VmModificationCondition GetRemoveAdapterModificationCondition(int generation, bool isLegacy, VmState state);
    Task<BackendResult> RemoveNetworkAdapterAsync(Guid vmId, VmNetworkAdapter adapter);
    Task<BackendResult> SetMacAddressAsync(Guid vmId, VmNetworkAdapter adapter, string newMac);
    Task<BackendResult> UpdateConnectionAsync(Guid vmId, VmNetworkAdapter adapter, Guid? switchId);
    Task<BackendResult<VmPcieSettings>> GetPcieSettingsAsync(Guid vmId);
    Task<BackendResult> SetBootPciExpressAsync(Guid vmId, bool enabled);
    Task<BackendResult<VmProcessorService.HostCapabilities>> GetHostCapabilitiesAsync();
    Task<int?> GetHostMaxVirtualCpuCountAsync(Guid vmId);
    VmModificationCondition GetProcessorModificationCondition(
        VmProcessorSettings settings,
        string propertyName,
        VmState state,
        VmProcessorService.HostCapabilities host,
        string? vmVersion);
    Task<BackendResult<VmSettingsSnapshot<VmProcessorSettings>>> GetVmProcessorAsync(
        Guid vmId,
        bool includePreviewSettings);
    Task<BackendResult> SetVmProcessorAsync(
        Guid vmId,
        VmProcessorSettings newSettings,
        IReadOnlyCollection<string> changedProperties);
    Task<BackendResult> ExportLocalGuardianAsync(Guid vmId, string path);
    Task<BackendResult<IReadOnlyList<VmSecurityService.SecureBootTemplate>>> GetSecureBootTemplatesAsync();
    Task<BackendResult<VmSecurityInfo>> GetSecuritySettingsAsync(Guid vmId);
    Task<BackendResult<VmVtpmInfo>> GetVtpmStateAsync(Guid vmId);
    Task<BackendResult> GrantHostAccessAsync(
        Guid vmId,
        string path,
        string? password = null,
        string? metadataPath = null);
    Task<BackendResult> ReissueLocalKeyProtectorAsync(Guid vmId);
    Task<BackendResult> RestorePreviousKeyProtectorAsync(Guid vmId);
    Task<BackendResult> RevokeHostAccessAsync(Guid vmId, string signingThumbprint, string encryptionThumbprint);
    Task<BackendResult> SetEncryptionAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetSecureBootAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetSecureBootTemplateAsync(Guid vmId, Guid templateId);
    Task<BackendResult> SetShieldingAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetTpmAsync(Guid vmId, bool enabled);
    Task<BackendResult> SetVtpmPolicyAsync(Guid vmId, VtpmPolicy policy, bool enabled);
    string? GetPipePathError(string? pipePath);
    VmModificationCondition GetSerialPortModificationCondition(VmState state);
    Task<BackendResult<List<VmSerialPort>>> GetSerialPortsAsync(Guid vmId);
    string NormalizePipePath(string? input);
    Task<BackendResult> SetDebuggerModeAsync(Guid vmId, int portNumber, bool enabled);
    Task<BackendResult> SetPipePathAsync(Guid vmId, int portNumber, string? pipePath);
    Task<BackendResult> SetPortSettingsAsync(Guid vmId, int portNumber, string? pipePath, bool? debuggerMode);
    Task<BackendResult<VmStorageSlot>> AddDriveAsync(Guid vmId, VmStorageAddRequest request);
    Task<BackendResult> CompactDiskAsync(Guid vmId, VmStorageAttachment drive);
    Task<BackendResult> ConvertVirtualDiskTypeAsync(Guid vmId, VmStorageAttachment drive, string targetVhdType);
    Task<BackendResult> DeleteAttachedMediaFileAsync(Guid vmId, VmStorageAttachment drive);
    Task<BackendResult> ExportDifferencingDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string destinationPath,
        System.IProgress<(int StepIndex, int Percent, string Message)>? progress = null);
    string? GetAddSlotError(
        int generation,
        bool isRunning,
        VmStorageAddRequest request,
        IEnumerable<VmStorageAttachment> items);
    IReadOnlyList<int> GetAvailableLocations(string type, int number, IEnumerable<VmStorageAttachment> items);
    VmStorageSlotPlan GetBestSlot(
        int generation,
        bool isRunning,
        string driveType,
        IEnumerable<VmStorageAttachment> items);
    IReadOnlyList<int> GetControllerNumbers(string type);
    IReadOnlyList<string> GetControllerTypes(int generation, bool isRunning, string driveType);
    VmModificationCondition GetMediaModificationCondition(VmStorageAttachment item, VmState state);
    Task<BackendResult<IReadOnlyList<VmPassthroughCandidate>>> GetPassthroughCandidatesAsync(Guid vmId);
    VmModificationCondition GetRemovalCondition(VmStorageAttachment item, VmState state);
    Task<BackendResult<List<VmStorageAttachment>>> GetVmStorageItemsAsync(Guid vmId);
    Task<BackendResult<VmDiskChainInspection>> InspectDifferencingChainAsync(
        string diskPath,
        string? overrideParentPath = null,
        bool ignoreParentIdMismatch = false);
    Task<BackendResult<VmDiskInspection>> InspectDiskAsync(Guid vmId, VmStorageAttachment drive);
    Task<BackendResult<VmResizeSafety>> InspectResizeSafetyAsync(Guid vmId, VmStorageAttachment drive);
    Task<BackendResult> MergeDifferencingDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string targetAncestorPath,
        System.IProgress<(int StepIndex, int Percent, string Message)>? progress = null);
    Task<BackendResult> ModifyDriveSlotAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string targetControllerType,
        int targetControllerNumber,
        int targetControllerLocation);
    Task<BackendResult> ModifyDvdDrivePathAsync(Guid vmId, VmStorageAttachment drive, string newIsoPath);
    Task<BackendResult> ModifyHardDrivePathAsync(Guid vmId, VmStorageAttachment drive, string newPath);
    VmStorageAddPreparation PrepareAddRequest(
        VmStorageAddRequest request,
        int generation,
        bool isRunning,
        IEnumerable<VmStorageAttachment> items);
    Task<BackendResult> ReconnectParentDiskAsync(
        Guid vmId,
        VmStorageAttachment drive,
        string newParentPath,
        bool ignoreIdMismatch);
    Task<BackendResult> RemoveDriveAsync(Guid vmId, VmStorageAttachment drive);
    Task<BackendResult> ResizeVirtualDiskAsync(Guid vmId, VmStorageAttachment drive, long newSizeGiB);
    Task<BackendResult> SetFullScsiCommandSetEnabledAsync(Guid vmId, bool enabled);
    Task<BackendResult> UpgradeVhdToVhdxAsync(
        Guid vmId,
        VmStorageAttachment drive,
        System.IProgress<int>? progress = null);
}
