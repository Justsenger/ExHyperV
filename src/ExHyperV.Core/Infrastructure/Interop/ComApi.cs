using System.Diagnostics;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;


namespace ExHyperV.Tools;

// ══════════════════════════════════════════════════════════════════
//  ComApi — 公开封装层
// ══════════════════════════════════════════════════════════════════
/// <summary>通过共享 STA 执行器访问宿主 ICS 和热点 COM/WinRT 接口。</summary>
/// <remarks>ICS 变更作用于宿主全局，需要网络管理权限。执行器为进程共享资源；单次调用创建的 COM 对象仍由创建者负责释放。</remarks>
internal static partial class ComApi
{
    // Scoped fault source for contract tests. Ordinary callers always use the native boundary.
    private static readonly AsyncLocal<Func<Guid, Guid, ApiResponse?>?> SharingFault = new();
    internal static IDisposable UseSharingFault(Func<Guid, Guid, ApiResponse?> source)
    {
        var old = SharingFault.Value; SharingFault.Value = source; return new SharingFaultScope(old);
    }
    private sealed class SharingFaultScope(Func<Guid, Guid, ApiResponse?>? previous) : IDisposable
    { public void Dispose() => SharingFault.Value = previous; }
    /// <summary>按连接 GUID 为指定公共侧与私有侧启用 ICS，共享变更前先确认目标存在。</summary>
    /// <remarks>替换不匹配的现有主机共享配置。查找目标时短暂重试；后续失败可能保留已经修改的共享配置。</remarks>
    /// <returns>操作响应；无法找到目标或 COM 调用失败时返回失败。</returns>
    /// <param name="publicConnectionId">提供外网连接的上游网络连接 GUID。</param>
    /// <param name="privateConnectionId">向 VM 提供共享的下游网络连接 GUID。</param>
    public static Task<ApiResponse> EnableIcsSharingForConnectionsAsync(
        Guid publicConnectionId, Guid privateConnectionId)
        => Task.Run(() =>
        {
            if (SharingFault.Value?.Invoke(publicConnectionId, privateConnectionId) is { } substitute) return substitute;
            if (publicConnectionId == Guid.Empty || privateConnectionId == Guid.Empty)
                return ApiResponse.Fail("ICS target connection GUID is missing.");
            try
            {
                RunOnSta(() =>
                {
                    var timer = Stopwatch.StartNew();
                    while (true)
                    {
                        try
                        {
                            IcsCore.Enable(publicConnectionId.ToString(), privateConnectionId.ToString());
                            return;
                        }
                        catch (IcsTargetNotFoundException) when (timer.ElapsedMilliseconds < 5000)
                        {
                            Thread.Sleep(250);
                        }
                    }
                });
                return ApiResponse.Ok();
            }
            catch (Exception ex)
            {
                return ApiResponse.Fail(ex.Message, ex.HResult, ApiErrorSource.Com, ex);
            }
        });

    /// <summary>枚举宿主可见网络连接及当前 ICS 角色。</summary>
    /// <returns>连接列表响应，失败与空列表有明确区别。</returns>
    public static Task<ApiResponse<List<IcsConnection>>> GetConnectionsAsync() => Task.Run(() =>
    {
        try { return ApiResponse<List<IcsConnection>>.Ok(RunOnSta(IcsCore.GetConnections)); }
        catch (Exception ex) { return ApiResponse<List<IcsConnection>>.Fail(ex.Message, ex.HResult, ApiErrorSource.Com, ex); }
    });

    /// <summary>按传入列表重新配置宿主全部 ICS 共享，并读取实际状态复核。</summary>
    /// <remarks>缺少恢复目标或复核不符会抛出 IcsException；中途失败可能已改变部分共享。</remarks>
    /// <param name="snapshot">先前读取的网络连接共享记录，按连接 GUID 匹配。</param>
    public static Task RestoreConnectionsAsync(IReadOnlyList<IcsConnection> snapshot) => Task.Run(() => RunOnSta(() =>
    {
        using var apartment = new NativeComApartment(sta: true);
        using (var connections = NetSharingConnections.Open())
        {
            var configs = new Dictionary<Guid, NetSharingConnections.Connection>();
            foreach (var connection in connections.Items) configs[connection.Id] = connection;
            foreach (var saved in snapshot.Where(c => c.Enabled))
                if (!configs.ContainsKey(saved.Id)) throw new IcsException($"ICS recovery target is missing: {saved.Id}");
            foreach (var config in configs.Values)
            {
                var desired = snapshot.SingleOrDefault(c => c.Id == config.Id && c.Enabled);
                if (config.SharingEnabled && (desired == null || config.SharingConnectionType != desired.Type))
                    config.DisableSharing();
            }
            foreach (var saved in snapshot.Where(c => c.Enabled).OrderBy(c => c.Type))
            {
                var config = configs[saved.Id];
                if (!config.SharingEnabled || config.SharingConnectionType != saved.Type)
                    config.EnableSharing(saved.Type);
            }
        }
        var actual = IcsCore.GetConnections().Where(c => c.Enabled).Select(c => (c.Id, c.Type)).ToHashSet();
        if (!actual.SetEquals(snapshot.Where(c => c.Enabled).Select(c => (c.Id, c.Type))))
            throw new IcsException("ICS recovery readback mismatch.");
    }));

    /// <summary>通过 WinRT 检查移动热点是否已启用或处于切换中。</summary>
    /// <returns>成功响应的数据为热点状态；无法判断返回失败，不把未知当作关闭。</returns>
    public static Task<ApiResponse<bool>> IsMobileHotspotActiveAsync() => Task.Run(() =>
    {
        try { return ApiResponse<bool>.Ok(RunOnSta(MobileHotspotInterop.ReadActive)); }
        catch (Exception ex)
        {
            string message = CoreErrorPresenter.ResolveRuntimeMessage(ex);
            return ApiResponse<bool>.Fail(message, ex.HResult, ApiErrorSource.Com, ex);
        }
    });

    private static partial class MobileHotspotInterop
    {
        private const int HrErrorServiceNotActive = unchecked((int)0x80070426);
        private const int HrErrorServiceDoesNotExist = unchecked((int)0x80070424);
        private const int HrErrorModNotFound = unchecked((int)0x8007007E);
        private const int HrErrorProcNotFound = unchecked((int)0x8007007F);
        private const int HrClassNotReg = unchecked((int)0x80040154);
        private const uint ScManagerConnect = 0x0001;
        private const uint ServiceQueryStatus = 0x0004;
        private const uint ServiceStopped = 0x00000001;
        private const int ErrorServiceDoesNotExist = 1060;

        private static bool IsHotspotServiceOrRuntimeUnavailableHr(int hr) => hr is
            HrErrorServiceNotActive or
            HrErrorServiceDoesNotExist or
            HrErrorModNotFound or
            HrErrorProcNotFound or
            HrClassNotReg;

        // Windows SDK ABI: INetworkInformationStatics / IVectorView<ConnectionProfile> /
        // INetworkOperatorTetheringManagerStatics2 / INetworkOperatorTetheringManager.
        // 使用原生 WinRT ABI，保持现有目标框架；本类不包含 Start/StopTethering 调用。
        public static unsafe bool ReadActive()
        {
            // 先只读检查 Windows Mobile Hotspot Service (icssvc)：
            // 1) 若服务未安装（如 Windows Server）或已停止，则移动热点不可能处于开启状态，直接返回 false；
            // 2) 避免 WinRT 激活 NetworkOperatorTetheringManager 反而按需唤醒 icssvc，随后在无 WlanSvc 的有线宿主上因 0x80070426 失败。
            if (IsServiceStoppedOrMissing("icssvc"))
                return false;

            Marshal.ThrowExceptionForHR(RoInitialize(0));
            nint information = 0, factory = 0, profiles = 0;
            try
            {
                information = Activate("Windows.Networking.Connectivity.NetworkInformation", new("5074f851-950d-4165-9c15-365619481eea"));
                factory = Activate("Windows.Networking.NetworkOperators.NetworkOperatorTetheringManager", new("5b235412-35f0-49e7-9b08-16d278fbaa42"));
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(information, 6))(information, &profiles));
                uint count = 0;
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Slot(profiles, 7))(profiles, &count));
                Exception? error = null;
                bool sawUnavailable = false;
                for (uint i = 0; i < count; i++)
                {
                    nint profile = 0, manager = 0;
                    try
                    {
                        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Slot(profiles, 6))(profiles, i, &profile));
                        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 7))(factory, profile, &manager));
                        int state = 0;
                        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(manager, 8))(manager, &state));
                        // 热点是全机状态；任选一个可查询的 profile 即可读取。
                        if (state == 2) return false; // Off
                        if (state is 1 or 3) return true; // On / InTransition
                        error = new InvalidOperationException("Mobile hotspot state is unknown.");
                    }
                    catch (COMException ex) when (IsHotspotServiceOrRuntimeUnavailableHr(ex.HResult))
                    {
                        sawUnavailable = true;
                        error = ex;
                    }
                    catch (Exception ex) { error = ex; }
                    finally { Release(manager); Release(profile); }
                }
                // 即使 icssvc 已被其他进程按需唤醒并处于空闲运行态，若无线服务（WlanSvc）与蓝牙服务（bthserv）均未运行，
                // 且 WinRT 明确返回服务/入口不可用或无可用 profile，则宿主机不可能正在广播移动热点。
                if ((sawUnavailable || count == 0) && CanConfirmHotspotInactiveByServices())
                    return false;
                // 其余读取失败或服务状态不明时，绝不把未知当作热点关闭。
                throw error ?? new InvalidOperationException("No connection profile is available to check mobile hotspot state.");
            }
            catch (COMException ex) when (IsHotspotServiceOrRuntimeUnavailableHr(ex.HResult) && CanConfirmHotspotInactiveByServices())
            {
                return false;
            }
            catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException && CanConfirmHotspotInactiveByServices())
            {
                return false;
            }
            finally { Release(profiles); Release(factory); Release(information); RoUninitialize(); }
        }

        private static bool CanConfirmHotspotInactiveByServices() =>
            IsServiceStoppedOrMissing("icssvc")
            || (IsServiceStoppedOrMissing("WlanSvc") && IsServiceStoppedOrMissing("bthserv"));

        private static bool IsServiceStoppedOrMissing(string serviceName)
        {
            nint scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == 0) return false;
            try
            {
                nint service = OpenServiceW(scm, serviceName, ServiceQueryStatus);
                if (service == 0)
                    return Marshal.GetLastPInvokeError() == ErrorServiceDoesNotExist;
                try
                {
                    if (!QueryServiceStatus(service, out SERVICE_STATUS status))
                        return false;
                    return status.CurrentState == ServiceStopped;
                }
                finally { _ = CloseServiceHandle(service); }
            }
            finally { _ = CloseServiceHandle(scm); }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SERVICE_STATUS
        {
            public uint ServiceType;
            public uint CurrentState;
            public uint ControlsAccepted;
            public uint Win32ExitCode;
            public uint ServiceSpecificExitCode;
            public uint CheckPoint;
            public uint WaitHint;
        }

        private static unsafe nint Slot(nint instance, int index) => (*(nint**)instance)[index];
        private static void Release(nint instance) { if (instance != 0) Marshal.Release(instance); }

        private static nint Activate(string name, Guid iid)
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(name, name.Length, out var text));
            try
            {
                Marshal.ThrowExceptionForHR(RoGetActivationFactory(text, ref iid, out var factory));
                return factory;
            }
            finally { WindowsDeleteString(text); }
        }

        [LibraryImport("combase.dll")] private static partial int RoInitialize(uint type);
        [LibraryImport("combase.dll")] private static partial void RoUninitialize();
        [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)] private static partial int WindowsCreateString(string source, int length, out nint value);
        [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint value);
        [LibraryImport("combase.dll")] private static partial int RoGetActivationFactory(nint name, ref Guid iid, out nint factory);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint OpenServiceW(nint scmHandle, string serviceName, uint desiredAccess);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("advapi32.dll", EntryPoint = "QueryServiceStatus", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool QueryServiceStatus(nint serviceHandle, out SERVICE_STATUS serviceStatus);
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("advapi32.dll", EntryPoint = "CloseServiceHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool CloseServiceHandle(nint handle);
    }

    // Serialize ICS calls on a native STA message pump.
    // Shared, lazy process-lifetime executor; callers own only their operation's COM objects.
    private static readonly Lazy<ComStaExecutor> Sta = new(() => new ComStaExecutor());
    /// <summary>在本进程共享的 STA 消息线程同步执行回调，供需要 STA 的 COM 操作使用。</summary>
    /// <remarks>调用线程会等待完成；回调异常传播。不要返回仍依赖 STA 线程访问的 COM 对象作为普通跨线程对象使用。</remarks>
    /// <param name="action">要在 STA 上完成的同步操作。</param>
    public static void RunOnSta(Action action) => RunOnSta(() => { action(); return true; });
    /// <summary>在本进程共享的 STA 消息线程同步执行回调，供需要 STA 的 COM 操作使用。</summary>
    /// <remarks>调用线程会等待完成；回调异常传播。不要返回仍依赖 STA 线程访问的 COM 对象作为普通跨线程对象使用。</remarks>
    /// <returns>泛型重载返回回调结果。</returns>
    /// <param name="func">要在 STA 上执行并返回结果的同步函数。</param>
    /// <typeparam name="T">同步回调的返回类型。</typeparam>
    public static T RunOnSta<T>(Func<T> func) => Sta.Value.Invoke(func);

}

// ══════════════════════════════════════════════════════════════════
//  IcsCore — ICS 内部实现
//  直接操作 HNetCfg.HNetShare COM 对象
//  必须在 STA 线程调用，由 ComApi.RunOnSta 保证
// ══════════════════════════════════════════════════════════════════
internal static partial class IcsCore
{
    // ICS 共享类型常量
    // 0 = ICSSHARINGTYPE_PUBLIC  （上游，连外网的那侧）
    // 1 = ICSSHARINGTYPE_PRIVATE （下游，虚拟机那侧）
    private const int Public = 0;
    private const int Private = 1;
    // hnetcfg!CNetSharingConfiguration::EnableSharing (E11 §5): another connection owns this role.
    private const int HNetErrShareTypeAlreadyEnabled = unchecked((int)0x80040201);
    private const int ErrorNoSuchDevInst = unchecked((int)0x800F020B);

    /// <summary>
    /// 为指定的公共和私有适配器启用 ICS。
    /// 先验证两个目标都存在再清场启用：目标缺失时立即失败且不动系统里任何现有共享。
    /// 若遇到 0x80040201（常见于 ROOT\Microsoft\HomeNet 残留已拔出/已删除网卡的孤立 ICS 标记），
    /// 仅清理不在当前活动连接集合中的孤立标记并重试一次。
    /// </summary>
    public static void Enable(string publicAdapterName, string privateAdapterName)
    {
        using var apartment = new NativeComApartment(sta: true);
        EnableCore(publicAdapterName, privateAdapterName, allowOrphanCleanup: true, preservedPrevious: null);
    }

    private static void EnableCore(
        string publicAdapterName,
        string privateAdapterName,
        bool allowOrphanCleanup,
        List<(Guid Id, int Type)>? preservedPrevious)
    {
        HashSet<Guid>? retryLiveIds = null;
        List<(Guid Id, int Type)>? retryPrevious = null;

        using (var connections = NetSharingConnections.Open(requireComplete: true))
        {
            NetSharingConnections.Connection? publicConfig = null;
            NetSharingConnections.Connection? privateConfig = null;
            var liveIds = new HashSet<Guid>();
            var enabledOthers = new List<NetSharingConnections.Connection>();
            var previous = new List<(Guid Id, int Type)>();
            var byId = new Dictionary<Guid, NetSharingConnections.Connection>();
            int publicMatches = 0;
            int privateMatches = 0;
            bool sameConnection = false;

            // 先完成目标定位，再修改全局 ICS 配置。
            foreach (var cfg in connections.Items)
            {
                try
                {
                    liveIds.Add(cfg.Id);
                    byId[cfg.Id] = cfg;
                    string connectionId = cfg.Id.ToString();
                    bool isPublic = string.Equals(connectionId, publicAdapterName, StringComparison.OrdinalIgnoreCase);
                    bool isPrivate = string.Equals(connectionId, privateAdapterName, StringComparison.OrdinalIgnoreCase);
                    if (isPublic) { publicConfig = cfg; publicMatches++; }
                    if (isPrivate) { privateConfig = cfg; privateMatches++; }
                    if (isPublic && isPrivate) sameConnection = true;
                    bool isTarget = isPublic || isPrivate;
                    if (cfg.SharingEnabled)
                    {
                        previous.Add((cfg.Id, cfg.SharingConnectionType));
                        if (!isTarget) enabledOthers.Add(cfg);
                    }
                }
                catch (Exception ex)
                {
                    throw new IcsException("ICS enumeration failed before any configuration change.", ex);
                }
            }

            if (publicMatches > 1 || privateMatches > 1)
                throw new IcsException("Multiple ICS connections match the selected adapter.");
            if (sameConnection)
                throw new IcsException("Public and private ICS adapters must be different connections.");
            if (publicConfig == null)
                throw new IcsTargetNotFoundException($"Public adapter not found: '{publicAdapterName}'");
            if (privateConfig == null)
                throw new IcsTargetNotFoundException($"Private adapter not found: '{privateAdapterName}'");

            var restoreList = preservedPrevious ?? previous;
            string stage = "Disable previous sharing";
            try
            {
                foreach (var cfg in enabledOthers) cfg.DisableSharing();
                if (publicConfig.SharingEnabled) publicConfig.DisableSharing();
                if (privateConfig.SharingEnabled) privateConfig.DisableSharing();
                stage = $"Enable public ICS connection {publicAdapterName}";
                publicConfig.EnableSharing(Public);
                stage = $"Enable private ICS connection {privateAdapterName}";
                privateConfig.EnableSharing(Private);
                stage = "Verify ICS configuration";
                if (!publicConfig.SharingEnabled || publicConfig.SharingConnectionType != Public ||
                    !privateConfig.SharingEnabled || privateConfig.SharingConnectionType != Private)
                    throw new IcsException("ICS readback did not match the requested connection pair.");
                return;
            }
            catch (COMException ex) when (allowOrphanCleanup && ex.HResult == HNetErrShareTypeAlreadyEnabled)
            {
                foreach (var cfg in new[] { privateConfig, publicConfig })
                {
                    try { if (cfg.SharingEnabled) cfg.DisableSharing(); } catch { }
                }
                retryLiveIds = liveIds;
                retryPrevious = restoreList;
                int cleared = ClearStaleSharedAccessIndices(EnumerateLiveIndices, indices =>
                    ClearOrphanedHomeNetSharingFlags(liveIds) + ResetSharedAccessIndices(indices));
                if (cleared == 0)
                {
                    var recoveryErrors = RestorePreviousSharing(privateConfig, publicConfig, restoreList, byId);
                    throw BuildEnableFailureException(stage, ex, recoveryErrors);
                }
                // ipnathlp.dll (SharedAccess) caches legacy ICS/index state in memory; restart it so the cleaned state takes effect.
                TryRestartSharedAccessService();
            }
            catch (Exception ex)
            {
                var recoveryErrors = RestorePreviousSharing(privateConfig, publicConfig, restoreList, byId);
                throw BuildEnableFailureException(stage, ex, recoveryErrors);
            }
        }

        // Re-open HNetCfg connections fresh after clearing orphaned HomeNet flags.
        if (retryLiveIds != null)
            EnableCore(publicAdapterName, privateAdapterName, allowOrphanCleanup: false, preservedPrevious: retryPrevious);
    }

    private static List<string> RestorePreviousSharing(
        NetSharingConnections.Connection privateConfig,
        NetSharingConnections.Connection publicConfig,
        List<(Guid Id, int Type)> previous,
        Dictionary<Guid, NetSharingConnections.Connection> byId)
    {
        var recoveryErrors = new List<string>();
        foreach (var cfg in new[] { privateConfig, publicConfig })
        {
            try { cfg.DisableSharing(); } catch (Exception recovery) { recoveryErrors.Add(recovery.Message); }
        }
        foreach (var old in previous.OrderBy(p => p.Type))
        {
            if (!byId.TryGetValue(old.Id, out var target)) continue;
            try { target.EnableSharing(old.Type); }
            catch (Exception recovery) { recoveryErrors.Add(recovery.Message); }
        }
        return recoveryErrors;
    }

    internal static string FormatComFailure(string stage, Exception ex)
    {
        string hex = $"0x{ex.HResult:X8}";
        string msg = (ex.Message ?? string.Empty).Trim();
        return msg.Contains(hex, StringComparison.OrdinalIgnoreCase)
            ? $"{stage}: {msg}"
            : $"{stage}: {msg} ({hex})";
    }

    private static IcsException BuildEnableFailureException(string stage, Exception ex, List<string> recoveryErrors)
    {
        string summary = FormatComFailure(stage, ex);
        string tail = recoveryErrors.Count == 0
            ? "Previous ICS configuration restored."
            : "ICS recovery failed: " + string.Join(", ", recoveryErrors);
        return new IcsException($"{summary}. {tail}", ex);
    }

    internal static bool TryParseHomeNetConnectionGuid(string? reference, out Guid guid)
    {
        guid = Guid.Empty;
        if (string.IsNullOrWhiteSpace(reference)) return false;
        int open = reference.IndexOf('{');
        int close = open >= 0 ? reference.IndexOf('}', open + 1) : -1;
        if (open >= 0 && close > open)
            return Guid.TryParse(reference.AsSpan(open, close - open + 1), out guid);
        int eq = reference.IndexOf('=');
        return eq >= 0 && Guid.TryParse(reference.AsSpan(eq + 1).Trim().Trim('"'), out guid);
    }

    private static int ClearOrphanedHomeNetSharingFlags(HashSet<Guid> liveConnectionIds)
    {
        int cleared = 0;
        var candidates = new List<ManagementObject>();
        try
        {
            var scope = new ManagementScope(@"\\.\root\Microsoft\HomeNet");
            scope.Connect();
            using var searcher = new ManagementObjectSearcher(
                scope,
                new ObjectQuery("SELECT * FROM HNet_ConnectionProperties WHERE IsIcsPublic = TRUE OR IsIcsPrivate = TRUE"));
            using var results = searcher.Get();
            // Finish enumeration before the first Put, including parsing every connection reference.
            foreach (ManagementBaseObject item in results)
            {
                if (item is not ManagementObject prop)
                {
                    item.Dispose();
                    throw new IcsException("Invalid HomeNet connection reference.");
                }
                candidates.Add(prop);
                if (!TryParseHomeNetConnectionGuid(prop["Connection"]?.ToString(), out var guid) || guid == Guid.Empty)
                    throw new IcsException("Invalid HomeNet connection reference.");
                if (liveConnectionIds.Contains(guid) || (prop["IsIcsPublic"] is not true && prop["IsIcsPrivate"] is not true))
                {
                    candidates.RemoveAt(candidates.Count - 1);
                    prop.Dispose();
                }
            }
            foreach (var prop in candidates)
            {
                prop["IsIcsPublic"] = false;
                prop["IsIcsPrivate"] = false;
                prop.Put();
                cleared++;
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("HomeNetOrphanCleanupFailed", error: ex);
            if (cleared == 0) throw;
        }
        finally
        {
            foreach (var prop in candidates) prop.Dispose();
        }
        return cleared;
    }

    internal static bool IsStaleSharedAccessIndex(object? rawValue, IReadOnlySet<int> liveIndices)
    {
        if (rawValue is null) return false;
        uint index;
        try { index = unchecked((uint)Convert.ToInt64(rawValue)); }
        catch { return false; }
        if (index == uint.MaxValue) return false; // 0xFFFFFFFF means no interface bound
        return index > int.MaxValue || !liveIndices.Contains((int)index);
    }

    private static IEnumerable<int> EnumerateLiveIndices()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            var props = ni.GetIPProperties();
            if (ni.Supports(NetworkInterfaceComponent.IPv4)) yield return props.GetIPv4Properties().Index;
            if (ni.Supports(NetworkInterfaceComponent.IPv6)) yield return props.GetIPv6Properties().Index;
        }
    }

    internal static int ClearStaleSharedAccessIndices(Func<IEnumerable<int>> enumerate, Func<IReadOnlySet<int>, int> cleanup)
    {
        try
        {
            // No HomeNet or registry writes until all adapters and supported IP families succeeded.
            var liveIndices = enumerate().ToHashSet();
            return liveIndices.Count == 0 ? 0 : cleanup(liveIndices);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("SharedAccessIndexCleanupFailed", error: ex);
            return 0;
        }
    }

    private static int ResetSharedAccessIndices(IReadOnlySet<int> liveIndices)
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\SharedAccess", writable: true);
        return key == null ? 0 : ResetSharedAccessIndices(liveIndices, key.GetValue, key.SetValue);
    }

    internal static int ResetSharedAccessIndices(IReadOnlySet<int> liveIndices, Func<string, object?> read,
        Action<string, object, RegistryValueKind> write)
    {
        int cleared = 0;
        foreach (string name in new[] { "PrivateIndex", "PublicIndex" })
        {
            if (read(name) is not int index || !IsStaleSharedAccessIndex(index, liveIndices)) continue;
            // ipnathlp!ResetIcsRegistrySettings keeps both DWORD values present.
            write(name, unchecked((int)0xFFFFFFFF), RegistryValueKind.DWord);
            cleared++;
        }
        return cleared;
    }

    private static void TryRestartSharedAccessService()
    {
        const uint ScManagerConnect = 0x0001;
        const uint ServiceQueryStatus = 0x0004;
        const uint ServiceStart = 0x0010;
        const uint ServiceStop = 0x0020;
        const uint ServiceControlStop = 0x00000001;
        const uint ServiceStopped = 1;
        const uint ServiceRunning = 4;

        nint scm = 0, svc = 0;
        try
        {
            scm = OpenSCManagerW(null, null, ScManagerConnect);
            if (scm == 0) return;
            svc = OpenServiceW(scm, "SharedAccess", ServiceQueryStatus | ServiceStart | ServiceStop);
            if (svc == 0) return;

            if (!TryQueryServiceProcess(svc, out var before)) return;
            if (before.CurrentState == ServiceRunning)
            {
                uint oldPid = before.ProcessId;
                _ = ControlService(svc, ServiceControlStop, out _);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000)
                {
                    Thread.Sleep(150);
                    if (!TryQueryServiceProcess(svc, out var cur)) break;
                    // SharedAccess may stay stopped or auto-trigger back into a brand-new PID (e.g. via HNS).
                    if (cur.CurrentState == ServiceStopped) break;
                    if (cur.CurrentState == ServiceRunning && oldPid != 0 && cur.ProcessId != 0 && cur.ProcessId != oldPid)
                    {
                        Thread.Sleep(350);
                        return;
                    }
                }
            }

            if (TryQueryServiceProcess(svc, out var afterStop) && afterStop.CurrentState == ServiceStopped)
            {
                _ = StartServiceW(svc, 0, 0);
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000)
                {
                    Thread.Sleep(150);
                    if (TryQueryServiceProcess(svc, out var cur) && cur.CurrentState == ServiceRunning)
                    {
                        Thread.Sleep(350);
                        return;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("SharedAccessRestartFailed", error: ex);
        }
        finally
        {
            if (svc != 0) CloseServiceHandle(svc);
            if (scm != 0) CloseServiceHandle(scm);
        }
    }

    private static unsafe bool TryQueryServiceProcess(nint service, out ServiceStatusProcess status)
    {
        status = default;
        fixed (ServiceStatusProcess* ptr = &status)
            return QueryServiceStatusEx(service, 0 /* SC_STATUS_PROCESS_INFO */, (nint)ptr, (uint)sizeof(ServiceStatusProcess), out _);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatusProcess
    {
        public uint ServiceType, CurrentState, ControlsAccepted, Win32ExitCode, ServiceSpecificExitCode, CheckPoint, WaitHint, ProcessId, ServiceFlags;
    }

    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenSCManagerW(string? machineName, string? databaseName, uint desiredAccess);
    [LibraryImport("advapi32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint OpenServiceW(nint scManager, string serviceName, uint desiredAccess);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ControlService(nint service, uint control, out ServiceStatus serviceStatus);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool StartServiceW(nint service, uint numServiceArgs, nint serviceArgVectors);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool QueryServiceStatusEx(nint service, int infoLevel, nint buffer, uint bufSize, out uint bytesNeeded);
    [LibraryImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseServiceHandle(nint handle);

    public static List<IcsConnection> GetConnections()
    {
        using var apartment = new NativeComApartment(sta: true);
        using var connections = NetSharingConnections.Open();
        var result = new List<IcsConnection>(connections.Items.Count);
        foreach (var connection in connections.Items)
        {
            try
            {
                bool enabled = connection.SharingEnabled;
                result.Add(new IcsConnection(connection.Id, connection.Name, enabled,
                    enabled ? connection.SharingConnectionType : -1));
            }
            catch (COMException ex) when (ex.HResult == ErrorNoSuchDevInst)
            {
                // Skip transiently removed adapter (e.g. Hyper-V vEthernet teardown).
            }
        }
        return result;
    }

}

// ══════════════════════════════════════════════════════════════════
//  IcsException — ICS 专用异常
// ══════════════════════════════════════════════════════════════════
/// <summary>表示 ICS 配置或恢复步骤无法完成。</summary>
internal class IcsException : Exception
{
    /// <summary>创建 ICS 失败异常并保留可选原始异常。</summary>
    /// <param name="message">失败原因。</param>
    /// <param name="inner">造成失败的原始异常，可为 null。</param>
    public IcsException(string message, Exception? inner = null) : base(message, inner) { if (inner != null) HResult = inner.HResult; }
}

// 仅表示目标连接尚未找到。共享修改阶段的异常不能进入重试，否则可能重复修改系统共享。
internal sealed class IcsTargetNotFoundException : IcsException
{
    public IcsTargetNotFoundException(string message) : base(message) { }
}

/// <summary>宿主网络连接及其 ICS 共享角色记录。</summary>
/// <param name="Id">稳定网络连接 GUID。</param>
/// <param name="Name">连接显示名称，不作为匹配身份。</param>
/// <param name="Enabled">是否已启用 ICS。</param>
/// <param name="Type">ICS 角色：0 为公共上游，1 为私有下游；在 Enabled=true 时生效。</param>
internal sealed record IcsConnection(Guid Id, string Name, bool Enabled, int Type);
