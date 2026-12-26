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
            string[] VirtualSystemIdentifiers,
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

        internal sealed record SavedGpuPartitionRecord(
            string[] HostResource,
            string[] VirtualSystemIdentifiers,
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

        internal static SavedGpuPartitionRecord[] ToSavedRecords(IReadOnlyList<CapturedGpuPartition> partitions)
            => partitions.Select(p => new SavedGpuPartitionRecord(
                p.HostResource ?? [],
                p.VirtualSystemIdentifiers ?? [],
                p.MinPartitionVRAM, p.MaxPartitionVRAM, p.OptimalPartitionVRAM,
                p.MinPartitionEncode, p.MaxPartitionEncode, p.OptimalPartitionEncode,
                p.MinPartitionDecode, p.MaxPartitionDecode, p.OptimalPartitionDecode,
                p.MinPartitionCompute, p.MaxPartitionCompute, p.OptimalPartitionCompute)).ToArray();

        internal static CapturedGpuPartition[] FromSavedRecords(IReadOnlyList<SavedGpuPartitionRecord> records)
            => records.Select(r => new CapturedGpuPartition(
                string.Empty,
                r.HostResource ?? [],
                r.VirtualSystemIdentifiers ?? [],
                r.MinPartitionVRAM, r.MaxPartitionVRAM, r.OptimalPartitionVRAM,
                r.MinPartitionEncode, r.MaxPartitionEncode, r.OptimalPartitionEncode,
                r.MinPartitionDecode, r.MaxPartitionDecode, r.OptimalPartitionDecode,
                r.MinPartitionCompute, r.MaxPartitionCompute, r.OptimalPartitionCompute)).ToArray();

        private static readonly string[] QuotaProperties =
        [
            "MinPartitionVRAM", "MaxPartitionVRAM", "OptimalPartitionVRAM",
            "MinPartitionEncode", "MaxPartitionEncode", "OptimalPartitionEncode",
            "MinPartitionDecode", "MaxPartitionDecode", "OptimalPartitionDecode",
            "MinPartitionCompute", "MaxPartitionCompute", "OptimalPartitionCompute"
        ];

        /// <summary>读取目标虚拟机当前所有 GPU-P 分区配置，不执行移除。</summary>
        internal static Task<ApiResponse<IReadOnlyList<CapturedGpuPartition>>> CaptureAllAsync(Guid vmId)
            => Task.Run(() => CapturePartitions(vmId));

        /// <summary>按已采集的 WMI 路径列表热移除 GPU-P 分区。</summary>
        internal static async Task<ApiResponse> DetachCapturedAsync(IReadOnlyList<CapturedGpuPartition> partitions)
        {
            using var diagnosticScope = DiagnosticScope.Begin();
            if (partitions == null || partitions.Count == 0)
                return ApiResponse.Ok();

            string[] paths = partitions.Select(item => item.WmiPath).Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            if (paths.Length == 0)
                return ApiResponse.Ok();

            return await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "RemoveResourceSettings",
                p => p["ResourceSettings"] = paths).ConfigureAwait(false);
        }

        /// <summary>读取目标虚拟机当前所有 GPU-P 分区配置并执行热移除。</summary>
        internal static async Task<(ApiResponse Result, IReadOnlyList<CapturedGpuPartition> Detached)> DetachAllAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            var captured = await CaptureAllAsync(vmId).ConfigureAwait(false);
            if (!captured.Success)
                return (ApiResponse.FromFailure(captured), Array.Empty<CapturedGpuPartition>());

            var items = captured.Data!;
            if (items.Count == 0)
                return (ApiResponse.Ok(), Array.Empty<CapturedGpuPartition>());

            DiagnosticScope.Step("GpuDetach", items.Count);
            var removeResult = await DetachCapturedAsync(items).ConfigureAwait(false);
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
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            if (partitions == null || partitions.Count == 0)
                return ApiResponse.Ok();

            if (skipIfAlreadyAttached)
            {
                var existing = await Task.Run(() => CapturePartitions(vmId)).ConfigureAwait(false);
                if (existing.Success && existing.Data is { Count: > 0 })
                    return ApiResponse.Ok();
            }

            DiagnosticScope.Step("GpuReattach", partitions.Count);
            bool hasChannelIds = partitions.Any(p => p.VirtualSystemIdentifiers.Length > 0);
            var buildResult = await Task.Run(() => BuildResourceSettingsXml(vmId, partitions, preserveChannelIds: hasChannelIds)).ConfigureAwait(false);
            if (!buildResult.Success || !buildResult.HasData)
                return ApiResponse.FromFailure(buildResult);

            var (vmSettingPath, xmls) = buildResult.Data!;
            var addResult = await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "AddResourceSettings",
                p =>
                {
                    p["AffectedConfiguration"] = vmSettingPath;
                    p["ResourceSettings"] = xmls;
                }).ConfigureAwait(false);
            if (addResult.Success || !hasChannelIds || addResult.ErrorKind == ApiErrorKind.OutcomeUnknown)
                return addResult;

            // 部分 Hyper-V 版本在热挂回时拒绝复用旧的 VirtualSystemIdentifiers，回退为由宿主重新分配通道 GUID。
            DiagnosticScope.Step("GpuChannelFallback", value: addResult.Code);
            var fallbackBuild = await Task.Run(() => BuildResourceSettingsXml(vmId, partitions, preserveChannelIds: false)).ConfigureAwait(false);
            if (!fallbackBuild.Success || !fallbackBuild.HasData)
                return addResult;
            var (fallbackPath, fallbackXmls) = fallbackBuild.Data!;
            return await WmiApi.InvokeAsync(
                "SELECT * FROM Msvm_VirtualSystemManagementService",
                "AddResourceSettings",
                p =>
                {
                    p["AffectedConfiguration"] = fallbackPath;
                    p["ResourceSettings"] = fallbackXmls;
                }).ConfigureAwait(false);
        }

        internal static ManagementObject? FirstOrDefaultDisposingRest(ManagementObjectCollection collection, Func<ManagementObject, bool>? predicate = null)
        {
            ManagementObject? match = null;
            foreach (ManagementBaseObject item in collection)
            {
                if (item is ManagementObject mo && match == null && (predicate == null || predicate(mo)))
                {
                    match = mo;
                    continue;
                }
                item.Dispose();
            }
            return match;
        }

        internal static ManagementObject? FindDefaultPartitionTemplate(ManagementScope scope)
        {
            using var poolSearcher = new ManagementObjectSearcher(scope,
                new ObjectQuery("SELECT * FROM Msvm_ResourcePool WHERE ResourceType = 32770 AND ResourceSubType = 'Microsoft:Hyper-V:GPU Partition' AND Primordial = TRUE"));
            using var poolCollection = poolSearcher.Get();
            using var pool = FirstOrDefaultDisposingRest(poolCollection);
            if (pool == null) return null;

            using var capsCollection = pool.GetRelated("Msvm_AllocationCapabilities");
            using var caps = FirstOrDefaultDisposingRest(capsCollection);
            if (caps == null) return null;

            using var templateCollection = caps.GetRelated("Msvm_GpuPartitionSettingData");
            return FirstOrDefaultDisposingRest(templateCollection,
                t => t["InstanceID"]?.ToString()?.EndsWith("\\Default", StringComparison.OrdinalIgnoreCase) == true);
        }

        private static ApiResponse<IReadOnlyList<CapturedGpuPartition>> CapturePartitions(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId, detail: true);
            try
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var searcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery($"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                using var settings = searcher.Get();
                using var vmSetting = FirstOrDefaultDisposingRest(settings);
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
                        string[] channelIds = gpu["VirtualSystemIdentifiers"] as string[] ?? [];
                        list.Add(new CapturedGpuPartition(
                            path,
                            hostResource,
                            channelIds,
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
            IReadOnlyList<CapturedGpuPartition> partitions,
            bool preserveChannelIds)
        {
            try
            {
                var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                using var vmSearcher = new ManagementObjectSearcher(ms,
                    new ObjectQuery($"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                using var vmSettings = vmSearcher.Get();
                using var vmSetting = FirstOrDefaultDisposingRest(vmSettings);
                if (vmSetting == null)
                    return ApiResponse<(string, string[])>.Fail(SR.Error_Vm_GetSettings, kind: ApiErrorKind.NotFound);
                string vmSettingPath = vmSetting.Path.Path;

                using var baseTemplate = FindDefaultPartitionTemplate(ms);
                if (baseTemplate == null)
                    return ApiResponse<(string, string[])>.Fail(SR.Error_Gpu_NoPartition, kind: ApiErrorKind.NotFound);

                var xmls = new string[partitions.Count];
                for (int i = 0; i < partitions.Count; i++)
                {
                    var item = partitions[i];
                    using var instance = (ManagementBaseObject)baseTemplate.Clone();
                    instance["InstanceID"] = null;
                    if (item.HostResource.Length > 0)
                        instance["HostResource"] = item.HostResource;
                    if (preserveChannelIds && item.VirtualSystemIdentifiers.Length > 0)
                    {
                        try { instance["VirtualSystemIdentifiers"] = item.VirtualSystemIdentifiers; }
                        catch (ManagementException) { }
                    }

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
