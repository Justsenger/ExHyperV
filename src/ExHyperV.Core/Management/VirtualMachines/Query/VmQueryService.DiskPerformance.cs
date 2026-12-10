using ExHyperV.Models;
using ExHyperV.Tools;
using System.IO;
using System.Management;

namespace ExHyperV.Services
{
    public partial class VmQueryService
    {
        private const string DiskPerfClass = "Win32_PerfFormattedData_Counters_HyperVVirtualStorageDevice";
        private static readonly Dictionary<string, string> DiskCounterColumns = new()
        {
            [nameof(VmDiskStatus.ReadBytesPerSecond)] = "ReadBytesPersec",
            [nameof(VmDiskStatus.WriteBytesPerSecond)] = "WriteBytesPersec",
            [nameof(VmDiskStatus.ReadOperationsPerSecond)] = "ReadOperationsPerSec",
            [nameof(VmDiskStatus.WriteOperationsPerSecond)] = "WriteOperationsPerSec",
            [nameof(VmDiskStatus.QueueLength)] = "QueueLength",
            [nameof(VmDiskStatus.ErrorCount)] = "ErrorCount"
        };
        internal sealed record PerfItem(
            string WmiName,
            ulong? Read,
            ulong? Write,
            ulong? ReadOps = null,
            ulong? WriteOps = null,
            ulong? QueueLength = null,
            ulong? ErrorCount = null);

        // --- 性能监控相关方法 ---

        /// <summary>采样磁盘性能计数器，将磁盘读写速率写入传入的虚拟机模型。</summary>
        /// <param name="vms">要采样的虚拟机集合；更新方法会修改其中对应性能字段，调用者负责安排呈现线程。</param>
        /// <remarks>读写速率单位为字节/秒，按后备文件或物理设备统计，共享介质使用介质级速率。完整设备身份与计数器唯一匹配时更新值；采样状态见 PerformanceSample，非活动 VM 为 NotApplicable。</remarks>
        public Task UpdateDiskPerformanceAsync(IEnumerable<VmInstance> vms) => UpdateDiskPerformanceAsync(vms, DiskCounterColumns.Keys);

        internal async Task UpdateDiskPerformanceAsync(IEnumerable<VmInstance> vms, IEnumerable<string> requestedMetrics)
        {
            var machines = vms.ToArray();
            var observedAt = DateTimeOffset.UtcNow;
            foreach (var vm in machines)
                foreach (var disk in vm.Disks)
                    disk.SetPerformanceState(new(vm.IsRunning ? PerformanceSampleState.Unavailable
                        : InactivePerformanceState(vm), observedAt));
            if (!machines.Any(vm => vm.IsRunning && vm.Disks.Count > 0)) return;
            try
            {
                var perfTask = ReadDiskCountersAsync(requestedMetrics);
                var realizedSettingsTask = WmiApi.QueryAsync(
                    "SELECT InstanceID FROM Msvm_VirtualSystemSettingData WHERE VirtualSystemType = 'Microsoft:Hyper-V:System:Realized'",
                    obj => obj["InstanceID"]?.ToString() ?? "", WmiScope.HyperV);
                var identitiesTask = WmiApi.QueryAsync(
                    "SELECT InstanceID, HostResource FROM Msvm_StorageAllocationSettingData WHERE ResourceType = 31 OR ResourceType = 16",
                    obj => (
                        InstanceId: obj["InstanceID"]?.ToString() ?? "",
                        Paths: obj["HostResource"] as string[]
                            ?? (obj["HostResource"] is string path ? [path] : Array.Empty<string>())), WmiScope.HyperV);
                var physicalIdentitiesTask = machines.Any(vm => vm.IsRunning && vm.Disks.Any(disk => disk.DiskType == "Physical"))
                    ? WmiApi.QueryAsync("SELECT PNPDeviceID FROM Win32_DiskDrive", obj => obj["PNPDeviceID"]?.ToString() ?? "", WmiScope.CimV2)
                    : Task.FromResult(ApiResponse<List<string>>.Ok([]));
                await Task.WhenAll(perfTask, realizedSettingsTask, identitiesTask, physicalIdentitiesTask).ConfigureAwait(false);
                var perf = await perfTask;
                var realizedSettings = await realizedSettingsTask;
                var identities = await identitiesTask;
                var physicalIdentities = await physicalIdentitiesTask;
                if (!perf.Success)
                {
                    var failed = InventoryErrorKind(perf, optionalClass: true);
                    SetDiskSampleFailure(machines, observedAt, failed == ApiErrorKind.Unsupported
                        ? PerformanceSampleState.Unsupported : PerformanceSampleState.Failed,
                        perf.Error);
                    return;
                }
                var identityRows = identities.Data ?? [];
                string[] realizedPaths = [];
                if (realizedSettings.Success && identities.Success)
                {
                    var realizedIds = new HashSet<string>(
                        (realizedSettings.Data ?? []).Where(id => !string.IsNullOrWhiteSpace(id)),
                        StringComparer.OrdinalIgnoreCase);
                    realizedPaths = identityRows
                        .Where(row => realizedIds.Contains(ExtractSettingPrefix(row.InstanceId)))
                        .SelectMany(row => row.Paths)
                        .ToArray();
                }
                ApplyDiskPerformance(machines, perf.Data ?? [],
                    identityRows.SelectMany(row => row.Paths), observedAt, physicalIdentities.Data ?? [], realizedPaths);
                foreach (var disk in machines.Where(vm => vm.IsRunning).SelectMany(vm => vm.Disks))
                {
                    if (disk.DiskType == "Physical" && !physicalIdentities.Success)
                        disk.SetPerformanceState(new(PerformanceSampleState.Failed, observedAt, physicalIdentities.Error));
                    else if (disk.DiskType != "Physical" && !identities.Success)
                        disk.SetPerformanceState(new(PerformanceSampleState.Failed, observedAt, identities.Error));
                }
            }
            catch (Exception ex) { SetDiskSampleFailure(machines, observedAt, PerformanceSampleState.Failed, ex.Message); }
        }

        private static async Task<ApiResponse<List<PerfItem>>> ReadDiskCountersAsync(IEnumerable<string> requestedMetrics)
        {
            var columns = requestedMetrics.Select(metric => DiskCounterColumns[metric]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            PerfItem Map(ManagementObject row)
            {
                ulong? Counter(string column) => columns.Contains(column) && row.HasProperty(column)
                    ? row[column] switch { ulong n => n, uint n => n, _ => null } : null;
                return new(row["Name"]?.ToString() ?? "", Counter("ReadBytesPersec"), Counter("WriteBytesPersec"),
                    Counter("ReadOperationsPerSec"), Counter("WriteOperationsPerSec"), Counter("QueueLength"), Counter("ErrorCount"));
            }

            string Projection() => "SELECT " + string.Join(", ", columns.Prepend("Name")) + " FROM " + DiskPerfClass;
            var result = await WmiApi.QueryAsync(Projection(), Map, WmiScope.CimV2).ConfigureAwait(false);
            if (!result.Success && result.Code == (int)ManagementStatus.InvalidQuery)
            {
                // An older provider can expose only a subset of the requested counters.
                using var schema = new ManagementClass(new ManagementScope(WmiScope.CimV2), new ManagementPath(DiskPerfClass), null);
                schema.Get();
                columns.IntersectWith(schema.Properties.Cast<PropertyData>().Select(property => property.Name));
                result = await WmiApi.QueryAsync(Projection(), Map, WmiScope.CimV2).ConfigureAwait(false);
            }
            return result;
        }

        private static void SetDiskSampleFailure(IEnumerable<VmInstance> machines, DateTimeOffset observedAt,
            PerformanceSampleState state, string error)
        {
            foreach (var disk in machines.Where(vm => vm.IsRunning).SelectMany(vm => vm.Disks))
                disk.SetPerformanceState(new(state, observedAt, error));
        }

        internal static void ApplyDiskPerformance(IEnumerable<VmInstance> machines, IReadOnlyList<PerfItem> samples,
            IEnumerable<string> registeredPaths, DateTimeOffset observedAt, IEnumerable<string>? physicalIdentities = null,
            IEnumerable<string>? realizedPaths = null)
        {
            var registeredList = registeredPaths.Select(CanonicalDiskPath).Where(path => path != null)
                .Select(path => path!).ToArray();
            var paths = registeredList.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var owners = paths.SelectMany(path => DiskCounterNames(path).Select(name => (Name: name, Path: path)))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Select(item => item.Path)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray(), StringComparer.OrdinalIgnoreCase);

            var realizedList = (realizedPaths ?? registeredList).Select(CanonicalDiskPath)
                .Where(path => path != null).Select(path => path!).ToArray();
            var realizedExactNames = new HashSet<string>(
                realizedList.SelectMany(DiskCounterNames), StringComparer.OrdinalIgnoreCase);
            var encodedFamilyBases = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (string regPath in paths)
            {
                if (!TryParseCheckpointFamily(regPath, out string regBase, out string regExt, out _)) continue;
                foreach (string encBase in DiskCounterNames(regBase))
                {
                    string key = CheckpointFamilyKey(encBase, regExt);
                    if (!encodedFamilyBases.TryGetValue(key, out var set))
                        encodedFamilyBases[key] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(regBase);
                }
            }
            var realizedFamilyCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string activePath in realizedList)
            {
                if (!TryParseCheckpointFamily(activePath, out string activeBase, out string activeExt, out _)) continue;
                string key = CheckpointFamilyKey(activeBase, activeExt);
                realizedFamilyCounts[key] = realizedFamilyCounts.GetValueOrDefault(key) + 1;
            }

            var devices = (physicalIdentities ?? []).Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var deviceOwners = devices.GroupBy(EncodeDiskCounterName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);
            foreach (var vm in machines)
            {
                foreach (var disk in vm.Disks)
                {
                    if (!vm.IsRunning)
                    {
                        disk.SetPerformanceState(new(InactivePerformanceState(vm), observedAt));
                        continue;
                    }
                    string? path = disk.DiskType == "Physical" ? null : CanonicalDiskPath(disk.Path);
                    bool pathRegistered = path != null && paths.Contains(path, StringComparer.OrdinalIgnoreCase);
                    var names = disk.DiskType == "Physical"
                        ? !devices.Contains(disk.PnpDeviceId, StringComparer.OrdinalIgnoreCase) ? [] : new[] { EncodeDiskCounterName(disk.PnpDeviceId) }
                        : !pathRegistered ? [] : DiskCounterNames(path!);
                    var matches = samples.Where(sample => names.Contains(sample.WmiName, StringComparer.OrdinalIgnoreCase)).ToArray();
                    bool ambiguous = matches.Length > 1
                        || samples.Any(sample => names.Any(name => HasCounterDuplicateSuffix(sample.WmiName, name)))
                        || path != null && names.Any(name => owners.TryGetValue(name, out var candidates) && candidates.Length > 1)
                        || disk.DiskType == "Physical" && names.Any(name => deviceOwners.GetValueOrDefault(name) > 1);
                    if (!ambiguous && matches.Length == 0 && pathRegistered && realizedList.Length > 0
                        && TryParseCheckpointFamily(path!, out string familyBase, out string baseExt, out string avhdExt))
                    {
                        // Hyper-V retains the open-time .vhd(x)/.avhd(x) counter instance name across online checkpoint
                        // create/merge until the VM restarts. Match strictly when one realized attachment and one live
                        // counter instance exist in the collision-free checkpoint family.
                        string[] encodedBases = DiskCounterNames(familyBase);
                        bool familyCollision = encodedBases.Any(enc =>
                            encodedFamilyBases.TryGetValue(CheckpointFamilyKey(enc, baseExt), out var set) && set.Count > 1);
                        int realizedCount = realizedFamilyCounts.GetValueOrDefault(CheckpointFamilyKey(familyBase, baseExt));
                        var familyMatches = new List<PerfItem>();
                        bool hasFamilyDuplicate = false;
                        foreach (var candidate in samples)
                        {
                            if (realizedExactNames.Contains(candidate.WmiName)) continue;
                            if (!IsCheckpointFamilyCounterName(candidate.WmiName, encodedBases, baseExt, avhdExt, out bool isDup)) continue;
                            if (isDup) hasFamilyDuplicate = true;
                            else familyMatches.Add(candidate);
                        }
                        if (hasFamilyDuplicate || familyMatches.Count > 1
                            || (familyMatches.Count > 0 && (familyCollision || realizedCount != 1)))
                        {
                            ambiguous = true;
                        }
                        else if (familyMatches.Count == 1)
                        {
                            matches = [familyMatches[0]];
                        }
                    }
                    if (ambiguous)
                    {
                        disk.SetPerformanceState(new(PerformanceSampleState.Ambiguous, observedAt, SR.Query_StorageCounterDiskAmbiguous));
                        continue;
                    }
                    if (matches.Length == 0)
                    {
                        disk.SetPerformanceState(new(PerformanceSampleState.Unavailable, observedAt, SR.Query_DiskIdentityCounterNotFound));
                        continue;
                    }
                    var sample = matches[0];
                    var valid = new PerformanceSampleInfo(PerformanceSampleState.Valid, observedAt);
                    var missing = new PerformanceSampleInfo(PerformanceSampleState.Unavailable, observedAt, SR.Query_CounterMissingOrOutOfRange);
                    PerformanceSampleInfo Apply(ulong? value, Action<long> set)
                    {
                        if (value is not ulong number || number > long.MaxValue) return missing;
                        set((long)number);
                        return valid;
                    }

                    disk.ReadBytesSample = Apply(sample.Read, value => disk.ReadBytesPerSecond = value);
                    disk.WriteBytesSample = Apply(sample.Write, value => disk.WriteBytesPerSecond = value);
                    disk.ReadOperationsSample = Apply(sample.ReadOps, value => disk.ReadOperationsPerSecond = value);
                    disk.WriteOperationsSample = Apply(sample.WriteOps, value => disk.WriteOperationsPerSecond = value);
                    disk.QueueLengthSample = Apply(sample.QueueLength, value => disk.QueueLength = value);
                    disk.ErrorCountSample = Apply(sample.ErrorCount, value => disk.ErrorCount = value);
                    disk.PerformanceSample = disk.ReadBytesSample.IsValid && disk.WriteBytesSample.IsValid ? valid : missing;
                }
            }
        }

        private static string? CanonicalDiskPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return null;
            try
            {
                if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) path = @"\\" + path[8..];
                else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase)) path = path[4..];
                if (!Path.IsPathFullyQualified(path)) return null;
                return Path.GetFullPath(path);
            }
            catch { return null; }
        }

        private static string[] DiskCounterNames(string path)
            => new[] { EncodeDiskCounterName(path), EncodeDiskCounterName(path.StartsWith(@"\\", StringComparison.Ordinal)
                ? @"\\?\UNC\" + path[2..] : @"\\?\" + path) }.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        // 保留完整路径中的原有标点；编码碰撞必须由全宿主路径集合检出，不能剥掉标点后模糊匹配。
        private static string EncodeDiskCounterName(string path)
            => path.Replace('\\', '-').Replace('/', '-').Replace('(', '[').Replace(')', ']');

        private static bool HasCounterDuplicateSuffix(string instance, string candidate)
            => PerfCounterInstanceName.HasDuplicateSuffix(instance, candidate);

        private static string ExtractSettingPrefix(string instanceId)
        {
            int sep = instanceId.IndexOf('\\');
            return sep > 0 ? instanceId[..sep] : instanceId;
        }

        private static string CheckpointFamilyKey(string basePath, string baseExt) => basePath + "\0" + baseExt;

        private static bool TryParseCheckpointFamily(string canonicalPath, out string canonicalBase, out string baseExt, out string avhdExt)
        {
            canonicalBase = baseExt = avhdExt = "";
            if (canonicalPath.EndsWith(".vhdx", StringComparison.OrdinalIgnoreCase))
            {
                canonicalBase = canonicalPath[..^5];
                baseExt = ".vhdx";
                avhdExt = ".avhdx";
                return canonicalBase.Length > 0 && canonicalBase[^1] is not ('\\' or '/');
            }
            if (canonicalPath.EndsWith(".vhd", StringComparison.OrdinalIgnoreCase))
            {
                canonicalBase = canonicalPath[..^4];
                baseExt = ".vhd";
                avhdExt = ".avhd";
                return canonicalBase.Length > 0 && canonicalBase[^1] is not ('\\' or '/');
            }
            int extLen = canonicalPath.EndsWith(".avhdx", StringComparison.OrdinalIgnoreCase) ? 6
                : canonicalPath.EndsWith(".avhd", StringComparison.OrdinalIgnoreCase) ? 5 : 0;
            if (extLen == 0) return false;
            string withoutExt = canonicalPath[..^extLen];
            const int guidLen = 36;
            if (withoutExt.Length <= guidLen + 1 || withoutExt[^(guidLen + 1)] != '_') return false;
            if (!Guid.TryParseExact(withoutExt.AsSpan(^guidLen), "D", out _)) return false;
            canonicalBase = withoutExt[..^(guidLen + 1)];
            if (canonicalBase.Length == 0 || canonicalBase[^1] is '\\' or '/') return false;
            baseExt = extLen == 6 ? ".vhdx" : ".vhd";
            avhdExt = extLen == 6 ? ".avhdx" : ".avhd";
            return true;
        }

        private static bool IsCheckpointFamilyCounterName(
            string instanceName,
            string[] encodedBasePrefixes,
            string baseExt,
            string avhdExt,
            out bool hasDuplicateSuffix)
        {
            hasDuplicateSuffix = false;
            if (string.IsNullOrEmpty(instanceName)) return false;
            ReadOnlySpan<char> span = instanceName.AsSpan();
            int hash = instanceName.LastIndexOf('#');
            if (hash > 0 && hash < instanceName.Length - 1 && uint.TryParse(span[(hash + 1)..], out _))
            {
                span = span[..hash];
                hasDuplicateSuffix = true;
            }
            const int guidLen = 36;
            foreach (string prefix in encodedBasePrefixes)
            {
                if (span.Length == prefix.Length + baseExt.Length
                    && span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && span.EndsWith(baseExt, StringComparison.OrdinalIgnoreCase))
                    return true;
                if (span.Length == prefix.Length + 1 + guidLen + avhdExt.Length
                    && span.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    && span[prefix.Length] == '_'
                    && span.EndsWith(avhdExt, StringComparison.OrdinalIgnoreCase)
                    && Guid.TryParseExact(span.Slice(prefix.Length + 1, guidLen), "D", out _))
                    return true;
            }
            hasDuplicateSuffix = false;
            return false;
        }
    }
}
