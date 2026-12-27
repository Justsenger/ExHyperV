using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>读取宿主 GPU 及分区能力，并配置宿主 GPU 分配策略。</summary>
public static partial class HostGpuService
{
        private static readonly TimeSpan CachedSnapshotMaxAge = TimeSpan.FromSeconds(30);
        private static readonly Lock CacheGate = new();
        private static long cacheGeneration;
        private static string? cachedAdapterFingerprint;
        private static long cachedSnapshotTicks;
        private static IReadOnlyList<HostGpuInfo>? cachedSnapshot;
        private static Task<List<HostGpuInfo>>? inflightCachedRead;

        /// <summary>规范化 GPU 设备 ID：转为区域无关大写、移除设备前缀及接口 GUID，并统一路径分隔符。</summary>
        private static string NormalizeDeviceId(string deviceId) => GpuDeviceId.NormalizeHash(deviceId);

        internal static void InvalidateCache()
        {
            using (CacheGate.EnterScope())
            {
                cacheGeneration++;
                cachedAdapterFingerprint = null;
                cachedSnapshotTicks = 0;
                cachedSnapshot = null;
            }
        }

        internal static string ComputeAdapterFingerprint(
            IReadOnlyList<(string InstanceId, string Name, string Manufacturer, string DriverVersion, bool IsComputeAccelerator)> adapters)
        {
            if (adapters.Count == 0) return string.Empty;
            var entries = new string[adapters.Count];
            for (int i = 0; i < adapters.Count; i++)
            {
                var a = adapters[i];
                entries[i] = string.Concat(
                    a.InstanceId, "\u001f",
                    a.Name, "\u001f",
                    a.DriverVersion, "\u001f",
                    a.IsComputeAccelerator ? "1" : "0");
            }
            Array.Sort(entries, StringComparer.OrdinalIgnoreCase);
            return string.Join('\n', entries);
        }

        /// <summary>读取宿主 GPU 列表的短期缓存快照；通过快速 CfgMgr32 在位设备指纹感知热插拔与驱动变更，避免高频轮询反复执行 WMI 与 DXGI 探测。</summary>
        internal static async Task<ApiResponse<IReadOnlyList<HostGpuInfo>>> GetHostGpusCachedAsync(TimeSpan? maxAge = null)
        {
            try
            {
                var adapters = await Task.Run(() => Win32Api.GetPresentDisplayAndComputeAdapters()).ConfigureAwait(false);
                string fingerprint = ComputeAdapterFingerprint(adapters);
                long maxAgeMs = Math.Max(0L, (long)(maxAge ?? CachedSnapshotMaxAge).TotalMilliseconds);
                Task<List<HostGpuInfo>>? sharedRead = null;
                bool startNew = false;

                using (CacheGate.EnterScope())
                {
                    if (cachedSnapshot is not null &&
                        string.Equals(cachedAdapterFingerprint, fingerprint, StringComparison.Ordinal) &&
                        unchecked(Environment.TickCount64 - cachedSnapshotTicks) < maxAgeMs)
                    {
                        return ApiResponse<IReadOnlyList<HostGpuInfo>>.Ok(cachedSnapshot);
                    }

                    if (inflightCachedRead is not null)
                    {
                        sharedRead = inflightCachedRead;
                    }
                    else
                    {
                        startNew = true;
                        sharedRead = ReadHostGpusCoreAsync(adapters, fingerprint);
                        inflightCachedRead = sharedRead;
                    }
                }

                try
                {
                    var fresh = await sharedRead.ConfigureAwait(false);
                    return ApiResponse<IReadOnlyList<HostGpuInfo>>.Ok(fresh.AsReadOnly());
                }
                finally
                {
                    if (startNew)
                    {
                        using (CacheGate.EnterScope())
                        {
                            if (ReferenceEquals(inflightCachedRead, sharedRead))
                                inflightCachedRead = null;
                        }
                    }
                }
            }
            catch (Exception ex) { return ApiResponse<IReadOnlyList<HostGpuInfo>>.Fail(ex.Message, exception: ex); }
        }

        /// <summary>读取当前在位的 PCI/ACPI 显示适配器，并关联 Hyper-V 可分区资源。</summary>
        /// <returns>GPU 清单或查询错误；专用显存为 null 表示未取得，0 是有效容量。原生设备枚举的部分失败可能表现为缺项或空清单。</returns>
        /// <remarks>GPU 分区要求 Windows build ≥ 17134，并由设备的 IsPartitionable 表示当前是否存在可分区资源。宿主分配限制通过 SetAssignmentRestrictionsRelaxed 配置。</remarks>
        public static async Task<ApiResponse<IReadOnlyList<HostGpuInfo>>> GetHostGpusAsync()
        {
            try { return ApiResponse<IReadOnlyList<HostGpuInfo>>.Ok((await ReadHostGpusAsync()).AsReadOnly()); }
            catch (Exception ex) { return ApiResponse<IReadOnlyList<HostGpuInfo>>.Fail(ex.Message, exception: ex); }
        }


        /// <summary>查询当前存在的显示适配器并补充驱动、显存和可分区资源信息。</summary>
        /// <returns>新的可变 GPU 列表；IsPartitionable 表示是否匹配到可分区资源。</returns>
        /// <remarks>专用显存为 null 表示未取得，0 是有效容量。首次查询可能初始化 PCI ID 名称数据。</remarks>
        internal static Task<List<HostGpuInfo>> ReadHostGpusAsync() =>
            ReadHostGpusCoreAsync(preEnumeratedAdapters: null, precomputedFingerprint: null);

        private static async Task<List<HostGpuInfo>> ReadHostGpusCoreAsync(
            List<(string InstanceId, string Name, string Manufacturer, string DriverVersion, bool IsComputeAccelerator)>? preEnumeratedAdapters,
            string? precomputedFingerprint)
        {
            long generation;
            using (CacheGate.EnterScope()) generation = cacheGeneration;

            var pciInfoProvider = new PciIds();
            var pciInitTask = pciInfoProvider.EnsureInitializedAsync();

            // 设备列表 + 完整 InstanceId + 厂商 + 驱动版本：走原生 CfgMgr 的"在位"枚举(Win32Api.GetPresentDisplayAndComputeAdapters)。
            // 覆盖 Display（GPU / vGPU）与 ComputeAccelerator（NPU / vNPU）；可分区能力由 IsPartitionable 单独标识。
            using var diagnosticScope = DiagnosticScope.Begin(detail: true, caller: nameof(ReadHostGpusAsync));
            var adapters = preEnumeratedAdapters ?? await Task.Run(() => Win32Api.GetPresentDisplayAndComputeAdapters());
            var knownAdapters = adapters.Select(a => (a.InstanceId, a.Name, a.IsComputeAccelerator)).ToList();
            var memoryInfoTask = Task.Run(() => DxgiGpuMemory.ReadAdapterMemoryInfo(knownAdapters));
            var partRespTask = WmiApi.QueryAsync(
                "SELECT Name FROM Msvm_PartitionableGpu",
                obj => obj["Name"]?.ToString() ?? "");

            await Task.WhenAll(pciInitTask, memoryInfoTask, partRespTask);
            var memoryInfo = await memoryInfoTask;
            var partResp = await partRespTask;
            DiagnosticScope.Step("GpuProbe", partResp.Code, partResp.Data?.Count, caller: nameof(ReadHostGpusAsync));

            // 未安装 Hyper-V 或管理服务不可用时，仍保留宿主已检测到的 GPU / NPU 清单，仅将 IsPartitionable 标记为 false。
            if (!partResp.Success)
            {
                CoreDiagnostics.Report("PartitionableGpuQueryUnavailable", errorKind: partResp.ErrorKind, errorSource: partResp.ErrorSource,
                    errorCode: partResp.Code, diagnostic: partResp.DiagnosticCode);
            }

            // 同一块显卡在部分驱动（如 Intel Iris Xe / Arc）下会同时暴露裸 SR-IOV 接口与 \GPUPARAV 半虚拟化接口；
            // 消费级平台未启用硬件 SR-IOV VF 时裸接口开机报 0x80070032，始终优先选用 \GPUPARAV 接口。
            var partitionableByNormalizedId = partResp.Success && partResp.HasData
                ? GpuDeviceId.IndexPartitionablePool(partResp.Data)
                : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var gpuList = new List<HostGpuInfo>();
            foreach (var (instanceId, name, manu, driverVersion, isComputeAccelerator) in adapters)
            {
                if (string.IsNullOrEmpty(name)) continue;
                string normalizedId = NormalizeDeviceId(instanceId);
                partitionableByNormalizedId.TryGetValue(normalizedId, out var partitionablePath);

                string vendor = pciInfoProvider.GetVendorFromInstanceId(instanceId, manu);
                string chipVendor = string.IsNullOrWhiteSpace(manu)
                    ? pciInfoProvider.GetChipVendorFromInstanceId(instanceId)
                    : manu;
                memoryInfo.TryGetValue(instanceId, out var memCaps);
                ulong? sharedSystemMemory = memCaps?.SharedSystemMemory;
                if (isComputeAccelerator && sharedSystemMemory is null or 0
                    && HostSystemInfoService.TryReadHostMemoryMiB() is { TotalMiB: > 0 } hostRam)
                {
                    // Windows MCDM 计算加速器默认共享上限为物理内存的 50%（与任务管理器 NPU 共享内存一致）。
                    sharedSystemMemory = (ulong)hostRam.TotalMiB * 1024UL * 1024UL / 2UL;
                }
                gpuList.Add(new HostGpuInfo
                {
                    DeviceKind = isComputeAccelerator ? GpuDeviceKind.Npu : GpuDeviceKind.Gpu,
                    Name = name,
                    Manu = chipVendor,
                    InstanceId = instanceId,
                    DriverVersion = driverVersion,
                    Vendor = vendor,
                    MemoryBytes = memCaps?.DedicatedVideoMemory,
                    SharedSystemMemoryBytes = sharedSystemMemory,
                    PartitionableGpuPath = partitionablePath ?? string.Empty
                });
            }

            var ordered = gpuList
                .OrderBy(g => g.DeviceKind == GpuDeviceKind.Npu ? 1 : 0)
                .ToList();

            if (partResp.Success)
            {
                string fingerprint = precomputedFingerprint ?? ComputeAdapterFingerprint(adapters);
                var snapshot = ordered.ToArray();
                using (CacheGate.EnterScope())
                {
                    if (cacheGeneration == generation)
                    {
                        cachedAdapterFingerprint = fingerprint;
                        cachedSnapshotTicks = Environment.TickCount64;
                        cachedSnapshot = snapshot;
                    }
                }
            }

            return ordered;
        }

        // ── 环境检测 ────────────────────────────────────────────────

        /// <summary>按应用规则检查 Windows 构建号是否达到 GPU 分区功能的版本门槛。</summary>
        /// <returns>构建号至少为 17134 时为 true。</returns>
        /// <param name="buildNumber">Windows 构建号；null 使用本机版本。</param>
        public static bool IsGpuPartitioningVersionSupported(int? buildNumber = null) =>
            (buildNumber ?? Environment.OSVersion.Version.Build) >= 17134;

}
