using System.Management;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    /// <summary>运行中虚拟机的 GPU-P 分区热摘除与热挂回辅助器，用于绕过 Hyper-V 保存状态/快照的 GPU-P 限制。</summary>
    internal static class VmGpuPartitionHotSwap
    {
        internal sealed record CapturedGpuPartition(
            string WmiPath,
            string[] HostResource,
            ulong? MinPartitionVRAM,
            ulong? MaxPartitionVRAM,
            ulong? OptimalPartitionVRAM,
            ulong? MinPartitionEncode,
            ulong? MaxPartitionEncode,
            ulong? OptimalPartitionEncode,
            ulong? MinPartitionDecode,
            ulong? MaxPartitionDecode,
            ulong? OptimalPartitionDecode,
            ulong? MinPartitionCompute,
            ulong? MaxPartitionCompute,
            ulong? OptimalPartitionCompute);

        private static readonly string[] QuotaProperties =
        [
            "MinPartitionVRAM", "MaxPartitionVRAM", "OptimalPartitionVRAM",
            "MinPartitionEncode", "MaxPartitionEncode", "OptimalPartitionEncode",
            "MinPartitionDecode", "MaxPartitionDecode", "OptimalPartitionDecode",
            "MinPartitionCompute", "MaxPartitionCompute", "OptimalPartitionCompute"
        ];

        /// <summary>读取目标虚拟机当前所有 GPU-P 分区配置并执行热移除。</summary>
        internal static async Task<(ApiResponse Result, IReadOnlyList<CapturedGpuPartition> Detached)> DetachAllAsync(Guid vmId)
        {
            var captured = await Task.Run(() => CapturePartitions(vmId)).ConfigureAwait(false);
            if (!captured.Success)
                return (ApiResponse.Fail(captured.Error, captured.Code, captured.ErrorSource, captured.Exception, captured.ErrorKind), Array.Empty<CapturedGpuPartition>());

            var items = captured.Data!;
            if (items.Count == 0)
                return (ApiResponse.Ok(), Array.Empty<CapturedGpuPartition>());

            string[] paths = items.Select(item => item.WmiPath).ToArray();
            var removeResult = await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "RemoveResourceSettings",
                p => p["ResourceSettings"] = paths).ConfigureAwait(false);

            return removeResult.Success
                ? (ApiResponse.Ok(), items)
                : (removeResult, Array.Empty<CapturedGpuPartition>());
        }

        /// <summary>将此前热摘除的 GPU-P 分区按原资源与配额热挂回目标虚拟机。</summary>
        internal static async Task<ApiResponse> ReattachAllAsync(
            Guid vmId,
            IReadOnlyList<CapturedGpuPartition> partitions,
            bool skipIfAlreadyAttached = false)
        {
            if (partitions == null || partitions.Count == 0)
                return ApiResponse.Ok();

            if (skipIfAlreadyAttached)
            {
                var existing = await Task.Run(() => CapturePartitions(vmId)).ConfigureAwait(false);
                if (existing.Success && existing.Data is { Count: > 0 })
                    return ApiResponse.Ok();
            }

            var buildResult = await Task.Run(() => BuildResourceSettingsXml(vmId, partitions)).ConfigureAwait(false);
            if (!buildResult.Success || !buildResult.HasData)
                return ApiResponse.Fail(buildResult.Error, buildResult.Code, buildResult.ErrorSource, buildResult.Exception, buildResult.ErrorKind);

            var (vmSettingPath, xmls) = buildResult.Data!;
            return await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "AddResourceSettings",
                p =>
                {
                    p["AffectedConfiguration"] = vmSettingPath;
                    p["ResourceSettings"] = xmls;
                }).ConfigureAwait(false);
        }

        private static ApiResponse<IReadOnlyList<CapturedGpuPartition>> CapturePartitions(Guid vmId)
        {
            try
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var searcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery($"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                using var settings = searcher.Get();
                using var vmSetting = settings.Cast<ManagementObject>().FirstOrDefault();
                if (vmSetting == null)
                    return ApiResponse<IReadOnlyList<CapturedGpuPartition>>.Ok(Array.Empty<CapturedGpuPartition>());

                var list = new List<CapturedGpuPartition>();
                using var gpuSettings = vmSetting.GetRelated("Msvm_GpuPartitionSettingData");
                foreach (ManagementObject gpu in gpuSettings)
                {
                    using (gpu)
                    {
                        string path = gpu.Path?.Path ?? "";
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        string[] hostResource = gpu["HostResource"] as string[] ?? [];
                        list.Add(new CapturedGpuPartition(
                            path,
                            hostResource,
                            ReadNullableUInt64(gpu, "MinPartitionVRAM"),
                            ReadNullableUInt64(gpu, "MaxPartitionVRAM"),
                            ReadNullableUInt64(gpu, "OptimalPartitionVRAM"),
                            ReadNullableUInt64(gpu, "MinPartitionEncode"),
                            ReadNullableUInt64(gpu, "MaxPartitionEncode"),
                            ReadNullableUInt64(gpu, "OptimalPartitionEncode"),
                            ReadNullableUInt64(gpu, "MinPartitionDecode"),
                            ReadNullableUInt64(gpu, "MaxPartitionDecode"),
                            ReadNullableUInt64(gpu, "OptimalPartitionDecode"),
                            ReadNullableUInt64(gpu, "MinPartitionCompute"),
                            ReadNullableUInt64(gpu, "MaxPartitionCompute"),
                            ReadNullableUInt64(gpu, "OptimalPartitionCompute")));
                    }
                }
                return ApiResponse<IReadOnlyList<CapturedGpuPartition>>.Ok(list);
            }
            catch (Exception ex)
            {
                return ApiResponse<IReadOnlyList<CapturedGpuPartition>>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
            }
        }

        private static ApiResponse<(string VmSettingPath, string[] ResourceXmls)> BuildResourceSettingsXml(
            Guid vmId,
            IReadOnlyList<CapturedGpuPartition> partitions)
        {
            try
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var vmSearcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery($"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                using var vmSettings = vmSearcher.Get();
                using var vmSetting = vmSettings.Cast<ManagementObject>().FirstOrDefault();
                if (vmSetting == null)
                    return ApiResponse<(string, string[])>.Fail(Properties.Resources.Error_Vm_GetSettings, kind: ApiErrorKind.NotFound);
                string vmSettingPath = vmSetting.Path.Path;

                using var poolSearcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery("SELECT * FROM Msvm_ResourcePool WHERE ResourceType = 32770 AND ResourceSubType = 'Microsoft:Hyper-V:GPU Partition' AND Primordial = TRUE"));
                using var poolCollection = poolSearcher.Get();
                using var pool = poolCollection.Cast<ManagementObject>().FirstOrDefault();
                if (pool == null)
                    return ApiResponse<(string, string[])>.Fail(Properties.Resources.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);

                using var capsCollection = pool.GetRelated("Msvm_AllocationCapabilities");
                using var caps = capsCollection.Cast<ManagementObject>().FirstOrDefault();
                if (caps == null)
                    return ApiResponse<(string, string[])>.Fail(Properties.Resources.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);

                using var templateCollection = caps.GetRelated("Msvm_GpuPartitionSettingData");
                using var baseTemplate = templateCollection.Cast<ManagementObject>()
                    .FirstOrDefault(t => t["InstanceID"]?.ToString()?.EndsWith("\\Default", StringComparison.OrdinalIgnoreCase) == true);
                if (baseTemplate == null)
                    return ApiResponse<(string, string[])>.Fail(Properties.Resources.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);

                var xmls = new string[partitions.Count];
                for (int i = 0; i < partitions.Count; i++)
                {
                    var item = partitions[i];
                    using var instance = (ManagementBaseObject)baseTemplate.Clone();
                    instance["InstanceID"] = null;
                    if (item.HostResource.Length > 0)
                        instance["HostResource"] = item.HostResource;

                    ulong?[] values =
                    [
                        item.MinPartitionVRAM, item.MaxPartitionVRAM, item.OptimalPartitionVRAM,
                        item.MinPartitionEncode, item.MaxPartitionEncode, item.OptimalPartitionEncode,
                        item.MinPartitionDecode, item.MaxPartitionDecode, item.OptimalPartitionDecode,
                        item.MinPartitionCompute, item.MaxPartitionCompute, item.OptimalPartitionCompute
                    ];
                    for (int q = 0; q < QuotaProperties.Length; q++)
                    {
                        if (values[q].HasValue)
                            instance[QuotaProperties[q]] = values[q]!.Value;
                    }

                    xmls[i] = instance.GetText(TextFormat.CimDtd20);
                }

                return ApiResponse<(string, string[])>.Ok((vmSettingPath, xmls));
            }
            catch (Exception ex)
            {
                return ApiResponse<(string, string[])>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
            }
        }

        private static ulong? ReadNullableUInt64(ManagementObject obj, string property)
        {
            object? raw = obj[property];
            return raw == null ? null : Convert.ToUInt64(raw);
        }
    }
}
