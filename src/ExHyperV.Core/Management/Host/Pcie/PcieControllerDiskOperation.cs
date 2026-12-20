using ExHyperV.Models;
using ExHyperV.Tools;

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
}
