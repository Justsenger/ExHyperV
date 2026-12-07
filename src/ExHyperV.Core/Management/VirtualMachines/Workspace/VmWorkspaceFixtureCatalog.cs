using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Tools;

[assembly: InternalsVisibleTo("Generator")]

namespace ExHyperV.Services;

/// <summary>工作区演示夹具中的宿主机能力快照。</summary>
internal sealed record VmWorkspaceFixtureHost(
    string Name,
    string Architecture,
    bool IsIntel,
    bool IsArm64,
    bool HardwareIsolationSupported,
    int LogicalProcessorCount,
    string CpuModel,
    long MemoryMiB,
    IReadOnlyList<string> Switches);

/// <summary>工作区演示夹具中的处理器配置视图。</summary>
internal sealed record VmWorkspaceFixtureProcessor(
    int Count,
    ulong Reservation,
    ulong Limit,
    int RelativeWeight,
    bool? ExposeVirtualizationExtensions,
    bool? EnableHostResourceProtection,
    bool? CompatibilityForMigrationEnabled,
    string CompatibilityForMigrationMode,
    bool? CompatibilityForOlderOperatingSystemsEnabled,
    string SmtMode,
    bool? DisableSpeculationControls,
    ulong? MaxProcessorsPerNumaNode,
    ulong? MaxNumaNodesPerSocket,
    IReadOnlyList<string> SupportedProps);

/// <summary>工作区演示夹具中的内存配置视图。</summary>
internal sealed record VmWorkspaceFixtureMemory(
    long Startup,
    long Assigned,
    int UsedPercent,
    bool DynamicMemoryEnabled,
    long Minimum,
    long Maximum,
    int Buffer,
    uint Weight,
    byte? BackingPageSize,
    bool SupportsBackingPageSize,
    bool? SgxEnabled,
    IReadOnlyList<string> SupportedProps);

/// <summary>工作区演示夹具中的电源与电池设置视图。</summary>
internal sealed record VmWorkspaceFixturePower(
    bool HibernationEnabled,
    bool HibernationAvailable,
    bool TurnOffOnGuestRestart,
    bool TurnOffOnGuestRestartAvailable,
    bool BatteryEnabled,
    bool BatteryAvailable);

/// <summary>工作区演示夹具中的控制台与显示设置视图。</summary>
internal sealed record VmWorkspaceFixtureConsole(
    bool Available,
    bool BasicEnabled,
    bool LockOnDisconnect,
    bool LockOnDisconnectAvailable,
    int ResolutionType,
    int Width,
    int Height,
    bool ResolutionAvailable,
    bool ResolutionKnown,
    bool EnhancedClipboard,
    bool EnhancedClipboardAvailable,
    bool EnhancedAudioOutput,
    bool EnhancedAudioOutputAvailable,
    bool EnhancedAudioInput,
    bool EnhancedAudioInputAvailable);

/// <summary>工作区演示夹具中的兼容与其他高级设置视图。</summary>
internal sealed record VmWorkspaceFixtureCompat(
    bool BootPciExpress,
    bool BootPciExpressAvailable,
    bool FullScsiEnabled,
    bool FullScsiAvailable,
    bool NumLockEnabled,
    bool NumLockAvailable);

/// <summary>工作区演示夹具中的 PCIe 系统能力视图。</summary>
internal sealed record VmWorkspaceFixturePcie(
    bool EmulationAvailable,
    bool EmulationEnabled,
    bool TopologyAvailable,
    bool DeviceAvailable);

/// <summary>工作区演示夹具中的安全与 vTPM 策略视图。</summary>
internal sealed record VmWorkspaceFixtureSecurity(
    bool Available,
    bool SecureBootEnabled,
    string SecureBootTemplateId,
    bool TpmEnabled,
    bool EncryptEnabled,
    bool Shielded,
    bool BindToHostTpm,
    bool BindToHostTpmAvailable,
    bool VirtualizationBasedSecurityOptOut,
    bool VbsOptOutAvailable,
    bool MigrationDisabled,
    bool MigratableAvailable);

/// <summary>工作区演示夹具中的单个检查点树节点。</summary>
internal sealed record VmWorkspaceFixtureCheckpointNode(
    string Id,
    string? ParentId,
    string Name,
    string SnapshotType,
    string CreatedAtUtc,
    bool IsCurrent);

/// <summary>工作区演示夹具中的检查点配置与树结构视图。</summary>
internal sealed record VmWorkspaceFixtureCheckpoints(
    bool Enabled,
    bool EnabledAvailable,
    bool Available,
    string? CurrentId,
    IReadOnlyList<VmWorkspaceFixtureCheckpointNode> Nodes);

/// <summary>工作区演示夹具中的存储挂载项。</summary>
internal sealed record VmWorkspaceFixtureStorageItem(
    string Id,
    string DisplayName,
    string DriveType,
    string DiskType,
    string VhdType,
    string ControllerType,
    int ControllerNumber,
    int ControllerLocation,
    string Path,
    string? ParentPath,
    long FileSizeBytes,
    long CapacityBytes,
    string FileSizeText,
    string CapacityText,
    bool HasIsoMedia,
    int? DiskNumber,
    string? SerialNumber);

/// <summary>工作区演示夹具中的网络适配器项。</summary>
internal sealed record VmWorkspaceFixtureNetworkAdapter(
    string Id,
    string Name,
    bool IsLegacy,
    bool IsConnected,
    string SwitchName,
    string MacAddress,
    bool IsStaticMac,
    string VlanMode,
    IReadOnlyList<string> Ipv4,
    IReadOnlyList<string> Ipv6);

/// <summary>工作区演示夹具中的引导顺序项。</summary>
internal sealed record VmWorkspaceFixtureBootEntry(
    string Id,
    string Type,
    string DisplayName,
    string Description);

/// <summary>工作区演示夹具中的单台虚拟机完整快照。</summary>
internal sealed record VmWorkspaceFixtureVm(
    string Id,
    Guid Guid,
    string Name,
    string OsType,
    string OsDisplayName,
    string? GroupName,
    VmState State,
    string Uptime,
    int Generation,
    string ConfigurationVersion,
    bool NetworkAdapterIsLegacy,
    VmWorkspaceFixtureProcessor Processor,
    VmWorkspaceFixtureMemory Memory,
    VmWorkspaceFixturePower Power,
    VmWorkspaceFixtureConsole Console,
    VmWorkspaceFixtureCompat Compat,
    VmWorkspaceFixturePcie Pcie,
    VmWorkspaceFixtureSecurity Security,
    VmWorkspaceFixtureCheckpoints Checkpoints,
    IReadOnlyList<VmWorkspaceFixtureStorageItem> Storage,
    IReadOnlyList<VmWorkspaceFixtureNetworkAdapter> Network,
    IReadOnlyList<VmWorkspaceFixtureBootEntry> BootOrder,
    VmWorkspaceConditionsSnapshot Conditions);

/// <summary>单个工作区演示预设夹具。</summary>
internal sealed record VmWorkspaceFixturePreset(
    string Id,
    string Title,
    string Description,
    string DefaultVmId,
    VmWorkspaceFixtureHost Host,
    IReadOnlyList<VmWorkspaceFixtureVm> Vms);

/// <summary>经 CoreErrorPresenter 真实清洗后的标准错误回执样例。</summary>
internal sealed record VmWorkspaceFixtureErrorSample(
    string Id,
    string Title,
    string RawInput,
    int Code,
    string ErrorSource,
    string Summary,
    string Detail,
    string SummaryEn,
    string DetailEn,
    string DiagnosticCode,
    string ErrorKind);

/// <summary>全部工作区演示预设与错误样例的聚合契约包。</summary>
internal sealed record VmWorkspaceFixtureBundle(
    int SchemaVersion,
    string Culture,
    string FallbackCulture,
    string DefaultPreset,
    IReadOnlyList<VmWorkspaceFixturePreset> Presets,
    IReadOnlyList<VmWorkspaceFixtureErrorSample> ErrorSamples);

/// <summary>
/// 从真实 C# DTO、VmWorkspaceService.EvaluateConditions 与 CoreErrorPresenter 确定性生成
/// Contracts/Fixtures/*.json 的单一事实源目录。使用 Utf8JsonWriter 实现零反射序列化，完全兼容 NativeAOT。
/// </summary>
internal static class VmWorkspaceFixtureCatalog
{
    internal const int SchemaVersion = 1;
    internal const string PrimaryCultureName = "zh-CN";
    internal const string FallbackCultureName = "en-US";

    internal const string BundleFileName = "workspace-fixtures.json";
    internal const string DefaultFileName = "default.json";
    internal const string SavedShieldedFileName = "saved-shielded.json";
    internal const string SuspendedGen2FileName = "suspended-gen2.json";
    internal const string OffGen1X64FileName = "off-gen1-x64.json";
    internal const string ErrorSamplesFileName = "error-samples.json";

    private const string WindowsSecureBootTemplateId = "1734c6e8-3154-4dda-ba5f-a874cc483422";
    private const string UefiCaSecureBootTemplateId = "272e7447-90a4-4563-a4b9-8e4ab00526ce";

    internal static readonly IReadOnlyList<string> PresetIds =
    [
        "default",
        "saved-shielded",
        "suspended-gen2",
        "off-gen1-x64",
    ];

    internal static readonly IReadOnlyList<string> FixtureFileNames =
    [
        BundleFileName,
        DefaultFileName,
        SavedShieldedFileName,
        SuspendedGen2FileName,
        OffGen1X64FileName,
        ErrorSamplesFileName,
    ];

    private static readonly string[] Arm64V12ProcessorProps =
    [
        "AllowAcountMcount",
        "CpuBrandString",
        "DisableSpeculationControls",
        "EnableHostResourceProtection",
        "EnablePageShattering",
        "EnablePerfmonArchPmu",
        "ExposeVirtualizationExtensions",
        "HwThreadsPerCore",
        "Limit",
        "LimitCPUID",
        "LimitProcessorFeatures",
        "LimitProcessorFeaturesMode",
        "LpiMode",
        "MaxClusterCountPerSocket",
        "MaxNumaNodesPerSocket",
        "MaxProcessorCountPerL3",
        "MaxProcessorsPerNumaNode",
        "PerfCpuAutonomousActivityWindow",
        "PerfCpuEnergyPerformancePreference",
        "PerfCpuFreqCapMhz",
        "PerfCpuFreqDesiredMhz",
        "PerfCpuFreqMinMhz",
        "PerfCpuIgnoreHostMaxFrequency",
        "PhysicalAddressWidth",
        "Reservation",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly string[] IntelX64V12ProcessorProps =
    [
        "ApicMode",
        "CpuBrandString",
        "DisableSpeculationControls",
        "EnableHostResourceProtection",
        "EnablePageShattering",
        "EnablePerfmonIpt",
        "EnablePerfmonLbr",
        "EnablePerfmonPebs",
        "EnablePerfmonPmu",
        "ExposeVirtualizationExtensions",
        "ExtendedVirtualizationExtensions",
        "HwThreadsPerCore",
        "L3CacheWays",
        "L3ProcessorDistributionPolicy",
        "Limit",
        "LimitCPUID",
        "LimitProcessorFeatures",
        "LimitProcessorFeaturesMode",
        "MaxClusterCountPerSocket",
        "MaxHwIsolatedGuests",
        "MaxNumaNodesPerSocket",
        "MaxProcessorCountPerL3",
        "MaxProcessorsPerNumaNode",
        "PerfCpuAutonomousActivityWindow",
        "PerfCpuEnergyPerformancePreference",
        "PerfCpuFreqCapMhz",
        "PerfCpuFreqDesiredMhz",
        "PerfCpuFreqMinMhz",
        "PerfCpuIgnoreHostMaxFrequency",
        "PhysicalAddressWidth",
        "Reservation",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly string[] Gen1V9ProcessorProps =
    [
        "DisableSpeculationControls",
        "EnableHostResourceProtection",
        "ExposeVirtualizationExtensions",
        "HwThreadsPerCore",
        "Limit",
        "LimitCPUID",
        "LimitProcessorFeatures",
        "LimitProcessorFeaturesMode",
        "MaxNumaNodesPerSocket",
        "MaxProcessorsPerNumaNode",
        "Reservation",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly string[] Arm64V12MemoryProps =
    [
        "BackingPageSize",
        "BackingType",
        "CxlEnabled",
        "DynamicMemoryEnabled",
        "DynMemOperationAlignment",
        "EnableColdHint",
        "EnableEpf",
        "EnableGpaPinning",
        "EnableHotHint",
        "EnablePrivateCompressionStore",
        "Limit",
        "MaxMemoryBlocksPerNumaNode",
        "MemoryAccessTrackingPolicy",
        "MemoryAccessTrackingState",
        "MemoryEncryptionPolicy",
        "Reservation",
        "TargetMemoryBuffer",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly string[] IntelX64V12MemoryProps =
    [
        "BackingPageSize",
        "BackingType",
        "CxlEnabled",
        "DynamicMemoryEnabled",
        "DynMemOperationAlignment",
        "EnableColdHint",
        "EnableEpf",
        "EnableGpaPinning",
        "EnableHotHint",
        "EnablePrivateCompressionStore",
        "Limit",
        "MaxMemoryBlocksPerNumaNode",
        "MemoryAccessTrackingPolicy",
        "MemoryAccessTrackingState",
        "MemoryEncryptionPolicy",
        "Reservation",
        "SgxEnabled",
        "SgxLaunchControlDefault",
        "SgxLaunchControlMode",
        "SgxSize",
        "TargetMemoryBuffer",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly string[] Gen1V9MemoryProps =
    [
        "BackingPageSize",
        "DynamicMemoryEnabled",
        "Limit",
        "MaxMemoryBlocksPerNumaNode",
        "Reservation",
        "TargetMemoryBuffer",
        "VirtualQuantity",
        "Weight",
    ];

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        NewLine = "\n",
    };

    private const int FixtureHostOsBuild = 28000;

    /// <summary>在固定 zh-CN 界面区域与基准宿主 Build（28000）下构建全部工作区预设与错误样例 DTO。</summary>
    internal static VmWorkspaceFixtureBundle BuildBundle()
    {
        var zhCn = CultureInfo.GetCultureInfo(PrimaryCultureName);
        var enUs = CultureInfo.GetCultureInfo(FallbackCultureName);
        var previousUi = CultureInfo.CurrentUICulture;
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentUICulture = zhCn;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        using var hostBuildScope = VmFeatureDiagnostics.PushHostBuildOverride(FixtureHostOsBuild);
        try
        {
            VmWorkspaceFixturePreset[] presets =
            [
                BuildDefaultPreset(),
                BuildSavedShieldedPreset(),
                BuildSuspendedGen2Preset(),
                BuildOffGen1X64Preset(),
            ];
            VmWorkspaceFixtureErrorSample[] errorSamples = BuildErrorSamples(zhCn, enUs);
            return new VmWorkspaceFixtureBundle(
                SchemaVersion: SchemaVersion,
                Culture: PrimaryCultureName,
                FallbackCulture: FallbackCultureName,
                DefaultPreset: "default",
                Presets: presets,
                ErrorSamples: errorSamples);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUi;
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    /// <summary>按预设名称获取单个工作区夹具预设，未命中时返回 null。</summary>
    internal static VmWorkspaceFixturePreset? GetPreset(string? presetId)
    {
        if (string.IsNullOrWhiteSpace(presetId))
            return null;
        string normalized = presetId.Trim().ToLowerInvariant();
        var bundle = BuildBundle();
        foreach (var preset in bundle.Presets)
        {
            if (string.Equals(preset.Id, normalized, StringComparison.OrdinalIgnoreCase))
                return preset;
        }
        return null;
    }

    /// <summary>
    /// 生成全部 6 个确定性 UTF-8 LF JSON 夹具文件内容（文件名到完整文本，含单一末尾换行）。
    /// Generator（--write / --check）与 Core.Tests 均直接调用本方法保证字节级一致。
    /// </summary>
    internal static IReadOnlyDictionary<string, string> BuildFiles()
    {
        var bundle = BuildBundle();
        var presetMap = bundle.Presets.ToDictionary(p => p.Id, StringComparer.Ordinal);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [BundleFileName] = Serialize(writer => WriteBundle(writer, bundle)),
            [DefaultFileName] = Serialize(writer => WriteStandalonePreset(writer, presetMap["default"])),
            [SavedShieldedFileName] = Serialize(writer => WriteStandalonePreset(writer, presetMap["saved-shielded"])),
            [SuspendedGen2FileName] = Serialize(writer => WriteStandalonePreset(writer, presetMap["suspended-gen2"])),
            [OffGen1X64FileName] = Serialize(writer => WriteStandalonePreset(writer, presetMap["off-gen1-x64"])),
            [ErrorSamplesFileName] = Serialize(writer => WriteStandaloneErrorSamples(writer, bundle.ErrorSamples)),
        };
    }

    private static VmWorkspaceFixturePreset BuildDefaultPreset()
    {
        var host = new VmWorkspaceFixtureHost(
            Name: "EXHYPERV-DEMO",
            Architecture: "ARM64",
            IsIntel: false,
            IsArm64: true,
            HardwareIsolationSupported: false,
            LogicalProcessorCount: 12,
            CpuModel: "Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz",
            MemoryMiB: 32768,
            Switches: ["Default Switch", "Internal Lab Switch"]);

        var vmTest = CreateVm(
            host: host,
            id: "vm-test",
            guid: new Guid("7A9C4E12-8B3F-4D21-9E6A-0F1B2C3D4E5F"),
            name: "test",
            osType: "windows",
            osDisplayName: "Windows",
            groupName: "测试环境",
            state: VmState.Running,
            uptime: "02:18:45",
            generation: 2,
            configurationVersion: "12.0",
            networkAdapterIsLegacy: false,
            processor: new VmWorkspaceFixtureProcessor(
                Count: 4,
                Reservation: 0,
                Limit: 100000,
                RelativeWeight: 100,
                ExposeVirtualizationExtensions: false,
                EnableHostResourceProtection: false,
                CompatibilityForMigrationEnabled: false,
                CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                CompatibilityForOlderOperatingSystemsEnabled: false,
                SmtMode: nameof(SmtMode.Inherit),
                DisableSpeculationControls: false,
                MaxProcessorsPerNumaNode: 12,
                MaxNumaNodesPerSocket: 1,
                SupportedProps: Arm64V12ProcessorProps),
            memory: new VmWorkspaceFixtureMemory(
                Startup: 4096,
                Assigned: 4096,
                UsedPercent: 52,
                DynamicMemoryEnabled: false,
                Minimum: 512,
                Maximum: 8192,
                Buffer: 20,
                Weight: 5000,
                BackingPageSize: 0,
                SupportsBackingPageSize: true,
                SgxEnabled: null,
                SupportedProps: Arm64V12MemoryProps),
            power: new VmWorkspaceFixturePower(
                HibernationEnabled: false,
                HibernationAvailable: true,
                TurnOffOnGuestRestart: false,
                TurnOffOnGuestRestartAvailable: true,
                BatteryEnabled: true,
                BatteryAvailable: true),
            console: new VmWorkspaceFixtureConsole(
                Available: true,
                BasicEnabled: true,
                LockOnDisconnect: true,
                LockOnDisconnectAvailable: true,
                ResolutionType: 4,
                Width: 1920,
                Height: 1080,
                ResolutionAvailable: true,
                ResolutionKnown: true,
                EnhancedClipboard: true,
                EnhancedClipboardAvailable: true,
                EnhancedAudioOutput: true,
                EnhancedAudioOutputAvailable: true,
                EnhancedAudioInput: false,
                EnhancedAudioInputAvailable: true),
            compat: new VmWorkspaceFixtureCompat(
                BootPciExpress: false,
                BootPciExpressAvailable: true,
                FullScsiEnabled: false,
                FullScsiAvailable: true,
                NumLockEnabled: false,
                NumLockAvailable: true),
            pcie: new VmWorkspaceFixturePcie(
                EmulationAvailable: true,
                EmulationEnabled: false,
                TopologyAvailable: true,
                DeviceAvailable: false),
            security: new VmWorkspaceFixtureSecurity(
                Available: true,
                SecureBootEnabled: true,
                SecureBootTemplateId: WindowsSecureBootTemplateId,
                TpmEnabled: true,
                EncryptEnabled: false,
                Shielded: false,
                BindToHostTpm: false,
                BindToHostTpmAvailable: true,
                VirtualizationBasedSecurityOptOut: false,
                VbsOptOutAvailable: true,
                MigrationDisabled: false,
                MigratableAvailable: true),
            checkpoints: new VmWorkspaceFixtureCheckpoints(
                Enabled: true,
                EnabledAvailable: true,
                Available: true,
                CurrentId: "cp-test-1",
                Nodes:
                [
                    new VmWorkspaceFixtureCheckpointNode(
                        Id: "cp-test-0",
                        ParentId: null,
                        Name: "初始系统安装",
                        SnapshotType: "Production",
                        CreatedAtUtc: "2026-11-18T09:00:00Z",
                        IsCurrent: false),
                    new VmWorkspaceFixtureCheckpointNode(
                        Id: "cp-test-1",
                        ParentId: "cp-test-0",
                        Name: "开发环境基线",
                        SnapshotType: "Production",
                        CreatedAtUtc: "2026-12-01T15:20:00Z",
                        IsCurrent: true),
                ]),
            storage:
            [
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-test-0",
                    DisplayName: "test.vhdx",
                    DriveType: "HardDisk",
                    DiskType: "Virtual",
                    VhdType: "Dynamic",
                    ControllerType: "SCSI",
                    ControllerNumber: 0,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\Virtual Hard Disks\test.vhdx",
                    ParentPath: null,
                    FileSizeBytes: 56_371_445_760L,
                    CapacityBytes: 137_438_953_472L,
                    FileSizeText: "52.5 GiB",
                    CapacityText: "128.0 GiB",
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-test-1",
                    DisplayName: "WDC SN850X 2TB",
                    DriveType: "HardDisk",
                    DiskType: "Physical",
                    VhdType: "Physical",
                    ControllerType: "SCSI",
                    ControllerNumber: 0,
                    ControllerLocation: 1,
                    Path: @"\\.\PhysicalDrive2",
                    ParentPath: null,
                    FileSizeBytes: 2_000_398_934_016L,
                    CapacityBytes: 2_000_398_934_016L,
                    FileSizeText: "1.8 TiB",
                    CapacityText: "1.8 TiB",
                    HasIsoMedia: false,
                    DiskNumber: 2,
                    SerialNumber: "WD-WCC6Y4K8921A"),
            ],
            network:
            [
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-test-0",
                    Name: "网络适配器",
                    IsLegacy: false,
                    IsConnected: true,
                    SwitchName: "Default Switch",
                    MacAddress: "00:15:5D:01:2A:0B",
                    IsStaticMac: false,
                    VlanMode: "Off",
                    Ipv4: ["172.24.118.94"],
                    Ipv6: ["fe80::215:5dff:fe01:2a0b"]),
            ],
            bootOrder:
            [
                new VmWorkspaceFixtureBootEntry("boot-win", "File", "Windows Boot Manager", "Windows 启动管理器"),
                new VmWorkspaceFixtureBootEntry("boot-scsi", "Drive", "EFI SCSI Device", "test.vhdx"),
                new VmWorkspaceFixtureBootEntry("boot-pxe", "Network", "EFI Network", "PXE 网络引导"),
            ]);

        var vmWin11Arm64 = CreateVm(
            host: host,
            id: "vm-win11-arm64",
            guid: new Guid("A4C18E09-5D72-4F8B-9124-6E30B7C54A18"),
            name: "Windows11-ARM64",
            osType: "windows",
            osDisplayName: "Windows",
            groupName: "测试环境",
            state: VmState.PoweredOff,
            uptime: "00:00:00",
            generation: 2,
            configurationVersion: "12.0",
            networkAdapterIsLegacy: false,
            processor: new VmWorkspaceFixtureProcessor(
                Count: 6,
                Reservation: 0,
                Limit: 100000,
                RelativeWeight: 100,
                ExposeVirtualizationExtensions: false,
                EnableHostResourceProtection: false,
                CompatibilityForMigrationEnabled: false,
                CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                CompatibilityForOlderOperatingSystemsEnabled: false,
                SmtMode: nameof(SmtMode.Inherit),
                DisableSpeculationControls: false,
                MaxProcessorsPerNumaNode: 12,
                MaxNumaNodesPerSocket: 1,
                SupportedProps: Arm64V12ProcessorProps),
            memory: new VmWorkspaceFixtureMemory(
                Startup: 8192,
                Assigned: 0,
                UsedPercent: 0,
                DynamicMemoryEnabled: false,
                Minimum: 1024,
                Maximum: 16384,
                Buffer: 20,
                Weight: 5000,
                BackingPageSize: 0,
                SupportsBackingPageSize: true,
                SgxEnabled: null,
                SupportedProps: Arm64V12MemoryProps),
            power: new VmWorkspaceFixturePower(
                HibernationEnabled: true,
                HibernationAvailable: true,
                TurnOffOnGuestRestart: false,
                TurnOffOnGuestRestartAvailable: true,
                BatteryEnabled: true,
                BatteryAvailable: true),
            console: new VmWorkspaceFixtureConsole(
                Available: true,
                BasicEnabled: true,
                LockOnDisconnect: false,
                LockOnDisconnectAvailable: true,
                ResolutionType: 4,
                Width: 1920,
                Height: 1080,
                ResolutionAvailable: true,
                ResolutionKnown: true,
                EnhancedClipboard: true,
                EnhancedClipboardAvailable: true,
                EnhancedAudioOutput: true,
                EnhancedAudioOutputAvailable: true,
                EnhancedAudioInput: true,
                EnhancedAudioInputAvailable: true),
            compat: new VmWorkspaceFixtureCompat(
                BootPciExpress: false,
                BootPciExpressAvailable: true,
                FullScsiEnabled: false,
                FullScsiAvailable: true,
                NumLockEnabled: true,
                NumLockAvailable: true),
            pcie: new VmWorkspaceFixturePcie(
                EmulationAvailable: true,
                EmulationEnabled: false,
                TopologyAvailable: true,
                DeviceAvailable: false),
            security: new VmWorkspaceFixtureSecurity(
                Available: true,
                SecureBootEnabled: true,
                SecureBootTemplateId: WindowsSecureBootTemplateId,
                TpmEnabled: true,
                EncryptEnabled: false,
                Shielded: false,
                BindToHostTpm: false,
                BindToHostTpmAvailable: true,
                VirtualizationBasedSecurityOptOut: true,
                VbsOptOutAvailable: true,
                MigrationDisabled: false,
                MigratableAvailable: true),
            checkpoints: new VmWorkspaceFixtureCheckpoints(
                Enabled: true,
                EnabledAvailable: true,
                Available: true,
                CurrentId: null,
                Nodes: []),
            storage:
            [
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-arm-0",
                    DisplayName: "Windows11-ARM64.vhdx",
                    DriveType: "HardDisk",
                    DiskType: "Virtual",
                    VhdType: "Dynamic",
                    ControllerType: "SCSI",
                    ControllerNumber: 0,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\Virtual Hard Disks\Windows11-ARM64.vhdx",
                    ParentPath: null,
                    FileSizeBytes: 39_513_699_123L,
                    CapacityBytes: 137_438_953_472L,
                    FileSizeText: "36.8 GiB",
                    CapacityText: "128.0 GiB",
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
            ],
            network:
            [
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-arm-0",
                    Name: "网络适配器",
                    IsLegacy: false,
                    IsConnected: true,
                    SwitchName: "Default Switch",
                    MacAddress: "00:15:5D:2A:9F:0C",
                    IsStaticMac: false,
                    VlanMode: "Off",
                    Ipv4: [],
                    Ipv6: []),
            ],
            bootOrder:
            [
                new VmWorkspaceFixtureBootEntry("boot-win", "File", "Windows Boot Manager", "Windows 启动管理器"),
                new VmWorkspaceFixtureBootEntry("boot-scsi", "Drive", "EFI SCSI Device", "Windows11-ARM64.vhdx"),
                new VmWorkspaceFixtureBootEntry("boot-pxe", "Network", "EFI Network", "PXE 网络引导"),
            ]);

        var vmWin7Gen1 = CreateVm(
            host: host,
            id: "vm-win7-gen1",
            guid: new Guid("6F2E91B4-8C35-4A1D-B703-2D94E18F5C62"),
            name: "Win7-Gen1",
            osType: "windows",
            osDisplayName: "Windows",
            groupName: null,
            state: VmState.PoweredOff,
            uptime: "00:00:00",
            generation: 1,
            configurationVersion: "9.0",
            networkAdapterIsLegacy: false,
            processor: new VmWorkspaceFixtureProcessor(
                Count: 2,
                Reservation: 0,
                Limit: 100000,
                RelativeWeight: 100,
                ExposeVirtualizationExtensions: false,
                EnableHostResourceProtection: false,
                CompatibilityForMigrationEnabled: false,
                CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                CompatibilityForOlderOperatingSystemsEnabled: false,
                SmtMode: nameof(SmtMode.Inherit),
                DisableSpeculationControls: false,
                MaxProcessorsPerNumaNode: 4,
                MaxNumaNodesPerSocket: 1,
                SupportedProps: Gen1V9ProcessorProps),
            memory: new VmWorkspaceFixtureMemory(
                Startup: 2048,
                Assigned: 0,
                UsedPercent: 0,
                DynamicMemoryEnabled: false,
                Minimum: 512,
                Maximum: 4096,
                Buffer: 20,
                Weight: 5000,
                BackingPageSize: 0,
                SupportsBackingPageSize: true,
                SgxEnabled: null,
                SupportedProps: Gen1V9MemoryProps),
            power: new VmWorkspaceFixturePower(
                HibernationEnabled: false,
                HibernationAvailable: true,
                TurnOffOnGuestRestart: false,
                TurnOffOnGuestRestartAvailable: true,
                BatteryEnabled: false,
                BatteryAvailable: false),
            console: new VmWorkspaceFixtureConsole(
                Available: false,
                BasicEnabled: false,
                LockOnDisconnect: false,
                LockOnDisconnectAvailable: true,
                ResolutionType: 4,
                Width: 1280,
                Height: 1024,
                ResolutionAvailable: true,
                ResolutionKnown: true,
                EnhancedClipboard: false,
                EnhancedClipboardAvailable: false,
                EnhancedAudioOutput: false,
                EnhancedAudioOutputAvailable: false,
                EnhancedAudioInput: false,
                EnhancedAudioInputAvailable: false),
            compat: new VmWorkspaceFixtureCompat(
                BootPciExpress: false,
                BootPciExpressAvailable: false,
                FullScsiEnabled: false,
                FullScsiAvailable: true,
                NumLockEnabled: false,
                NumLockAvailable: true),
            pcie: new VmWorkspaceFixturePcie(
                EmulationAvailable: false,
                EmulationEnabled: false,
                TopologyAvailable: false,
                DeviceAvailable: false),
            security: new VmWorkspaceFixtureSecurity(
                Available: false,
                SecureBootEnabled: false,
                SecureBootTemplateId: string.Empty,
                TpmEnabled: false,
                EncryptEnabled: false,
                Shielded: false,
                BindToHostTpm: false,
                BindToHostTpmAvailable: false,
                VirtualizationBasedSecurityOptOut: false,
                VbsOptOutAvailable: false,
                MigrationDisabled: false,
                MigratableAvailable: false),
            checkpoints: new VmWorkspaceFixtureCheckpoints(
                Enabled: true,
                EnabledAvailable: true,
                Available: true,
                CurrentId: null,
                Nodes: []),
            storage:
            [
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-gen1-os",
                    DisplayName: "Win7_SP1_x64.vhd",
                    DriveType: "HardDisk",
                    DiskType: "Virtual",
                    VhdType: "Dynamic",
                    ControllerType: "IDE",
                    ControllerNumber: 0,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\Virtual Hard Disks\Win7_SP1_x64.vhd",
                    ParentPath: null,
                    FileSizeBytes: 19_756_849_562L,
                    CapacityBytes: 68_719_476_736L,
                    FileSizeText: "18.4 GiB",
                    CapacityText: "64.0 GiB",
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-gen1-dvd",
                    DisplayName: "光驱",
                    DriveType: "DvdDrive",
                    DiskType: "Empty",
                    VhdType: "ISO",
                    ControllerType: "IDE",
                    ControllerNumber: 1,
                    ControllerLocation: 0,
                    Path: string.Empty,
                    ParentPath: null,
                    FileSizeBytes: 0L,
                    CapacityBytes: 0L,
                    FileSizeText: string.Empty,
                    CapacityText: string.Empty,
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
            ],
            network:
            [
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-gen1-0",
                    Name: "网络适配器",
                    IsLegacy: false,
                    IsConnected: true,
                    SwitchName: "Default Switch",
                    MacAddress: "00:15:5D:01:71:01",
                    IsStaticMac: false,
                    VlanMode: "Off",
                    Ipv4: [],
                    Ipv6: []),
            ],
            bootOrder:
            [
                new VmWorkspaceFixtureBootEntry("bios-cd", "CD", "CD", "光驱"),
                new VmWorkspaceFixtureBootEntry("bios-ide", "IDE", "IDE", "Win7_SP1_x64.vhd"),
                new VmWorkspaceFixtureBootEntry("bios-legacy-nic", "LegacyNetworkAdapter", "旧版网络适配器", "传统 PXE 启动"),
                new VmWorkspaceFixtureBootEntry("bios-floppy", "Floppy", "软盘", "软盘驱动器"),
            ]);

        return new VmWorkspaceFixturePreset(
            Id: "default",
            Title: "默认演示工作区",
            Description: "运行中第 2 代 test、已关机第 2 代 Windows11-ARM64 与已关机第 1 代 Win7-Gen1",
            DefaultVmId: "vm-test",
            Host: host,
            Vms: [vmTest, vmWin11Arm64, vmWin7Gen1]);
    }

    private static VmWorkspaceFixturePreset BuildSavedShieldedPreset()
    {
        var host = new VmWorkspaceFixtureHost(
            Name: "EXHYPERV-SEC-X64",
            Architecture: "X64",
            IsIntel: true,
            IsArm64: false,
            HardwareIsolationSupported: true,
            LogicalProcessorCount: 16,
            CpuModel: "Intel(R) Xeon(R) Gold 6430 @ 2.10 GHz",
            MemoryMiB: 65536,
            Switches: ["Default Switch", "Corp Isolated Switch"]);

        VmWorkspaceFixtureVm MakeShieldedVm(string id, Guid guid, string name, VmState state) =>
            CreateVm(
                host: host,
                id: id,
                guid: guid,
                name: name,
                osType: "windows",
                osDisplayName: "Windows",
                groupName: "受防护工作负载",
                state: state,
                uptime: "00:00:00",
                generation: 2,
                configurationVersion: "12.0",
                networkAdapterIsLegacy: false,
                processor: new VmWorkspaceFixtureProcessor(
                    Count: 8,
                    Reservation: 0,
                    Limit: 100000,
                    RelativeWeight: 200,
                    ExposeVirtualizationExtensions: false,
                    EnableHostResourceProtection: true,
                    CompatibilityForMigrationEnabled: false,
                    CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                    CompatibilityForOlderOperatingSystemsEnabled: false,
                    SmtMode: nameof(SmtMode.MultiThread),
                    DisableSpeculationControls: false,
                    MaxProcessorsPerNumaNode: 16,
                    MaxNumaNodesPerSocket: 1,
                    SupportedProps: IntelX64V12ProcessorProps),
                memory: new VmWorkspaceFixtureMemory(
                    Startup: 16384,
                    Assigned: state == VmState.Saved ? 16384 : 0,
                    UsedPercent: state == VmState.Saved ? 48 : 0,
                    DynamicMemoryEnabled: false,
                    Minimum: 4096,
                    Maximum: 32768,
                    Buffer: 20,
                    Weight: 5000,
                    BackingPageSize: 0,
                    SupportsBackingPageSize: true,
                    SgxEnabled: false,
                    SupportedProps: IntelX64V12MemoryProps),
                power: new VmWorkspaceFixturePower(
                    HibernationEnabled: false,
                    HibernationAvailable: true,
                    TurnOffOnGuestRestart: false,
                    TurnOffOnGuestRestartAvailable: true,
                    BatteryEnabled: false,
                    BatteryAvailable: true),
                console: new VmWorkspaceFixtureConsole(
                    Available: true,
                    BasicEnabled: false,
                    LockOnDisconnect: true,
                    LockOnDisconnectAvailable: true,
                    ResolutionType: 4,
                    Width: 1920,
                    Height: 1080,
                    ResolutionAvailable: false,
                    ResolutionKnown: false,
                    EnhancedClipboard: false,
                    EnhancedClipboardAvailable: true,
                    EnhancedAudioOutput: false,
                    EnhancedAudioOutputAvailable: true,
                    EnhancedAudioInput: false,
                    EnhancedAudioInputAvailable: true),
                compat: new VmWorkspaceFixtureCompat(
                    BootPciExpress: false,
                    BootPciExpressAvailable: true,
                    FullScsiEnabled: false,
                    FullScsiAvailable: true,
                    NumLockEnabled: false,
                    NumLockAvailable: true),
                pcie: new VmWorkspaceFixturePcie(
                    EmulationAvailable: true,
                    EmulationEnabled: false,
                    TopologyAvailable: true,
                    DeviceAvailable: false),
                security: new VmWorkspaceFixtureSecurity(
                    Available: true,
                    SecureBootEnabled: true,
                    SecureBootTemplateId: WindowsSecureBootTemplateId,
                    TpmEnabled: true,
                    EncryptEnabled: true,
                    Shielded: true,
                    BindToHostTpm: true,
                    BindToHostTpmAvailable: true,
                    VirtualizationBasedSecurityOptOut: false,
                    VbsOptOutAvailable: true,
                    MigrationDisabled: true,
                    MigratableAvailable: true),
                checkpoints: new VmWorkspaceFixtureCheckpoints(
                    Enabled: false,
                    EnabledAvailable: true,
                    Available: true,
                    CurrentId: null,
                    Nodes: []),
                storage:
                [
                    new VmWorkspaceFixtureStorageItem(
                        Id: $"st-{id}-0",
                        DisplayName: $"{name}.vhdx",
                        DriveType: "HardDisk",
                        DiskType: "Virtual",
                        VhdType: "Dynamic",
                        ControllerType: "SCSI",
                        ControllerNumber: 0,
                        ControllerLocation: 0,
                        Path: $@"D:\Hyper-V\Shielded\{name}.vhdx",
                        ParentPath: null,
                        FileSizeBytes: 68_719_476_736L,
                        CapacityBytes: 274_877_906_944L,
                        FileSizeText: "64.0 GiB",
                        CapacityText: "256.0 GiB",
                        HasIsoMedia: false,
                        DiskNumber: null,
                        SerialNumber: null),
                ],
                network:
                [
                    new VmWorkspaceFixtureNetworkAdapter(
                        Id: $"nic-{id}-0",
                        Name: "受防护网络适配器",
                        IsLegacy: false,
                        IsConnected: true,
                        SwitchName: "Corp Isolated Switch",
                        MacAddress: state == VmState.Saved ? "00:15:5D:88:10:01" : "00:15:5D:88:10:02",
                        IsStaticMac: true,
                        VlanMode: "Access",
                        Ipv4: [],
                        Ipv6: []),
                ],
                bootOrder:
                [
                    new VmWorkspaceFixtureBootEntry("boot-win", "File", "Windows Boot Manager", "Windows 启动管理器"),
                    new VmWorkspaceFixtureBootEntry("boot-scsi", "Drive", "EFI SCSI Device", $"{name}.vhdx"),
                ]);

        var savedVm = MakeShieldedVm(
            "vm-saved-shielded",
            new Guid("2E8D4F10-6A1B-4C93-8E55-19A0B3C7D401"),
            "Shielded-Corp-01",
            VmState.Saved);

        var offVm = MakeShieldedVm(
            "vm-off-shielded",
            new Guid("4F7A1C88-3B92-4E61-9D40-22B8E5F1A704"),
            "Shielded-Corp-Off",
            VmState.PoweredOff);

        return new VmWorkspaceFixturePreset(
            Id: "saved-shielded",
            Title: "已保存与受防护虚拟机",
            Description: "验证已保存电源态与受防护安全策略双重门控锁定",
            DefaultVmId: "vm-saved-shielded",
            Host: host,
            Vms: [savedVm, offVm]);
    }

    private static VmWorkspaceFixturePreset BuildSuspendedGen2Preset()
    {
        var host = new VmWorkspaceFixtureHost(
            Name: "EXHYPERV-DEMO",
            Architecture: "ARM64",
            IsIntel: false,
            IsArm64: true,
            HardwareIsolationSupported: false,
            LogicalProcessorCount: 12,
            CpuModel: "Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz",
            MemoryMiB: 32768,
            Switches: ["Default Switch", "Internal Lab Switch"]);

        var suspendedVm = CreateVm(
            host: host,
            id: "vm-suspended-gen2",
            guid: new Guid("9C3A7B21-4D8E-4F12-B601-88E2C4A9F502"),
            name: "Ubuntu-Lab-Paused",
            osType: "linux",
            osDisplayName: "Ubuntu",
            groupName: "实验环境",
            state: VmState.Suspended,
            uptime: "05:41:10",
            generation: 2,
            configurationVersion: "12.0",
            networkAdapterIsLegacy: false,
            processor: new VmWorkspaceFixtureProcessor(
                Count: 4,
                Reservation: 0,
                Limit: 100000,
                RelativeWeight: 100,
                ExposeVirtualizationExtensions: false,
                EnableHostResourceProtection: false,
                CompatibilityForMigrationEnabled: false,
                CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                CompatibilityForOlderOperatingSystemsEnabled: false,
                SmtMode: nameof(SmtMode.Inherit),
                DisableSpeculationControls: false,
                MaxProcessorsPerNumaNode: 12,
                MaxNumaNodesPerSocket: 1,
                SupportedProps: Arm64V12ProcessorProps),
            memory: new VmWorkspaceFixtureMemory(
                Startup: 6144,
                Assigned: 4096,
                UsedPercent: 61,
                DynamicMemoryEnabled: true,
                Minimum: 1024,
                Maximum: 8192,
                Buffer: 20,
                Weight: 5000,
                BackingPageSize: 0,
                SupportsBackingPageSize: true,
                SgxEnabled: null,
                SupportedProps: Arm64V12MemoryProps),
            power: new VmWorkspaceFixturePower(
                HibernationEnabled: false,
                HibernationAvailable: true,
                TurnOffOnGuestRestart: false,
                TurnOffOnGuestRestartAvailable: true,
                BatteryEnabled: false,
                BatteryAvailable: true),
            console: new VmWorkspaceFixtureConsole(
                Available: true,
                BasicEnabled: true,
                LockOnDisconnect: false,
                LockOnDisconnectAvailable: true,
                ResolutionType: 3,
                Width: 1920,
                Height: 1080,
                ResolutionAvailable: true,
                ResolutionKnown: true,
                EnhancedClipboard: true,
                EnhancedClipboardAvailable: true,
                EnhancedAudioOutput: true,
                EnhancedAudioOutputAvailable: true,
                EnhancedAudioInput: false,
                EnhancedAudioInputAvailable: true),
            compat: new VmWorkspaceFixtureCompat(
                BootPciExpress: false,
                BootPciExpressAvailable: true,
                FullScsiEnabled: false,
                FullScsiAvailable: true,
                NumLockEnabled: false,
                NumLockAvailable: true),
            pcie: new VmWorkspaceFixturePcie(
                EmulationAvailable: true,
                EmulationEnabled: false,
                TopologyAvailable: true,
                DeviceAvailable: false),
            security: new VmWorkspaceFixtureSecurity(
                Available: true,
                SecureBootEnabled: true,
                SecureBootTemplateId: UefiCaSecureBootTemplateId,
                TpmEnabled: true,
                EncryptEnabled: false,
                Shielded: false,
                BindToHostTpm: false,
                BindToHostTpmAvailable: true,
                VirtualizationBasedSecurityOptOut: false,
                VbsOptOutAvailable: true,
                MigrationDisabled: false,
                MigratableAvailable: true),
            checkpoints: new VmWorkspaceFixtureCheckpoints(
                Enabled: true,
                EnabledAvailable: true,
                Available: true,
                CurrentId: "cp-ubuntu-current",
                Nodes:
                [
                    new VmWorkspaceFixtureCheckpointNode(
                        Id: "cp-ubuntu-root",
                        ParentId: null,
                        Name: "纯净系统基线",
                        SnapshotType: "Production",
                        CreatedAtUtc: "2026-11-20T08:00:00Z",
                        IsCurrent: false),
                    new VmWorkspaceFixtureCheckpointNode(
                        Id: "cp-ubuntu-branch",
                        ParentId: "cp-ubuntu-root",
                        Name: "内核调试分支",
                        SnapshotType: "Standard",
                        CreatedAtUtc: "2026-11-28T14:30:00Z",
                        IsCurrent: false),
                    new VmWorkspaceFixtureCheckpointNode(
                        Id: "cp-ubuntu-current",
                        ParentId: "cp-ubuntu-branch",
                        Name: "当前暂停快照",
                        SnapshotType: "Standard",
                        CreatedAtUtc: "2026-12-06T19:15:00Z",
                        IsCurrent: true),
                ]),
            storage:
            [
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-ubuntu-0",
                    DisplayName: "Ubuntu-Lab-Paused.avhdx",
                    DriveType: "HardDisk",
                    DiskType: "Virtual",
                    VhdType: "Differencing",
                    ControllerType: "SCSI",
                    ControllerNumber: 0,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\Ubuntu-Lab\Ubuntu-Lab-Paused.avhdx",
                    ParentPath: @"D:\Hyper-V\Ubuntu-Lab\Ubuntu-Lab-Paused.vhdx",
                    FileSizeBytes: 12_884_901_888L,
                    CapacityBytes: 137_438_953_472L,
                    FileSizeText: "12.0 GiB",
                    CapacityText: "128.0 GiB",
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
            ],
            network:
            [
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-ubuntu-0",
                    Name: "网络适配器",
                    IsLegacy: false,
                    IsConnected: true,
                    SwitchName: "Internal Lab Switch",
                    MacAddress: "00:15:5D:3C:77:02",
                    IsStaticMac: false,
                    VlanMode: "Off",
                    Ipv4: ["10.20.40.18"],
                    Ipv6: ["fe80::215:5dff:fe3c:7702"]),
            ],
            bootOrder:
            [
                new VmWorkspaceFixtureBootEntry("boot-ubuntu", "File", "ubuntu", "GRUB UEFI 引导程序"),
                new VmWorkspaceFixtureBootEntry("boot-scsi", "Drive", "EFI SCSI Device", "Ubuntu-Lab-Paused.avhdx"),
                new VmWorkspaceFixtureBootEntry("boot-pxe", "Network", "EFI Network", "PXE 网络引导"),
            ]);

        return new VmWorkspaceFixturePreset(
            Id: "suspended-gen2",
            Title: "已暂停第 2 代与检查点分支",
            Description: "验证已暂停电源态、动态内存与三节点检查点树门控",
            DefaultVmId: "vm-suspended-gen2",
            Host: host,
            Vms: [suspendedVm]);
    }

    private static VmWorkspaceFixturePreset BuildOffGen1X64Preset()
    {
        var host = new VmWorkspaceFixtureHost(
            Name: "EXHYPERV-LEGACY-X64",
            Architecture: "X64",
            IsIntel: true,
            IsArm64: false,
            HardwareIsolationSupported: false,
            LogicalProcessorCount: 16,
            CpuModel: "Intel(R) Core(TM) i7-14700K @ 3.40 GHz",
            MemoryMiB: 65536,
            Switches: ["Default Switch", "Legacy VLAN Switch"]);

        var gen1Vm = CreateVm(
            host: host,
            id: "vm-off-gen1-x64",
            guid: new Guid("5B1E6C34-9F2A-4D78-A410-77C3D5E1B603"),
            name: "Legacy-ERP-Gen1",
            osType: "windows",
            osDisplayName: "Windows",
            groupName: "传统业务",
            state: VmState.PoweredOff,
            uptime: "00:00:00",
            generation: 1,
            configurationVersion: "9.0",
            networkAdapterIsLegacy: true,
            processor: new VmWorkspaceFixtureProcessor(
                Count: 2,
                Reservation: 0,
                Limit: 100000,
                RelativeWeight: 100,
                ExposeVirtualizationExtensions: false,
                EnableHostResourceProtection: false,
                CompatibilityForMigrationEnabled: true,
                CompatibilityForMigrationMode: nameof(VmMigrationCompatibilityMode.MinimumFeatureSet),
                CompatibilityForOlderOperatingSystemsEnabled: false,
                SmtMode: nameof(SmtMode.Inherit),
                DisableSpeculationControls: false,
                MaxProcessorsPerNumaNode: 8,
                MaxNumaNodesPerSocket: 1,
                SupportedProps: Gen1V9ProcessorProps),
            memory: new VmWorkspaceFixtureMemory(
                Startup: 4096,
                Assigned: 0,
                UsedPercent: 0,
                DynamicMemoryEnabled: false,
                Minimum: 1024,
                Maximum: 8192,
                Buffer: 20,
                Weight: 5000,
                BackingPageSize: 0,
                SupportsBackingPageSize: true,
                SgxEnabled: null,
                SupportedProps: Gen1V9MemoryProps),
            power: new VmWorkspaceFixturePower(
                HibernationEnabled: false,
                HibernationAvailable: true,
                TurnOffOnGuestRestart: false,
                TurnOffOnGuestRestartAvailable: true,
                BatteryEnabled: false,
                BatteryAvailable: false),
            console: new VmWorkspaceFixtureConsole(
                Available: false,
                BasicEnabled: false,
                LockOnDisconnect: false,
                LockOnDisconnectAvailable: true,
                ResolutionType: 4,
                Width: 1280,
                Height: 1024,
                ResolutionAvailable: true,
                ResolutionKnown: true,
                EnhancedClipboard: false,
                EnhancedClipboardAvailable: false,
                EnhancedAudioOutput: false,
                EnhancedAudioOutputAvailable: false,
                EnhancedAudioInput: false,
                EnhancedAudioInputAvailable: false),
            compat: new VmWorkspaceFixtureCompat(
                BootPciExpress: false,
                BootPciExpressAvailable: false,
                FullScsiEnabled: false,
                FullScsiAvailable: true,
                NumLockEnabled: true,
                NumLockAvailable: true),
            pcie: new VmWorkspaceFixturePcie(
                EmulationAvailable: false,
                EmulationEnabled: false,
                TopologyAvailable: false,
                DeviceAvailable: false),
            security: new VmWorkspaceFixtureSecurity(
                Available: false,
                SecureBootEnabled: false,
                SecureBootTemplateId: string.Empty,
                TpmEnabled: false,
                EncryptEnabled: false,
                Shielded: false,
                BindToHostTpm: false,
                BindToHostTpmAvailable: false,
                VirtualizationBasedSecurityOptOut: false,
                VbsOptOutAvailable: false,
                MigrationDisabled: false,
                MigratableAvailable: false),
            checkpoints: new VmWorkspaceFixtureCheckpoints(
                Enabled: true,
                EnabledAvailable: true,
                Available: true,
                CurrentId: null,
                Nodes: []),
            storage:
            [
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-erp-os",
                    DisplayName: "Legacy-ERP-OS.vhd",
                    DriveType: "HardDisk",
                    DiskType: "Virtual",
                    VhdType: "Fixed",
                    ControllerType: "IDE",
                    ControllerNumber: 0,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\Legacy-ERP\Legacy-ERP-OS.vhd",
                    ParentPath: null,
                    FileSizeBytes: 85_899_345_920L,
                    CapacityBytes: 85_899_345_920L,
                    FileSizeText: "80.0 GiB",
                    CapacityText: "80.0 GiB",
                    HasIsoMedia: false,
                    DiskNumber: null,
                    SerialNumber: null),
                new VmWorkspaceFixtureStorageItem(
                    Id: "st-erp-iso",
                    DisplayName: "ERP-Setup-SP3.iso",
                    DriveType: "DvdDrive",
                    DiskType: "Iso",
                    VhdType: "ISO",
                    ControllerType: "IDE",
                    ControllerNumber: 1,
                    ControllerLocation: 0,
                    Path: @"D:\Hyper-V\ISO\ERP-Setup-SP3.iso",
                    ParentPath: null,
                    FileSizeBytes: 4_509_715_661L,
                    CapacityBytes: 4_509_715_661L,
                    FileSizeText: "4.2 GiB",
                    CapacityText: "4.2 GiB",
                    HasIsoMedia: true,
                    DiskNumber: null,
                    SerialNumber: null),
            ],
            network:
            [
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-erp-legacy",
                    Name: "旧版网络适配器",
                    IsLegacy: true,
                    IsConnected: true,
                    SwitchName: "Legacy VLAN Switch",
                    MacAddress: "00:15:5D:09:41:01",
                    IsStaticMac: true,
                    VlanMode: "Off",
                    Ipv4: [],
                    Ipv6: []),
                new VmWorkspaceFixtureNetworkAdapter(
                    Id: "nic-erp-synth",
                    Name: "网络适配器",
                    IsLegacy: false,
                    IsConnected: true,
                    SwitchName: "Default Switch",
                    MacAddress: "00:15:5D:09:41:02",
                    IsStaticMac: false,
                    VlanMode: "Off",
                    Ipv4: [],
                    Ipv6: []),
            ],
            bootOrder:
            [
                new VmWorkspaceFixtureBootEntry("bios-cd", "CD", "CD", "ERP-Setup-SP3.iso"),
                new VmWorkspaceFixtureBootEntry("bios-ide", "IDE", "IDE", "Legacy-ERP-OS.vhd"),
                new VmWorkspaceFixtureBootEntry("bios-legacy-nic", "LegacyNetworkAdapter", "旧版网络适配器", "传统 PXE 启动"),
                new VmWorkspaceFixtureBootEntry("bios-floppy", "Floppy", "软盘", "软盘驱动器"),
            ]);

        return new VmWorkspaceFixturePreset(
            Id: "off-gen1-x64",
            Title: "已关机第 1 代 x64 传统工作负载",
            Description: "验证第 1 代 IDE 存储、旧版仿真网卡与第 2 代专属功能门控",
            DefaultVmId: "vm-off-gen1-x64",
            Host: host,
            Vms: [gen1Vm]);
    }

    private static VmWorkspaceFixtureVm CreateVm(
        VmWorkspaceFixtureHost host,
        string id,
        Guid guid,
        string name,
        string osType,
        string osDisplayName,
        string? groupName,
        VmState state,
        string uptime,
        int generation,
        string configurationVersion,
        bool networkAdapterIsLegacy,
        VmWorkspaceFixtureProcessor processor,
        VmWorkspaceFixtureMemory memory,
        VmWorkspaceFixturePower power,
        VmWorkspaceFixtureConsole console,
        VmWorkspaceFixtureCompat compat,
        VmWorkspaceFixturePcie pcie,
        VmWorkspaceFixtureSecurity security,
        VmWorkspaceFixtureCheckpoints checkpoints,
        IReadOnlyList<VmWorkspaceFixtureStorageItem> storage,
        IReadOnlyList<VmWorkspaceFixtureNetworkAdapter> network,
        IReadOnlyList<VmWorkspaceFixtureBootEntry> bootOrder)
    {
        var procSettings = new VmProcessorSettings
        {
            Count = processor.Count,
            Reservation = processor.Reservation,
            Limit = processor.Limit,
            RelativeWeight = processor.RelativeWeight,
            ExposeVirtualizationExtensions = processor.ExposeVirtualizationExtensions,
            EnableHostResourceProtection = processor.EnableHostResourceProtection,
            CompatibilityForMigrationEnabled = processor.CompatibilityForMigrationEnabled,
            CompatibilityForMigrationMode = Enum.Parse<VmMigrationCompatibilityMode>(processor.CompatibilityForMigrationMode, ignoreCase: false),
            CompatibilityForOlderOperatingSystemsEnabled = processor.CompatibilityForOlderOperatingSystemsEnabled,
            SmtMode = Enum.Parse<SmtMode>(processor.SmtMode, ignoreCase: false),
            DisableSpeculationControls = processor.DisableSpeculationControls,
            MaxProcessorsPerNumaNode = processor.MaxProcessorsPerNumaNode,
            MaxNumaNodesPerSocket = processor.MaxNumaNodesPerSocket,
            SupportedProps = new HashSet<string>(processor.SupportedProps, StringComparer.OrdinalIgnoreCase),
        };

        var memSettings = new VmMemorySettings
        {
            Startup = memory.Startup,
            DynamicMemoryEnabled = memory.DynamicMemoryEnabled,
            Minimum = memory.Minimum,
            Maximum = memory.Maximum,
            Buffer = memory.Buffer,
            Weight = memory.Weight,
            BackingPageSize = memory.BackingPageSize,
            SgxEnabled = memory.SgxEnabled,
            SupportedProps = new HashSet<string>(memory.SupportedProps, StringComparer.Ordinal),
        };
        memSettings.ConfigurePageSizeSupport(memory.SupportsBackingPageSize);

        var input = new VmWorkspaceConditionInput
        {
            VmId = guid,
            State = state,
            Generation = generation,
            ConfigurationVersion = configurationVersion,
            IsIntelHost = host.IsIntel,
            IsArm64Host = host.IsArm64,
            HardwareIsolationSupported = host.HardwareIsolationSupported,
            HibernationAvailable = power.HibernationAvailable,
            TurnOffOnGuestRestartAvailable = power.TurnOffOnGuestRestartAvailable,
            BatteryAvailable = power.BatteryAvailable,
            ConsoleAvailable = console.Available,
            ConsoleEnabled = console.Available ? console.BasicEnabled : null,
            LockOnDisconnectAvailable = console.LockOnDisconnectAvailable,
            ResolutionAvailable = console.ResolutionAvailable,
            ResolutionKnown = console.ResolutionKnown,
            EnhancedClipboardAvailable = console.EnhancedClipboardAvailable,
            EnhancedAudioOutputAvailable = console.EnhancedAudioOutputAvailable,
            EnhancedAudioInputAvailable = console.EnhancedAudioInputAvailable,
            BootPciExpressAvailable = compat.BootPciExpressAvailable,
            FullScsiAvailable = compat.FullScsiAvailable,
            FullScsiEnabled = compat.FullScsiEnabled,
            NumLockAvailable = compat.NumLockAvailable,
            PcieEmulationAvailable = pcie.EmulationAvailable,
            PcieEmulationEnabled = pcie.EmulationEnabled,
            PcieTopologyAvailable = pcie.TopologyAvailable,
            PcieDeviceAvailable = pcie.DeviceAvailable,
            CheckpointsEnabledAvailable = checkpoints.EnabledAvailable,
            CheckpointsAvailable = checkpoints.Available,
            IdentityAvailable = true,
            MetadataAvailable = true,
            AffinityAvailable = true,
            StorageAvailable = true,
            SerialAvailable = true,
            NetworkAvailable = true,
            NetworkAdapterIsLegacy = networkAdapterIsLegacy,
            MmioAvailable = true,
            GpuAvailable = true,
            ProcessorSettings = procSettings,
            MemorySettings = memSettings,
        };

        if (generation == 2 && security.Available)
        {
            input.SecurityAvailable = true;
            input.Security = new VmSecurityService.VmSecurityInfo(
                security.SecureBootEnabled,
                security.SecureBootTemplateId,
                security.TpmEnabled,
                security.EncryptEnabled,
                security.Shielded);
            input.Shielded = security.Shielded;
            input.TpmEnabled = security.TpmEnabled;
            input.VbsOptOut = security.VirtualizationBasedSecurityOptOut;
            input.BindToHostTpmAvailable = security.BindToHostTpmAvailable;
            input.VbsOptOutAvailable = security.VbsOptOutAvailable;
            input.MigratableAvailable = security.MigratableAvailable;
        }

        var conditions = VmWorkspaceService.EvaluateConditions(input);
        return new VmWorkspaceFixtureVm(
            Id: id,
            Guid: guid,
            Name: name,
            OsType: osType,
            OsDisplayName: osDisplayName,
            GroupName: groupName,
            State: state,
            Uptime: uptime,
            Generation: generation,
            ConfigurationVersion: configurationVersion,
            NetworkAdapterIsLegacy: networkAdapterIsLegacy,
            Processor: processor,
            Memory: memory,
            Power: power,
            Console: console,
            Compat: compat,
            Pcie: pcie,
            Security: security,
            Checkpoints: checkpoints,
            Storage: storage,
            Network: network,
            BootOrder: bootOrder,
            Conditions: conditions);
    }

    private static VmWorkspaceFixtureErrorSample[] BuildErrorSamples(CultureInfo zhCn, CultureInfo enUs)
    {
        const string batteryRaw =
            "“test”无法删除设备“Virtual Battery”: %%2147749889 (0x80041001)\r\n。(虚拟机 ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)\r\n当虚拟机正在运行时，“test”无法删除设备“Virtual Battery”。(虚拟机 ID 3B92533F-BB6A-42A1-ABB2-52ED18FD7974)";
        var batteryResp = ApiResponse.Fail(batteryRaw, 32768, ApiErrorSource.Wmi, kind: ApiErrorKind.OperationFailed)
            .WithDiagnostic(CoreErrorCode.MethodFailed, batteryRaw);

        const string deniedRaw = "Access denied (0x80070005)";
        var deniedResp = ApiResponse.Fail(deniedRaw, 32769, ApiErrorSource.Wmi, kind: ApiErrorKind.AccessDenied);

        var unknownResp = ApiResponse.Fail(string.Empty, kind: ApiErrorKind.OutcomeUnknown)
            .WithDiagnostic(CoreErrorCode.VmmsRecoveredOutcomeUnknown);

        return
        [
            CreateErrorSample("wmi-battery-running", "运行态移除虚拟电池 WMI 失败", batteryRaw, batteryResp, zhCn, enUs),
            CreateErrorSample("access-denied", "WMI 拒绝访问", deniedRaw, deniedResp, zhCn, enUs),
            CreateErrorSample("outcome-unknown", "服务恢复后结果未决", string.Empty, unknownResp, zhCn, enUs),
        ];
    }

    private static VmWorkspaceFixtureErrorSample CreateErrorSample(
        string id,
        string title,
        string rawInput,
        ApiResponse response,
        CultureInfo zhCn,
        CultureInfo enUs)
    {
        var zh = CoreErrorPresenter.Present(response, zhCn);
        var en = CoreErrorPresenter.Present(response, enUs);
        return new VmWorkspaceFixtureErrorSample(
            Id: id,
            Title: title,
            RawInput: rawInput,
            Code: response.Code,
            ErrorSource: response.ErrorSource.ToString(),
            Summary: zh.Summary,
            Detail: zh.Detail,
            SummaryEn: en.Summary,
            DetailEn: en.Detail,
            DiagnosticCode: zh.DiagnosticCode.ToString(),
            ErrorKind: zh.ErrorKind);
    }

    private static string Serialize(Action<Utf8JsonWriter> write)
    {
        using var stream = new MemoryStream(16 * 1024);
        using (var writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            write(writer);
        }
        return Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    private static void WriteBundle(Utf8JsonWriter writer, VmWorkspaceFixtureBundle bundle)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", bundle.SchemaVersion);
        writer.WriteString("culture", bundle.Culture);
        writer.WriteString("fallbackCulture", bundle.FallbackCulture);
        writer.WriteString("defaultPreset", bundle.DefaultPreset);

        writer.WriteStartArray("presetIds");
        foreach (var preset in bundle.Presets)
            writer.WriteStringValue(preset.Id);
        writer.WriteEndArray();

        writer.WriteStartObject("presets");
        foreach (var preset in bundle.Presets)
        {
            writer.WritePropertyName(preset.Id);
            WritePresetBody(writer, preset, includeEnvelopeMetadata: false);
        }
        writer.WriteEndObject();

        writer.WritePropertyName("errorSamples");
        WriteErrorSampleMap(writer, bundle.ErrorSamples);
        writer.WriteEndObject();
    }

    private static void WriteStandalonePreset(Utf8JsonWriter writer, VmWorkspaceFixturePreset preset) =>
        WritePresetBody(writer, preset, includeEnvelopeMetadata: true);

    private static void WriteStandaloneErrorSamples(Utf8JsonWriter writer, IReadOnlyList<VmWorkspaceFixtureErrorSample> samples)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schemaVersion", SchemaVersion);
        writer.WriteString("culture", PrimaryCultureName);
        writer.WriteString("fallbackCulture", FallbackCultureName);
        writer.WritePropertyName("errorSamples");
        WriteErrorSampleMap(writer, samples);
        writer.WriteEndObject();
    }

    private static void WriteErrorSampleMap(Utf8JsonWriter writer, IReadOnlyList<VmWorkspaceFixtureErrorSample> samples)
    {
        writer.WriteStartObject();
        foreach (var sample in samples)
        {
            writer.WritePropertyName(sample.Id);
            writer.WriteStartObject();
            writer.WriteString("id", sample.Id);
            writer.WriteString("title", sample.Title);
            writer.WriteString("rawInput", sample.RawInput);
            writer.WriteNumber("code", sample.Code);
            writer.WriteString("errorSource", sample.ErrorSource);
            writer.WriteString("summary", sample.Summary);
            writer.WriteString("detail", sample.Detail);
            writer.WriteString("summaryEn", sample.SummaryEn);
            writer.WriteString("detailEn", sample.DetailEn);
            writer.WriteString("diagnosticCode", sample.DiagnosticCode);
            writer.WriteString("errorKind", sample.ErrorKind);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    private static void WritePresetBody(Utf8JsonWriter writer, VmWorkspaceFixturePreset preset, bool includeEnvelopeMetadata)
    {
        writer.WriteStartObject();
        if (includeEnvelopeMetadata)
        {
            writer.WriteNumber("schemaVersion", SchemaVersion);
            writer.WriteString("culture", PrimaryCultureName);
        }
        writer.WriteString("id", preset.Id);
        writer.WriteString("title", preset.Title);
        writer.WriteString("description", preset.Description);
        writer.WriteString("defaultVmId", preset.DefaultVmId);

        writer.WriteStartObject("host");
        writer.WriteString("name", preset.Host.Name);
        writer.WriteString("architecture", preset.Host.Architecture);
        writer.WriteBoolean("isIntel", preset.Host.IsIntel);
        writer.WriteBoolean("isArm64", preset.Host.IsArm64);
        writer.WriteBoolean("hardwareIsolationSupported", preset.Host.HardwareIsolationSupported);
        writer.WriteNumber("logicalProcessorCount", preset.Host.LogicalProcessorCount);
        writer.WriteString("cpuModel", preset.Host.CpuModel);
        writer.WriteNumber("memoryMiB", preset.Host.MemoryMiB);
        WriteStringArray(writer, "switches", preset.Host.Switches);
        writer.WriteEndObject();

        writer.WriteStartArray("vms");
        foreach (var vm in preset.Vms)
            WriteVm(writer, vm);
        writer.WriteEndArray();

        writer.WriteEndObject();
    }

    private static void WriteVm(Utf8JsonWriter writer, VmWorkspaceFixtureVm vm)
    {
        writer.WriteStartObject();
        writer.WriteString("id", vm.Id);
        writer.WriteString("guid", vm.Guid.ToString("D", CultureInfo.InvariantCulture).ToUpperInvariant());
        writer.WriteString("name", vm.Name);
        writer.WriteString("osType", vm.OsType);
        writer.WriteString("osDisplayName", vm.OsDisplayName);
        WriteNullableString(writer, "groupName", vm.GroupName);
        writer.WriteString("state", vm.State.ToString());
        writer.WriteString("uptime", vm.Uptime);
        writer.WriteNumber("generation", vm.Generation);
        writer.WriteString("configurationVersion", vm.ConfigurationVersion);
        writer.WriteBoolean("networkAdapterIsLegacy", vm.NetworkAdapterIsLegacy);

        writer.WriteStartObject("processor");
        writer.WriteNumber("count", vm.Processor.Count);
        writer.WriteNumber("reservation", vm.Processor.Reservation);
        writer.WriteNumber("limit", vm.Processor.Limit);
        writer.WriteNumber("relativeWeight", vm.Processor.RelativeWeight);
        WriteNullableBool(writer, "exposeVirtualizationExtensions", vm.Processor.ExposeVirtualizationExtensions);
        WriteNullableBool(writer, "enableHostResourceProtection", vm.Processor.EnableHostResourceProtection);
        WriteNullableBool(writer, "compatibilityForMigrationEnabled", vm.Processor.CompatibilityForMigrationEnabled);
        writer.WriteString("compatibilityForMigrationMode", vm.Processor.CompatibilityForMigrationMode);
        WriteNullableBool(writer, "compatibilityForOlderOperatingSystemsEnabled", vm.Processor.CompatibilityForOlderOperatingSystemsEnabled);
        writer.WriteString("smtMode", vm.Processor.SmtMode);
        WriteNullableBool(writer, "disableSpeculationControls", vm.Processor.DisableSpeculationControls);
        WriteNullableUInt64(writer, "maxProcessorsPerNumaNode", vm.Processor.MaxProcessorsPerNumaNode);
        WriteNullableUInt64(writer, "maxNumaNodesPerSocket", vm.Processor.MaxNumaNodesPerSocket);
        WriteStringArray(writer, "supportedProps", vm.Processor.SupportedProps);
        writer.WriteEndObject();

        writer.WriteStartObject("memory");
        writer.WriteNumber("startup", vm.Memory.Startup);
        writer.WriteNumber("assigned", vm.Memory.Assigned);
        writer.WriteNumber("usedPercent", vm.Memory.UsedPercent);
        writer.WriteBoolean("dynamicMemoryEnabled", vm.Memory.DynamicMemoryEnabled);
        writer.WriteNumber("minimum", vm.Memory.Minimum);
        writer.WriteNumber("maximum", vm.Memory.Maximum);
        writer.WriteNumber("buffer", vm.Memory.Buffer);
        writer.WriteNumber("weight", vm.Memory.Weight);
        WriteNullableByte(writer, "backingPageSize", vm.Memory.BackingPageSize);
        writer.WriteBoolean("supportsBackingPageSize", vm.Memory.SupportsBackingPageSize);
        WriteNullableBool(writer, "sgxEnabled", vm.Memory.SgxEnabled);
        WriteStringArray(writer, "supportedProps", vm.Memory.SupportedProps);
        writer.WriteEndObject();

        writer.WriteStartObject("power");
        writer.WriteBoolean("hibernationEnabled", vm.Power.HibernationEnabled);
        writer.WriteBoolean("hibernationAvailable", vm.Power.HibernationAvailable);
        writer.WriteBoolean("turnOffOnGuestRestart", vm.Power.TurnOffOnGuestRestart);
        writer.WriteBoolean("turnOffOnGuestRestartAvailable", vm.Power.TurnOffOnGuestRestartAvailable);
        writer.WriteBoolean("batteryEnabled", vm.Power.BatteryEnabled);
        writer.WriteBoolean("batteryAvailable", vm.Power.BatteryAvailable);
        writer.WriteEndObject();

        writer.WriteStartObject("console");
        writer.WriteBoolean("available", vm.Console.Available);
        writer.WriteBoolean("basicEnabled", vm.Console.BasicEnabled);
        writer.WriteBoolean("lockOnDisconnect", vm.Console.LockOnDisconnect);
        writer.WriteBoolean("lockOnDisconnectAvailable", vm.Console.LockOnDisconnectAvailable);
        writer.WriteNumber("resolutionType", vm.Console.ResolutionType);
        writer.WriteNumber("width", vm.Console.Width);
        writer.WriteNumber("height", vm.Console.Height);
        writer.WriteBoolean("resolutionAvailable", vm.Console.ResolutionAvailable);
        writer.WriteBoolean("resolutionKnown", vm.Console.ResolutionKnown);
        writer.WriteBoolean("enhancedClipboard", vm.Console.EnhancedClipboard);
        writer.WriteBoolean("enhancedClipboardAvailable", vm.Console.EnhancedClipboardAvailable);
        writer.WriteBoolean("enhancedAudioOutput", vm.Console.EnhancedAudioOutput);
        writer.WriteBoolean("enhancedAudioOutputAvailable", vm.Console.EnhancedAudioOutputAvailable);
        writer.WriteBoolean("enhancedAudioInput", vm.Console.EnhancedAudioInput);
        writer.WriteBoolean("enhancedAudioInputAvailable", vm.Console.EnhancedAudioInputAvailable);
        writer.WriteEndObject();

        writer.WriteStartObject("compat");
        writer.WriteBoolean("bootPciExpress", vm.Compat.BootPciExpress);
        writer.WriteBoolean("bootPciExpressAvailable", vm.Compat.BootPciExpressAvailable);
        writer.WriteBoolean("fullScsiEnabled", vm.Compat.FullScsiEnabled);
        writer.WriteBoolean("fullScsiAvailable", vm.Compat.FullScsiAvailable);
        writer.WriteBoolean("numLockEnabled", vm.Compat.NumLockEnabled);
        writer.WriteBoolean("numLockAvailable", vm.Compat.NumLockAvailable);
        writer.WriteEndObject();

        writer.WriteStartObject("pcie");
        writer.WriteBoolean("emulationAvailable", vm.Pcie.EmulationAvailable);
        writer.WriteBoolean("emulationEnabled", vm.Pcie.EmulationEnabled);
        writer.WriteBoolean("topologyAvailable", vm.Pcie.TopologyAvailable);
        writer.WriteBoolean("deviceAvailable", vm.Pcie.DeviceAvailable);
        writer.WriteEndObject();

        writer.WriteStartObject("security");
        writer.WriteBoolean("available", vm.Security.Available);
        writer.WriteBoolean("secureBootEnabled", vm.Security.SecureBootEnabled);
        writer.WriteString("secureBootTemplateId", vm.Security.SecureBootTemplateId);
        writer.WriteBoolean("tpmEnabled", vm.Security.TpmEnabled);
        writer.WriteBoolean("encryptEnabled", vm.Security.EncryptEnabled);
        writer.WriteBoolean("shielded", vm.Security.Shielded);
        writer.WriteBoolean("bindToHostTpm", vm.Security.BindToHostTpm);
        writer.WriteBoolean("bindToHostTpmAvailable", vm.Security.BindToHostTpmAvailable);
        writer.WriteBoolean("virtualizationBasedSecurityOptOut", vm.Security.VirtualizationBasedSecurityOptOut);
        writer.WriteBoolean("vbsOptOutAvailable", vm.Security.VbsOptOutAvailable);
        writer.WriteBoolean("migrationDisabled", vm.Security.MigrationDisabled);
        writer.WriteBoolean("migratableAvailable", vm.Security.MigratableAvailable);
        writer.WriteEndObject();

        writer.WriteStartObject("checkpoints");
        writer.WriteBoolean("enabled", vm.Checkpoints.Enabled);
        writer.WriteBoolean("enabledAvailable", vm.Checkpoints.EnabledAvailable);
        writer.WriteBoolean("available", vm.Checkpoints.Available);
        WriteNullableString(writer, "currentId", vm.Checkpoints.CurrentId);
        writer.WriteStartArray("nodes");
        foreach (var node in vm.Checkpoints.Nodes)
        {
            writer.WriteStartObject();
            writer.WriteString("id", node.Id);
            WriteNullableString(writer, "parentId", node.ParentId);
            writer.WriteString("name", node.Name);
            writer.WriteString("snapshotType", node.SnapshotType);
            writer.WriteString("createdAtUtc", node.CreatedAtUtc);
            writer.WriteBoolean("isCurrent", node.IsCurrent);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();

        writer.WriteStartArray("storage");
        foreach (var disk in vm.Storage)
        {
            writer.WriteStartObject();
            writer.WriteString("id", disk.Id);
            writer.WriteString("displayName", disk.DisplayName);
            writer.WriteString("driveType", disk.DriveType);
            writer.WriteString("diskType", disk.DiskType);
            writer.WriteString("vhdType", disk.VhdType);
            writer.WriteString("controllerType", disk.ControllerType);
            writer.WriteNumber("controllerNumber", disk.ControllerNumber);
            writer.WriteNumber("controllerLocation", disk.ControllerLocation);
            writer.WriteString("path", disk.Path);
            WriteNullableString(writer, "parentPath", disk.ParentPath);
            writer.WriteNumber("fileSizeBytes", disk.FileSizeBytes);
            writer.WriteNumber("capacityBytes", disk.CapacityBytes);
            writer.WriteString("fileSizeText", disk.FileSizeText);
            writer.WriteString("capacityText", disk.CapacityText);
            writer.WriteBoolean("hasIsoMedia", disk.HasIsoMedia);
            WriteNullableInt32(writer, "diskNumber", disk.DiskNumber);
            WriteNullableString(writer, "serialNumber", disk.SerialNumber);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteStartArray("network");
        foreach (var nic in vm.Network)
        {
            writer.WriteStartObject();
            writer.WriteString("id", nic.Id);
            writer.WriteString("name", nic.Name);
            writer.WriteBoolean("isLegacy", nic.IsLegacy);
            writer.WriteBoolean("isConnected", nic.IsConnected);
            writer.WriteString("switchName", nic.SwitchName);
            writer.WriteString("macAddress", nic.MacAddress);
            writer.WriteBoolean("isStaticMac", nic.IsStaticMac);
            writer.WriteString("vlanMode", nic.VlanMode);
            WriteStringArray(writer, "ipv4", nic.Ipv4);
            WriteStringArray(writer, "ipv6", nic.Ipv6);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WriteStartArray("bootOrder");
        foreach (var entry in vm.BootOrder)
        {
            writer.WriteStartObject();
            writer.WriteString("id", entry.Id);
            writer.WriteString("type", entry.Type);
            writer.WriteString("displayName", entry.DisplayName);
            writer.WriteString("description", entry.Description);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();

        writer.WritePropertyName("conditions");
        WriteConditionsSnapshot(writer, vm.Conditions);

        writer.WriteEndObject();
    }

    private static void WriteConditionsSnapshot(Utf8JsonWriter writer, VmWorkspaceConditionsSnapshot snapshot)
    {
        writer.WriteStartObject();
        writer.WriteString("vmId", snapshot.VmId.ToString("D", CultureInfo.InvariantCulture));
        writer.WriteString("state", snapshot.State.ToString());
        writer.WriteNumber("generation", snapshot.Generation);
        writer.WriteString("configurationVersion", snapshot.ConfigurationVersion);
        writer.WriteString("vmRevision", snapshot.VmRevision);
        writer.WriteStartObject("fields");
        foreach (var (key, field) in snapshot.Fields.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            writer.WritePropertyName(key);
            writer.WriteStartObject();
            writer.WriteBoolean("available", field.Available);
            writer.WriteBoolean("canModify", field.CanModify);
            writer.WriteString("reasonCode", field.ReasonCode.ToString());
            WriteStringArray(writer, "reasonArgs", field.ReasonArgs);
            WriteNullableString(writer, "reason", field.Reason);
            WriteNullableString(writer, "requiredState", field.RequiredState?.ToString());
            writer.WriteBoolean("isHardUnsupported", field.IsHardUnsupported);
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static void WriteStringArray(Utf8JsonWriter writer, string name, IReadOnlyList<string> values)
    {
        writer.WriteStartArray(name);
        foreach (string value in values)
            writer.WriteStringValue(value);
        writer.WriteEndArray();
    }

    private static void WriteNullableString(Utf8JsonWriter writer, string name, string? value)
    {
        if (value is null) writer.WriteNull(name);
        else writer.WriteString(name, value);
    }

    private static void WriteNullableBool(Utf8JsonWriter writer, string name, bool? value)
    {
        if (value.HasValue) writer.WriteBoolean(name, value.Value);
        else writer.WriteNull(name);
    }

    private static void WriteNullableByte(Utf8JsonWriter writer, string name, byte? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
        else writer.WriteNull(name);
    }

    private static void WriteNullableInt32(Utf8JsonWriter writer, string name, int? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
        else writer.WriteNull(name);
    }

    private static void WriteNullableUInt64(Utf8JsonWriter writer, string name, ulong? value)
    {
        if (value.HasValue) writer.WriteNumber(name, value.Value);
        else writer.WriteNull(name);
    }
}
