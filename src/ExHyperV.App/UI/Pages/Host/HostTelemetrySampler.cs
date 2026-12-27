using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed class HostTelemetrySampler
{
    private static readonly object PrewarmGate = new();
    private static HostInventorySnapshot? prewarmedEnvironment;
    private static Task? prewarmEnvironmentTask;
    private static int prewarmVersion;

    private static readonly Lazy<string> InitialProcessorModel = new(() =>
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"HARDWARE\Description\System\CentralProcessor\0");
            return key?.GetValue("ProcessorNameString")?.ToString()?.Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            AppDiagnostics.FailureOnce("Host", "CpuNameReadFailed", ex, TraceEventType.Warning);
            return string.Empty;
        }
    });

    internal static string GetInitialProcessorModel() => InitialProcessorModel.Value;

    internal static TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    internal static void PrewarmEnvironment(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) return;
        lock (PrewarmGate)
        {
            if (prewarmedEnvironment != null || (prewarmEnvironmentTask != null && !prewarmEnvironmentTask.IsCompleted))
                return;
            int version = prewarmVersion;
            prewarmEnvironmentTask = RunPrewarmEnvironmentAsync(version, cancellationToken);
        }
    }

    internal static void InvalidatePrewarmedEnvironment()
    {
        lock (PrewarmGate)
        {
            prewarmVersion++;
            prewarmedEnvironment = null;
            prewarmEnvironmentTask = null;
        }
    }

    internal static void UpdatePrewarmedEnvironment(HostInventorySnapshot snapshot)
    {
        if (!snapshot.HasSlices(HostInventorySlices.Environment)) return;
        lock (PrewarmGate)
            prewarmedEnvironment = snapshot;
    }

    internal static HostInventorySnapshot CreateInitialSnapshotWithPrewarm()
    {
        HostInventorySnapshot? cached;
        lock (PrewarmGate) cached = prewarmedEnvironment;
        return cached ?? CreateInitialSnapshot();
    }

    private static async Task RunPrewarmEnvironmentAsync(int version, CancellationToken cancellationToken)
    {
        try
        {
            var snapshot = await Task.Run(
                () => new HostTelemetrySampler().LoadSlicesAsync(null, HostInventorySlices.Environment, cancellationToken),
                cancellationToken).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;
            lock (PrewarmGate)
            {
                if (prewarmVersion == version)
                    prewarmedEnvironment = snapshot;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            AppDiagnostics.FailureOnce("Host", "EnvPrewarmFailed", ex, TraceEventType.Warning);
        }
    }

    public static HostInventorySnapshot CreateInitialSnapshot()
    {
        var memory = AppBackend.Current.Host.TryReadHostMemoryMiB();
        return new HostInventorySnapshot
        {
            HostName = Environment.MachineName,
            CpuModel = GetInitialProcessorModel(),
            Arch = AppBackend.Current.Host.GetArchitecture(),
            LogicalProcessorCount = Math.Max(1, Environment.ProcessorCount),
            TotalMemoryGiB = memory is { TotalMiB: > 0 } ? memory.Value.TotalMiB / 1024d : null
        };
    }

    public async Task<HostInventorySnapshot> LoadSlicesAsync(
        HostInventorySnapshot? existing,
        HostInventorySlices slices,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var baseSnap = existing ?? CreateInitialSnapshot();
        if (slices == HostInventorySlices.None) return baseSnap;

        bool needSys = (slices & (HostInventorySlices.Environment | HostInventorySlices.Compute)) != 0;
        bool needDiag = (slices & HostInventorySlices.Environment) != 0
            || ((slices & HostInventorySlices.Compute) != 0 && baseSnap.Diagnostics == null);
        bool needGpu = (slices & HostInventorySlices.Gpu) != 0;
        bool needDisk = (slices & HostInventorySlices.Storage) != 0;
        bool needNet = (slices & HostInventorySlices.Network) != 0;
        bool needHostSettings = (slices & HostInventorySlices.Settings) != 0;
        bool needNuma = (slices & (HostInventorySlices.Compute | HostInventorySlices.Settings)) != 0;
        bool needEnvFlags = (slices & HostInventorySlices.Environment) != 0;
        bool needSched = (slices & (HostInventorySlices.Compute | HostInventorySlices.Settings)) != 0;
        bool needGpuPolicy = (slices & (HostInventorySlices.Gpu | HostInventorySlices.Settings)) != 0;
        bool needOpenHcl = (slices & HostInventorySlices.Settings) != 0;
        bool needIov = needEnvFlags || needHostSettings;

        var sysTask = needSys ? AppBackend.Current.Host.GetSystemInfoAsync() : null;
        var memSpecTask = needSys ? AppBackend.Current.Host.GetMemoryDisplaySpecAsync() : null;
        var diagTask = needDiag ? AppBackend.Current.Host.GetHyperVDiagnosticsAsync() : null;
        var gpuTask = needGpu ? SafeGetGpusAsync() : null;
        var diskTask = needDisk ? SafeGetDisksAsync() : null;
        var netTask = needNet ? SafeGetNetworkAsync(cancellationToken, diagTask) : null;
        var settingsTask = needHostSettings ? SafeGetHostSettingsAsync() : null;
        var numaTask = needNuma ? SafeGetNumaAsync() : null;

        bool cpuVirtOk = baseSnap.CpuVirtOk;
        bool gpuPv = baseSnap.GpuPvSupported;
        bool iommuOk = baseSnap.IommuOk;
        HostIommuReason iommuReason = baseSnap.IommuReason;
        var iovState = baseSnap.IovState;
        var iovError = baseSnap.IovReadError;
        HostIovPendingKind iovPending = baseSnap.IovPending;
        HyperVSchedulerType runSched = baseSnap.RunningScheduler;
        HyperVSchedulerType cfgSched = baseSnap.ConfiguredScheduler;
        bool? gpuRelaxed = baseSnap.GpuRestrictionsRelaxed;
        bool? mpoEnabled = baseSnap.MultiPlaneOverlayEnabled;
        bool hagsSupported = baseSnap.HardwareGpuSchedulingSupported;
        bool? hagsEnabled = baseSnap.HardwareGpuSchedulingEnabled;
        bool? openHcl = baseSnap.OpenHclFromFileEnabled;

        var policyTask = Task.Run(async () =>
        {
            if (needEnvFlags)
            {
                cpuVirtOk = await AppBackend.Current.Host.IsVirtualizationEnabledAsync().ConfigureAwait(false);
                gpuPv = AppBackend.Current.Host.IsGpuPartitioningVersionSupported();
                var iommuStatus = await AppBackend.Current.Host.GetIommuStatusAsync().ConfigureAwait(false);
                iommuOk = iommuStatus.Available;
                iommuReason = iommuStatus.Reason;
            }
            if (needSched)
            {
                runSched = await AppBackend.Current.Host.GetSchedulerTypeAsync().ConfigureAwait(false);
                if (needHostSettings)
                    cfgSched = AppBackend.Current.Host.GetConfiguredSchedulerType();
            }
            if (needIov)
            {
                iovState = null;
                try
                {
                    var host = AppBackend.Current.Host;
                    var result = host.GetIovState();
                    if (result.HasData) iovState = result.Data;
                    iovPending = host.ResolveIovPending(iovState, iommuOk);
                    iovError = result.HasData ? null : result.Success
                        ? L10n.Get("Host_Iov_ReadFailed") : CoreMessageResolver.ResolveError(result);
                }
                catch (Exception ex) { iovError = CoreMessageResolver.ResolveException(ex); }
            }
            if (needGpuPolicy)
            {
                var gpu = AppBackend.Current.Host.GetAssignmentRestrictionsRelaxed();
                if (gpu.HasData) gpuRelaxed = gpu.Data;
                var mpo = AppBackend.Current.Host.IsMultiPlaneOverlayEnabled();
                if (mpo.HasData) mpoEnabled = mpo.Data;
                hagsSupported = AppBackend.Current.Host.IsHardwareGpuSchedulingSupported();
                if (hagsSupported)
                {
                    var hags = AppBackend.Current.Host.IsHardwareGpuSchedulingEnabled();
                    if (hags.HasData) hagsEnabled = hags.Data;
                }
            }
            if (needOpenHcl)
            {
                try { openHcl = AppBackend.Current.Host.IsFirmwareLoadFromFileEnabled(); }
                catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
                {
                    // A restricted or unavailable registry key leaves the setting unknown.
                }
            }
        }, cancellationToken);

        var tasks = new List<Task> { policyTask };
        if (sysTask != null) tasks.Add(sysTask);
        if (memSpecTask != null) tasks.Add(memSpecTask);
        if (diagTask != null) tasks.Add(diagTask);
        if (gpuTask != null) tasks.Add(gpuTask);
        if (diskTask != null) tasks.Add(diskTask);
        if (netTask != null) tasks.Add(netTask);
        if (settingsTask != null) tasks.Add(settingsTask);
        if (numaTask != null) tasks.Add(numaTask);

        try
        {
            await Task.WhenAll(tasks).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            UiEvent.ObserveAll(tasks, nameof(HostTelemetrySampler));
            throw;
        }
        cancellationToken.ThrowIfCancellationRequested();

        var sysInfo = sysTask != null ? await sysTask : null;
        string memSpec = memSpecTask != null ? await memSpecTask : baseSnap.MemoryDisplaySpec;
        var diag = diagTask != null ? await diagTask : baseSnap.Diagnostics;
        var gpus = gpuTask != null ? await gpuTask : baseSnap.Gpus;
        var disks = diskTask != null ? await diskTask : baseSnap.Disks;
        var network = netTask != null ? await netTask : baseSnap.Network;
        var hostSettings = settingsTask != null ? await settingsTask : baseSnap.HostSettings;
        var numa = numaTask != null ? await numaTask : baseSnap.NumaSpanningEnabled;

        var memory = AppBackend.Current.Host.TryReadHostMemoryMiB();
        var memoryNodes = (slices & HostInventorySlices.Compute) != 0
            ? AppBackend.Current.Host.TryReadHostMemoryNodes()
            : null;
        var initialMemory = memory is { TotalMiB: > 0 } m && m.AvailableMiB <= m.TotalMiB
            ? new HostMemoryUsage((m.TotalMiB - m.AvailableMiB) / 1024d, m.TotalMiB / 1024d, m.AvailableMiB / 1024d,
                (int)Math.Round(100d * (m.TotalMiB - m.AvailableMiB) / m.TotalMiB))
            : baseSnap.InitialMemory;
        cancellationToken.ThrowIfCancellationRequested();

        return new HostInventorySnapshot
        {
            LoadedSlices = needNet && network?.Ready != true ? (baseSnap.LoadedSlices | slices) & ~HostInventorySlices.Network : baseSnap.LoadedSlices | slices,
            HostName = Environment.MachineName,
            OsCaption = sysInfo != null ? sysInfo.Caption : baseSnap.OsCaption,
            CpuModel = sysInfo != null ? sysInfo.CpuModel : baseSnap.CpuModel,
            Arch = AppBackend.Current.Host.GetArchitecture(),
            LogicalProcessorCount = Math.Max(1, Environment.ProcessorCount),
            TotalMemoryGiB = memory is { TotalMiB: > 0 } ? memory.Value.TotalMiB / 1024d : baseSnap.TotalMemoryGiB,
            InitialMemory = initialMemory,
            InitialMemoryNodes = memoryNodes is { Count: > 0 } ? memoryNodes : baseSnap.InitialMemoryNodes,
            MemoryDisplaySpec = memSpec,
            CpuVirtOk = cpuVirtOk,
            GpuPvSupported = gpuPv,
            IommuOk = iommuOk,
            IommuReason = iommuReason,
            IovState = iovState,
            IovReadError = iovError,
            IovPending = iovPending,
            Diagnostics = diag,
            RunningScheduler = runSched,
            ConfiguredScheduler = cfgSched,
            HostSettings = hostSettings,
            NumaSpanningEnabled = numa,
            GpuRestrictionsRelaxed = gpuRelaxed,
            MultiPlaneOverlayEnabled = mpoEnabled,
            HardwareGpuSchedulingSupported = hagsSupported,
            HardwareGpuSchedulingEnabled = hagsEnabled,
            OpenHclFromFileEnabled = openHcl,
            VmSummary = baseSnap.VmSummary,
            Gpus = gpus,
            Disks = disks,
            Network = network
        };
    }

    public static HostLiveSample SampleProcessorAndMemory(IHostCpuThreadMonitor cpu)
    {
        var report = cpu.GetThreadUsage();
        double? totalCpu = report.Sample.IsValid && report.Threads.Count > 0 && report.Threads.All(t => t.Sample.IsValid)
            ? Math.Clamp(report.Threads.Average(t => (double)t.TotalUsagePercent), 0, 100) : null;
        var memory = AppBackend.Current.Host.TryReadHostMemoryMiB();
        var memoryNodes = AppBackend.Current.Host.TryReadHostMemoryNodes();
        return new HostLiveSample
        {
            CpuPercent = totalCpu, CpuReport = report,
            Memory = memory is { TotalMiB: > 0 } m && m.AvailableMiB <= m.TotalMiB
                ? new((m.TotalMiB - m.AvailableMiB) / 1024d, m.TotalMiB / 1024d, m.AvailableMiB / 1024d,
                    (int)Math.Round(100d * (m.TotalMiB - m.AvailableMiB) / m.TotalMiB)) : null,
            MemoryNodes = memoryNodes.Count > 0 ? memoryNodes : null,
        };
    }

    private sealed record VmScopeData(
        HostVmSummary? Summary,
        IReadOnlyList<HostRunningVmEntry>? RunningVms,
        IReadOnlyList<VmGpuUsageEntry>? Gpus,
        IReadOnlyList<VmPassthroughDiskEntry>? Storage,
        IReadOnlyList<VmStorageDiskEntry>? StorageDisks,
        IReadOnlyDictionary<Guid, VmNetworkUsageEntry>? Networks);

    public static async Task<HostLiveSample> SampleDevicesAsync(
        HostInventorySnapshot inventory,
        IHostDeviceTelemetry devices,
        IHostNetworkTelemetry network,
        HostTelemetryScope scope,
        bool refreshVms,
        CancellationToken token,
        IVmQueryScope? vmQuery = null)
    {
        token.ThrowIfCancellationRequested();
        double? freq = null;
        IReadOnlyDictionary<int, HostDiskActivity> diskStats = new Dictionary<int, HostDiskActivity>();
        IReadOnlyDictionary<string, HostGpuActivity> gpuStats = new Dictionary<string, HostGpuActivity>();
        HostNetworkReadings? networkStats = null;

        if (scope.IncludeDevices)
        {
            var metrics = devices.Read(inventory.Disks.Select(d => d.Number).ToArray());
            freq = metrics.CpuGHz;
            diskStats = metrics.Disks;
            gpuStats = metrics.Gpus;
        }
        if (scope.IncludeNetworkRates && inventory.Network is { Error: null } net)
            networkStats = new(network.GetAdapterThroughput(net.Interfaces.Select(n => n.ConnectionId)), ReadSwitchMetrics(network, net.Switches));

        var vmResult = refreshVms && scope.RequiresVmQuery
            ? await ReadVmScopeAsync(scope, inventory.Disks, token, vmQuery).ConfigureAwait(false)
            : null;
        return new HostLiveSample
        {
            HasDeviceTelemetry = scope.IncludeDevices,
            CpuFreqGHz = freq,
            Disks = diskStats,
            Gpus = gpuStats,
            Network = networkStats,
            VmSummary = vmResult?.Summary,
            RunningVms = vmResult?.RunningVms,
            VmGpus = vmResult?.Gpus,
            VmStorage = vmResult?.Storage,
            VmStorageDisks = vmResult?.StorageDisks
        };
    }

    private static async Task<IReadOnlyList<HostGpuInfo>> SafeGetGpusAsync()
    {
        try
        {
            var res = await AppBackend.Current.Host.GetHostGpusAsync().ConfigureAwait(false);
            return res.HasData ? res.Data! : [];
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Host", "GpuInventoryFailed", ex, TraceEventType.Warning);
            return [];
        }
    }

    private static async Task<IReadOnlyList<HostDiskInfo>> SafeGetDisksAsync()
    {
        try
        {
            var res = await AppBackend.Current.Host.GetHostDisksAsync().ConfigureAwait(false);
            return res.HasData ? res.Data! : [];
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Host", "DiskInventoryFailed", ex, TraceEventType.Warning);
            return [];
        }
    }

    private static async Task<HostNetworkInventory> SafeGetNetworkAsync(
        CancellationToken token, Task<HyperVEnvironmentStatus>? diagnostics)
    {
        var vmTask = ReadVmScopeAsync(new(false, false, false, false, false, true), [], token);
        IReadOnlyList<SwitchInfo> switches = [];
        IReadOnlyList<SwitchUpstreamAdapter> adapters = [];
        IReadOnlyDictionary<Guid, VmNetworkUsageEntry> networks;
        string? error = null;
        string? vmError = null;
        try { (switches, adapters) = await AppBackend.Current.Host.GetNetworkInfoAsync().WaitAsync(token).ConfigureAwait(false); }
        catch (Exception ex) { error = CoreMessageResolver.ResolveException(ex); }
        try
        {
            var vm = await vmTask.ConfigureAwait(false);
            networks = vm?.Networks ?? throw new InvalidDataException(L10n.Get("Err_NoValidData"));
        }
        catch (Exception ex) when (!token.IsCancellationRequested)
        {
            networks = new Dictionary<Guid, VmNetworkUsageEntry>();
            vmError = CoreMessageResolver.ResolveException(ex);
        }

        // VMMS can return successful empty enumerations while stopped. Only trust this poll's diagnostics.
        token.ThrowIfCancellationRequested();
        if (switches.Count == 0 || networks.Count == 0)
        {
            try
            {
                var status = await (diagnostics ?? AppBackend.Current.Host.GetHyperVDiagnosticsAsync())
                    .WaitAsync(token).ConfigureAwait(false);
                string? unavailable = status.Vmms.DiagnosticKind switch
                {
                    HyperVDiagnosticKind.NotRunning => L10n.Get("Host_Env_HvInfo_VmmsStopped"),
                    HyperVDiagnosticKind.ServiceDisabled => L10n.Get("Host_Env_HvInfo_VmmsDisabled"),
                    HyperVDiagnosticKind.NotFound => L10n.Get("Host_Env_HvInfo_VmmsMissing"),
                    HyperVDiagnosticKind.ExecutableMissing => L10n.Get("Host_Env_HvInfo_VmmsExeMissing"),
                    _ when status.Hypervisor.State == HyperVCheckState.NotReady => L10n.Get("Host_Env_HvInfo_Inactive"),
                    _ when status.Vmms.State != HyperVCheckState.Passed => L10n.Get("Host_Env_HvInfo_Unknown"),
                    _ => null
                };
                if (unavailable != null) error = vmError = unavailable;
            }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                string message = CoreMessageResolver.ResolveException(ex);
                if (switches.Count == 0) error ??= message;
                if (networks.Count == 0) vmError ??= message;
            }
        }
        return new(switches, adapters, networks, error, vmError);
    }

    private static async Task<HyperVHostSettings?> SafeGetHostSettingsAsync()
    {
        try { return await AppBackend.Current.Host.GetHostSettingsAsync().ConfigureAwait(false); }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Host", "SettingsReadFailed", ex, TraceEventType.Warning);
            return null;
        }
    }

    private static async Task<bool?> SafeGetNumaAsync()
    {
        try
        {
            var res = await AppBackend.Current.Host.GetNumaSpanningEnabledAsync().ConfigureAwait(false);
            return res.HasData ? res.Data : null;
        }
        catch (Exception ex)
        {
            if (ex is not OperationCanceledException) AppDiagnostics.FailureOnce("Host", "NumaStateReadFailed", ex, TraceEventType.Warning);
            return null;
        }
    }

    private static async Task<HostVmSummary?> ReadVmSummaryAsync(CancellationToken cancellationToken) =>
        (await ReadVmScopeAsync(new HostTelemetryScope(false, false, true, false, false, false), [], cancellationToken)
            .ConfigureAwait(false))?.Summary;

    private static int? ResolveDiskNumberForPath(string? filePath, IReadOnlyList<HostDiskInfo> disks)
    {
        if (string.IsNullOrWhiteSpace(filePath) || disks.Count == 0) return null;
        string normalized = filePath.Trim();
        if (normalized.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            normalized = normalized[4..];
        int? bestDisk = null;
        int bestLen = -1;
        foreach (var disk in disks)
        {
            if (disk.IsOffline == true || disk.VolumePaths.Count == 0) continue;
            foreach (string root in disk.VolumePaths)
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                if (normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) && root.Length > bestLen)
                {
                    bestLen = root.Length;
                    bestDisk = disk.Number;
                }
            }
        }
        return bestDisk;
    }

    private static async Task<VmScopeData?> ReadVmScopeAsync(
        HostTelemetryScope scope,
        IReadOnlyList<HostDiskInfo> hostDisks,
        CancellationToken cancellationToken,
        IVmQueryScope? reusableQuery = null)
    {
        try
        {
            var fields = new List<VmQueryField>
            {
                VmIdentityFields.Id,
                VmIdentityFields.Name,
                VmIdentityFields.State
            };
            if (scope.IncludeVmMemory)
            {
                fields.Add(VmMemoryFields.DynamicMemoryEnabled);
                fields.Add(VmMemoryFields.AssignedMiB);
                fields.Add(VmMemoryFields.PressurePercent);
                fields.Add(VmMemoryFields.SmartPagingMiB);
            }
            if (scope.IncludeVmGpu)
            {
                fields.Add(VmGpuFields.HostDeviceInstanceId);
                fields.Add(VmGpuPerformanceFields.Gpu3d);
                fields.Add(VmGpuPerformanceFields.GpuCopy);
                fields.Add(VmGpuPerformanceFields.GpuEncode);
                fields.Add(VmGpuPerformanceFields.GpuDecode);
                fields.Add(VmGpuPerformanceFields.GpuCompute);
                fields.Add(VmGpuPerformanceFields.HasGpuEngineInstance);
                fields.Add(VmGpuPerformanceFields.DedicatedMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.SharedMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.LocalMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.CommittedMemoryBytes);
                fields.Add(VmGpuPerformanceFields.AdapterGpu3d);
                fields.Add(VmGpuPerformanceFields.AdapterGpuCopy);
                fields.Add(VmGpuPerformanceFields.AdapterGpuEncode);
                fields.Add(VmGpuPerformanceFields.AdapterGpuDecode);
                fields.Add(VmGpuPerformanceFields.AdapterGpuCompute);
                fields.Add(VmGpuPerformanceFields.AdapterGpuNodes);
                fields.Add(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes);
                fields.Add(VmGpuPerformanceFields.AdapterCommittedMemoryBytes);
            }
            if (scope.IncludeVmStorage)
            {
                fields.Add(VmStorageFields.DriveType);
                fields.Add(VmStorageFields.DiskType);
                fields.Add(VmStorageFields.Path);
                fields.Add(VmStorageFields.DiskNumber);
                fields.Add(VmStorageFields.FileSizeBytes);
                fields.Add(VmStorageFields.ReadBytesPerSecond);
                fields.Add(VmStorageFields.WriteBytesPerSecond);
                fields.Add(VmStorageFields.ReadOperationsPerSecond);
                fields.Add(VmStorageFields.WriteOperationsPerSecond);
                fields.Add(VmStorageFields.QueueLength);
            }
            if (scope.IncludeVmNetwork)
            {
                fields.AddRange((VmQueryField[])[VmNetworkFields.DeviceId, VmNetworkFields.SwitchId, VmNetworkFields.IsLegacy,
                    VmNetworkFields.VlanMode, VmNetworkFields.AccessVlanId, VmNetworkFields.NativeVlanId,
                    VmNetworkFields.TrunkAllowedVlanIds, VmNetworkFields.PvlanPrimaryId, VmNetworkFields.PvlanMode, VmNetworkFields.IpAddressSource]);
                fields.Add(VmNetworkFields.Name);
                fields.Add(VmNetworkFields.IsConnected);
                fields.Add(VmNetworkFields.SwitchName);
                fields.Add(VmNetworkFields.SendBytesPerSecond);
                fields.Add(VmNetworkFields.ReceiveBytesPerSecond);
                fields.Add(VmNetworkFields.IpAddresses);
            }

            IVmQueryScope? ownedQuery = reusableQuery == null ? AppBackend.Current.Query.CreateScope() : null;
            var query = reusableQuery ?? ownedQuery!;
            Task<BackendResult<VmQueryResult>> queryTask = query.QueryAsync(new VmQueryRequest(fields.ToArray()), cancellationToken);
            BackendResult<VmQueryResult> res;
            try
            {
                // A reusable query remains owned by the tracked sample until the read finishes.
                res = reusableQuery == null
                    ? await queryTask.WaitAsync(cancellationToken).ConfigureAwait(false)
                    : await queryTask.ConfigureAwait(false);
            }
            finally
            {
                UiEvent.DisposeAfter(queryTask, ownedQuery);
            }
            if (!res.HasData)
            {
                if (scope.IncludeVmNetwork) throw new InvalidOperationException(CoreMessageResolver.ResolveError(res));
                return null;
            }

            var numaPlacements = scope.IncludeVmMemory
                ? AppBackend.Current.Host.TryReadVmMemoryNodePlacements()
                : null;

            int total = res.Data!.VirtualMachines.Count;
            int running = 0;
            bool stateValid = true;
            var allocations = scope.IncludeVmMemory ? new List<VmMemoryAllocationEntry>() : null;
            var runningVms = scope.IncludeVmList ? new List<HostRunningVmEntry>() : null;
            var gpuList = scope.IncludeVmGpu ? new List<VmGpuUsageEntry>() : null;
            var storageList = scope.IncludeVmStorage ? new List<VmPassthroughDiskEntry>() : null;
            var storageDiskList = scope.IncludeVmStorage ? new List<VmStorageDiskEntry>() : null;
            var netList = scope.IncludeVmNetwork ? new Dictionary<Guid, VmNetworkUsageEntry>() : null;

            foreach (var row in res.Data.VirtualMachines)
            {
                var state = row.Get(VmIdentityFields.State);
                if (!state.HasValue)
                {
                    stateValid = false;
                    if (netList == null) continue;
                }

                Guid id = row.Get(VmIdentityFields.Id) is { HasValue: true } idVal ? idVal.Value : Guid.Empty;
                string? rawName = row.Get(VmIdentityFields.Name) is { HasValue: true } nameVal ? nameVal.Value : null;
                string name = string.IsNullOrWhiteSpace(rawName)
                    ? (id != Guid.Empty ? id.ToString("D") : "VM")
                    : rawName;

                bool isRunning = state.HasValue && state.Value == VmState.Running;
                if (isRunning)
                {
                    running++;
                    if (runningVms != null && id != Guid.Empty)
                        runningVms.Add(new HostRunningVmEntry(id, name));
                }

                bool holdsMemory = isRunning || (state.Value is
                    VmState.Suspended or VmState.Starting or VmState.ShuttingDown or
                    VmState.Saving or VmState.Stopping or VmState.Suspending or VmState.Resuming);

                if (allocations != null && holdsMemory)
                {
                    var assigned = row.Get(VmMemoryFields.AssignedMiB);
                    // 单台虚拟机取值失败只跳过该机，不能连带丢弃其余虚拟机的内存占用。
                    if (assigned.HasValue && assigned.Value > 0)
                    {
                        bool? isDynamic = row.Get(VmMemoryFields.DynamicMemoryEnabled) is { HasValue: true } dyn ? dyn.Value : null;
                        int? pressurePct = row.Get(VmMemoryFields.PressurePercent) is { HasValue: true } pres && pres.Value > 0 ? pres.Value : null;
                        long smartPagingMiB = row.Get(VmMemoryFields.SmartPagingMiB) is { HasValue: true } sp && sp.Value > 0 ? sp.Value : 0L;
                        int? prefNode = null;
                        long remotePages = 0L;
                        if (numaPlacements != null && !string.IsNullOrWhiteSpace(rawName) && numaPlacements.TryGetValue(rawName, out var np))
                        {
                            prefNode = np.PreferredNodeIndex;
                            remotePages = np.RemotePhysicalPages;
                        }
                        allocations.Add(new VmMemoryAllocationEntry(id, name, assigned.Value / 1024.0, isDynamic, prefNode, remotePages, pressurePct, smartPagingMiB));
                    }
                }

                if (gpuList != null)
                {
                    var gpuAssign = row.GetCollection(VmQueryCollection.GpuAssignments);
                    var assignedIds = new List<string>();
                    var adapterList = new List<VmGpuAdapterTelemetry>();
                    foreach (var gRow in gpuAssign.Rows)
                    {
                        string devId = gRow.Get(VmGpuFields.HostDeviceInstanceId) is { HasValue: true } devVal && !string.IsNullOrWhiteSpace(devVal.Value)
                            ? devVal.Value! : string.Empty;
                        if (devId.Length > 0 && !assignedIds.Contains(devId, StringComparer.OrdinalIgnoreCase))
                            assignedIds.Add(devId);
                        if (devId.Length > 0)
                        {
                            double? ReadAdPct(VmQueryField<double> f) =>
                                isRunning && gRow.Get(f) is { HasValue: true } val && double.IsFinite(val.Value) ? val.Value : null;
                            ulong? ReadAdMem(VmQueryField<ulong> f) =>
                                isRunning && gRow.Get(f) is { HasValue: true } val ? val.Value : null;
                            adapterList.Add(new VmGpuAdapterTelemetry(
                                devId,
                                ReadAdPct(VmGpuPerformanceFields.AdapterGpu3d),
                                ReadAdPct(VmGpuPerformanceFields.AdapterGpuCopy),
                                ReadAdPct(VmGpuPerformanceFields.AdapterGpuEncode),
                                ReadAdPct(VmGpuPerformanceFields.AdapterGpuDecode),
                                ReadAdMem(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes),
                                ReadAdMem(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes),
                                ReadAdMem(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes),
                                ReadAdMem(VmGpuPerformanceFields.AdapterCommittedMemoryBytes),
                                ReadAdPct(VmGpuPerformanceFields.AdapterGpuCompute),
                                gRow.Get(VmGpuPerformanceFields.AdapterGpuNodes) is { HasValue: true } nodes ? nodes.Value : null));
                        }
                    }

                    bool hasEngine = row.Get(VmGpuPerformanceFields.HasGpuEngineInstance) is { HasValue: true } eng && eng.Value;
                    if (assignedIds.Count > 0 || (isRunning && hasEngine))
                    {
                        double? ReadPct(VmQueryField<double> f) =>
                            isRunning && row.Get(f) is { HasValue: true } val && double.IsFinite(val.Value) ? val.Value : null;
                        ulong? ReadMem(VmQueryField<ulong> f) =>
                            isRunning && row.Get(f) is { HasValue: true } val ? val.Value : null;
                        gpuList.Add(new VmGpuUsageEntry(
                            id, name, isRunning, assignedIds.ToArray(),
                            ReadPct(VmGpuPerformanceFields.Gpu3d),
                            ReadPct(VmGpuPerformanceFields.GpuCopy),
                            ReadPct(VmGpuPerformanceFields.GpuEncode),
                            ReadPct(VmGpuPerformanceFields.GpuDecode),
                            hasEngine,
                            ReadMem(VmGpuPerformanceFields.DedicatedMemoryUsedBytes),
                            ReadMem(VmGpuPerformanceFields.SharedMemoryUsedBytes),
                            ReadMem(VmGpuPerformanceFields.LocalMemoryUsedBytes),
                            ReadMem(VmGpuPerformanceFields.CommittedMemoryBytes),
                            adapterList,
                            ReadPct(VmGpuPerformanceFields.GpuCompute)));
                    }
                }

                if (storageList != null && storageDiskList != null)
                {
                    var disks = row.GetCollection(VmQueryCollection.Storage);
                    foreach (var dRow in disks.Rows)
                    {
                        var driveType = dRow.Get(VmStorageFields.DriveType);
                        var diskType = dRow.Get(VmStorageFields.DiskType);
                        var diskNum = dRow.Get(VmStorageFields.DiskNumber);
                        string path = dRow.Get(VmStorageFields.Path) is { HasValue: true } pVal ? pVal.Value ?? string.Empty : string.Empty;

                        bool isPhysical = diskType.HasValue && string.Equals(diskType.Value, "Physical", StringComparison.OrdinalIgnoreCase);
                        bool isVirtual = diskType.HasValue && string.Equals(diskType.Value, "Virtual", StringComparison.OrdinalIgnoreCase);
                        bool isHardDisk = !driveType.HasValue || string.Equals(driveType.Value, "HardDisk", StringComparison.OrdinalIgnoreCase);

                        double? ReadRate(VmQueryField<long> f) => isRunning && dRow.Get(f) is { HasValue: true } v ? v.Value : null;
                        long? ReadLong(VmQueryField<long> f) => isRunning && dRow.Get(f) is { HasValue: true } v ? v.Value : null;
                        long? ReadSize(VmQueryField<long> f) => dRow.Get(f) is { HasValue: true } v && v.Value > 0 ? v.Value : null;

                        if (isPhysical && diskNum.HasValue && holdsMemory)
                        {
                            storageList.Add(new VmPassthroughDiskEntry(
                                id, name, diskNum.Value,
                                ReadRate(VmStorageFields.ReadBytesPerSecond),
                                ReadRate(VmStorageFields.WriteBytesPerSecond),
                                ReadLong(VmStorageFields.ReadOperationsPerSecond),
                                ReadLong(VmStorageFields.WriteOperationsPerSecond),
                                ReadLong(VmStorageFields.QueueLength)));
                        }

                        if (!isHardDisk || (!isPhysical && !isVirtual)) continue;
                        int? targetDisk = isPhysical && diskNum.HasValue
                            ? diskNum.Value
                            : ResolveDiskNumberForPath(path, hostDisks);
                        long? actualBytes = isPhysical
                            ? (targetDisk is { } dn ? hostDisks.FirstOrDefault(d => d.Number == dn)?.SizeBytes : null)
                            : ReadSize(VmStorageFields.FileSizeBytes);

                        storageDiskList.Add(new VmStorageDiskEntry(
                            id, name, isRunning, isPhysical, targetDisk, path,
                            actualBytes,
                            ReadRate(VmStorageFields.ReadBytesPerSecond),
                            ReadRate(VmStorageFields.WriteBytesPerSecond),
                            ReadLong(VmStorageFields.ReadOperationsPerSecond),
                            ReadLong(VmStorageFields.WriteOperationsPerSecond),
                            ReadLong(VmStorageFields.QueueLength)));
                    }
                }

                if (netList != null)
                {
                    var nics = row.GetCollection(VmQueryCollection.NetworkAdapters);
                    var portError = nics.State == VmQueryValueState.Available
                        ? null
                        : string.IsNullOrWhiteSpace(nics.Error)
                            ? L10n.Get("Err_NoValidData")
                            : CoreMessageResolver.PresentRaw(nics.Error).Summary;
                    var adapters = new List<VmNetworkAdapterUsage>();
                    foreach (var nRow in nics.Rows)
                    {
                        if (nRow.Get(VmNetworkFields.DeviceId) is not { HasValue: true } device || device.Value == Guid.Empty)
                        {
                            portError = L10n.Get("Err_NoValidData");
                            continue;
                        }
                        T? Value<T>(VmQueryField<T> field) where T : struct => nRow.Get(field) is { HasValue: true } value ? value.Value : null;
                        adapters.Add(new(device.Value, nRow.Get(VmNetworkFields.Name).Value ?? L10n.Get("Host_Net_DefaultAdapter"),
                            Value(VmNetworkFields.SwitchId), nRow.Get(VmNetworkFields.SwitchName).Value, Value(VmNetworkFields.IsConnected),
                            Value(VmNetworkFields.IsLegacy), Value(VmNetworkFields.VlanMode), Value(VmNetworkFields.AccessVlanId),
                            Value(VmNetworkFields.NativeVlanId), nRow.Get(VmNetworkFields.TrunkAllowedVlanIds).Value ?? [],
                            Value(VmNetworkFields.PvlanPrimaryId), Value(VmNetworkFields.PvlanMode), nRow.Get(VmNetworkFields.IpAddresses).Value ?? [],
                            nRow.Get(VmNetworkFields.IpAddressSource).Value, isRunning ? Value(VmNetworkFields.SendBytesPerSecond) : null,
                            isRunning ? Value(VmNetworkFields.ReceiveBytesPerSecond) : null));
                    }
                    if (id == Guid.Empty && !Guid.TryParse(row.Key, out id)) throw new InvalidDataException(L10n.Get("Err_NoValidData"));
                    netList.Add(id, new(id, name, state.HasValue ? state.Value : null, adapters.ToDictionary(p => p.DeviceId), portError));
                }
            }

            HostVmSummary? summary = null;
            if (allocations != null && stateValid)
            {
                allocations.Sort((a, b) => b.AllocatedGiB.CompareTo(a.AllocatedGiB));
                summary = new(total, running, allocations);
            }

            return new VmScopeData(summary, runningVms, gpuList, storageList, storageDiskList, netList);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch when (!scope.IncludeVmNetwork)
        {
            return null;
        }
    }

    private static Dictionary<Guid, NetworkThroughputReading> ReadSwitchMetrics(IHostNetworkTelemetry network, IReadOnlyList<SwitchInfo> switches)
    {
        var map = new Dictionary<Guid, NetworkThroughputReading>();
        var names = switches.ToLookup(s => s.SwitchName, StringComparer.OrdinalIgnoreCase);
        foreach (var sw in switches)
            if (Guid.TryParse(sw.Id, out var id)) map[id] = names[sw.SwitchName].Count() == 1
                ? network.GetSwitchThroughput(sw.SwitchName) : new(new(PerformanceSampleState.Ambiguous, DateTimeOffset.UtcNow), null);
        return map;
    }

}
