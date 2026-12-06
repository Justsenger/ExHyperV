using System.Management;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>读取宿主 GPU 及分区能力，并配置宿主 GPU 分配策略。</summary>
public static partial class HostGpuService
{

        /// <summary>规范化 GPU 设备 ID：转为大写、移除设备前缀及接口 GUID，并统一路径分隔符。</summary>
        /// <param name="deviceId">设备实例 ID 或可分区 GPU 路径；空白值返回空字符串。</param>
        /// <returns>用于匹配的规范化字符串，不用于直接显示或证明物理卡唯一性。</returns>
        private static string NormalizeDeviceId(string deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId)) return string.Empty;
            var normalizedId = deviceId.ToUpper();

            if (normalizedId.StartsWith(@"\\?\")) normalizedId = normalizedId.Substring(4);

            int suffixIndex = normalizedId.IndexOf("{");
            if (suffixIndex != -1) normalizedId = normalizedId.Substring(0, suffixIndex);

            return normalizedId.Replace('\\', '#').TrimEnd('#');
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
        internal static async Task<List<HostGpuInfo>> ReadHostGpusAsync()
        {
            var pciInfoProvider = new PciIds();
            var pciInitTask = pciInfoProvider.EnsureInitializedAsync();

            // 设备列表 + 完整 InstanceId + 厂商 + 驱动版本：走原生 CfgMgr 的"在位"枚举(Win32Api.GetPresentDisplayAndComputeAdapters)。
            //    覆盖 Display（GPU-PV）与 ComputeAccelerator（NPU-PV，仅纳入已在 Msvm_PartitionableGpu 暴露的设备）。
            var adaptersTask = Task.Run(() => Win32Api.GetPresentDisplayAndComputeAdapters());
            var memoryInfoTask = Task.Run(DxgiGpuMemory.ReadAdapterMemoryInfo);
            var partRespTask = WmiApi.QueryAsync(
                "SELECT Name FROM Msvm_PartitionableGpu",
                obj => obj["Name"]?.ToString() ?? "");

            await Task.WhenAll(pciInitTask, adaptersTask, memoryInfoTask, partRespTask);
            var adapters = await adaptersTask;
            var memoryInfo = await memoryInfoTask;
            var partResp = await partRespTask;

            if (!partResp.Success) throw new InvalidOperationException(partResp.Error, partResp.Exception);

            var partitionableByNormalizedId = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (partResp.HasData)
            {
                foreach (var partitionableGpuPath in partResp.Data)
                {
                    if (string.IsNullOrEmpty(partitionableGpuPath)) continue;
                    string normalized = NormalizeDeviceId(partitionableGpuPath);
                    if (string.IsNullOrEmpty(normalized)) continue;
                    // 同一块显卡在部分驱动（如 Intel Iris Xe / Arc）下会同时暴露裸 SR-IOV 接口与 \GPUPARAV 半虚拟化接口；
                    // 消费级平台未启用硬件 SR-IOV VF 时裸接口开机报 0x80070032，始终优先选用 \GPUPARAV 接口。
                    if (!partitionableByNormalizedId.TryGetValue(normalized, out string? existingPath) ||
                        (partitionableGpuPath.EndsWith(@"\GPUPARAV", StringComparison.OrdinalIgnoreCase) &&
                         !existingPath.EndsWith(@"\GPUPARAV", StringComparison.OrdinalIgnoreCase)))
                    {
                        partitionableByNormalizedId[normalized] = partitionableGpuPath;
                    }
                }
            }

            var gpuList = new List<HostGpuInfo>();
            foreach (var (instanceId, name, manu, driverVersion, isComputeAccelerator) in adapters)
            {
                if (string.IsNullOrEmpty(name)) continue;
                string normalizedId = NormalizeDeviceId(instanceId);
                partitionableByNormalizedId.TryGetValue(normalizedId, out var partitionablePath);

                // ComputeAccelerator（如 NPU）仅在 Hyper-V 实际暴露为可分区资源（NPU-PV）时纳入清单，避免普通非可分区加速设备污染显卡列表。
                if (isComputeAccelerator && string.IsNullOrEmpty(partitionablePath)) continue;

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

            return gpuList
                .OrderBy(g => g.DeviceKind == GpuDeviceKind.Npu ? 1 : 0)
                .ToList();
        }

        // ── 环境检测 ────────────────────────────────────────────────

        /// <summary>按应用规则检查 Windows 构建号是否达到 GPU 分区功能的版本门槛。</summary>
        /// <returns>构建号至少为 17134 时为 true。</returns>
        /// <param name="buildNumber">Windows 构建号；null 使用本机版本。</param>
        public static bool IsGpuPartitioningVersionSupported(int? buildNumber = null) =>
            (buildNumber ?? Environment.OSVersion.Version.Build) >= 17134;

}
