using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>工作区条件快照使用的规范化字段键常量。</summary>
internal static class VmWorkspaceFieldKeys
{
    internal const string PowerEnableHibernation = "Power.EnableHibernation";
    internal const string PowerTurnOffOnGuestRestart = "Power.TurnOffOnGuestRestart";
    internal const string PowerBatteryEnabled = "Power.BatteryEnabled";

    internal const string ConsoleBasicEnabled = "Console.BasicEnabled";
    internal const string ConsoleLockOnDisconnect = "Console.LockOnDisconnect";
    internal const string ConsoleResolution = "Console.Resolution";
    internal const string ConsoleEnhancedClipboard = "Console.EnhancedClipboard";
    internal const string ConsoleEnhancedAudioOutput = "Console.EnhancedAudioOutput";
    internal const string ConsoleEnhancedAudioInput = "Console.EnhancedAudioInput";

    internal const string CompatBootPciExpress = "Compat.BootPciExpress";
    internal const string CompatAllowFullScsiCommandSet = "Compat.AllowFullScsiCommandSet";
    internal const string CompatNumLock = "Compat.NumLock";

    internal const string SecuritySecureBoot = "Security.SecureBoot";
    internal const string SecuritySecureBootTemplate = "Security.SecureBootTemplate";
    internal const string SecurityEncryption = "Security.Encryption";
    internal const string SecurityShielding = "Security.Shielding";
    internal const string SecurityTpm = "Security.Tpm";

    internal const string VtpmManageKeys = "Vtpm.ManageKeys";
    internal const string VtpmBindToHostTpm = "Vtpm.BindToHostTpm";
    internal const string VtpmVbsOptOut = "Vtpm.VbsOptOut";
    internal const string VtpmMigratable = "Vtpm.Migratable";

    internal const string BootBootOrder = "Boot.BootOrder";
    internal const string SerialPorts = "Serial.Ports";
    internal const string MmioSettings = "Mmio.Settings";

    internal const string CheckpointsEnabled = "Checkpoints.Enabled";
    internal const string CheckpointsRename = "Checkpoints.Rename";

    internal const string IdentityName = "Identity.Name";
    internal const string IdentityGroup = "Identity.Group";
    internal const string IdentityMetadata = "Identity.Metadata";

    internal const string ProcessorAffinity = "Processor.Affinity";
    internal const string StorageMedia = "Storage.Media";

    internal const string PcieEmulationEnabled = "Pcie.EmulationEnabled";
    internal const string PcieTopology = "Pcie.Topology";
    internal const string PcieGuestMode = "Pcie.GuestMode";

    internal const string NetworkAddSynthetic = "Network.AddSynthetic";
    internal const string NetworkAddLegacy = "Network.AddLegacy";
    internal const string NetworkStaticMac = "Network.StaticMac";
    internal const string NetworkConnection = "Network.Connection";
    internal const string NetworkVlan = "Network.Vlan";
    internal const string NetworkBandwidth = "Network.Bandwidth";
    internal const string NetworkMacSpoofingAllowed = "Network.MacSpoofingAllowed";
    internal const string NetworkDhcpGuardEnabled = "Network.DhcpGuardEnabled";
    internal const string NetworkRouterGuardEnabled = "Network.RouterGuardEnabled";
    internal const string NetworkTeamingAllowed = "Network.TeamingAllowed";
    internal const string NetworkStormLimit = "Network.StormLimit";
    internal const string NetworkMonitorMode = "Network.MonitorMode";
    internal const string NetworkVmqEnabled = "Network.VmqEnabled";
    internal const string NetworkIpsecOffloadEnabled = "Network.IpsecOffloadEnabled";
    internal const string NetworkSriovEnabled = "Network.SriovEnabled";

    internal const string GpuPartitions = "Gpu.Partitions";
}

/// <summary>聚合虚拟机页面级修改条件快照与修订摘要的只读工作区服务。</summary>
/// <remarks>所有条件判定均直接委托给各领域服务的公开条件方法，不维护第二套业务规则，且不依赖运行时反射以兼容 NativeAOT。</remarks>
public static class VmWorkspaceService
{
    private static readonly (string PropertyName, string NativeName)[] ProcessorConditionProperties =
    [
        (nameof(VmProcessorSettings.Count), "VirtualQuantity"),
        (nameof(VmProcessorSettings.Reservation), "Reservation"),
        (nameof(VmProcessorSettings.Limit), "Limit"),
        (nameof(VmProcessorSettings.RelativeWeight), "Weight"),
        (nameof(VmProcessorSettings.ExposeVirtualizationExtensions), "ExposeVirtualizationExtensions"),
        (nameof(VmProcessorSettings.EnableHostResourceProtection), "EnableHostResourceProtection"),
        (nameof(VmProcessorSettings.CompatibilityForMigrationEnabled), "LimitProcessorFeatures"),
        (nameof(VmProcessorSettings.CompatibilityForMigrationMode), "LimitProcessorFeaturesMode"),
        (nameof(VmProcessorSettings.CompatibilityForOlderOperatingSystemsEnabled), "LimitCPUID"),
        (nameof(VmProcessorSettings.SmtMode), "HwThreadsPerCore"),
        (nameof(VmProcessorSettings.DisableSpeculationControls), "DisableSpeculationControls"),
        (nameof(VmProcessorSettings.EnablePerfmonArchPmu), "EnablePerfmonArchPmu"),
        (nameof(VmProcessorSettings.AllowAcountMcount), "AllowAcountMcount"),
        (nameof(VmProcessorSettings.CpuBrandString), "CpuBrandString"),
        (nameof(VmProcessorSettings.ApicMode), "ApicMode"),
        (nameof(VmProcessorSettings.L3CacheWays), "L3CacheWays"),
        (nameof(VmProcessorSettings.L3DistributionPolicy), "L3ProcessorDistributionPolicy"),
        (nameof(VmProcessorSettings.PageShatterMode), "EnablePageShattering"),
        (nameof(VmProcessorSettings.PerfCpuFreqCapMhz), "PerfCpuFreqCapMhz"),
        (nameof(VmProcessorSettings.PerfCpuFreqMinMhz), "PerfCpuFreqMinMhz"),
        (nameof(VmProcessorSettings.PerfCpuFreqDesiredMhz), "PerfCpuFreqDesiredMhz"),
        (nameof(VmProcessorSettings.PerfCpuEnergyPerformancePreference), "PerfCpuEnergyPerformancePreference"),
        (nameof(VmProcessorSettings.PerfCpuAutonomousActivityWindow), "PerfCpuAutonomousActivityWindow"),
        (nameof(VmProcessorSettings.PerfCpuIgnoreHostMaxFrequency), "PerfCpuIgnoreHostMaxFrequency"),
        (nameof(VmProcessorSettings.EnablePerfmonPmu), "EnablePerfmonPmu"),
        (nameof(VmProcessorSettings.EnablePerfmonLbr), "EnablePerfmonLbr"),
        (nameof(VmProcessorSettings.EnablePerfmonPebs), "EnablePerfmonPebs"),
        (nameof(VmProcessorSettings.EnablePerfmonIpt), "EnablePerfmonIpt"),
        (nameof(VmProcessorSettings.HardwareIsolationExtensionsEnabled), "ExtendedVirtualizationExtensions"),
        (nameof(VmProcessorSettings.MaxHwIsolatedGuests), "MaxHwIsolatedGuests"),
        (nameof(VmProcessorSettings.MaxClusterCountPerSocket), "MaxClusterCountPerSocket"),
        (nameof(VmProcessorSettings.MaxProcessorCountPerL3), "MaxProcessorCountPerL3"),
        (nameof(VmProcessorSettings.MaxProcessorsPerNumaNode), "MaxProcessorsPerNumaNode"),
        (nameof(VmProcessorSettings.MaxNumaNodesPerSocket), "MaxNumaNodesPerSocket"),
        (nameof(VmProcessorSettings.PhysicalAddressWidth), "PhysicalAddressWidth"),
        (nameof(VmProcessorSettings.LpiMode), "LpiMode"),
    ];

    private static readonly (string PropertyName, string NativeName)[] MemoryConditionProperties =
    [
        (nameof(VmMemorySettings.Startup), "VirtualQuantity"),
        (nameof(VmMemorySettings.DynamicMemoryEnabled), "DynamicMemoryEnabled"),
        (nameof(VmMemorySettings.Minimum), "Reservation"),
        (nameof(VmMemorySettings.Maximum), "Limit"),
        (nameof(VmMemorySettings.Buffer), "TargetMemoryBuffer"),
        (nameof(VmMemorySettings.Weight), "Weight"),
        (nameof(VmMemorySettings.BackingPageSize), "BackingPageSize"),
        (nameof(VmMemorySettings.BackingType), "BackingType"),
        (nameof(VmMemorySettings.DynMemOperationAlignment), "DynMemOperationAlignment"),
        (nameof(VmMemorySettings.MemoryAccessTrackingPolicy), "MemoryAccessTrackingPolicy"),
        (nameof(VmMemorySettings.MemoryAccessTrackingState), "MemoryAccessTrackingState"),
        (nameof(VmMemorySettings.MemoryEncryptionPolicy), "MemoryEncryptionPolicy"),
        (nameof(VmMemorySettings.EnableColdHint), "EnableColdHint"),
        (nameof(VmMemorySettings.EnableHotHint), "EnableHotHint"),
        (nameof(VmMemorySettings.EnableEpf), "EnableEpf"),
        (nameof(VmMemorySettings.EnablePrivateCompressionStore), "EnablePrivateCompressionStore"),
        (nameof(VmMemorySettings.MaxMemoryBlocksPerNumaNode), "MaxMemoryBlocksPerNumaNode"),
        (nameof(VmMemorySettings.SgxEnabled), "SgxEnabled"),
        (nameof(VmMemorySettings.SgxSize), "SgxSize"),
        (nameof(VmMemorySettings.SgxLaunchControlMode), "SgxLaunchControlMode"),
        (nameof(VmMemorySettings.SgxLaunchControlDefault), "SgxLaunchControlDefault"),
        (nameof(VmMemorySettings.EnableGpaPinning), "EnableGpaPinning"),
        (nameof(VmMemorySettings.CxlEnabled), "CxlEnabled"),
    ];

    private static readonly VmQueryField[] BaseSnapshotQueryFields =
    [
        VmPowerBatteryFields.EnableHibernation,
        VmPowerBatteryFields.TurnOffOnGuestRestart,
        VmPowerBatteryFields.BatteryEnabled,
        VmConsoleFields.BasicEnabled,
        VmConsoleFields.LockOnDisconnect,
        VmConsoleFields.EnhancedClipboard,
        VmConsoleFields.EnhancedAudioOutput,
        VmConsoleFields.EnhancedAudioInput,
        VmDisplayFields.ResolutionType,
        VmDisplayFields.Width,
        VmDisplayFields.Height,
        VmPcieFields.BootPciExpress,
        VmPcieFields.EmulationEnabled,
        VmPcieFields.Topology,
        VmStorageGlobalFields.AllowFullScsiCommandSet,
        VmBootGlobalFields.NumLock,
        VmCheckpointGlobalFields.Enabled,
    ];

    private static readonly VmQueryField[] Gen2SnapshotQueryFields =
    [
        .. BaseSnapshotQueryFields,
        VmSecurityFields.SecureBootEnabled,
        VmSecurityFields.SecureBootTemplateId,
        VmSecurityFields.TpmEnabled,
        VmSecurityFields.EncryptEnabled,
        VmSecurityFields.Shielded,
        VmSecurityFields.BindToHostTpm,
        VmSecurityFields.VirtualizationBasedSecurityOptOut,
        VmSecurityFields.MigratablePolicy,
    ];

    private static readonly VmStorageAttachment RepresentativeVirtualDisk = new()
    {
        DriveType = "HardDisk",
        DiskType = "Virtual",
    };

    /// <summary>所有标注 modification kind="supported" 的 VmQueryField 到工作区条件键的完整映射。</summary>
    internal static IReadOnlyDictionary<string, string> QueryFieldConditionKeyMap { get; } = BuildQueryFieldConditionKeyMap();

    /// <summary>根据给定的虚拟机上下文同步评估完整的工作区字段修改条件快照与确定性 VmRevision。</summary>
    /// <param name="input">包含电源状态、代数、配置版本、宿主能力与各设置可用性标记的输入上下文。</param>
    /// <returns>包含全部规范化字段条件与 16 位小写十六进制 VmRevision 的只读快照。</returns>
    public static VmWorkspaceConditionsSnapshot EvaluateConditions(VmWorkspaceConditionInput input)
        => EvaluateConditions(input, null);

    private static VmWorkspaceConditionsSnapshot EvaluateConditions(VmWorkspaceConditionInput input,
        VmProcessorService.HostCapabilities? observedHost)
    {
        ArgumentNullException.ThrowIfNull(input);

        string configVersion = input.ConfigurationVersion?.Trim() ?? string.Empty;
        bool isArm64 = input.IsArm64Host ?? VmProcessorService.IsArm64Host;
        bool isIntel = input.IsIntelHost ?? DetectIsIntelHostSync(isArm64);
        bool hwIsolation = input.HardwareIsolationSupported ?? false;
        var hostCaps = observedHost ?? new VmProcessorService.HostCapabilities(isIntel, isArm64, hwIsolation);

        bool? effectiveShielded = input.Shielded ?? input.Security?.Shielded;
        bool? effectiveTpmEnabled = input.TpmEnabled ?? input.Security?.TpmEnabled;
        bool? effectiveVbsOptOut = input.VbsOptOut;

        var procSettings = input.ProcessorSettings ?? new VmProcessorSettings();
        var memSettings = input.MemorySettings ?? new VmMemorySettings
        {
            SupportedProps = new HashSet<string>(StringComparer.Ordinal),
        };

        var fields = new Dictionary<string, VmFieldConditionSnapshot>(96, StringComparer.Ordinal)
        {
            // Power
            [VmWorkspaceFieldKeys.PowerEnableHibernation] = VmFieldConditionSnapshot.FromCondition(
                VmPowerService.GetHibernationModificationCondition(input.HibernationAvailable, input.State),
                available: input.HibernationAvailable),
            [VmWorkspaceFieldKeys.PowerTurnOffOnGuestRestart] = VmFieldConditionSnapshot.FromCondition(
                VmPowerService.GetTurnOffOnGuestRestartModificationCondition(input.TurnOffOnGuestRestartAvailable, input.State),
                available: input.TurnOffOnGuestRestartAvailable),
            [VmWorkspaceFieldKeys.PowerBatteryEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmPowerService.GetBatteryModificationCondition(input.BatteryAvailable, input.State),
                available: input.BatteryAvailable),

            // Console
            [VmWorkspaceFieldKeys.ConsoleBasicEnabled] = EvaluateBasicConsole(input, effectiveShielded),
            [VmWorkspaceFieldKeys.ConsoleLockOnDisconnect] = VmFieldConditionSnapshot.FromCondition(
                VmConsoleSupportService.GetLockOnDisconnectModificationCondition(input.LockOnDisconnectAvailable, input.State),
                available: input.LockOnDisconnectAvailable),
            [VmWorkspaceFieldKeys.ConsoleResolution] = VmFieldConditionSnapshot.FromCondition(
                VmDisplaySettingsService.GetModificationCondition(input.State),
                available: input.ResolutionAvailable && input.ResolutionKnown),
            [VmWorkspaceFieldKeys.ConsoleEnhancedClipboard] = EvaluateEnhancedConsole(
                input, effectiveShielded, input.EnhancedClipboardAvailable),
            [VmWorkspaceFieldKeys.ConsoleEnhancedAudioOutput] = EvaluateEnhancedConsole(
                input, effectiveShielded, input.EnhancedAudioOutputAvailable),
            [VmWorkspaceFieldKeys.ConsoleEnhancedAudioInput] = EvaluateEnhancedConsole(
                input, effectiveShielded, input.EnhancedAudioInputAvailable),

            // Compatibility
            [VmWorkspaceFieldKeys.CompatBootPciExpress] = VmFieldConditionSnapshot.FromCondition(
                VmPcieService.GetModificationCondition(
                    new VmPcieSettings { BootPciExpressAvailable = input.BootPciExpressAvailable },
                    nameof(VmPcieSettings.BootPciExpress),
                    input.State,
                    input.Generation),
                available: input.BootPciExpressAvailable),
            [VmWorkspaceFieldKeys.CompatAllowFullScsiCommandSet] = VmFieldConditionSnapshot.FromCondition(
                VmStorageService.GetFullScsiModificationCondition(
                    input.FullScsiAvailable,
                    input.Generation,
                    input.State,
                    input.FullScsiEnabled,
                    effectiveShielded,
                    effectiveVbsOptOut),
                available: input.FullScsiAvailable),
            [VmWorkspaceFieldKeys.CompatNumLock] = VmFieldConditionSnapshot.FromCondition(
                VmBootService.GetNumLockModificationCondition(input.State),
                available: input.NumLockAvailable),

            // Security
            [VmWorkspaceFieldKeys.SecuritySecureBoot] = EvaluateSecuritySetting(input, VmSecurityService.Setting.SecureBoot),
            [VmWorkspaceFieldKeys.SecuritySecureBootTemplate] = EvaluateSecuritySetting(input, VmSecurityService.Setting.SecureBootTemplate),
            [VmWorkspaceFieldKeys.SecurityEncryption] = EvaluateSecuritySetting(input, VmSecurityService.Setting.Encryption),
            [VmWorkspaceFieldKeys.SecurityShielding] = EvaluateSecuritySetting(input, VmSecurityService.Setting.Shielding),
            [VmWorkspaceFieldKeys.SecurityTpm] = EvaluateSecuritySetting(input, VmSecurityService.Setting.Tpm),

            // vTPM
            [VmWorkspaceFieldKeys.VtpmManageKeys] = VmFieldConditionSnapshot.FromCondition(
                VmSecurityService.GetKeyChangeCondition(input.Generation, input.State),
                available: input.Generation == 2),
            [VmWorkspaceFieldKeys.VtpmBindToHostTpm] = EvaluateVtpmPolicy(
                input, VtpmPolicy.BindToHostTpm, input.BindToHostTpmAvailable == true, effectiveShielded, effectiveTpmEnabled),
            [VmWorkspaceFieldKeys.VtpmVbsOptOut] = EvaluateVtpmPolicy(
                input, VtpmPolicy.VirtualizationBasedSecurityOptOut, input.VbsOptOutAvailable == true, effectiveShielded, effectiveTpmEnabled),
            [VmWorkspaceFieldKeys.VtpmMigratable] = EvaluateVtpmPolicy(
                input, VtpmPolicy.DisableMigration, input.MigratableAvailable == true, effectiveShielded, effectiveTpmEnabled),

            // Boot / Serial / MMIO
            [VmWorkspaceFieldKeys.BootBootOrder] = VmFieldConditionSnapshot.FromCondition(
                VmBootService.GetBootOrderModificationCondition(input.Generation, input.State),
                available: input.Generation is 1 or 2),
            [VmWorkspaceFieldKeys.SerialPorts] = VmFieldConditionSnapshot.FromCondition(
                VmSerialPortService.GetModificationCondition(input.State),
                available: input.SerialAvailable),
            [VmWorkspaceFieldKeys.MmioSettings] = VmFieldConditionSnapshot.FromCondition(
                VmMmioService.GetModificationCondition(input.State),
                available: input.MmioAvailable),

            // Checkpoints
            [VmWorkspaceFieldKeys.CheckpointsEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmCheckpointService.GetCheckpointsEnabledModificationCondition(input.CheckpointsEnabledAvailable, input.State),
                available: input.CheckpointsEnabledAvailable),
            [VmWorkspaceFieldKeys.CheckpointsRename] = VmFieldConditionSnapshot.FromCondition(
                EvaluateCheckpointRename(input.State),
                available: input.CheckpointsAvailable),

            // Identity / Group / Metadata / Affinity / Storage
            [VmWorkspaceFieldKeys.IdentityName] = VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.PoweredOffOrRunning(input.State),
                available: input.IdentityAvailable),
            [VmWorkspaceFieldKeys.IdentityGroup] = VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.PoweredOffOrRunning(input.State),
                available: input.IdentityAvailable),
            [VmWorkspaceFieldKeys.IdentityMetadata] = VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.PoweredOffOrRunning(input.State),
                available: input.MetadataAvailable),
            [VmWorkspaceFieldKeys.ProcessorAffinity] = VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.PoweredOffOrRunning(input.State),
                available: input.AffinityAvailable),
            [VmWorkspaceFieldKeys.StorageMedia] = VmFieldConditionSnapshot.FromCondition(
                VmStorageService.GetMediaModificationCondition(RepresentativeVirtualDisk, input.State),
                available: input.StorageAvailable),

            // PCIe
            [VmWorkspaceFieldKeys.PcieEmulationEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmPcieService.GetModificationCondition(
                    new VmPcieSettings
                    {
                        SystemSettingsAvailable = input.PcieEmulationAvailable,
                        EmulationEnabled = input.PcieEmulationEnabled,
                    },
                    nameof(VmPcieSettings.EmulationEnabled),
                    input.State,
                    input.Generation),
                available: input.PcieEmulationAvailable),
            [VmWorkspaceFieldKeys.PcieTopology] = VmFieldConditionSnapshot.FromCondition(
                VmPcieService.GetModificationCondition(
                    new VmPcieSettings { SystemSettingsAvailable = input.PcieTopologyAvailable },
                    nameof(VmPcieSettings.Topology),
                    input.State,
                    input.Generation),
                available: input.PcieTopologyAvailable),
            [VmWorkspaceFieldKeys.PcieGuestMode] = VmFieldConditionSnapshot.FromCondition(
                VmPcieService.GetDeviceModeModificationCondition(
                    new VmPcieDeviceSetting { GuestModeAvailable = input.PcieDeviceAvailable },
                    input.State,
                    input.Generation),
                available: input.PcieDeviceAvailable),

            // Network
            [VmWorkspaceFieldKeys.NetworkAddSynthetic] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetAddAdapterModificationCondition(input.Generation, isLegacy: false, hasStaticMac: false, input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkAddLegacy] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetAddAdapterModificationCondition(input.Generation, isLegacy: true, hasStaticMac: false, input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkStaticMac] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetMacModificationCondition(input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkConnection] = VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.PoweredOffOrRunning(input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkVlan] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.VlanMode), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkBandwidth] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.BandwidthLimitBitsPerSecond), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkMacSpoofingAllowed] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.MacSpoofingAllowed), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkDhcpGuardEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.DhcpGuardEnabled), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkRouterGuardEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.RouterGuardEnabled), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkTeamingAllowed] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.TeamingAllowed), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkStormLimit] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.StormLimit), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkMonitorMode] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.MonitorMode), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkVmqEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.VmqEnabled), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkIpsecOffloadEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.IpsecOffloadEnabled), input.State),
                available: input.NetworkAvailable),
            [VmWorkspaceFieldKeys.NetworkSriovEnabled] = VmFieldConditionSnapshot.FromCondition(
                VmNetworkService.GetFeatureModificationCondition(input.NetworkAdapterIsLegacy, nameof(VmNetworkAdapter.SriovEnabled), input.State),
                available: input.NetworkAvailable),

            // GPU
            [VmWorkspaceFieldKeys.GpuPartitions] = VmFieldConditionSnapshot.FromCondition(
                VmGpuService.GetPartitionModificationCondition(input.State),
                available: input.GpuAvailable),
        };

        string? versionArg = configVersion.Length > 0 ? configVersion : null;

        foreach (var (propertyName, nativeName) in ProcessorConditionProperties)
        {
            var condition = VmProcessorService.GetModificationCondition(procSettings, propertyName, input.State, hostCaps, versionArg);
            bool available = procSettings.SupportedProps.Contains(nativeName)
                && condition.ReasonCode is not (ConditionReasonCode.HostSettingMissing or ConditionReasonCode.UnknownSetting);
            fields["Processor." + propertyName] = VmFieldConditionSnapshot.FromCondition(condition, available);
        }

        foreach (var (propertyName, nativeName) in MemoryConditionProperties)
        {
            var condition = VmMemoryService.GetModificationCondition(
                memSettings, propertyName, input.State, versionArg, input.Generation, hostCaps.IsIntel);
            bool hasNative = memSettings.SupportedProps is not { } props
                || props.Contains(nativeName)
                || (propertyName == nameof(VmMemorySettings.BackingPageSize) && props.Contains("HugePagesEnabled"));
            bool available = hasNative
                && condition.ReasonCode is not (ConditionReasonCode.HostSettingMissing or ConditionReasonCode.UnknownSetting);
            fields["Memory." + propertyName] = VmFieldConditionSnapshot.FromCondition(condition, available);
        }

        string revision = ComputeRevision(
            input,
            configVersion,
            hostCaps,
            effectiveShielded,
            effectiveTpmEnabled,
            effectiveVbsOptOut,
            procSettings,
            memSettings);

        return new VmWorkspaceConditionsSnapshot(
            VmId: input.VmId,
            State: input.State,
            Generation: input.Generation,
            ConfigurationVersion: configVersion,
            VmRevision: revision,
            Fields: new ReadOnlyDictionary<string, VmFieldConditionSnapshot>(fields));
    }

    /// <summary>以纯只读 WMI 查询读取指定虚拟机的当前状态、宿主能力与设置可用性，返回页面级修改条件快照。</summary>
    /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    /// <returns>成功时返回完整的工作区条件快照。单个可选子查询失败时对应字段按安全关闭策略锁定为不可用。</returns>
    public static async Task<ApiResponse<VmWorkspaceConditionsSnapshot>> GetConditionsSnapshotAsync(
        Guid vmId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (vmId == Guid.Empty)
            return ApiResponse<VmWorkspaceConditionsSnapshot>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);

        var configState = await VmConfigurationState.ReadAsync(vmId).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (!configState.HasData)
        {
            if (configState.Success)
                return ApiResponse<VmWorkspaceConditionsSnapshot>.Fail(SR.Common_VmNotFound, kind: ApiErrorKind.NotFound);

            var failed = ApiResponse<VmWorkspaceConditionsSnapshot>.Fail(
                configState.Error,
                configState.Code,
                configState.ErrorSource,
                configState.Exception,
                configState.ErrorKind);
            return configState.DiagnosticCode == CoreErrorCode.None
                ? failed
                : failed.WithDiagnostic(configState.DiagnosticCode, configState.DiagnosticArgs.ToArray());
        }

        var vm = configState.Data;
        var queryFields = vm.Generation == 2 ? Gen2SnapshotQueryFields : BaseSnapshotQueryFields;

        using var queryService = new VmQueryService();
        var queryTask = RunSafelyAsync(() => queryService.QueryAsync(new VmQueryRequest(queryFields, [vmId]), cancellationToken), cancellationToken);
        // 保持纯只读语义：调用不修改 HKLM AzureFeatureSet 注册表开关的 GetVmProcessorAsync(Guid) 重载。
        var procTask = RunSafelyAsync(() => VmProcessorService.GetVmProcessorAsync(vmId), cancellationToken);
        var hostCapsTask = RunSafelyAsync(VmProcessorService.GetHostCapabilitiesAsync, cancellationToken);
        var memTask = RunSafelyAsync(() => VmMemoryService.GetVmMemorySettingsAsync(vmId), cancellationToken);

        await Task.WhenAll(queryTask, procTask, hostCapsTask, memTask).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var queryResp = await queryTask.ConfigureAwait(false);
        var procResp = await procTask.ConfigureAwait(false);
        var hostCapsResp = await hostCapsTask.ConfigureAwait(false);
        var memResp = await memTask.ConfigureAwait(false);

        VmQueryRow? row = queryResp is { HasData: true, Data.VirtualMachines.Count: > 0 }
            ? queryResp.Data.VirtualMachines[0]
            : null;

        var basicConsole = row?.Get(VmConsoleFields.BasicEnabled);
        var resolutionType = row?.Get(VmDisplayFields.ResolutionType);
        var pcieEmulation = row?.Get(VmPcieFields.EmulationEnabled);
        var fullScsi = row?.Get(VmStorageGlobalFields.AllowFullScsiCommandSet);

        var input = new VmWorkspaceConditionInput
        {
            VmId = vmId,
            State = vm.State,
            Generation = vm.Generation,
            ConfigurationVersion = vm.Version,
            IsIntelHost = hostCapsResp is { HasData: true } ? hostCapsResp.Data.IsIntel : null,
            IsArm64Host = hostCapsResp is { HasData: true } ? hostCapsResp.Data.IsArm64 : null,
            HardwareIsolationSupported = hostCapsResp is { HasData: true } && hostCapsResp.Data.HardwareIsolationSupported,

            HibernationAvailable = row?.Get(VmPowerBatteryFields.EnableHibernation).HasValue == true,
            TurnOffOnGuestRestartAvailable = row?.Get(VmPowerBatteryFields.TurnOffOnGuestRestart).HasValue == true,
            BatteryAvailable = row?.Get(VmPowerBatteryFields.BatteryEnabled).HasValue == true,

            ConsoleAvailable = basicConsole?.HasValue == true,
            ConsoleEnabled = basicConsole?.HasValue == true ? basicConsole.Value : null,
            LockOnDisconnectAvailable = row?.Get(VmConsoleFields.LockOnDisconnect).HasValue == true,
            ResolutionAvailable = resolutionType?.HasValue == true,
            ResolutionKnown = resolutionType?.HasValue == true && resolutionType.Value is 2 or 3 or 4,
            EnhancedClipboardAvailable = row?.Get(VmConsoleFields.EnhancedClipboard).HasValue == true,
            EnhancedAudioOutputAvailable = row?.Get(VmConsoleFields.EnhancedAudioOutput).HasValue == true,
            EnhancedAudioInputAvailable = row?.Get(VmConsoleFields.EnhancedAudioInput).HasValue == true,

            BootPciExpressAvailable = row?.Get(VmPcieFields.BootPciExpress).HasValue == true,
            PcieEmulationAvailable = pcieEmulation?.HasValue == true,
            PcieEmulationEnabled = pcieEmulation?.HasValue == true && pcieEmulation.Value,
            PcieTopologyAvailable = row?.Get(VmPcieFields.Topology).HasValue == true,
            PcieDeviceAvailable = false,

            FullScsiAvailable = fullScsi?.HasValue == true,
            FullScsiEnabled = fullScsi?.HasValue == true && fullScsi.Value,
            NumLockAvailable = row?.Get(VmBootGlobalFields.NumLock).HasValue == true,
            CheckpointsEnabledAvailable = row?.Get(VmCheckpointGlobalFields.Enabled).HasValue == true,

            ProcessorSettings = procResp is { HasData: true } ? procResp.Data.Values : null,
            MemorySettings = memResp is { HasData: true } ? memResp.Data.Values : null,
        };

        if (vm.Generation == 2 && row != null)
        {
            var secureBoot = row.Get(VmSecurityFields.SecureBootEnabled);
            var secureBootTemplate = row.Get(VmSecurityFields.SecureBootTemplateId);
            var tpm = row.Get(VmSecurityFields.TpmEnabled);
            var encrypt = row.Get(VmSecurityFields.EncryptEnabled);
            var shielded = row.Get(VmSecurityFields.Shielded);
            var bindToHostTpm = row.Get(VmSecurityFields.BindToHostTpm);
            var vbsOptOut = row.Get(VmSecurityFields.VirtualizationBasedSecurityOptOut);
            var migratable = row.Get(VmSecurityFields.MigratablePolicy);

            if (secureBoot.HasValue && tpm.HasValue && encrypt.HasValue && shielded.HasValue)
            {
                input.SecurityAvailable = true;
                input.Security = new VmSecurityInfo(
                    secureBoot.Value,
                    secureBootTemplate.HasValue ? secureBootTemplate.Value ?? string.Empty : string.Empty,
                    tpm.Value,
                    encrypt.Value,
                    shielded.Value);
            }

            input.Shielded = shielded.HasValue ? shielded.Value : null;
            input.TpmEnabled = tpm.HasValue ? tpm.Value : null;
            input.VbsOptOut = vbsOptOut.HasValue ? vbsOptOut.Value : null;
            input.BindToHostTpmAvailable = bindToHostTpm.HasValue;
            input.VbsOptOutAvailable = vbsOptOut.HasValue;
            input.MigratableAvailable = migratable.HasValue && migratable.Value <= 1;
        }

        return ApiResponse<VmWorkspaceConditionsSnapshot>.Ok(EvaluateConditions(input, hostCapsResp is { HasData: true } ? hostCapsResp.Data : null));
    }

    private static VmFieldConditionSnapshot EvaluateBasicConsole(VmWorkspaceConditionInput input, bool? effectiveShielded)
    {
        if (input.Generation == 2 && effectiveShielded is null)
        {
            var baseCondition = VmConsoleSupportService.GetModificationCondition(input.Generation, input.State, shielded: false);
            return baseCondition.CanModify
                ? VmFieldConditionSnapshot.FromCondition(
                    VmModificationCondition.Denied(SR.Security_HyperVConfigOrServiceNotFound),
                    available: input.ConsoleAvailable)
                : VmFieldConditionSnapshot.FromCondition(baseCondition, available: input.ConsoleAvailable);
        }

        return VmFieldConditionSnapshot.FromCondition(
            VmConsoleSupportService.GetModificationCondition(input.Generation, input.State, shielded: effectiveShielded == true),
            available: input.ConsoleAvailable);
    }

    private static VmFieldConditionSnapshot EvaluateEnhancedConsole(
        VmWorkspaceConditionInput input,
        bool? effectiveShielded,
        bool featureAvailable)
    {
        if (input.Generation != 2)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmConsoleSupportService.GetModificationCondition(input.Generation, VmState.PoweredOff, shielded: false),
                available: false);
        }

        if (effectiveShielded is null)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.Denied(SR.Security_HyperVConfigOrServiceNotFound),
                available: featureAvailable);
        }

        if (effectiveShielded == true)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmConsoleSupportService.GetModificationCondition(input.Generation, VmState.PoweredOff, shielded: true),
                available: featureAvailable);
        }

        if (input.ConsoleEnabled == false)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.Denied(SR.Error_Video_NoController),
                available: featureAvailable);
        }

        if (input.ConsoleEnabled is null)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.Denied(SR.Console_VmConfigurationNotFound),
                available: featureAvailable);
        }

        return VmFieldConditionSnapshot.FromCondition(
            VmModificationCondition.PoweredOffOrRunning(input.State),
            available: featureAvailable);
    }

    private static VmFieldConditionSnapshot EvaluateSecuritySetting(
        VmWorkspaceConditionInput input,
        VmSecurityService.Setting setting)
    {
        if (input.Generation != 2)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmSecurityService.GetModificationCondition(input.Generation, input.State, default, setting),
                available: false);
        }

        if (!input.SecurityAvailable && input.Security is null)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.Unsupported(SR.Security_HyperVConfigOrServiceNotFound),
                available: false);
        }

        if (input.Security is { } security)
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmSecurityService.GetModificationCondition(input.Generation, input.State, security, setting),
                available: true);
        }

        var power = VmModificationCondition.PoweredOff(input.State);
        return VmFieldConditionSnapshot.FromCondition(
            power.CanModify ? VmModificationCondition.Denied(SR.Security_HyperVConfigOrServiceNotFound) : power,
            available: false);
    }

    private static VmFieldConditionSnapshot EvaluateVtpmPolicy(
        VmWorkspaceConditionInput input,
        VtpmPolicy policy,
        bool policyAvailable,
        bool? effectiveShielded,
        bool? effectiveTpmEnabled)
    {
        if (input.Generation == 2
            && input.State == VmState.PoweredOff
            && (effectiveShielded is null || (policy == VtpmPolicy.BindToHostTpm && effectiveTpmEnabled is null)))
        {
            return VmFieldConditionSnapshot.FromCondition(
                VmModificationCondition.Denied(SR.Security_HyperVConfigOrServiceNotFound),
                available: policyAvailable);
        }

        return VmFieldConditionSnapshot.FromCondition(
            VmSecurityService.GetVtpmPolicyModificationCondition(
                input.Generation,
                input.State,
                policy,
                policyAvailable,
                effectiveShielded == true,
                effectiveTpmEnabled == true),
            available: policyAvailable);
    }

    private static VmModificationCondition EvaluateCheckpointRename(VmState state) =>
        state is VmState.PoweredOff or VmState.Running or VmState.Saved or VmState.Suspended or VmState.FastSaved or VmState.Hibernated
            ? VmModificationCondition.Allowed
            : VmModificationCondition.PoweredOff(state);

    private static bool DetectIsIntelHostSync(bool isArm64)
    {
        if (isArm64 || HostProcessorPlatformService.GetArchitecture() != Architecture.X64)
            return false;
        if (X86Base.IsSupported)
        {
            var (_, ebx, ecx, edx) = X86Base.CpuId(0, 0);
            return ebx == 0x756e6547 && edx == 0x49656e69 && ecx == 0x6c65746e;
        }
        return false;
    }

    private static async Task<ApiResponse<T>?> RunSafelyAsync<T>(
        Func<Task<ApiResponse<T>>> operation,
        CancellationToken cancellationToken)
    {
        try
        {
            return await operation().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static string ComputeRevision(
        VmWorkspaceConditionInput input,
        string configVersion,
        VmProcessorService.HostCapabilities hostCaps,
        bool? effectiveShielded,
        bool? effectiveTpmEnabled,
        bool? effectiveVbsOptOut,
        VmProcessorSettings proc,
        VmMemorySettings mem)
    {
        var sb = new StringBuilder(512);
        static void AppendBool(StringBuilder b, bool v) => b.Append(v ? '1' : '0');
        static void AppendNullableBool(StringBuilder b, bool? v) => b.Append(v is null ? '?' : v.Value ? '1' : '0');

        sb.Append("v1|");
        sb.Append(input.VmId.ToString("D", CultureInfo.InvariantCulture)).Append('|');
        sb.Append(input.State.ToString()).Append('|');
        sb.Append(input.Generation.ToString(CultureInfo.InvariantCulture)).Append('|');
        sb.Append(configVersion).Append('|');

        AppendBool(sb, hostCaps.IsIntel);
        AppendBool(sb, hostCaps.IsArm64);
        AppendBool(sb, hostCaps.HardwareIsolationSupported);
        sb.Append('|');

        AppendBool(sb, input.HibernationAvailable);
        AppendBool(sb, input.TurnOffOnGuestRestartAvailable);
        AppendBool(sb, input.BatteryAvailable);
        AppendBool(sb, input.ConsoleAvailable);
        AppendNullableBool(sb, input.ConsoleEnabled);
        AppendBool(sb, input.LockOnDisconnectAvailable);
        AppendBool(sb, input.ResolutionAvailable);
        AppendBool(sb, input.ResolutionKnown);
        AppendBool(sb, input.EnhancedClipboardAvailable);
        AppendBool(sb, input.EnhancedAudioOutputAvailable);
        AppendBool(sb, input.EnhancedAudioInputAvailable);
        AppendBool(sb, input.BootPciExpressAvailable);
        AppendBool(sb, input.FullScsiAvailable);
        AppendBool(sb, input.FullScsiEnabled);
        AppendBool(sb, input.NumLockAvailable);
        AppendBool(sb, input.SecurityAvailable);
        AppendBool(sb, input.CheckpointsEnabledAvailable);
        AppendBool(sb, input.CheckpointsAvailable);
        AppendBool(sb, input.IdentityAvailable);
        AppendBool(sb, input.MetadataAvailable);
        AppendBool(sb, input.AffinityAvailable);
        AppendBool(sb, input.StorageAvailable);
        AppendBool(sb, input.SerialAvailable);
        AppendBool(sb, input.NetworkAvailable);
        AppendBool(sb, input.NetworkAdapterIsLegacy);
        AppendBool(sb, input.PcieEmulationAvailable);
        AppendBool(sb, input.PcieEmulationEnabled);
        AppendBool(sb, input.PcieTopologyAvailable);
        AppendBool(sb, input.PcieDeviceAvailable);
        AppendBool(sb, input.MmioAvailable);
        AppendBool(sb, input.GpuAvailable);
        sb.Append('|');

        AppendNullableBool(sb, effectiveShielded);
        AppendNullableBool(sb, effectiveTpmEnabled);
        AppendNullableBool(sb, effectiveVbsOptOut);
        AppendNullableBool(sb, input.BindToHostTpmAvailable);
        AppendNullableBool(sb, input.VbsOptOutAvailable);
        AppendNullableBool(sb, input.MigratableAvailable);
        if (input.Security is { } sec)
        {
            sb.Append(':');
            AppendBool(sb, sec.SecureBootEnabled);
            AppendBool(sb, sec.TpmEnabled);
            AppendBool(sb, sec.EncryptEnabled);
            AppendBool(sb, sec.Shielded);
            sb.Append(':').Append(sec.SecureBootTemplateId ?? string.Empty);
        }
        sb.Append('|');

        sb.Append(proc.Count.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(proc.Reservation.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(proc.Limit.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(proc.RelativeWeight.ToString(CultureInfo.InvariantCulture)).Append(',');
        AppendNullableBool(sb, proc.ExposeVirtualizationExtensions);
        AppendNullableBool(sb, proc.EnableHostResourceProtection);
        AppendNullableBool(sb, proc.EnablePerfmonPmu);
        AppendNullableBool(sb, proc.EnablePerfmonPebs);
        AppendNullableBool(sb, proc.EnablePerfmonIpt);
        AppendNullableBool(sb, proc.EnablePerfmonLbr);
        AppendNullableBool(sb, proc.EnablePerfmonArchPmu);
        AppendNullableBool(sb, proc.CompatibilityForMigrationEnabled);
        AppendNullableBool(sb, proc.CompatibilityForOlderOperatingSystemsEnabled);
        AppendNullableBool(sb, proc.DisableSpeculationControls);
        AppendNullableBool(sb, proc.HardwareIsolationExtensionsEnabled);
        sb.Append(',');
        if (proc.SupportedProps.Count > 0)
        {
            var sortedProcProps = proc.SupportedProps.ToArray();
            Array.Sort(sortedProcProps, StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < sortedProcProps.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(sortedProcProps[i]);
            }
        }
        sb.Append('|');

        sb.Append(mem.Startup.ToString(CultureInfo.InvariantCulture)).Append(',');
        AppendBool(sb, mem.DynamicMemoryEnabled);
        sb.Append(',');
        sb.Append(mem.Minimum.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(mem.Maximum.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(mem.Buffer.ToString(CultureInfo.InvariantCulture)).Append(',');
        sb.Append(mem.Weight.ToString(CultureInfo.InvariantCulture)).Append(',');
        AppendNullableBool(sb, mem.SgxEnabled);
        AppendNullableBool(sb, mem.CxlEnabled);
        AppendNullableBool(sb, mem.EnableGpaPinning);
        sb.Append(',');
        sb.Append(mem.BackingPageSize?.ToString(CultureInfo.InvariantCulture) ?? "?");
        sb.Append(',');
        sb.Append(mem.BackingType?.ToString(CultureInfo.InvariantCulture) ?? "?");
        sb.Append(',');
        if (mem.SupportedProps is null)
        {
            sb.Append('*');
        }
        else if (mem.SupportedProps.Count > 0)
        {
            var sortedMemProps = mem.SupportedProps.ToArray();
            Array.Sort(sortedMemProps, StringComparer.Ordinal);
            for (int i = 0; i < sortedMemProps.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(sortedMemProps[i]);
            }
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash.AsSpan(0, 8)).ToLowerInvariant();
    }

    private static IReadOnlyDictionary<string, string> BuildQueryFieldConditionKeyMap()
    {
        var map = new Dictionary<string, string>(128, StringComparer.Ordinal)
        {
            ["VmAffinityFields.SavedProcessors"] = VmWorkspaceFieldKeys.ProcessorAffinity,
            ["VmBootFields.Order"] = VmWorkspaceFieldKeys.BootBootOrder,
            ["VmBootGlobalFields.NumLock"] = VmWorkspaceFieldKeys.CompatNumLock,
            ["VmCheckpointFields.Name"] = VmWorkspaceFieldKeys.CheckpointsRename,
            ["VmCheckpointGlobalFields.Enabled"] = VmWorkspaceFieldKeys.CheckpointsEnabled,
            ["VmConsoleFields.BasicEnabled"] = VmWorkspaceFieldKeys.ConsoleBasicEnabled,
            ["VmConsoleFields.EnhancedAudioInput"] = VmWorkspaceFieldKeys.ConsoleEnhancedAudioInput,
            ["VmConsoleFields.EnhancedAudioOutput"] = VmWorkspaceFieldKeys.ConsoleEnhancedAudioOutput,
            ["VmConsoleFields.EnhancedClipboard"] = VmWorkspaceFieldKeys.ConsoleEnhancedClipboard,
            ["VmConsoleFields.LockOnDisconnect"] = VmWorkspaceFieldKeys.ConsoleLockOnDisconnect,
            ["VmDisplayFields.Height"] = VmWorkspaceFieldKeys.ConsoleResolution,
            ["VmDisplayFields.ResolutionType"] = VmWorkspaceFieldKeys.ConsoleResolution,
            ["VmDisplayFields.Width"] = VmWorkspaceFieldKeys.ConsoleResolution,
            ["VmGroupFields.Id"] = VmWorkspaceFieldKeys.IdentityGroup,
            ["VmIdentityFields.Name"] = VmWorkspaceFieldKeys.IdentityName,
            ["VmMetadataFields.Value"] = VmWorkspaceFieldKeys.IdentityMetadata,
            ["VmMmioFields.HighBaseMiB"] = VmWorkspaceFieldKeys.MmioSettings,
            ["VmMmioFields.HighSizeMiB"] = VmWorkspaceFieldKeys.MmioSettings,
            ["VmMmioFields.LowSizeMiB"] = VmWorkspaceFieldKeys.MmioSettings,
            ["VmNetworkFields.AccessVlanId"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.BandwidthLimitBitsPerSecond"] = VmWorkspaceFieldKeys.NetworkBandwidth,
            ["VmNetworkFields.BandwidthReservationBitsPerSecond"] = VmWorkspaceFieldKeys.NetworkBandwidth,
            ["VmNetworkFields.DhcpGuardEnabled"] = VmWorkspaceFieldKeys.NetworkDhcpGuardEnabled,
            ["VmNetworkFields.IpsecOffloadEnabled"] = VmWorkspaceFieldKeys.NetworkIpsecOffloadEnabled,
            ["VmNetworkFields.IsConnected"] = VmWorkspaceFieldKeys.NetworkConnection,
            ["VmNetworkFields.IsStaticMac"] = VmWorkspaceFieldKeys.NetworkStaticMac,
            ["VmNetworkFields.MacAddress"] = VmWorkspaceFieldKeys.NetworkStaticMac,
            ["VmNetworkFields.MacSpoofingAllowed"] = VmWorkspaceFieldKeys.NetworkMacSpoofingAllowed,
            ["VmNetworkFields.MonitorMode"] = VmWorkspaceFieldKeys.NetworkMonitorMode,
            ["VmNetworkFields.NativeVlanId"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.PvlanMode"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.PvlanPrimaryId"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.PvlanSecondaryId"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.RouterGuardEnabled"] = VmWorkspaceFieldKeys.NetworkRouterGuardEnabled,
            ["VmNetworkFields.SriovEnabled"] = VmWorkspaceFieldKeys.NetworkSriovEnabled,
            ["VmNetworkFields.StormLimit"] = VmWorkspaceFieldKeys.NetworkStormLimit,
            ["VmNetworkFields.SwitchId"] = VmWorkspaceFieldKeys.NetworkConnection,
            ["VmNetworkFields.SwitchName"] = VmWorkspaceFieldKeys.NetworkConnection,
            ["VmNetworkFields.TeamingAllowed"] = VmWorkspaceFieldKeys.NetworkTeamingAllowed,
            ["VmNetworkFields.TrunkAllowedVlanIds"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.VlanMode"] = VmWorkspaceFieldKeys.NetworkVlan,
            ["VmNetworkFields.VmqEnabled"] = VmWorkspaceFieldKeys.NetworkVmqEnabled,
            ["VmPcieDeviceFields.GuestMode"] = VmWorkspaceFieldKeys.PcieGuestMode,
            ["VmPcieFields.BootPciExpress"] = VmWorkspaceFieldKeys.CompatBootPciExpress,
            ["VmPcieFields.EmulationEnabled"] = VmWorkspaceFieldKeys.PcieEmulationEnabled,
            ["VmPcieFields.Topology"] = VmWorkspaceFieldKeys.PcieTopology,
            ["VmPowerBatteryFields.BatteryEnabled"] = VmWorkspaceFieldKeys.PowerBatteryEnabled,
            ["VmPowerBatteryFields.EnableHibernation"] = VmWorkspaceFieldKeys.PowerEnableHibernation,
            ["VmPowerBatteryFields.TurnOffOnGuestRestart"] = VmWorkspaceFieldKeys.PowerTurnOffOnGuestRestart,
            ["VmSecurityFields.BindToHostTpm"] = VmWorkspaceFieldKeys.VtpmBindToHostTpm,
            ["VmSecurityFields.EncryptEnabled"] = VmWorkspaceFieldKeys.SecurityEncryption,
            ["VmSecurityFields.MigratablePolicy"] = VmWorkspaceFieldKeys.VtpmMigratable,
            ["VmSecurityFields.SecureBootEnabled"] = VmWorkspaceFieldKeys.SecuritySecureBoot,
            ["VmSecurityFields.SecureBootTemplateId"] = VmWorkspaceFieldKeys.SecuritySecureBootTemplate,
            ["VmSecurityFields.Shielded"] = VmWorkspaceFieldKeys.SecurityShielding,
            ["VmSecurityFields.TpmEnabled"] = VmWorkspaceFieldKeys.SecurityTpm,
            ["VmSecurityFields.VirtualizationBasedSecurityOptOut"] = VmWorkspaceFieldKeys.VtpmVbsOptOut,
            ["VmSerialPortFields.DebuggerMode"] = VmWorkspaceFieldKeys.SerialPorts,
            ["VmSerialPortFields.PipePath"] = VmWorkspaceFieldKeys.SerialPorts,
            ["VmStorageFields.Path"] = VmWorkspaceFieldKeys.StorageMedia,
            ["VmStorageGlobalFields.AllowFullScsiCommandSet"] = VmWorkspaceFieldKeys.CompatAllowFullScsiCommandSet,
        };

        foreach (var (propertyName, _) in ProcessorConditionProperties)
            map["VmProcessorFields." + propertyName] = "Processor." + propertyName;

        foreach (var (propertyName, _) in MemoryConditionProperties)
            map["VmMemoryFields." + propertyName] = "Memory." + propertyName;

        return new ReadOnlyDictionary<string, string>(map);
    }
}
