using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using ExHyperV.Tools;
using ExHyperV.Models;
using Microsoft.Win32;

namespace ExHyperV.Services
{


    /// <summary>PCIe 存储控制器名下的物理磁盘，用于直通前确认能否脱机。</summary>
    /// <param name="Number">宿主磁盘编号。</param>
    /// <param name="FriendlyName">磁盘显示名称。</param>
    /// <param name="IsSystem">是否包含系统分区。</param>
    /// <param name="IsBoot">是否为启动磁盘。</param>
    /// <param name="IsOffline">是否已经脱机。</param>
    public readonly record struct ControllerDisk(int Number, string FriendlyName, bool IsSystem, bool IsBoot, bool IsOffline)
    {
        /// <summary>是否承载宿主机分页文件、休眠文件或崩溃转储文件。</summary>
        public bool HasSpecialFiles { get; init; }
        // 磁盘号会复用；执行时用内部身份记录验证预览中的同一块盘。
        internal HostDiskSnapshot? Snapshot { get; init; }
    }

    // 真实系统和隔离回归检查共用同一协调流程；替身只替换实际设备读写。
    internal sealed record PcieControllerDiskBackend(
        Func<string, Task<ApiResponse<List<ControllerDisk>>>> Read,
        Func<int, bool, Task<ApiResponse>> SetOffline,
        Func<HostDiskSnapshot, Task<ApiResponse>> Restore);

    internal static class PcieControllerDiskOperation
    {
        internal static string Resource(string instanceId) => "0:pcie-controller:" + instanceId.ToUpperInvariant();

        internal static async Task<ApiResponse> ExecuteAsync(string instanceId,
            IReadOnlyList<ControllerDisk>? expected, bool offlineApproved, bool leavingHost,
            Func<Task<ApiResponse>> transfer, PcieControllerDiskBackend backend,
            Func<Task<ApiResponse>>? validateAssignment = null, bool transferRequired = true)
        {
            try
            {
                return await HostResourceLock.RunAsync(Resource(instanceId), async () =>
                {
                    var discovered = await backend.Read(instanceId);
                    if (!discovered.HasData) return ReadFailure(discovered);
                    var beforeLock = discovered.Data!.ToArray();
                    Task<ApiResponse> Run() => ExecuteUnderLockAsync(instanceId, beforeLock, expected,
                        offlineApproved, leavingHost, transfer, backend, validateAssignment, transferRequired);
                    // 控制器还没有可见磁盘时仍保有控制器锁，并在执行前再查一次关联。
                    return beforeLock.Length == 0 ? await Run() :
                        await HostResourceLock.RunAsync(beforeLock.Select(d => HostDiskResource.Disk(d.Number)), Run);
                });
            }
            catch (Exception error)
            {
                return HostDiskService.LockFailure(error);
            }
        }

        private static async Task<ApiResponse> ExecuteUnderLockAsync(string instanceId, ControllerDisk[] beforeLock,
            IReadOnlyList<ControllerDisk>? expected, bool offlineApproved, bool leavingHost,
            Func<Task<ApiResponse>> transfer, PcieControllerDiskBackend backend,
            Func<Task<ApiResponse>>? validateAssignment, bool transferRequired)
        {
            HostResourceLock.AssertHeld(Resource(instanceId));
            foreach (var disk in beforeLock) HostResourceLock.AssertHeld(HostDiskResource.Disk(disk.Number));
            var read = await backend.Read(instanceId);
            if (!read.HasData) return ReadFailure(read);
            var originals = read.Data!.ToArray();
            if (!SameDisks(beforeLock, originals) || (expected != null && !SameDisks(expected, originals)))
                return Changed();
            if (leavingHost && originals.Any(IsCritical))
                return ApiResponse.Fail(SR.Pcie_ControllerHasSystemOrBootDisk, kind: ApiErrorKind.InvalidState);
            // 审批只覆盖预览时列出的联机盘，不能把后来恢复联机的盘悄悄加入。
            if (leavingHost && originals.Any(d => !d.IsOffline &&
                    (expected == null || !offlineApproved || !expected.Any(e => e.Number == d.Number && !e.IsOffline))))
                return ApiResponse.Fail(SR.Pcie_OfflineDisksChanged, kind: ApiErrorKind.Conflict);

            if (validateAssignment != null)
            {
                var identity = await validateAssignment().ConfigureAwait(false);
                if (!identity.Success) return identity;
            }
            if (!transferRequired) return ApiResponse.Ok();

            var touched = new List<HostDiskSnapshot>();
            bool transferStarted = false;
            ApiResponse outcome = ApiResponse.Ok();
            try
            {
                if (leavingHost)
                {
                    foreach (var disk in originals.Where(d => !d.IsOffline))
                    {
                        read = await backend.Read(instanceId);
                        if (!read.HasData) { outcome = ReadFailure(read); break; }
                        if (!SameDisks(originals, read.Data!) || read.Data!.Any(IsCritical))
                        { outcome = Changed(); break; }
                        touched.Add(disk.Snapshot!); // 部分副作用后失败也必须恢复。
                        outcome = await backend.SetOffline(disk.Number, true);
                        if (!outcome.Success) break;
                    }
                }
                if (outcome.Success)
                {
                    // 外部工具不遵循锁；转移前最后核对一次归属及关键标志。
                    read = await backend.Read(instanceId);
                    if (!read.HasData) outcome = ReadFailure(read);
                    else if (!SameDisks(originals, read.Data!) || (leavingHost && read.Data!.Any(IsCritical))) outcome = Changed();
                    else if (leavingHost && read.Data.Any(d => !d.IsOffline))
                        outcome = ApiResponse.Fail(SR.Pcie_OfflineDisksChanged, kind: ApiErrorKind.Conflict);
                    else
                    {
                        transferStarted = true;
                        outcome = await transfer();
                    }
                }
            }
            catch (CoreOperationException error) { outcome = error.Result; }
            catch (Exception error)
            {
                outcome = ApiResponse.Fail(error.Message, exception: error, kind: ApiErrorKind.OperationFailed);
            }
            if (outcome.Success || outcome.ErrorKind == ApiErrorKind.OutcomeUnknown) return outcome;

            var errors = new List<string>();
            // 设备转移本身也可能影响状态；失败后恢复执行入口采集的全部关联盘。
            var restore = transferStarted ? originals.Select(d => d.Snapshot!) : touched;
            foreach (var original in restore)
            {
                try
                {
                    var restored = await backend.Restore(original);
                    if (restored.ErrorKind == ApiErrorKind.OutcomeUnknown)
                        return ApiResponse.Fail(outcome.Error + "\n" + restored.Error, restored.Code,
                            restored.ErrorSource, restored.Exception, ApiErrorKind.OutcomeUnknown);
                    if (!restored.Success) errors.Add(SR.Pcie_DiskRestoreFailed(original.Number,restored.Error));
                }
                catch (Exception error) { errors.Add(SR.Pcie_DiskRestoreFailed(original.Number,error.Message)); }
            }
            return errors.Count == 0 ? outcome : ApiResponse.Fail(outcome.Error + "\n" + string.Join("\n", errors),
                exception: outcome.Exception, kind: ApiErrorKind.CleanupRequired);
        }

        internal static async Task<ApiResponse> OnlineAsync(string instanceId, ControllerDisk expected,
            PcieControllerDiskBackend backend)
        {
            try
            {
                return await HostResourceLock.RunAsync(new[] { Resource(instanceId), HostDiskResource.Disk(expected.Number) }, async () =>
                {
                    var read = await backend.Read(instanceId);
                    if (!read.HasData) return ReadFailure(read);
                    var matching = read.Data!.Where(d => d.Number == expected.Number).ToArray();
                    if (matching.Length != 1 || !SameDisks(new[] { expected }, matching) || IsCritical(matching[0]))
                        return Changed();
                    return await backend.SetOffline(expected.Number, false);
                });
            }
            catch (Exception error) { return HostDiskService.LockFailure(error); }
        }

        private static bool IsCritical(ControllerDisk disk) => disk.IsSystem || disk.IsBoot || disk.HasSpecialFiles ||
            disk.Snapshot is { IsSystem: true } or { IsBoot: true };

        private static bool SameDisks(IReadOnlyList<ControllerDisk> expected, IReadOnlyList<ControllerDisk> actual) =>
            expected.Count == actual.Count && expected.Select(d => d.Number).Distinct().Count() == expected.Count &&
            actual.Select(d => d.Number).Distinct().Count() == actual.Count && expected.All(e =>
                e.Snapshot != null && actual.Any(a => a.Number == e.Number && a.Snapshot != null && e.Snapshot.SameDevice(a.Snapshot)));

        private static ApiResponse Changed() => ApiResponse.Fail(
            SR.Pcie_ControllerDisksOrIdentityChanged, kind: ApiErrorKind.Conflict);
        private static ApiResponse ReadFailure(ApiResponse<List<ControllerDisk>> response) => ApiResponse.Fail(
            string.IsNullOrEmpty(response.Error) ? SR.Pcie_ControllerDisksUnconfirmed : response.Error,
            response.Code, response.ErrorSource, response.Exception, response.ErrorKind);
    }

    /// <summary>读取宿主 PCIe/DDA 分配状态并执行设备转移。</summary>
    /// <remarks>变更需要管理员、Hyper-V 和设备管理权限，可能关闭 VM、禁用宿主设备或改变设备归属。交互式操作优先使用 PcieAssignmentSession 获取确认步骤。</remarks>
    public static class HostPcieService
    {
        internal static PcieAssignmentTarget FromInternalStatus(string status)
        {
            string normalized = NormalizeAssignmentStatus(status);
            if (normalized == HostKey) return PcieAssignmentTarget.Host;
            if (normalized == DismountedKey || string.IsNullOrWhiteSpace(normalized)) return PcieAssignmentTarget.Unassigned;
            if (!Guid.TryParse(normalized, out var id) || id == Guid.Empty)
                throw new ArgumentException(SR.Pcie_VmTargetMustBeGuid, nameof(status));
            return PcieAssignmentTarget.ForVirtualMachine(id);
        }

        internal static string ToInternalStatus(PcieAssignmentTarget target) => target.Kind switch
        {
            PcieAssignmentKind.Host => HostKey,
            PcieAssignmentKind.Unassigned => DismountedKey,
            PcieAssignmentKind.VirtualMachine => target.VirtualMachineId!.Value.ToString("D"),
            _ => throw new InvalidOperationException(SR.Pcie_AssignmentTargetUnknown)
        };

        // 字符串标记仅供内部执行流程使用；公开契约由 PcieAssignmentTarget 表示归属。
        // 内部入口仍归一化旧版本产生的中英文标识文本。
        /// <summary>表示设备归属宿主的固定标识。</summary>
        internal static readonly string HostKey = "\u200BHost";
        /// <summary>设备已从宿主卸除且未分配给 VM 的稳定状态值。</summary>
        internal static readonly string DismountedKey = "\u200BDismounted";

        internal static string NormalizeAssignmentTarget(string target) =>
            IsLegacyResourceValue(target, "Host", "\u200B") ? HostKey : target;

        internal static string NormalizeAssignmentStatus(string status)
        {
            status = NormalizeAssignmentTarget(status);
            return IsLegacyResourceValue(status, "Status_Dismounted") ? DismountedKey : status;
        }

        internal static string GetAssignmentTargetKey(PcieAssignmentTarget target)
        {
            ArgumentNullException.ThrowIfNull(target);
            if (target.Kind == PcieAssignmentKind.Unassigned)
                throw new ArgumentException(SR.Pcie_AssignmentTargetCannotBeUnassigned, nameof(target));
            return ToInternalStatus(target);
        }

        /// <summary>将设备分配身份转换为本地化显示文本，不用于反向识别身份。</summary>
        /// <returns>宿主/已卸除的本地化名称，或 VM 名称。</returns>
        /// <param name="status">分配状态身份，可为 HostKey、DismountedKey 或 VM 名称。</param>
        internal static string GetAssignmentDisplayName(string status)
        {
            status = NormalizeAssignmentStatus(status);
            return status == HostKey ? Properties.Resources.Host
                : status == DismountedKey ? Properties.Resources.Status_Dismounted : status;
        }

        private static bool IsLegacyResourceValue(string value, string resourceName, string prefix = "") =>
            value == prefix + Properties.Resources.ResourceManager.GetString(resourceName,
                System.Globalization.CultureInfo.GetCultureInfo("en-US")) ||
            value == prefix + Properties.Resources.ResourceManager.GetString(resourceName,
                System.Globalization.CultureInfo.GetCultureInfo("zh-CN"));

        private static string GetPureId(string? instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return string.Empty;
            int idx = instanceId.IndexOf(@"\VEN_", StringComparison.OrdinalIgnoreCase);
            return idx >= 0 ? instanceId.Substring(idx) : instanceId;
        }

        private readonly record struct PciListEntry(
            PciDeviceInfo Metadata,
            string InstanceId,
            string Path,
            string Status);

        /// <summary>将 PCI LocationPath 的最后一个功能号归零，用于关联同一多功能设备的各功能。</summary>
        /// <returns>同卡匹配键；空输入返回空字符串。</returns>
        /// <param name="locationPath">设备的 PCI LocationPath。</param>
        internal static string CardKey(string? locationPath)
        {
            if (string.IsNullOrEmpty(locationPath)) return string.Empty;
            return System.Text.RegularExpressions.Regex.Replace(
                locationPath, @"#PCI\(([0-9A-Fa-f]{2})[0-9A-Fa-f]{2}\)$", "#PCI(${1}00)");
        }

        /// <summary>查询指定 PCIe 存储控制器关联的宿主物理磁盘。</summary>
        /// <returns>直接连接到控制器的磁盘及系统、启动、脱机标志；无匹配时为空列表，查询失败返回错误。</returns>
        /// <param name="controllerInstanceId">控制器的完整 PnP InstanceId。</param>
        public static async Task<ApiResponse<List<ControllerDisk>>> GetControllerDisksAsync(string controllerInstanceId)
        {
            if (string.IsNullOrEmpty(controllerInstanceId))
                return ApiResponse<List<ControllerDisk>>.Fail(SR.Pcie_ControllerPnpIdRequired, kind: ApiErrorKind.InvalidArgument);
            var result = await ReadControllerDisksAsync([controllerInstanceId]);
            return result[controllerInstanceId];
        }

        internal delegate bool TryGetDeviceChildrenDelegate(string instanceId, out IReadOnlyList<string> children);

        internal static bool IsStorageOrUnknownControllerClass(string? pnpClass)
        {
            if (string.IsNullOrWhiteSpace(pnpClass)) return true;
            return pnpClass.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("HDC", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("DiskDrive", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("Storage", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("System", StringComparison.OrdinalIgnoreCase)
                || pnpClass.Equals("Unknown", StringComparison.OrdinalIgnoreCase);
        }

        internal static Dictionary<string, ApiResponse<HashSet<int>>> ResolveControllerDiskNumbers(
            IReadOnlyCollection<string> controllerIds,
            IReadOnlyList<(int Number, string Pnp)> drives,
            Func<string, string?> getDeviceParent,
            TryGetDeviceChildrenDelegate tryGetDeviceChildren,
            Func<string, bool>? isStorageOrUnknownController = null)
        {
            var distinctIds = controllerIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var resolved = new Dictionary<string, ApiResponse<HashSet<int>>>(StringComparer.OrdinalIgnoreCase);
            if (distinctIds.Length == 0) return resolved;

            var attachedByController = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
            var descendantsByController = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

            // 1. 严格向下枚举每个目标控制器的 DEVPKEY_Device_Children 子树，避免 GetDeviceParent 漏判或中途节点断链。
            foreach (string controllerId in distinctIds)
            {
                var descendants = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { controllerId };
                var queue = new Queue<(string Id, int Depth)>();
                queue.Enqueue((controllerId, 0));
                bool verifiable = true;

                while (queue.Count > 0 && visited.Count < MaxIncludedScannedNodes)
                {
                    var (current, depth) = queue.Dequeue();
                    if (!tryGetDeviceChildren(current, out var children))
                    {
                        verifiable = false;
                        break;
                    }
                    if (depth >= MaxIncludedTraversalDepth) continue;
                    foreach (string child in children)
                    {
                        if (string.IsNullOrWhiteSpace(child)) continue;
                        if (child.StartsWith(@"PCI\", StringComparison.OrdinalIgnoreCase)
                            || child.StartsWith(@"PCIP\", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (!visited.Add(child)) continue;
                        descendants.Add(child);
                        queue.Enqueue((child, depth + 1));
                    }
                }

                if (!verifiable)
                {
                    resolved[controllerId] = ApiResponse<HashSet<int>>.Fail(
                        SR.Pcie_ControllerDisksUnconfirmed, kind: ApiErrorKind.InvalidState);
                }
                else
                {
                    attachedByController[controllerId] = new HashSet<int>();
                    descendantsByController[controllerId] = descendants;
                }
            }

            // 2. 结合向下子设备集合与向上父链校验每块宿主物理磁盘的归属；对未知父链绝不静默跳过。
            bool hasUnverifiableDiskParent = false;
            foreach (var drive in drives)
            {
                if (drive.Number < 0) continue;
                if (string.IsNullOrWhiteSpace(drive.Pnp))
                {
                    hasUnverifiableDiskParent = true;
                    continue;
                }

                bool matchedDownward = false;
                foreach (var (controllerId, descendants) in descendantsByController)
                {
                    if (descendants.Contains(drive.Pnp))
                    {
                        attachedByController[controllerId].Add(drive.Number);
                        matchedDownward = true;
                    }
                }

                string? firstParent = getDeviceParent(drive.Pnp);
                if (string.IsNullOrWhiteSpace(firstParent))
                {
                    if (!matchedDownward)
                        hasUnverifiableDiskParent = true;
                    continue;
                }

                var seenAncestors = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { drive.Pnp };
                string? currentParent = firstParent;
                for (int hop = 0; hop < MaxIncludedTraversalDepth && !string.IsNullOrWhiteSpace(currentParent); hop++)
                {
                    if (!seenAncestors.Add(currentParent)) break;
                    if (attachedByController.TryGetValue(currentParent, out var attached))
                        attached.Add(drive.Number);
                    currentParent = getDeviceParent(currentParent);
                }
            }

            // 3. 若存在父链不可验证的磁盘，拒绝所有存储类或未知类别控制器的操作以防误关系统盘所在控制器。
            foreach (var (controllerId, attached) in attachedByController)
            {
                if (hasUnverifiableDiskParent
                    && (isStorageOrUnknownController?.Invoke(controllerId) ?? true))
                {
                    resolved[controllerId] = ApiResponse<HashSet<int>>.Fail(
                        SR.Pcie_ControllerDisksUnconfirmed, kind: ApiErrorKind.InvalidState);
                }
                else
                {
                    resolved[controllerId] = ApiResponse<HashSet<int>>.Ok(attached);
                }
            }

            return resolved;
        }

        // The picker checks every host device, including vendor-class storage controllers.
        // Enumerate drives once for the whole inventory while keeping each controller's failure independent.
        internal static async Task<Dictionary<string, ApiResponse<List<ControllerDisk>>>> ReadControllerDisksAsync(
            IReadOnlyCollection<string> controllerIds)
        {
            var distinctIds = controllerIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var result = new Dictionary<string, ApiResponse<List<ControllerDisk>>>(StringComparer.OrdinalIgnoreCase);
            if (distinctIds.Length == 0) return result;
            var drives = await WmiApi.QueryAsync(
                "SELECT Index, PNPDeviceID FROM Win32_DiskDrive",
                obj => (Number: Convert.ToInt32(obj["Index"] ?? -1), Pnp: obj["PNPDeviceID"]?.ToString() ?? ""),
                WmiScope.CimV2);
            if (!drives.Success)
            {
                var failure = ApiResponse<List<ControllerDisk>>.Fail(drives.Error, drives.Code, drives.ErrorSource, drives.Exception, drives.ErrorKind);
                foreach (var id in distinctIds) result[id] = failure;
                return result;
            }

            var resolved = ResolveControllerDiskNumbers(
                distinctIds,
                drives.Data ?? [],
                Win32Api.GetDeviceParent,
                Win32Api.TryGetDeviceChildren,
                id => IsStorageOrUnknownControllerClass(Win32Api.GetDeviceClass(id)));

            var numbers = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in distinctIds)
            {
                if (!resolved.TryGetValue(id, out var entry) || !entry.HasData)
                {
                    result[id] = entry is not null
                        ? ApiResponse<List<ControllerDisk>>.Fail(entry.Error, entry.Code, entry.ErrorSource, entry.Exception, entry.ErrorKind)
                        : ApiResponse<List<ControllerDisk>>.Fail(SR.Pcie_ControllerDisksUnconfirmed, kind: ApiErrorKind.InvalidState);
                }
                else if (entry.Data!.Count == 0)
                {
                    result[id] = ApiResponse<List<ControllerDisk>>.Ok([]);
                }
                else
                {
                    numbers[id] = entry.Data;
                }
            }
            if (numbers.Count == 0) return result;

            var specialDiskNumbers = await ReadSpecialFileDiskNumbersAsync().ConfigureAwait(false);
            var mdResp = await WmiApi.QueryCimAsync(
                "SELECT Number, FriendlyName, UniqueId, SerialNumber, Size, IsSystem, IsBoot, IsOffline, IsReadOnly FROM MSFT_Disk",
                obj =>
                {
                    int number = Convert.ToInt32(obj["Number"] ?? -1);
                    return new ControllerDisk(
                        number,
                        obj["FriendlyName"]?.ToString() ?? string.Empty,
                        Convert.ToBoolean(obj["IsSystem"] ?? false),
                        Convert.ToBoolean(obj["IsBoot"] ?? false),
                        Convert.ToBoolean(obj["IsOffline"] ?? false))
                    {
                        HasSpecialFiles = specialDiskNumbers.Contains(number),
                        Snapshot = new HostDiskSnapshot(number,
                            obj["UniqueId"]?.ToString() ?? "", obj["SerialNumber"]?.ToString()?.Trim() ?? "",
                            Convert.ToInt64(obj["Size"]), Convert.ToBoolean(obj["IsOffline"]),
                            Convert.ToBoolean(obj["IsReadOnly"]), Convert.ToBoolean(obj["IsSystem"]),
                            Convert.ToBoolean(obj["IsBoot"]))
                    };
                },
                WmiScope.Storage);
            foreach (var (id, attached) in numbers)
            {
                if (!mdResp.Success)
                {
                    result[id] = ApiResponse<List<ControllerDisk>>.Fail(mdResp.Error, mdResp.Code, mdResp.ErrorSource, mdResp.Exception, mdResp.ErrorKind);
                    continue;
                }
                var disks = (mdResp.Data ?? []).Where(d => attached.Contains(d.Number)).ToList();
                result[id] = disks.Count == attached.Count ? ApiResponse<List<ControllerDisk>>.Ok(disks)
                    : ApiResponse<List<ControllerDisk>>.Fail(SR.Pcie_ControllerDisksEnumerationPending, kind: ApiErrorKind.Conflict);
            }
            return result;
        }

        private static async Task<HashSet<int>> ReadSpecialFileDiskNumbersAsync()
        {
            var driveLetters = new HashSet<char>();
            try
            {
                var pageFiles = await WmiApi.QueryAsync(
                    "SELECT Name FROM Win32_PageFileUsage",
                    obj => obj["Name"]?.ToString() ?? string.Empty,
                    WmiScope.CimV2).ConfigureAwait(false);
                if (pageFiles.HasData)
                {
                    foreach (string name in pageFiles.Data!)
                        TryAddDriveLetter(name, driveLetters);
                }
            }
            catch { }

            try
            {
                using var crashKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CrashControl");
                if (crashKey?.GetValue("CrashDumpEnabled") is int dumpEnabled && dumpEnabled != 0)
                {
                    string dumpFile = Environment.ExpandEnvironmentVariables(crashKey.GetValue("DumpFile")?.ToString() ?? string.Empty);
                    TryAddDriveLetter(dumpFile, driveLetters);
                }
            }
            catch { }

            try
            {
                using var powerKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
                if (powerKey?.GetValue("HibernateEnabled") is int hiberEnabled && hiberEnabled != 0)
                    TryAddDriveLetter(Environment.SystemDirectory, driveLetters);
            }
            catch { }

            var diskNumbers = new HashSet<int>();
            if (driveLetters.Count == 0) return diskNumbers;

            try
            {
                var parts = await WmiApi.QueryCimAsync(
                    "SELECT DiskNumber, DriveLetter FROM MSFT_Partition",
                    obj => (Disk: Convert.ToInt32(obj["DiskNumber"] ?? -1), Letter: obj["DriveLetter"]?.ToString() ?? string.Empty),
                    WmiScope.Storage).ConfigureAwait(false);
                if (parts.HasData)
                {
                    foreach (var (disk, letter) in parts.Data!)
                    {
                        if (disk >= 0 && letter.Length > 0 && driveLetters.Contains(char.ToUpperInvariant(letter[0])))
                            diskNumbers.Add(disk);
                    }
                }
            }
            catch { }

            return diskNumbers;
        }

        private static void TryAddDriveLetter(string? path, HashSet<char> letters)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            string trimmed = path.Trim();
            if (trimmed.Length >= 2 && char.IsLetter(trimmed[0]) && trimmed[1] == ':')
                letters.Add(char.ToUpperInvariant(trimmed[0]));
        }

        private static async Task<bool> IsHostIovUnsupportedAsync()
        {
            try
            {
                var caps = await WmiApi.QueryAsync(
                    "SELECT IovSupport FROM Msvm_VirtualEthernetSwitchManagementCapabilities",
                    obj => obj["IovSupport"] is bool supported ? supported : (bool?)null,
                    WmiScope.HyperV).ConfigureAwait(false);
                if (caps.HasData)
                {
                    var flags = caps.Data!.Where(x => x.HasValue).Select(x => x!.Value).ToArray();
                    if (flags.Length > 0 && flags.All(supported => !supported))
                        return true;
                }
            }
            catch { }
            return false;
        }

        private static bool IsPcipDriverMissing()
        {
            try
            {
                string driverPath = Path.Combine(Environment.SystemDirectory, "drivers", "pcip.sys");
                if (!File.Exists(driverPath)) return true;
                using var svcKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\pcip");
                return svcKey is null;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>读取宿主 PCIe 设备、当前归属与可选虚拟机目标。</summary>
        /// <returns>设备与稳定 GUID 目标列表，显式 WMI 查询失败返回错误，原生 PnP 枚举的部分失败仍可能表现为设备缺项或空清单。</returns>
        public static Task<ApiResponse<PcieHostInfo>> GetPCIeInfoAsync() => ReadPcieInfoAsync(false);

        private static async Task<ApiResponse<List<string>>> ReadAssignedIdsAsync(Guid vmId, bool requireCompleteAssignments)
        {
            var ids = new List<string>();
            var settingResp = await WmiApi.QueryAsync(
                $"SELECT InstanceID FROM Msvm_VirtualSystemSettingData " +
                $"WHERE {VmIdentity.SettingsPredicate(vmId)}",
                obj => obj["InstanceID"]?.ToString() ?? string.Empty,
                WmiScope.HyperV);
            if (!settingResp.Success) return ApiResponse<List<string>>.Fail(settingResp.Error, settingResp.Code, settingResp.ErrorSource, settingResp.Exception, settingResp.ErrorKind);
            if (!settingResp.HasData || settingResp.Data.Count == 0)
                return ApiResponse<List<string>>.Fail(SR.Pcie_VmConfigChangedDuringQuery, kind: ApiErrorKind.Conflict);
            if (requireCompleteAssignments && settingResp.Data.Any(string.IsNullOrWhiteSpace))
                return ApiResponse<List<string>>.Fail(SR.Pcie_VmConfigIdentityUnconfirmed, kind: ApiErrorKind.InvalidState);

            foreach (var settingId in (settingResp.Data ?? []).Where(s => !string.IsNullOrEmpty(s)))
            {
                string escapedSettingId = WmiApi.Escape(settingId);
                var pciResp = await WmiApi.QueryAsync(
                    $"SELECT HostResource FROM Msvm_PciExpressSettingData " +
                    $"WHERE InstanceID LIKE '{escapedSettingId}\\\\%'",
                    obj => obj["HostResource"] is string[] hr && hr.Length > 0 ? hr[0] : null,
                    WmiScope.HyperV);

                if (!pciResp.Success) return ApiResponse<List<string>>.Fail(pciResp.Error, pciResp.Code, pciResp.ErrorSource, pciResp.Exception, pciResp.ErrorKind);
                if (requireCompleteAssignments && (pciResp.Data ?? []).Any(string.IsNullOrWhiteSpace))
                    return ApiResponse<List<string>>.Fail(SR.Pcie_DeviceResourceReferenceMissing, kind: ApiErrorKind.InvalidState);
                foreach (var hostResource in (pciResp.Data ?? []).Where(r => r != null))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(
                        hostResource!, @"DeviceID=""Microsoft:[^\\]+\\\\(.+?)""");
                    if (!match.Success)
                    {
                        if (requireCompleteAssignments)
                            return ApiResponse<List<string>>.Fail(SR.Pcie_DeviceResourceResolveFailed, kind: ApiErrorKind.InvalidState);
                        continue;
                    }
                    string rawId = match.Groups[1].Value.Replace("\\\\", "\\");
                    string pureId = GetPureId(rawId);
                    if (!string.IsNullOrEmpty(pureId)) ids.Add(pureId);
                    else if (requireCompleteAssignments)
                        return ApiResponse<List<string>>.Fail(SR.Pcie_DeviceResourceIdentityInvalid, kind: ApiErrorKind.InvalidState);
                }
            }
            return ApiResponse<List<string>>.Ok(ids);
        }

        private static async Task<ApiResponse<PcieHostInfo>> ReadPcieInfoAsync(bool requireCompleteAssignments)
        {
            var deviceList = new List<PcieDeviceInfo>();
            var vmTargets = new List<PcieAssignmentTarget>();

            return await Task.Run(async () =>
            {
                try
                {
                    var pciInfoProvider = new PciIds();
                    var metadata = pciInfoProvider.EnsureInitializedAsync();
                    var enumeration = Task.Run(() => Win32Api.GetAllDevices());
                    var vmDeviceAssignments = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

                    var targets = WmiApi.QueryAsync(
                        "SELECT Name, ElementName FROM Msvm_ComputerSystem",
                        obj => (Id: obj["Name"]?.ToString(), Name: obj["ElementName"]?.ToString()), WmiScope.HyperV);
                    await Task.WhenAll(metadata, enumeration, targets);
                    var vmResp = await targets;
                    if (!vmResp.Success) return ApiResponse<PcieHostInfo>.Fail(vmResp.Error, vmResp.Code, vmResp.ErrorSource, vmResp.Exception, vmResp.ErrorKind);
                    foreach (var vm in vmResp.Data ?? [])
                        if (Guid.TryParse(vm.Id, out var id) && id != Guid.Empty)
                            vmTargets.Add(PcieAssignmentTarget.ForVirtualMachine(id, vm.Name));

                    // WMI 替换 Get-VMAssignableDevice：
                    // Msvm_ComputerSystem → Msvm_VirtualSystemSettingData(Realized) → Msvm_PciExpressSettingData → HostResource
                    var assignments = new ApiResponse<List<string>>[vmTargets.Count];
                    await Parallel.ForEachAsync(Enumerable.Range(0, vmTargets.Count),
                        new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (index, _) =>
                        {
                            assignments[index] = await ReadAssignedIdsAsync(vmTargets[index].VirtualMachineId!.Value, requireCompleteAssignments);
                        });
                    for (int i = 0; i < assignments.Length; i++)
                    {
                        var result = assignments[i];
                        if (!result.HasData)
                            return ApiResponse<PcieHostInfo>.Fail(result.Error, result.Code, result.ErrorSource, result.Exception, result.ErrorKind);
                        string target = ToInternalStatus(vmTargets[i]);
                        foreach (var id in result.Data)
                        {
                            if (requireCompleteAssignments && vmDeviceAssignments.TryGetValue(id, out var owner)
                                && !owner.Equals(target, StringComparison.OrdinalIgnoreCase))
                                return ApiResponse<PcieHostInfo>.Fail(SR.Pcie_DeviceOwnedByMultipleVms, kind: ApiErrorKind.AmbiguousTarget);
                            vmDeviceAssignments[id] = target;
                        }
                    }

                    // ── 2. 枚举所有 PCI 设备（Win32Api，替换 Get-PnpDevice）──────────
                    var iovUnsupportedTask = IsHostIovUnsupportedAsync();
                    var allPciDevices = await enumeration;
                    bool hostIovUnsupported = await iovUnsupportedTask;
                    bool pcipDriverMissing = IsPcipDriverMissing();
                    var childrenByParent = allPciDevices
                        .Where(d => !string.IsNullOrWhiteSpace(d.ParentInstanceId))
                        .GroupBy(d => d.ParentInstanceId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(
                            g => g.Key,
                            g => g.ToList(),
                            StringComparer.OrdinalIgnoreCase);
                    var devicesById = allPciDevices
                        .Where(d => !string.IsNullOrWhiteSpace(d.InstanceId))
                        .GroupBy(d => d.InstanceId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(
                            g => g.Key,
                            g => g.OrderByDescending(d => d.IsPresent).First(),
                            StringComparer.OrdinalIgnoreCase);

                    // ── 3. 按设备身份合并 PCI/PCIP 节点并判定当前归属 ──
                    // Service 是功能驱动名，不是设备存在性或 DDA 可用性的依据；未装驱动时合法为空。
                    // PnP 在位状态判定宿主设备，WMI 判定 VM 归属，在位 PCIP 判定“已卸除”。
                    foreach (var entry in ResolvePciListEntries(allPciDevices, vmDeviceAssignments))
                    {
                        PciDeviceInfo pciDev = entry.Metadata;
                        string vendor = pciInfoProvider.GetVendorFromInstanceId(
                            pciDev.InstanceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase)
                                ? pciDev.InstanceId
                                : entry.InstanceId,
                            pciDev.Manufacturer);
                        string classType = pciDev.Class;
                        IReadOnlyList<PcieIncludedDevice> includedDevices = ResolveIncludedDevices(
                            pciDev.InstanceId,
                            classType,
                            childrenByParent);
                        IReadOnlyList<PcieHardwareRestriction> hardwareRestrictions = ResolveHardwareRestrictions(
                            pciDev.InstanceId,
                            devicesById,
                            isOnHost: string.Equals(entry.Status, HostKey, StringComparison.OrdinalIgnoreCase),
                            hostIovUnsupported: hostIovUnsupported,
                            pcipDriverMissing: pcipDriverMissing);

                        deviceList.Add(new PcieDeviceInfo
                        {
                            FriendlyName = string.IsNullOrWhiteSpace(pciDev.FriendlyName)
                                ? entry.InstanceId
                                : pciDev.FriendlyName,
                            Assignment = vmTargets.FirstOrDefault(target => ToInternalStatus(target) == entry.Status)
                                ?? FromInternalStatus(entry.Status),
                            ClassType = classType,
                            DisplayClassType = classType,
                            IncludedDevices = includedDevices,
                            InstanceId = entry.InstanceId,
                            Path = entry.Path,
                            Vendor = vendor,
                            HardwareRestrictions = hardwareRestrictions,
                            OnPostPath = pciDev.OnPostPath == true
                        });
                    }

                    // 按类型排序
                    deviceList.Sort((a, b) =>
                    {
                        static int GetOrder(PcieDeviceInfo d)
                        {
                            string cls = d.ClassType ?? "";
                            string name = d.FriendlyName ?? "";
                            if (cls.Equals("Display", StringComparison.OrdinalIgnoreCase) ||
                                name.Contains("GPU", StringComparison.OrdinalIgnoreCase) ||
                                name.Contains("显卡", StringComparison.OrdinalIgnoreCase) ||
                                name.Contains("Graphics", StringComparison.OrdinalIgnoreCase))
                                return 0;
                            // NPU/AI 加速器：紧随显卡置于顶部，但不抢显卡的最前位（当前能直通、尚不可用）
                            if (cls.Equals("ComputeAccelerator", StringComparison.OrdinalIgnoreCase))
                                return 1;
                            if (name.Contains("Audio", StringComparison.OrdinalIgnoreCase) ||
                                name.Contains("声音", StringComparison.OrdinalIgnoreCase) ||
                                cls.Equals("Media", StringComparison.OrdinalIgnoreCase) ||
                                cls.Equals("Sound", StringComparison.OrdinalIgnoreCase))
                                return 2;
                            if (cls.Equals("Net", StringComparison.OrdinalIgnoreCase) ||
                                cls.Equals("NetClient", StringComparison.OrdinalIgnoreCase))
                                return 3;
                            if (cls.Equals("USB", StringComparison.OrdinalIgnoreCase))
                                return 4;
                            if (cls.Equals("SCSIAdapter", StringComparison.OrdinalIgnoreCase) ||
                                cls.Equals("HDC", StringComparison.OrdinalIgnoreCase) ||
                                cls.Equals("DiskDrive", StringComparison.OrdinalIgnoreCase))
                                return 5;
                            return 6;
                        }
                        return GetOrder(a).CompareTo(GetOrder(b));
                    });
                    return ApiResponse<PcieHostInfo>.Ok(new(deviceList.AsReadOnly(), vmTargets.AsReadOnly()));
                }
                catch (Exception ex)
                {
                    return ApiResponse<PcieHostInfo>.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
                }
            });
        }

        /// <summary>
        /// 按设备实例身份合并 PCI（宿主设备）与 PCIP（Hyper-V 可分配设备）。
        /// PureId 是状态判断的身份；LocationPath 仅作为 DDA 操作参数，不能用于把换卡后的历史节点
        /// 与当前设备合并。非在位且没有 VM 分配记录的节点只是 PnP 历史记录，不生成列表项。
        /// </summary>
        private static List<PciListEntry> ResolvePciListEntries(
            IReadOnlyList<PciDeviceInfo> allDevices,
            IReadOnlyDictionary<string, string> vmDeviceAssignments)
        {
            static bool IsPci(PciDeviceInfo d) =>
                d.InstanceId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase);

            static bool IsPcip(PciDeviceInfo d) =>
                d.InstanceId.StartsWith("PCIP\\", StringComparison.OrdinalIgnoreCase);

            static int MetadataScore(PciDeviceInfo d)
            {
                int score = 0;
                if (!string.IsNullOrWhiteSpace(d.FriendlyName)) score += 8;
                if (!string.IsNullOrWhiteSpace(d.Class)) score += 4;
                if (!string.IsNullOrWhiteSpace(d.Manufacturer)) score += 2;
                if (!string.IsNullOrWhiteSpace(d.Service)
                    && !string.Equals(d.Service, "pcip", StringComparison.OrdinalIgnoreCase)) score++;
                return score;
            }

            static string? GetPciRootPath(PciDeviceInfo? d) =>
                d?.LocationPaths.FirstOrDefault(p =>
                    p.StartsWith("PCIROOT", StringComparison.OrdinalIgnoreCase));

            static string GetPciOperationInstanceId(string pureId, IEnumerable<PciDeviceInfo> devices)
            {
                // 优先使用系统实际记录的 PCI InstanceId，避免从非标准 ID 猜测。
                string? recordedPciId = devices
                    .Where(IsPci)
                    .OrderByDescending(d => d.IsPresent)
                    .ThenByDescending(MetadataScore)
                    .Select(d => d.InstanceId)
                    .FirstOrDefault();
                if (!string.IsNullOrWhiteSpace(recordedPciId)) return recordedPciId;

                // 标准 PCI/PCIP ID 的 PureId 从“\VEN_”开始；PCIP 仅有当前节点时需要还原
                // DismountSettingData/PNP Enable 使用的 PCI 前缀。
                if (pureId.StartsWith("\\", StringComparison.Ordinal))
                    return "PCI" + pureId;
                if (pureId.StartsWith("PCIP\\", StringComparison.OrdinalIgnoreCase))
                    return "PCI\\" + pureId[5..];
                if (pureId.StartsWith("PCI\\", StringComparison.OrdinalIgnoreCase))
                    return pureId;
                return string.Empty;
            }

            var deviceGroups = allDevices
                .Where(d => IsPcip(d)
                    || (IsPci(d) && !IsPciBridgeOrPort(d)))
                .Select(d => (Device: d, PureId: GetPureId(d.InstanceId)))
                .Where(x => !string.IsNullOrWhiteSpace(x.PureId))
                .GroupBy(x => x.PureId, StringComparer.OrdinalIgnoreCase);

            var entries = new List<PciListEntry>();
            foreach (var deviceGroup in deviceGroups)
            {
                string pureId = deviceGroup.Key;
                var devices = deviceGroup.Select(x => x.Device).ToList();

                var presentPci = devices
                    .Where(d => IsPci(d) && d.IsPresent)
                    .OrderByDescending(MetadataScore)
                    .FirstOrDefault();

                var presentPcip = devices
                    .Where(d => IsPcip(d) && d.IsPresent)
                    .OrderByDescending(MetadataScore)
                    .FirstOrDefault();

                vmDeviceAssignments.TryGetValue(pureId, out string? assignedVm);

                // 状态机只有三种可见状态；其余节点都是历史记录：
                // WMI 有精确身份的分配记录 → VM
                // 当前 PCI 在位                 → 主机
                // 当前 PCIP 在位                → 已卸除
                // 均不满足                      → 拔除/换卡后的历史节点，隐藏
                string status;
                if (!string.IsNullOrEmpty(assignedVm))
                    status = assignedVm;
                else if (presentPci != null)
                    status = HostKey;
                else if (presentPcip != null)
                    status = DismountedKey;
                else
                    continue;

                // 路径只取当前节点；VM 分配状态下当前节点可能已转为 phantom，才允许使用同身份的
                // 历史 PCI/PCIP 路径。没有 PCIROOT 路径的设备不能执行 DDA，不展示不可操作的行。
                string? path = GetPciRootPath(presentPci)
                    ?? GetPciRootPath(presentPcip)
                    ?? (!string.IsNullOrEmpty(assignedVm)
                        ? devices.Select(GetPciRootPath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p))
                        : null);
                if (string.IsNullOrWhiteSpace(path)) continue;

                PciDeviceInfo metadata = presentPci
                    ?? devices.Where(IsPci).OrderByDescending(MetadataScore).FirstOrDefault()
                    ?? presentPcip
                    ?? devices.OrderByDescending(MetadataScore).First();

                string operationInstanceId = GetPciOperationInstanceId(pureId, devices);
                if (string.IsNullOrWhiteSpace(operationInstanceId)) continue;

                entries.Add(new PciListEntry(
                    metadata,
                    operationInstanceId,
                    path,
                    status));
            }

            return entries;
        }

        private const int MaxIncludedTraversalDepth = 8;
        private const int MaxHardwareGateParentDepth = 32;
        private const int MaxIncludedActiveNodes = 256;
        private const int MaxIncludedScannedNodes = 4096;

        /// <summary>
        /// 判定 PCI 节点是否为总线桥、根端口或交换机端口（规则 3：HeaderType != 0，不可直通，直接过滤不入列表）。
        /// 依据 pciprop.h：DEVPKEY_PciDevice_DeviceType 0..5 为功能端点，6..14 为桥/端口类型；同时兼容未上报属性但绑定 pci 驱动的桥设备。
        /// </summary>
        internal static bool IsPciBridgeOrPort(PciDeviceInfo device) =>
            string.Equals(device.Service, "pci", StringComparison.OrdinalIgnoreCase)
            || device.PciDeviceType >= 6;

        /// <summary>
        /// 依据设备及其父链 PnP 属性判定不满足的 Hyper-V PCIe 直通硬性门禁。
        /// 规则 1：沿父链查找 PCI 根总线的 DEVPKEY_PciRootBus_NativePciExpressControl，对齐 vmms!VerifyNativePciExpressControl。
        /// </summary>
        internal static IReadOnlyList<PcieHardwareRestriction> ResolveHardwareRestrictions(
            string instanceId,
            IReadOnlyDictionary<string, PciDeviceInfo> devicesById,
            bool isOnHost = true,
            bool hostIovUnsupported = false,
            bool pcipDriverMissing = false)
        {
            if (string.IsNullOrWhiteSpace(instanceId)
                || !devicesById.TryGetValue(instanceId, out var device))
                return [];

            List<PcieHardwareRestriction>? restrictions = null;
            if (hostIovUnsupported)
                (restrictions ??= []).Add(PcieHardwareRestriction.HostIovUnsupported);
            if (pcipDriverMissing)
                (restrictions ??= []).Add(PcieHardwareRestriction.PcipDriverMissing);
            if (IsMissingNativePciExpressControl(device, devicesById))
                (restrictions ??= []).Add(PcieHardwareRestriction.NoNativePciExpressControl);
            if (device.RequiresReservedMemoryRegion == true)
                (restrictions ??= []).Add(PcieHardwareRestriction.RequiresReservedMemoryRegion);
            // 规则 4：非标准 PCIe 端点（DeviceType 0=Conventional / 1=PCI-X / 5=TreatedAsPci），对齐 vpcivsp/pcip 对显示类 BaseClass==3 的豁免。
            if (device.PciDeviceType is 0 or 1 or 5 && device.PciBaseClass != 3)
                (restrictions ??= []).Add(PcieHardwareRestriction.NotPciExpress);
            // 规则 5：声明了中断但仅支持传统 INTx（bit 0），不支持 MSI（bit 1）或 MSI-X（bit 2）。
            if (device.PciInterruptSupport is uint intMask && intMask != 0 && (intMask & 0x6u) == 0)
                (restrictions ??= []).Add(PcieHardwareRestriction.NoMessageSignaledInterrupt);
            if (isOnHost && device.IsDisableable == false)
                (restrictions ??= []).Add(PcieHardwareRestriction.NotDisableable);

            return restrictions is null ? [] : restrictions.AsReadOnly();
        }

        private static bool IsMissingNativePciExpressControl(
            PciDeviceInfo device,
            IReadOnlyDictionary<string, PciDeviceInfo> devicesById)
        {
            string? currentId = device.ParentInstanceId;
            if (string.IsNullOrWhiteSpace(currentId))
                return false;

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { device.InstanceId };
            for (int depth = 0; depth < MaxHardwareGateParentDepth && !string.IsNullOrWhiteSpace(currentId); depth++)
            {
                if (!visited.Add(currentId))
                    return false;
                if (!devicesById.TryGetValue(currentId, out var parent))
                    return false;
                if (parent.NativePciExpressControl is bool hasControl)
                    return !hasControl;
                if (string.IsNullOrWhiteSpace(parent.ParentInstanceId))
                    return true;
                currentId = parent.ParentInstanceId;
            }

            return false;
        }

        private static readonly HashSet<string> CompositeParentClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "System",
            "Multifunction",
            "MultiportSerial",
        };

        private static readonly HashSet<string> TraverseOnlyIncludedClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "System",
            "Multifunction",
        };

        private static readonly HashSet<string> EmitAndStopIncludedClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "SCSIAdapter",
            "HDC",
            "Bluetooth",
            "Display",
            "Ports",
        };

        private static readonly HashSet<string> StopIncludedDeviceClasses = new(StringComparer.OrdinalIgnoreCase)
        {
            "Firmware",
            "SoftwareDevice",
            "SoftwareComponent",
            "Extension",
            "Unknown",
            "Computer",
            "AudioEndpoint",
            "Monitor",
            "Volume",
            "VolumeSnapshot",
            "PrintQueue",
            "WSDPrintDevice",
            "WPD",
            "Battery",
            "Processor",
            "LegacyDriver",
            "NetService",
            "NetTrans",
            "DiskDrive",
            "CDROM",
            "TapeDrive",
            "MediumChanger",
            "FloppyDisk",
            "WCEUSBS",
        };

        private static readonly string[] StopIncludedInstancePrefixes =
        [
            @"PCI\",
            @"PCIP\",
            @"USB\ROOT_HUB",
            @"USB\VID_",
            @"USB4\",
            @"USBSTOR\",
            @"SWD\",
            @"BTHENUM\",
            @"BTHLE\",
            @"BTHLEDEVICE\",
            @"BTHHFENUM\",
            @"BTHMODEM\",
            @"SCSI\",
            @"STORAGE\",
            @"SD\",
            @"DISPLAY\",
            @"WPD\",
            @"SERENUM\",
            @"LPTENUM\",
            @"ACPI\",
            @"ISAPNP\",
            @"ROOT\",
            @"HTREE\",
        ];

        private enum IncludedNodeAction
        {
            Stop,
            TraverseOnly,
            Emit,
            EmitAndStop,
        }

        private static bool IsCompositeParent(
            string rootInstanceId,
            string parentClassType,
            IReadOnlyDictionary<string, List<PciDeviceInfo>> childrenByParent)
        {
            if (CompositeParentClasses.Contains(parentClassType?.Trim() ?? string.Empty))
                return true;

            if (!string.IsNullOrWhiteSpace(rootInstanceId)
                && childrenByParent.TryGetValue(rootInstanceId, out var directChildren))
            {
                foreach (var child in directChildren)
                {
                    if (child.IsPresent
                        && child.InstanceId.StartsWith(@"MF\", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }

            return false;
        }

        private static IncludedNodeAction ClassifyIncludedNode(PciDeviceInfo child, out string childClass)
        {
            childClass = string.Empty;
            if (!child.IsPresent || string.IsNullOrWhiteSpace(child.InstanceId))
                return IncludedNodeAction.Stop;

            foreach (var prefix in StopIncludedInstancePrefixes)
            {
                if (child.InstanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return IncludedNodeAction.Stop;
            }

            childClass = child.Class?.Trim() ?? string.Empty;
            if (childClass.Length == 0 || StopIncludedDeviceClasses.Contains(childClass))
                return IncludedNodeAction.Stop;

            if (TraverseOnlyIncludedClasses.Contains(childClass))
                return IncludedNodeAction.TraverseOnly;

            if (EmitAndStopIncludedClasses.Contains(childClass))
                return IncludedNodeAction.EmitAndStop;

            return IncludedNodeAction.Emit;
        }

        /// <summary>
        /// 为复合 PCIe 父节点提取宿主机当前在位观测到的主要非 PCI 硬件子设备。
        /// 仅穿过内部 System/Multifunction 节点，遇到下一级 PCI/PCIP、软件设备及 USB Hub 等外设边界即停止向下遍历。
        /// 按子设备完整 InstanceId 去重，保留同名多实例。设备卸除或分配给虚拟机后子设备离线时返回空列表。
        /// </summary>
        internal static IReadOnlyList<PcieIncludedDevice> ResolveIncludedDevices(
            string rootInstanceId,
            string parentClassType,
            IReadOnlyDictionary<string, List<PciDeviceInfo>> childrenByParent)
        {
            if (string.IsNullOrWhiteSpace(rootInstanceId)
                || !IsCompositeParent(rootInstanceId, parentClassType, childrenByParent))
                return [];

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                rootInstanceId
            };
            var pending = new Queue<(string ParentId, int Depth)>();
            pending.Enqueue((rootInstanceId, 0));

            int activeCount = 0;
            var items = new List<PcieIncludedDevice>();
            while (pending.Count > 0 && activeCount < MaxIncludedActiveNodes && visited.Count < MaxIncludedScannedNodes)
            {
                var (parentId, depth) = pending.Dequeue();
                if (depth >= MaxIncludedTraversalDepth) continue;
                if (!childrenByParent.TryGetValue(parentId, out var children)) continue;

                foreach (var child in children)
                {
                    if (activeCount >= MaxIncludedActiveNodes || visited.Count >= MaxIncludedScannedNodes) break;
                    if (string.IsNullOrWhiteSpace(child.InstanceId) || !visited.Add(child.InstanceId)) continue;

                    var action = ClassifyIncludedNode(child, out string childClass);
                    if (action == IncludedNodeAction.Stop) continue;

                    activeCount++;
                    if (action is IncludedNodeAction.Emit or IncludedNodeAction.EmitAndStop)
                    {
                        string name = ResolveIncludedDeviceName(child, childClass);
                        if (name.Length > 0)
                            items.Add(new PcieIncludedDevice { Name = name, ClassType = childClass });
                    }

                    if (action is IncludedNodeAction.TraverseOnly or IncludedNodeAction.Emit)
                        pending.Enqueue((child.InstanceId, depth + 1));
                }
            }

            items.Sort((a, b) =>
            {
                int order = GetIncludedClassOrder(a.ClassType).CompareTo(GetIncludedClassOrder(b.ClassType));
                if (order != 0) return order;
                int clsOrder = StringComparer.OrdinalIgnoreCase.Compare(a.ClassType, b.ClassType);
                if (clsOrder != 0) return clsOrder;
                return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            });
            return items.Count == 0 ? [] : items.AsReadOnly();
        }

        private static string ResolveIncludedDeviceName(PciDeviceInfo child, string childClass)
        {
            if (!string.IsNullOrWhiteSpace(child.FriendlyName)) return child.FriendlyName.Trim();
            if (!string.IsNullOrWhiteSpace(child.SystemName)) return child.SystemName.Trim();
            if (!string.IsNullOrWhiteSpace(child.BusReportedDescription)) return child.BusReportedDescription.Trim();
            return childClass;
        }

        private static int GetIncludedClassOrder(string classType) => classType.ToUpperInvariant() switch
        {
            "DISPLAY" => 0,
            "COMPUTEACCELERATOR" => 1,
            "NET" or "NETCLIENT" => 2,
            "MODEM" => 3,
            "BLUETOOTH" => 4,
            "MEDIA" or "SOUND" => 5,
            "SCSIADAPTER" or "HDC" => 6,
            "CAMERA" or "IMAGE" => 7,
            "USB" or "USBDEVICE" => 8,
            "PORTS" or "MULTIPORTSERIAL" => 9,
            "HIDCLASS" or "KEYBOARD" or "MOUSE" => 10,
            "SENSOR" => 11,
            "SECURITYDEVICES" => 12,
            "SMARTCARDREADER" => 13,
            _ => 20,
        };


        /// <summary>按当前归属和稳定目标执行 PCIe 设备卸除、分配或归还。</summary>
        /// <param name="target">目标宿主或带非空 GUID 的虚拟机；不能使用 Unassigned。</param>
        /// <param name="current">查询得到的设备归属；执行时重新核对，已经变化则返回 Conflict。</param>
        /// <param name="instanceId">设备的完整 PnP InstanceId，应与 path 来自同一设备查询结果。</param>
        /// <param name="path">同一设备的 DDA LocationPath；不得与另一设备的 InstanceId 拼接。</param>
        /// <param name="progress">可选的人类可读进度接收器。</param>
        /// <returns>步骤执行结果，失败可能发生在部分步骤已完成后；应刷新设备实际归属。</returns>
        /// <remarks>
        /// <para>分配给 VM 时将宿主关机动作设为 TurnOff；GuestControlledCacheTypes 关闭时，先强制关闭 VM 再启用该设置。已完成的 VM 配置和电源变化会保留。卸除宿主设备时，RequireAcsSupport 与 RequireDeviceMitigations 均为 false。</para>
        /// <para>同一控制器及关联盘的操作跨 Core 进程排队。联机数据盘须先脱机。失败且原归属或目标为宿主时，尝试归还宿主并恢复同一磁盘的原联机、只读状态，覆盖期间的外部修改。OutcomeUnknown 时先核实，恢复失败为 CleanupRequired。归还后的设备归属通过重新查询确认。</para>
        /// </remarks>
        public static Task<ApiResponse> ExecutePCIeOperationAsync(PcieAssignmentTarget target,
            PcieAssignmentTarget current, string instanceId, string path, IProgress<string>? progress = null)
        {
            string targetKey = GetAssignmentTargetKey(target);
            ArgumentNullException.ThrowIfNull(current);
            return ExecutePCIeOperationAsync(targetKey, ToInternalStatus(current), instanceId, path, progress);
        }

        internal static ApiResponse ValidateAssignmentKeys(string targetKey, string currentKey)
        {
            static bool IsVm(string key) => Guid.TryParse(key, out var id) && id != Guid.Empty;
            if (targetKey != HostKey && !IsVm(targetKey))
                return ApiResponse.Fail(SR.Pcie_TargetMustBeHostOrVmGuid, kind: ApiErrorKind.InvalidArgument);
            if (currentKey != HostKey && currentKey != DismountedKey && !IsVm(currentKey))
                return ApiResponse.Fail(SR.Pcie_OwnerVmGuidInvalid, kind: ApiErrorKind.InvalidArgument);
            return ApiResponse.Ok();
        }

        internal static Task<ApiResponse> ExecutePCIeOperationAsync(string targetKey, string currentKey,
            string instanceId, string path, IProgress<string>? progress = null)
            => ExecuteCoordinatedAsync(targetKey, currentKey, instanceId, path, null, false, progress);

        internal static Task<ApiResponse> ExecuteStorageAssignmentAsync(string targetKey, string currentKey,
            string instanceId, string path, IReadOnlyList<ControllerDisk> expectedDisks, bool offlineApproved)
            => ExecuteCoordinatedAsync(targetKey, currentKey, instanceId, path, expectedDisks, offlineApproved);

        private static async Task<ApiResponse> ExecuteCoordinatedAsync(string targetKey, string currentKey,
            string instanceId, string path, IReadOnlyList<ControllerDisk>? expectedDisks,
            bool offlineApproved, IProgress<string>? progress = null)
        {
            targetKey = NormalizeAssignmentTarget(targetKey);
            currentKey = NormalizeAssignmentStatus(currentKey);
            var valid = ValidateAssignmentKeys(targetKey, currentKey);
            if (!valid.Success) return valid;
            if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(path))
                return ApiResponse.Fail(SR.Pcie_DevicePnpIdAndLocationRequired, kind: ApiErrorKind.InvalidArgument);
            bool transferRequired = !string.Equals(targetKey, currentKey, StringComparison.OrdinalIgnoreCase);
            return await PcieControllerDiskOperation.ExecuteAsync(instanceId, expectedDisks, offlineApproved,
                currentKey == HostKey && targetKey != HostKey,
                () => RunVmTransferAsync(targetKey, currentKey,
                    () => ExecutePCIeOperationCoreAsync(targetKey, currentKey, instanceId, path, progress)),
                ControllerDiskBackend, () => ValidateAssignmentAsync(currentKey, instanceId, path),
                transferRequired);
        }

        internal static Task<ApiResponse> RunVmTransferAsync(string targetKey, string currentKey, Func<Task<ApiResponse>> transfer)
        {
            var vmLockKeys = new[] { targetKey, currentKey }
                .Select(key => Guid.TryParse(key, out var id) ? id : Guid.Empty)
                .Where(id => id != Guid.Empty).Distinct().Select(VmSettingsWriteLock.Resource).ToArray();
            return vmLockKeys.Length == 0 ? transfer() : HostResourceLock.RunAsync(vmLockKeys, transfer);
        }

        private static async Task<ApiResponse> ValidateAssignmentAsync(string currentKey, string instanceId, string path)
        {
            var snapshot = await ReadPcieInfoAsync(true).ConfigureAwait(false);
            if (!snapshot.HasData)
                return ApiResponse.Fail(snapshot.Error, snapshot.Code, snapshot.ErrorSource,
                    snapshot.Exception, snapshot.Success ? ApiErrorKind.InvalidState : snapshot.ErrorKind);
            return ValidateAssignmentSnapshot(snapshot.Data!.Devices, currentKey, instanceId, path);
        }

        internal static ApiResponse ValidateAssignmentSnapshot(IEnumerable<PcieDeviceInfo> devices,
            string currentKey, string instanceId, string path)
        {
            var entries = devices.ToArray();
            var matches = entries.Where(device =>
                string.Equals(device.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1)
                return ApiResponse.Fail(SR.Pcie_DeviceMissingOrNotUnique,
                    kind: matches.Length == 0 ? ApiErrorKind.NotFound : ApiErrorKind.AmbiguousTarget);
            var match = matches[0];
            if (!string.Equals(match.Path, path, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(ToInternalStatus(match.Assignment), currentKey, StringComparison.OrdinalIgnoreCase)
                || entries.Count(device => string.Equals(device.Path, path, StringComparison.OrdinalIgnoreCase)) != 1)
                return ApiResponse.Fail(SR.Pcie_DeviceLocationOrOwnerChanged, kind: ApiErrorKind.Conflict);
            return ApiResponse.Ok();
        }

        private static readonly PcieControllerDiskBackend ControllerDiskBackend = new(
            GetControllerDisksAsync, HostDiskService.SetDiskOfflineStatusCoreAsync, HostDiskService.RestoreDiskCoreAsync);

        internal static Task<ApiResponse> OnlineReturnedControllerDiskAsync(string instanceId, ControllerDisk disk)
            => PcieControllerDiskOperation.OnlineAsync(instanceId, disk, ControllerDiskBackend);

        private static async Task<ApiResponse> ExecutePCIeOperationCoreAsync(string targetKey, string currentKey,
            string instanceId, string path, IProgress<string>? progress)
        {
            HostResourceLock.AssertHeld(PcieControllerDiskOperation.Resource(instanceId));
            targetKey = NormalizeAssignmentTarget(targetKey);
            currentKey = NormalizeAssignmentStatus(currentKey);
            var valid = ValidateAssignmentKeys(targetKey, currentKey);
            if (!valid.Success) return valid;
            if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(path))
                return ApiResponse.Fail(SR.Pcie_DevicePnpIdAndLocationRequired, kind: ApiErrorKind.InvalidArgument);
            bool deviceOperationStarted = false;
            try
            {
                var identity = await ValidateAssignmentAsync(currentKey, instanceId, path).ConfigureAwait(false);
                if (!identity.Success) return identity;
                string deviceName = await ResolveDeviceDisplayNameAsync(instanceId).ConfigureAwait(false);
                foreach (string key in new[] { targetKey, currentKey }.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!Guid.TryParse(key, out var vmId)) continue;
                    var vm = await WmiApi.QueryFirstAsync(
                        $"SELECT Name FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}", obj => obj["Name"]?.ToString());
                    if (!vm.Success) return ApiResponse.Fail(vm.Error, vm.Code, vm.ErrorSource, vm.Exception, vm.ErrorKind);
                    if (!vm.HasData) return ApiResponse.Fail(SR.Pcie_AssignmentVmNotFound, kind: ApiErrorKind.NotFound);
                }
                if (string.Equals(targetKey, currentKey, StringComparison.OrdinalIgnoreCase)) return ApiResponse.Ok();
                var operations = PCIeCommands(targetKey, instanceId, path, currentKey);
                // 仅当操作含必须关机才能修改的静态设置（如 SetGuestCache）时强制关闭目标 VM。
                if (operations.Any(op => op.RequiresVmOff) && Guid.TryParse(targetKey, out var targetId))
                {
                    progress?.Report(Properties.Resources.Msg_PCIe_ShuttingDownVm);
                    var stopped = await VmPowerService.EnsureStoppedForDeviceChangeAsync(targetId);
                    if (!stopped.Success) return stopped;
                }
                foreach (var operation in operations)
                {
                    progress?.Report(operation.Message);
                    if (operation.TouchesDeviceState) deviceOperationStarted = true;
                    var outcome = await ExecuteOperationAsync(operation, instanceId);
                    if (!outcome.Success)
                    {
                        if (outcome.ErrorKind == ApiErrorKind.OutcomeUnknown) return outcome;
                        if (IsBusyDisableFailure(operation, outcome))
                        {
                            string busyMsg = string.Format(Properties.Resources.PCIePage_Error_DeviceBusy, deviceName);
                            outcome = ApiResponse.Fail(busyMsg, outcome.Code, outcome.ErrorSource, outcome.Exception, outcome.ErrorKind);
                        }
                        if (!deviceOperationStarted) return outcome;
                        var rollback = await RollbackToHostDetailedAsync(targetKey, currentKey, instanceId, path).ConfigureAwait(false);
                        return FormatRollbackFailure(deviceName, targetKey, currentKey, outcome, rollback);
                    }
                }
                return ApiResponse.Ok();
            }
            catch (CoreOperationException ex) when (ex.Result.ErrorKind == ApiErrorKind.OutcomeUnknown)
            {
                return ex.Result;
            }
            catch (Exception ex)
            {
                if (deviceOperationStarted)
                {
                    try
                    {
                        string deviceName = await ResolveDeviceDisplayNameAsync(instanceId).ConfigureAwait(false);
                        var failure = ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
                        var rollback = await RollbackToHostDetailedAsync(targetKey, currentKey, instanceId, path).ConfigureAwait(false);
                        return FormatRollbackFailure(deviceName, targetKey, currentKey, failure, rollback);
                    }
                    catch (Exception cleanup)
                    {
                        return ApiResponse.Fail(SR.Pcie_ErrorWithDeviceRestoreFailed(ex.Message,cleanup.Message),
                            exception: new AggregateException(ex, cleanup), kind: ApiErrorKind.CleanupRequired);
                    }
                }
                return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
            }
        }

        private static async Task<string> ResolveDeviceDisplayNameAsync(string instanceId)
        {
            try
            {
                var snapshot = await ReadPcieInfoAsync(false).ConfigureAwait(false);
                var match = snapshot.Data?.Devices.FirstOrDefault(d =>
                    string.Equals(d.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(match?.FriendlyName))
                    return match.FriendlyName;
            }
            catch { }
            return instanceId;
        }

        private static bool IsBusyDisableFailure(PCIeOperation operation, ApiResponse outcome)
        {
            if (operation.Type == PCIeOpType.PnpDisable
                && outcome.ErrorSource == ApiErrorSource.Win32
                && outcome.Code is NativeMethods.CR_REMOVE_VETOED or NativeMethods.CR_NEED_RESTART)
            {
                return true;
            }
            string err = outcome.Error ?? string.Empty;
            return operation.Type == PCIeOpType.Wmi
                && (err.Contains("0xC0000184", StringComparison.OrdinalIgnoreCase)
                    || err.Contains("禁用设备后", StringComparison.Ordinal)
                    || err.Contains("must be disabled", StringComparison.OrdinalIgnoreCase));
        }

        internal readonly record struct RollbackResult(bool Attempted, bool Restored, bool ReturnedToHost, ApiResponse Response);

        internal static ApiResponse FormatRollbackFailure(
            string deviceName,
            string targetKey,
            string currentKey,
            ApiResponse originalFailure,
            RollbackResult rollback)
        {
            if (!rollback.Attempted)
                return originalFailure;

            bool isHostToVm = currentKey == HostKey && targetKey != HostKey;
            string reason = (originalFailure.Error ?? string.Empty).Trim();
            if (!isHostToVm)
            {
                return rollback.Restored
                    ? originalFailure
                    : ApiResponse.Fail(
                        reason + SR.Pcie_DeviceRestoreFailedPrefix + rollback.Response.Error,
                        rollback.Response.Code,
                        rollback.Response.ErrorSource,
                        rollback.Response.Exception ?? originalFailure.Exception,
                        rollback.Response.ErrorKind == ApiErrorKind.OutcomeUnknown
                            ? ApiErrorKind.OutcomeUnknown
                            : ApiErrorKind.CleanupRequired);
            }

            // 已是面向用户的“正被占用”完整提示且已恢复时，直接返回避免重复套壳。
            if (rollback.Restored && reason.StartsWith(deviceName, StringComparison.OrdinalIgnoreCase))
                return ApiResponse.Fail(reason, originalFailure.Code, originalFailure.ErrorSource, originalFailure.Exception, originalFailure.ErrorKind);

            string cleanReason = reason.TrimEnd('。', '.');
            if (rollback.Restored)
            {
                string msg = string.Format(Properties.Resources.PCIePage_Error_FailedRestoredToHost, deviceName, cleanReason);
                return ApiResponse.Fail(msg, originalFailure.Code, originalFailure.ErrorSource, originalFailure.Exception, originalFailure.ErrorKind);
            }

            string failedMsg = rollback.ReturnedToHost
                ? string.Format(Properties.Resources.PCIePage_Error_FailedEnableAfterReturn, deviceName, cleanReason)
                : string.Format(Properties.Resources.PCIePage_Error_FailedReturnToHost, deviceName, cleanReason);

            return ApiResponse.Fail(
                failedMsg,
                rollback.Response.Code,
                rollback.Response.ErrorSource,
                rollback.Response.Exception ?? originalFailure.Exception,
                rollback.Response.ErrorKind == ApiErrorKind.OutcomeUnknown
                    ? ApiErrorKind.OutcomeUnknown
                    : ApiErrorKind.CleanupRequired);
        }

        // 失败回滚：仅当操作前设备在主机（主机→VM，即 currentVmName==HostKey），或目标就是主机（→主机方向）时，
        // 把设备恢复回主机。若设备已在宿主 PCI 枚举下（例如 PnpDisable 后 Dismount 失败、或 vmms 已自行回滚 VmProxy），
        // 直接重新启用，避免无条件调用 MountAssignableDevice 报“未卸除”而跳过启用、把设备卡死在 Code 22。
        // 若设备仍处于已卸除态（或无法确认卸除态），必须先确认 Mount 成功再启用；挂回失败或结果不明必须报告。
        // VM→VM、卸除→VM 原始态非主机，保持“已卸除”（可手动再分配恢复），不强行拉回。
        private static Task<RollbackResult> RollbackToHostDetailedAsync(string targetVmName, string currentVmName, string instanceId, string path) =>
            RollbackToHostDetailedAsync(
                targetVmName,
                currentVmName,
                () => IsDeviceDismountedAsync(path),
                () => WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_AssignableDeviceService",
                    "MountAssignableDevice",
                    p => p["DeviceLocationPath"] = path,
                    WmiScope.HyperV),
                () => Win32Api.EnablePnpDevice(instanceId));

        internal static async Task<RollbackResult> RollbackToHostDetailedAsync(
            string targetVmName,
            string currentVmName,
            Func<Task<ApiResponse<bool>>> isDismountedAsync,
            Func<Task<ApiResponse>> mountAsync,
            Func<ApiResponse> enableAsync)
        {
            if (currentVmName != HostKey && targetVmName != HostKey)
                return new(false, true, false, ApiResponse.Ok());
            var dismounted = await isDismountedAsync().ConfigureAwait(false);
            if (dismounted.Success && !dismounted.Data)
            {
                var enabled = enableAsync();
                return new(true, enabled.Success, true, enabled);
            }
            var mounted = await mountAsync().ConfigureAwait(false);
            if (!mounted.Success)
                return new(true, false, false, mounted);
            var reenabled = enableAsync();
            return new(true, reenabled.Success, true, reenabled);
        }

        internal static async Task<ApiResponse> RollbackToHostIfNeededAsync(
            string targetVmName,
            string currentVmName,
            Func<Task<ApiResponse<bool>>> isDismountedAsync,
            Func<Task<ApiResponse>> mountAsync,
            Func<ApiResponse> enableAsync) =>
            (await RollbackToHostDetailedAsync(targetVmName, currentVmName, isDismountedAsync, mountAsync, enableAsync).ConfigureAwait(false)).Response;

        private static async Task<ApiResponse<bool>> IsDeviceDismountedAsync(string path)
        {
            string escapedPath = WmiApi.Escape(path);
            var resp = await WmiApi.QueryAsync(
                $"SELECT LocationPath FROM Msvm_PciExpress WHERE LocationPath='{escapedPath}'",
                obj => obj["LocationPath"]?.ToString() ?? string.Empty,
                WmiScope.HyperV).ConfigureAwait(false);
            if (!resp.Success)
                return ApiResponse<bool>.Fail(resp.Error, resp.Code, resp.ErrorSource, resp.Exception, resp.ErrorKind);
            return ApiResponse<bool>.Ok((resp.Data?.Count ?? 0) > 0);
        }

        internal static bool IsPcipLoadFailure(ApiResponse response)
        {
            if (response.Success) return false;
            string err = response.Error ?? string.Empty;
            return err.Contains("pcip.sys", StringComparison.OrdinalIgnoreCase)
                || err.Contains("virtualization driver", StringComparison.OrdinalIgnoreCase)
                || err.Contains("虚拟化驱动程序", StringComparison.Ordinal);
        }

        internal static async Task<ApiResponse> DismountAssignableDeviceWithPcipRecoveryAsync(
            string devInstanceId,
            Func<Task<ApiResponse>> dismountAsync,
            Func<int> cleanupStalePcipNodes,
            Func<string?> readVmmsReason)
        {
            var first = await dismountAsync().ConfigureAwait(false);
            if (first.Success || !IsPcipLoadFailure(first))
                return first;

            int cleaned = 0;
            try { cleaned = cleanupStalePcipNodes(); }
            catch { }

            var finalResult = first;
            if (cleaned > 0)
            {
                var retried = await dismountAsync().ConfigureAwait(false);
                if (retried.Success) return retried;
                finalResult = retried;
                if (!IsPcipLoadFailure(retried)) return retried;
            }

            string? vmmsReason = null;
            try { vmmsReason = readVmmsReason(); }
            catch { }

            string message = !string.IsNullOrWhiteSpace(vmmsReason)
                ? string.Format(Properties.Resources.PCIePage_Error_PcipLoadFailedWithReason, vmmsReason.Trim())
                : Properties.Resources.PCIePage_Error_PcipLoadFailedRestart;

            return ApiResponse.Fail(message, finalResult.Code, finalResult.ErrorSource, finalResult.Exception, finalResult.ErrorKind);
        }

        private static string? ReadRecentVmmsPcipErrorReason()
        {
            try
            {
                const string channel = "Microsoft-Windows-Hyper-V-VMMS-Admin";
                const string queryText = "*[System[(Level=2 or Level=3) and TimeCreated[timediff(@SystemTime) <= 15000]]]";
                var query = new EventLogQuery(channel, PathType.LogName, queryText) { ReverseDirection = true };
                using var reader = new EventLogReader(query);
                for (int i = 0; i < 6; i++)
                {
                    using var record = reader.ReadEvent();
                    if (record is null) break;
                    string? desc = record.FormatDescription();
                    if (string.IsNullOrWhiteSpace(desc)) continue;
                    string firstLine = desc.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)[0].Trim();
                    if (firstLine.Length > 0
                        && !firstLine.Contains("pcip.sys", StringComparison.OrdinalIgnoreCase)
                        && !firstLine.Contains("虚拟化驱动程序", StringComparison.Ordinal))
                    {
                        return firstLine.Length > 140 ? firstLine[..140] + "…" : firstLine;
                    }
                }
            }
            catch { }
            return null;
        }


        // ── PCIe 操作类型 ──────────────────────────────────────────────
        private enum PCIeOpType { Wmi, WmiSilent, PnpEnable, PnpDisable }

        private record PCIeOperation(
            string Message,
            PCIeOpType Type,
            Func<Task<ApiResponse>>? WmiAction = null,
            bool RequiresVmOff = false,
            bool TouchesDeviceState = true);

        private static async Task<ApiResponse> ExecuteOperationAsync(PCIeOperation operation, string instanceId)
        {
            switch (operation.Type)
            {
                case PCIeOpType.PnpEnable: return Win32Api.EnablePnpDevice(instanceId);
                case PCIeOpType.PnpDisable: return Win32Api.DisablePnpDevice(instanceId);
                case PCIeOpType.Wmi: return await operation.WmiAction!();
                case PCIeOpType.WmiSilent:
                    var result = await operation.WmiAction!();
                    // 兼容设备的已确认失败可以忽略；未结束的任务不能当成已完成再启用设备。
                    if (result.ErrorKind == ApiErrorKind.OutcomeUnknown) return result;
                    await Task.Delay(1000);
                    return ApiResponse.Ok();
                default: return ApiResponse.Fail(SR.Pcie_OperationTypeUnknown, kind: ApiErrorKind.InvalidArgument);
            }
        }

        internal static async Task<ApiResponse> AddPcieResourceKeepingGpuPartitionsAfterAsync(
            Func<Task<(ApiResponse Result, IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition> Detached)>> detachGpuPartitionsAsync,
            Func<Task<ApiResponse>> addPcieDeviceAsync,
            Func<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>, Task<ApiResponse>> reattachGpuPartitionsAsync)
        {
            var (detachResult, detached) = await detachGpuPartitionsAsync().ConfigureAwait(false);
            if (!detachResult.Success)
                return detachResult;

            ApiResponse addResult;
            try
            {
                addResult = await addPcieDeviceAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (detached.Count == 0)
                    return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);

                return await RollbackDetachedGpuPartitionsAsync(
                    ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed),
                    detached,
                    reattachGpuPartitionsAsync).ConfigureAwait(false);
            }

            if (detached.Count == 0)
                return addResult;

            if (addResult.Success)
            {
                var reattachResult = await reattachGpuPartitionsAsync(detached).ConfigureAwait(false);
                if (reattachResult.Success)
                    return ApiResponse.Ok();

                return ApiResponse.Fail(
                    reattachResult.Error,
                    reattachResult.Code,
                    reattachResult.ErrorSource,
                    reattachResult.Exception,
                    reattachResult.ErrorKind == ApiErrorKind.OutcomeUnknown
                        ? ApiErrorKind.OutcomeUnknown
                        : ApiErrorKind.CleanupRequired);
            }

            if (addResult.ErrorKind == ApiErrorKind.OutcomeUnknown)
                return addResult;

            return await RollbackDetachedGpuPartitionsAsync(addResult, detached, reattachGpuPartitionsAsync).ConfigureAwait(false);
        }

        private static async Task<ApiResponse> RollbackDetachedGpuPartitionsAsync(
            ApiResponse originalFailure,
            IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition> detached,
            Func<IReadOnlyList<VmGpuPartitionHotSwap.CapturedGpuPartition>, Task<ApiResponse>> reattachGpuPartitionsAsync)
        {
            try
            {
                var rollback = await reattachGpuPartitionsAsync(detached).ConfigureAwait(false);
                if (rollback.Success)
                    return originalFailure;

                return ApiResponse.Fail(
                    originalFailure.Error + SR.Pcie_DeviceRestoreFailedPrefix + rollback.Error,
                    rollback.Code,
                    rollback.ErrorSource,
                    rollback.Exception ?? originalFailure.Exception,
                    rollback.ErrorKind == ApiErrorKind.OutcomeUnknown
                        ? ApiErrorKind.OutcomeUnknown
                        : ApiErrorKind.CleanupRequired);
            }
            catch (Exception rollbackEx)
            {
                return ApiResponse.Fail(
                    originalFailure.Error + SR.Pcie_DeviceRestoreFailedPrefix + rollbackEx.Message,
                    exception: originalFailure.Exception is null
                        ? rollbackEx
                        : new AggregateException(originalFailure.Exception, rollbackEx),
                    kind: ApiErrorKind.CleanupRequired);
            }
        }

        private static List<PCIeOperation> PCIeCommands(string targetKey, string instanceId, string path, string currentKey)
        {
            var ops = new List<PCIeOperation>();

            // WmiSilent：某些设备不支持标准 Mount，已确认的失败沿用兼容处理；结果未知必须停止。
            PCIeOperation MountDeviceSilent(string locationPath) => new(
                Properties.Resources.Status_MountingDevice, PCIeOpType.WmiSilent,
                WmiAction: () => WmiApi.InvokeAsync(
                    "SELECT * FROM Msvm_AssignableDeviceService",
                    "MountAssignableDevice",
                    p => { p["DeviceLocationPath"] = locationPath; },
                    WmiScope.HyperV));

            PCIeOperation AddDevice(string devInstanceId, string locationPath, Guid vmId) => new(
                Properties.Resources.Status_MountingDevice, PCIeOpType.Wmi,
                WmiAction: async () =>
                {
                    string vmSettingPath;
                    string resourceXml;
                    {
                        var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);

                        // 拿 PciExpress Default 模板
                        using var templateSearcher = new System.Management.ManagementObjectSearcher(ms,
                            new System.Management.ObjectQuery(
                                "SELECT * FROM Msvm_PciExpressSettingData WHERE InstanceID LIKE '%Default%'"));
                        using var templateCol = templateSearcher.Get();
                        using var template = templateCol.Cast<System.Management.ManagementObject>().FirstOrDefault();
                        if (template is null) return ApiResponse.Fail("Cannot find PciExpress Default template");

                        // 刚 Dismount 完，可分配设备注册可能滞后，重试几次避免偶发查不到（取出 __PATH 字符串即可，不留 COM 对象）
                        string escapedLocationPath = WmiApi.Escape(locationPath);
                        string? pcipPath = null;
                        for (int attempt = 0; attempt < 5 && string.IsNullOrEmpty(pcipPath); attempt++)
                        {
                            if (attempt > 0) await Task.Delay(500);
                            using var pcipSearcher = new System.Management.ManagementObjectSearcher(ms,
                                new System.Management.ObjectQuery(
                                    $"SELECT * FROM Msvm_PciExpress WHERE LocationPath='{escapedLocationPath}'"));
                            using var pcipCol = pcipSearcher.Get();
                            using var pcipDevice = pcipCol.Cast<System.Management.ManagementObject>().FirstOrDefault();
                            pcipPath = pcipDevice?["__PATH"]?.ToString();
                        }
                        if (string.IsNullOrEmpty(pcipPath)) return ApiResponse.Fail($"Cannot find PciExpress device at: {locationPath}");

                        template["HostResource"] = new string[] { pcipPath };

                        // 拿 VM VirtualSystemSettingData 路径
                        using var vmSettingSearcher = new System.Management.ManagementObjectSearcher(ms,
                            new System.Management.ObjectQuery(
                                $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                        using var vmSettingCol = vmSettingSearcher.Get();
                        using var vmSetting = vmSettingCol.Cast<System.Management.ManagementObject>().FirstOrDefault();
                        if (vmSetting is null) return ApiResponse.Fail($"Cannot find VM setting: {vmId:D}");

                        vmSettingPath = vmSetting["__PATH"]?.ToString() ?? "";
                        resourceXml = template.GetText(System.Management.TextFormat.CimDtd20);
                    }

                    // 当目标 VM 已挂载 GPU-PV 时，先暂存摘除再于 DDA 之后原样挂回，保证 .vmcx 中 DDA 位于 GPU-PV 之前，
                    // 避免开机阶段 gpupvdev 先占住 vid.sys 分区互斥锁导致 DDA 报 0x80070032。
                    return await AddPcieResourceKeepingGpuPartitionsAfterAsync(
                        () => VmGpuPartitionHotSwap.DetachAllAsync(vmId),
                        () => WmiApi.InvokeAsync(
                            "SELECT * FROM Msvm_VirtualSystemManagementService",
                            "AddResourceSettings",
                            p =>
                            {
                                p["AffectedConfiguration"] = vmSettingPath;
                                p["ResourceSettings"] = new string[] { resourceXml };
                            },
                            WmiScope.HyperV),
                        detached => VmGpuPartitionHotSwap.ReattachAllAsync(vmId, detached)).ConfigureAwait(false);
                });

            PCIeOperation DismountDevice(string devInstanceId, string locationPath) => new(
                Properties.Resources.Dismountdevice, PCIeOpType.Wmi,
                WmiAction: () => DismountAssignableDeviceWithPcipRecoveryAsync(
                    devInstanceId,
                    () => WmiApi.InvokeAsync(
                        "SELECT * FROM Msvm_AssignableDeviceService",
                        "DismountAssignableDevice",
                        p => {
                            var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);
                            using var cls = new System.Management.ManagementClass(ms, new System.Management.ManagementPath("Msvm_AssignableDeviceDismountSettingData"), null);
                            using var inst = cls.CreateInstance();
                            inst["DeviceInstancePath"] = devInstanceId;
                            inst["DeviceLocationPath"] = locationPath;
                            inst["RequireAcsSupport"] = false;
                            inst["RequireDeviceMitigations"] = false;
                            p["DismountSettingData"] = inst.GetText(System.Management.TextFormat.CimDtd20);
                        },
                        WmiScope.HyperV),
                    () => Win32Api.CleanupDisconnectedPcipNodes(devInstanceId),
                    ReadRecentVmmsPcipErrorReason));

            PCIeOperation RemoveDevice(string devInstanceId, string locationPath, Guid vmId) => new(
                Properties.Resources.Dismountdevice, PCIeOpType.Wmi,
                WmiAction: async () =>
                {
                    var ms = WmiConnectionCache.GetManagementScope(WmiScope.HyperV, WmiContext.Local);

                    // 拿 VM 的 Realized VirtualSystemSettingData
                    using var vmSettingSearcher = new System.Management.ManagementObjectSearcher(ms,
                        new System.Management.ObjectQuery(
                            $"SELECT InstanceID FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}"));
                    using var vmSettingCol = vmSettingSearcher.Get();
                    using var vmSetting = vmSettingCol.Cast<System.Management.ManagementObject>().FirstOrDefault();
                    if (vmSetting is null) return ApiResponse.Fail($"Cannot find VM setting: {vmId:D}");

                    string settingId = vmSetting["InstanceID"]?.ToString() ?? "";
                    string escapedSettingId = WmiApi.Escape(settingId);

                    // 找到该 VM 下匹配 pureId 的 PciExpressSettingData
                    using var pciSettingSearcher = new System.Management.ManagementObjectSearcher(ms,
                        new System.Management.ObjectQuery(
                            $"SELECT * FROM Msvm_PciExpressSettingData WHERE InstanceID LIKE '{escapedSettingId}\\\\%'"));
                    using var pciSettingCol = pciSettingSearcher.Get();

                    string pureId = GetPureId(devInstanceId);
                    System.Management.ManagementObject? targetSetting = null;
                    foreach (System.Management.ManagementObject obj in pciSettingCol)
                    {
                        if (obj["HostResource"] is string[] hr && hr.Length > 0
                            && hr[0].Contains(pureId.Replace("\\", "\\\\"), StringComparison.OrdinalIgnoreCase))
                        {
                            targetSetting = obj;
                            break;
                        }
                        obj.Dispose();
                    }
                    if (targetSetting is null) return ApiResponse.Fail($"Cannot find PciExpress setting for location: {locationPath}");

                    using (targetSetting)
                    {
                        // RemoveResourceSettings
                        return await WmiApi.InvokeAsync(
                            "SELECT * FROM Msvm_VirtualSystemManagementService",
                            "RemoveResourceSettings",
                            p => p["ResourceSettings"] = new string[] { targetSetting["__PATH"]?.ToString() ?? "" },
                            WmiScope.HyperV);
                    }
                });

            // AutomaticShutdownAction 可在虚拟机运行时修改。
            PCIeOperation SetAutoStop(Guid vmId) => new(
                Properties.Resources.PCIeService_SetShutdownToTurnOff, PCIeOpType.Wmi,
                WmiAction: () => WmiApi.WithObjectAsync(
                    $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => obj["AutomaticShutdownAction"] = (ushort)2,
                    submitMethod: "ModifySystemSettings",
                    submitParamName: "SystemSettings",
                    wrapInArray: false,
                    scope: WmiScope.HyperV,
                    serviceWql: "SELECT * FROM Msvm_VirtualSystemManagementService"),
                TouchesDeviceState: false);

            // 此字段仅能在虚拟机关闭时修改。
            PCIeOperation SetGuestCache(Guid vmId) => new(
                Properties.Resources.Action_EnableCpuCacheControl, PCIeOpType.Wmi,
                WmiAction: () => WmiApi.WithObjectAsync(
                    $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}",
                    obj => obj["GuestControlledCacheTypes"] = true,
                    submitMethod: "ModifySystemSettings",
                    submitParamName: "SystemSettings",
                    wrapInArray: false,
                    scope: WmiScope.HyperV,
                    serviceWql: "SELECT * FROM Msvm_VirtualSystemManagementService"),
                RequiresVmOff: true,
                TouchesDeviceState: false);

            // 已启用 GuestControlledCacheTypes 时无需关机或重复设置。
            bool guestCacheAlreadySet = false;
            if (targetKey != HostKey)
            {
                var cacheResp = WmiApi.QueryAsync(
                    $"SELECT GuestControlledCacheTypes FROM Msvm_VirtualSystemSettingData " +
                    $"WHERE {VmIdentity.SettingsPredicate(Guid.Parse(targetKey))}",
                    obj => obj["GuestControlledCacheTypes"] is bool b && b,
                    WmiScope.HyperV).GetAwaiter().GetResult();
                if (!cacheResp.Success) throw new InvalidOperationException(cacheResp.Error);
                if (cacheResp.Data is not { Count: > 0 }) throw new InvalidOperationException(SR.Pcie_TargetVmConfigNotFound);
                guestCacheAlreadySet = cacheResp.Data.Any(x => x);
            }

            if (currentKey == DismountedKey && targetKey == HostKey)
            {
                // 已卸除 → 主机：Mount 静默处理，某些设备（核显/NPU）不支持标准 Mount 但实际可用
                ops.Add(MountDeviceSilent(path));
                ops.Add(new(Properties.Resources.Status_EnablingDevice, PCIeOpType.PnpEnable));
            }
            else if (currentKey == DismountedKey && targetKey != HostKey)
            {
                ops.Add(SetAutoStop(Guid.Parse(targetKey)));
                if (!guestCacheAlreadySet) ops.Add(SetGuestCache(Guid.Parse(targetKey)));
                ops.Add(AddDevice(instanceId, path, Guid.Parse(targetKey)));
            }
            else if (currentKey == HostKey)
            {
                ops.Add(SetAutoStop(Guid.Parse(targetKey)));
                if (!guestCacheAlreadySet) ops.Add(SetGuestCache(Guid.Parse(targetKey)));
                ops.Add(new(Properties.Resources.Disabledevice, PCIeOpType.PnpDisable));
                ops.Add(DismountDevice(instanceId, path));
                ops.Add(AddDevice(instanceId, path, Guid.Parse(targetKey)));
            }
            else if (targetKey != HostKey && currentKey != HostKey)
            {
                ops.Add(SetAutoStop(Guid.Parse(targetKey)));
                if (!guestCacheAlreadySet) ops.Add(SetGuestCache(Guid.Parse(targetKey)));
                ops.Add(RemoveDevice(instanceId, path, Guid.Parse(currentKey)));
                ops.Add(AddDevice(instanceId, path, Guid.Parse(targetKey)));
            }
            else if (targetKey == HostKey && currentKey != HostKey)
            {
                // VM → 主机：Mount 静默处理，对齐 PS 版本行为
                ops.Add(RemoveDevice(instanceId, path, Guid.Parse(currentKey)));
                ops.Add(MountDeviceSilent(path));
                ops.Add(new(Properties.Resources.Status_EnablingDevice, PCIeOpType.PnpEnable));
            }

            return ops;
        }
    }
}
