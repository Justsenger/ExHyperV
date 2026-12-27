using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using ExHyperV.Models;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services
{
    /// <summary>读取和配置虚拟机 MMIO 地址空间，并按需通过启停目标虚拟机选择可用的宿主上限。</summary>
    /// <remarks>ConfigureMmioAsync 的首次探测会改写配置、反复启动并强制关闭目标；结果保存到主机共享配置并在进程内缓存。ComputeMmioPlan 只使用已有结果，不发起探测。</remarks>
    public static partial class VmMmioService
    {
        /// <summary>判断当前状态是否允许手动编辑 MMIO 配置。</summary>
        /// <param name="isRunning">虚拟机当前是否处于活动状态。</param>
        /// <returns>虚拟机未运行时为 true。</returns>
        internal static bool CanEdit(bool isRunning) => !isRunning;

    /// <summary>评估 MMIO 配置的修改条件。</summary>
    /// <param name="state">查询得到的虚拟机电源状态。</param>
    /// <returns>是否允许修改、原因及需要的电源状态。</returns>
    public static VmModificationCondition GetModificationCondition(VmState state) => VmModificationCondition.PoweredOff(state);

        /// <summary>读取虚拟机 MMIO 基址和间隙大小，单位为 MiB。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>成功时返回设置；目标不存在为 NotFound，读取失败保留错误；可空属性表示主机未提供该属性。</returns>
        public static async Task<ApiResponse<VmMmioSettings>> GetSettingsAsync(Guid vmId)
        {
            if (vmId == Guid.Empty)
                return ApiResponse<VmMmioSettings>.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            var response = await WmiApi.QueryFirstAsync(
                RealizedSettingsWql(vmId),
                obj => new VmMmioSettings
                {
                    LowSizeMiB = obj.TryGet<ulong>("LowMmioGapSize"),
                    HighSizeMiB = obj.TryGet<ulong>("HighMmioGapSize"),
                    HighBaseMiB = obj.TryGet<ulong>("HighMmioGapBase")
                });

            return response.IsEmpty ? ApiResponse<VmMmioSettings>.Fail(SR.Error_Vm_NotFound(vmId), kind: ApiErrorKind.NotFound) : response;
        }

        /// <summary>核对虚拟机未运行后，只写入指定的一个 MMIO 属性。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <param name="settings">所选字段的新值，单位 MiB；要修改的字段须填写非空值。</param>
        /// <param name="propertyName">要写入的 VmMmioSettings 属性名：LowSizeMiB、HighSizeMiB 或 HighBaseMiB。例如修改高位 MMIO 起始地址时传入 <c>nameof(VmMmioSettings.HighBaseMiB)</c>，只读取 settings 中该属性的值。</param>
        /// <returns>WMI 修改结果；无效属性名或执行失败通过错误响应报告。</returns>
        public static async Task<ApiResponse> SetSettingAsync(Guid vmId, VmMmioSettings settings, string propertyName)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            if (vmId == Guid.Empty || settings == null)
                return ApiResponse.Fail(SR.Mmio_VmGuidAndConfigRequired, kind: ApiErrorKind.InvalidArgument);
            if (propertyName is not (nameof(VmMmioSettings.LowSizeMiB) or nameof(VmMmioSettings.HighSizeMiB) or nameof(VmMmioSettings.HighBaseMiB)))
                return ApiResponse.Fail(SR.Mmio_PropertyUnsupported, kind: ApiErrorKind.InvalidArgument);
            var (nativeName, value) = propertyName switch
            {
                nameof(VmMmioSettings.LowSizeMiB) => ("LowMmioGapSize", settings.LowSizeMiB),
                nameof(VmMmioSettings.HighSizeMiB) => ("HighMmioGapSize", settings.HighSizeMiB),
                _ => ("HighMmioGapBase", settings.HighBaseMiB)
            };
            if (value is null)
                return ApiResponse.Fail(SR.Mmio_VmGuidAndConfigRequired, kind: ApiErrorKind.InvalidArgument);

            return await VmSettingsWriteLock.RunAsync(vmId, async () =>
            {
                var state = await VmConfigurationState.ReadAsync(vmId);
                if (!state.HasData)
                    return state.Success
                        ? ApiResponse.Fail(SR.Error_Vm_NotFound(vmId), kind: ApiErrorKind.NotFound)
                        : ApiResponse.FromFailure(state);
                var condition = GetModificationCondition(state.Data!.State);
                if (!condition.CanModify) return condition.ToResponse();
                bool high = nativeName != "LowMmioGapSize";
                ulong? hostCeiling = high ? ReadKnownHostCeilingMb() : null;
                uint? vmWidth = high ? await TryReadVmPhysicalAddressWidthAsync(vmId) : null;
                return await WmiApi.WithObjectAsync(
                    wql: RealizedSettingsWql(vmId),
                    modifier: obj => WriteSetting(nativeName, value.Value, obj.HasProperty, (name, size) =>
                    {
                        // 只取请求中的目标值。另一端须来自本次锁内即将提交的同一个 WMI 实例。
                        if (high)
                        {
                            ulong ceiling = ReadLayout(obj).Ceiling(hostCeiling, vmWidth);
                            if (!IsHighMmioChangeValid(name, size, obj.TryGet<ulong>, ceiling))
                                throw new CoreOperationException(ApiResponse.Fail(SR.Err_InvalidParameter, kind: ApiErrorKind.InvalidArgument));
                        }
                        obj[name] = size;
                    }));
            });
        }

        internal static bool IsHighMmioChangeValid(string name, ulong value, Func<string, ulong?> read, ulong ceiling)
            => name switch
            {
                "HighMmioGapBase" => read("HighMmioGapSize") is ulong size && FitsHighMmio(value, size, ceiling),
                "HighMmioGapSize" => read("HighMmioGapBase") is ulong start && FitsHighMmio(start, value, ceiling),
                _ => false
            };

        // [base, base + size) 可以恰好抵达上界。先比较基址再用减法，避免 ulong 回绕。
        internal static bool FitsHighMmio(ulong baseMiB, ulong sizeMiB, ulong ceilingMiB)
            => baseMiB <= ceilingMiB && sizeMiB <= ceilingMiB - baseMiB;

        internal static void WriteSetting(string name, ulong value, Func<string, bool> hasProperty, Action<string, ulong> write)
        {
            if (!hasProperty(name))
                throw new CoreOperationException(ApiResponse.Fail(SR.Mmio_PropertyUnsupported, kind: ApiErrorKind.Unsupported));
            write(name, value);
        }

        private const ulong ProbeSizeMb = 1024UL;

        // 旧系统无法查询物理位宽时的候选上界，按目标虚拟机的 GPA 上限筛选。
        private static readonly ulong[] ProbeCeilingCandidatesMb =
        {
            4294967296UL, 2147483648UL, 1073741824UL, 536870912UL,
            268435456UL, 134217728UL, 67108864UL,
            16777216UL, 4194304UL, 1048576UL, 524288UL,
            262144UL, 131072UL, 65536UL, 34816UL
        };

        // 所有候选值均无法启动时的回退上限（MB），保证 VM 不残留探测值。
        private const ulong FallbackCeilingMb = 34816UL;

        /// <summary>低位 MMIO 间隙目标大小，3584 MiB，即 3.5 GiB。</summary>
        internal const ulong DefaultLowSizeMiB = 3584UL;

        // 默认高低位 MMIO 总预算控制在 256 GiB（262144 MiB）以内：
        // Hyper-V 默认低位 512 MiB 时实测高位硬上限为 262656 MiB（总计 263168 MiB = 257 GiB）；
        // 当低位设为 3584 MiB 时，Windows 10 19041 VPCI 0x10003 在总 MMIO 超过 263168 MiB 时会导致多卡虚拟 PCI 无法上电（Code 43）。
        // 取 262144 - 3584 = 258560 MiB（252.5 GiB，512 MiB 对齐），兼顾 3.5 GiB 低位与 256 GiB 总预算。
        /// <summary>高位 MMIO 间隙目标大小，258560 MiB，即 252.5 GiB。</summary>
        internal const ulong DefaultHighSizeMiB = 258560UL;

        /// <summary>高低位 MMIO 总和安全上限，263168 MiB（257 GiB，对应默认 512 MiB 低位 + 262656 MiB 高位硬上限）。</summary>
        internal const ulong MaxSafeTotalMmioMiB = 263168UL;

        internal static bool IsGpuMmioReady(bool cacheEnabled, ulong lowMmioMiB, ulong highMmioMiB, ulong targetHighMiB)
        {
            if (!cacheEnabled || highMmioMiB < targetHighMiB || highMmioMiB > MaxSafeTotalMmioMiB)
                return false;
            return lowMmioMiB <= MaxSafeTotalMmioMiB - highMmioMiB;
        }

        // RequestStateChange 的目标状态
        private const ushort StateEnabled = 2;   // 开机
        private const ushort StateDisabled = 3;  // 关机（强制下电）

        // 主机 MMIO 上限（MB）缓存：只认第一次测得的结果，进程内复用，不再重探。
        private static ulong? _cachedCeilingMb;
        private static readonly SemaphoreSlim CeilingProbeLock = new(1, 1);

        /// <summary>复用主机已保存的 MMIO 上限；无结果时通过目标虚拟机逐档启停探测，再写入 MMIO 方案。</summary>
        /// <param name="vmId">目标虚拟机的稳定 GUID。</param>
        /// <returns>最终配置写入结果；探测或提交失败保留说明。操作可能部分改写配置，首次探测包括强制下电及保存主机级结果。</returns>
        /// <remarks>缺少缓存时会反复启动并强制关闭目标虚拟机以探测上限；结果保存到宿主共享配置。执行前应确认允许这些电源操作。</remarks>
    /// <editentry label="自动配置 MMIO" category="MMIO"/>
        public static async Task<ApiResponse> ConfigureMmioAsync(Guid vmId)
        {
            using var diagnosticScope = DiagnosticScope.Begin(vmId);
            if (vmId == Guid.Empty)
                return ApiResponse.Fail(SR.Common_VmGuidRequired, kind: ApiErrorKind.InvalidArgument);
            return await VmSettingsWriteLock.RunAsync(vmId, async () =>
            {
                var state = await VmConfigurationState.ReadAsync(vmId);
                if (!state.HasData)
                    return state.Success
                        ? ApiResponse.Fail(SR.Error_Vm_NotFound(vmId), kind: ApiErrorKind.NotFound)
                        : ApiResponse.FromFailure(state);
                var condition = GetModificationCondition(state.Data!.State);
                if (!condition.CanModify) return condition.ToResponse();
                try
                {
                    uint? vmPhysicalAddressWidth = await TryReadVmPhysicalAddressWidthAsync(vmId);
                    ulong hostCeilingMb = await EnsureCeilingAsync(vmId, vmPhysicalAddressWidth);

                    var resp = await WmiApi.WithObjectAsync(
                        wql: RealizedSettingsWql(vmId),
                        modifier: obj =>
                        {
                            ulong effectiveCeilingMb = ReadLayout(obj).Ceiling(hostCeilingMb, vmPhysicalAddressWidth);
                            var p = ComputeMmioPlan(effectiveCeilingMb);

                            CoreDiagnostics.Report("MmioCalculated", TraceEventType.Verbose);
                            CoreDiagnostics.Report("HighMmioBase", TraceEventType.Verbose, metrics: new(Value: (long)p.BaseMiB));
                            CoreDiagnostics.Report("HighMmioSize", TraceEventType.Verbose, metrics: new(Value: (long)p.HighSizeMiB));
                            CoreDiagnostics.Report("LowMmioSize", TraceEventType.Verbose, metrics: new(Value: (long)p.LowSizeMiB));

                            obj["HighMmioGapBase"] = p.BaseMiB;
                            obj["HighMmioGapSize"] = p.HighSizeMiB;
                            obj["LowMmioGapSize"] = p.LowSizeMiB;
                            obj["GuestControlledCacheTypes"] = true;
                        });

                    if (resp.Success) CoreDiagnostics.Report("MmioApplied", TraceEventType.Information);
                    return resp;
                }
                catch (CoreOperationException ex) { return ex.Result; }
                catch (Exception ex)
                {
                    CoreDiagnostics.Report("MmioApplyFailed", error: ex);
                    return ApiResponse.Fail(ex.Message, exception: ex, kind: ApiErrorKind.OperationFailed);
                }
            });
        }

        internal readonly record struct MmioLayout(int Generation, Version? ConfigVersion, bool IsIsolated)
        {
            // 宿主位宽未知时仍执行 vmwp 版本限制，预检不触发启停探测。
            internal ulong Ceiling(ulong? hostCeiling, uint? vmWidth)
                => ClampCeilingForVm(hostCeiling ?? ulong.MaxValue, Generation, ConfigVersion, vmWidth, IsIsolated);
        }

        internal static MmioLayout ReadLayout(ManagementObject obj) => new(
            VmConfigurationState.ParseGeneration(obj["VirtualSystemSubType"]?.ToString()),
            Version.TryParse(obj["Version"]?.ToString(), out var version) ? version : null,
            obj.TryGet<bool>("GuestStateIsolationEnabled") == true || obj.TryGet<ushort>("GuestStateIsolationType") is > 0);

        /// <summary>无副作用读取已知宿主 MMIO 上限。优先使用当前位宽，避免旧配置的 48 位封顶残留。</summary>
        internal static ulong? ReadKnownHostCeilingMb()
        {
            if (_cachedCeilingMb is ulong cached && cached > 0) return cached;
            if (HypervisorAddressWidthInfo.ReadPhysicalAddressWidth() is uint hostPaw &&
                HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(hostPaw) is ulong direct &&
                direct > 0)
                return direct;
            return MmioSettingsStore.GetMmioCeilingMb();
        }

        /// <summary>结合宿主已知上限与目标虚拟机的代数、配置版本、单机 PAW 与隔离状态计算生效 MMIO 方案（不触发启停探测）。</summary>
        internal static async Task<MmioPlan> ResolveEffectiveMmioPlanAsync(Guid vmId, MmioLayout layout)
        {
            ulong? hostCeilingMb = ReadKnownHostCeilingMb();
            uint? vmPaw = await TryReadVmPhysicalAddressWidthAsync(vmId).ConfigureAwait(false);
            return ComputeMmioPlan(layout.Ceiling(hostCeilingMb, vmPaw));
        }

        /// <summary>MMIO 间隙方案（单位 MiB）：高位基址、高位大小、低位大小。</summary>
        /// <param name="BaseMiB">高位 MMIO 基址，单位 MiB。</param>
        /// <param name="HighSizeMiB">高位 MMIO 间隙大小，单位 MiB。</param>
        /// <param name="LowSizeMiB">低位 MMIO 间隙大小，单位 MiB。</param>
        /// <param name="CeilingMiB">目标虚拟机的 GPA 上界，单位 MiB。</param>
        internal readonly record struct MmioPlan(ulong BaseMiB, ulong HighSizeMiB, ulong LowSizeMiB, ulong CeilingMiB);

        /// <summary>根据进程内缓存的宿主 MMIO 上限计算间隙。</summary>
        /// <returns>单位 MiB 的基址和高低间隙方案；没有已知上限时为 null。</returns>
        internal static MmioPlan? ComputeMmioPlan()
        {
            if (_cachedCeilingMb is not ulong ceilingMb || ceilingMb == 0) return null;
            return ComputeMmioPlan(ceilingMb);
        }

        internal static MmioPlan ComputeMmioPlan(ulong ceilingMb)
        {
            ulong finalBase = ceilingMb / 2;
            ulong remaining = ceilingMb > finalBase + DefaultLowSizeMiB
                ? ceilingMb - finalBase - DefaultLowSizeMiB
                : 0;
            ulong finalHighSize = Math.Min(remaining, DefaultHighSizeMiB);
            return new MmioPlan(finalBase, finalHighSize, DefaultLowSizeMiB, ceilingMb);
        }

        /// <summary>
        /// 结合 vmwp.exe 对配置版本、虚拟机代数、单机物理地址位宽与隔离边界的限制，钳制目标虚拟机可用 MMIO 上限。
        /// </summary>
        internal static ulong ClampCeilingForVm(
            ulong hostCeilingMb,
            int generation,
            Version? configVersion,
            uint? vmPhysicalAddressWidth,
            bool isIsolated)
            => ClampCeilingForVm(hostCeilingMb, generation, configVersion, vmPhysicalAddressWidth, isIsolated,
                RuntimeInformation.OSArchitecture, Environment.OSVersion.Version.Build,
                generation == 1 && configVersion?.Major >= 8 && AllowGen1VmScaleUp());

        private static bool AllowGen1VmScaleUp()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization");
                return key?.GetValue("AllowGen1VmScaleUp") is 1;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                return false;
            }
        }

        internal static ulong ClampCeilingForVm(ulong hostCeilingMb, int generation, Version? configVersion,
            uint? vmPhysicalAddressWidth, bool isIsolated, Architecture arch, int hostBuild, bool allowGen1VmScaleUp)
        {
            uint maxBits = HypervisorAddressWidthInfo.GetVmwpMaxGpaBits(arch, hostBuild, generation, configVersion, allowGen1VmScaleUp);
            ulong versionCapMb = 1UL << (int)(maxBits - 20);
            // WorkerConfiguration 从 11.1 起读取单机位宽。隔离占用子分区最高位，再与版本上限取小。
            if (configVersion >= new Version(11, 1) && vmPhysicalAddressWidth is uint vmPaw &&
                HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(vmPaw) is ulong vmPawCeilingMb)
            {
                hostCeilingMb = Math.Min(hostCeilingMb, vmPawCeilingMb);
            }
            return Math.Min(isIsolated ? hostCeilingMb / 2 : hostCeilingMb, versionCapMb);
        }

        private static async Task<uint?> TryReadVmPhysicalAddressWidthAsync(Guid vmId)
        {
            try
            {
                string escapedId = WmiApi.Escape(vmId.ToString("D"));
                var resp = await WmiApi.QueryFirstAsync(
                    $"SELECT * FROM Msvm_ProcessorSettingData WHERE InstanceID LIKE 'Microsoft:{escapedId}\\\\%'",
                    obj => obj.TryGet<uint>("PhysicalAddressWidth"));
                return resp.HasData && resp.Data is uint width && HypervisorAddressWidthInfo.IsValidPhysicalAddressWidth(width)
                    ? width
                    : null;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 进程缓存缺失时优先查询当前物理位宽，再使用持久化结果。两者均不可用时才逐档探测。
        /// </summary>
        private static async Task<ulong> EnsureCeilingAsync(Guid vmId, uint? vmWidth)
        {
            if (_cachedCeilingMb is ulong cached) return cached;

            await CeilingProbeLock.WaitAsync();
            try
            {
                if (_cachedCeilingMb is ulong cachedAfterWait) return cachedAfterWait;

                ulong? saved = MmioSettingsStore.GetMmioCeilingMb();
                if (HypervisorAddressWidthInfo.ReadPhysicalAddressWidth() is uint hostPaw &&
                    HypervisorAddressWidthInfo.ToHostMmioCeilingMiB(hostPaw) is ulong directCeilingMb &&
                    directCeilingMb > 0)
                {
                    CoreDiagnostics.Report(
                        "MmioCeilingDetected",
                        TraceEventType.Information,
                        details: $"mib={directCeilingMb},source=hypervisor,bits={hostPaw}");
                    _cachedCeilingMb = directCeilingMb;
                    if (saved != directCeilingMb) MmioSettingsStore.SaveMmioCeilingMb(directCeilingMb);
                    return directCeilingMb;
                }

                if (saved is > 0)
                {
                    _cachedCeilingMb = saved;
                    return saved.Value;
                }

                var layout = await WmiApi.QueryFirstAsync(RealizedSettingsWql(vmId), ReadLayout);
                if (!layout.HasData)
                    throw new CoreOperationException(layout.Success
                        ? ApiResponse.Fail(SR.Mmio_ConfigNotFound, kind: ApiErrorKind.NotFound)
                        : ApiResponse.FromFailure(layout));
                ulong vmLimit = layout.Data.Ceiling(null, vmWidth);
                ulong ceilingMb = await QueryHostMmioCeilingMbAsync(vmId, vmLimit);
                if (ceilingMb > 0)
                {
                    // 目标 VM 自身的上限不代表宿主上限。隔离探测已经占用最高位，避免随后再次折半。
                    if (layout.Data.IsIsolated) return ceilingMb * 2;
                    if (ceilingMb == vmLimit) return ceilingMb;
                    _cachedCeilingMb = ceilingMb;
                    MmioSettingsStore.SaveMmioCeilingMb(ceilingMb);   // 首次测得即持久化，此后不再启 VM 探测
                    return ceilingMb;
                }

                // 探测失败时仅让当前配置操作使用回退值。不要写入进程缓存，
                // 这样后续虚拟机仍有机会重新探测并取得可持久化的真实上限。
                return FallbackCeilingMb;
            }
            finally
            {
                CeilingProbeLock.Release();
            }
        }

        /// <summary>
        /// 逐档探测主机支持的高位 MMIO 上限（MiB）。
        /// 每个候选值都临时写入当前虚拟机并尝试启动；第一个启动成功的值即为上限。
        /// 成功后立即强制关机。返回 0 表示所有候选值均无法启动。
        /// 注意：本方法会临时改写 VM 的 MMIO，调用方随后写入最终配置覆盖它。
        /// </summary>
        private static Task<ulong> QueryHostMmioCeilingMbAsync(Guid vmId, ulong vmLimit) => ProbeCeilingAsync(
            ceilingMb => WmiApi.WithObjectAsync(RealizedSettingsWql(vmId), obj =>
            {
                obj["HighMmioGapBase"] = ceilingMb - ProbeSizeMb;
                obj["HighMmioGapSize"] = ProbeSizeMb;
            }),
            state => WmiApi.InvokeAsync(ComputerSystemWql(vmId), "RequestStateChange", p => p["RequestedState"] = state),
            vmLimit);

        internal static async Task<ulong> ProbeCeilingAsync(Func<ulong, Task<ApiResponse>> configure,
            Func<ushort, Task<ApiResponse>> power, ulong vmLimit)
        {
            foreach (ulong ceilingMb in ProbeCeilingCandidatesMb)
            {
                if (ceilingMb > vmLimit) continue;
                CoreDiagnostics.Report("MmioCeilingProbe", TraceEventType.Verbose, metrics: new(Value: (long)ceilingMb));

                var setResp = await configure(ceilingMb);
                OperationOutcomeUnknownException.ThrowIfUnknown(setResp);
                if (!setResp.Success) continue;

                var startResp = await power(StateEnabled);
                OperationOutcomeUnknownException.ThrowIfUnknown(startResp);
                if (!startResp.Success) continue;

                CoreDiagnostics.Report("MmioCeilingDetected", TraceEventType.Information, metrics: new(Value: (long)ceilingMb));
                var stop = await power(StateDisabled);
                OperationOutcomeUnknownException.ThrowIfUnknown(stop);
                if (!stop.Success)
                    throw new InvalidOperationException(SR.Mmio_ProbeShutdownFailed);

                return ceilingMb;
            }

            return 0;
        }

        private static string RealizedSettingsWql(Guid vmId) =>
            $"SELECT * FROM Msvm_VirtualSystemSettingData WHERE {VmIdentity.SettingsPredicate(vmId)}";

        private static string ComputerSystemWql(Guid vmId) =>
            $"SELECT * FROM Msvm_ComputerSystem WHERE {VmIdentity.ComputerSystemPredicate(vmId)}";
    }
}
