using Microsoft.Win32;
using ExHyperV.Tools;

namespace ExHyperV.Services
{
    public static partial class HostGpuService
    {
        private const string GpuAssignmentPolicyKey = @"SOFTWARE\Policies\Microsoft\Windows\HyperV";
        private const string DwmPolicyKey = @"SOFTWARE\Microsoft\Windows\Dwm";
        private const string OverlayTestModeValue = "OverlayTestMode";
        private const int OverlayTestModeDisabled = 5;
        private const string GraphicsDriversKey = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";
        private const string HardwareGpuSchedulingModeValue = "HwSchMode";
        private const int HardwareGpuSchedulingDisabled = 1;
        private const int HardwareGpuSchedulingEnabled = 2;
        internal const int HardwareGpuSchedulingMinBuild = 19041;

        /// <summary>读取宿主是否已放宽 GPU 分配限制。</summary>
        /// <returns>成功时两个策略均为 DWORD 0 才返回 true；未配置或其他值返回 false，读取异常返回失败。</returns>
        public static ApiResponse<bool> GetAssignmentRestrictionsRelaxed() => ReadPolicy(() =>
        {
            using var key = Registry.LocalMachine.OpenSubKey(GpuAssignmentPolicyKey);
            return (key?.GetValue("RequireSecureDeviceAssignment"), key?.GetValue("RequireSupportedDeviceAssignment"));
        });

        internal static ApiResponse<bool> ReadPolicy(Func<(object? Secure, object? Supported)> read)
        {
            try
            {
                var values = read();
                return ApiResponse<bool>.Ok(values.Secure is int secure && secure == 0
                    && values.Supported is int supported && supported == 0);
            }
            catch (Exception ex)
            {
                return ApiResponse<bool>.Fail(ex.Message, exception: ex, kind: FailureKind(ex));
            }
        }

        private static ApiErrorKind FailureKind(Exception error) => error is UnauthorizedAccessException or System.Security.SecurityException
            ? ApiErrorKind.AccessDenied : ApiErrorKind.OperationFailed;

        /// <summary>设置是否放宽宿主 GPU 分配限制。</summary>
        /// <param name="relaxed">true 放宽安全和设备支持限制；false 删除这两个覆盖值，恢复系统默认策略。</param>
        /// <returns>两个策略值均完成修改时成功；否则返回失败原因。</returns>
        /// <remarks>写入或删除可能部分完成；第二个值失败时不撤销第一个值。false 表示恢复默认，不恢复此前自定义的值。通过 <see cref="HostGpuService.GetAssignmentRestrictionsRelaxed"/> 读取是否已放宽限制。</remarks>
        public static ApiResponse SetAssignmentRestrictionsRelaxed(bool relaxed) => ChangePolicy(() =>
            {
                if (relaxed)
                {
                    using var key = Registry.LocalMachine.CreateSubKey(GpuAssignmentPolicyKey);
                    if (key == null) throw new InvalidOperationException(SR.HostGpu_AssignmentPolicyKeyOpenFailed);
                    key.SetValue("RequireSecureDeviceAssignment", 0, RegistryValueKind.DWord);
                    key.SetValue("RequireSupportedDeviceAssignment", 0, RegistryValueKind.DWord);
                }
                else
                {
                    using var key = Registry.LocalMachine.OpenSubKey(GpuAssignmentPolicyKey, writable: true);
                    if (key == null) return;
                    key.DeleteValue("RequireSecureDeviceAssignment", throwOnMissingValue: false);
                    key.DeleteValue("RequireSupportedDeviceAssignment", throwOnMissingValue: false);
                }
                InvalidateCache();
            });

        /// <summary>读取宿主机多平面叠加（MPO）的启用配置。</summary>
        /// <returns>成功时 OverlayTestMode 为 DWORD 5 返回 false，缺失或其他值返回 true；读取异常返回失败。</returns>
        /// <remarks>通过 <see cref="HostGpuService.SetMultiPlaneOverlayEnabled(bool)"/> 修改配置，重启宿主机后生效。</remarks>
        public static ApiResponse<bool> IsMultiPlaneOverlayEnabled() => ReadMultiPlaneOverlay(() =>
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(DwmPolicyKey);
            return key?.GetValue(OverlayTestModeValue);
        });

        internal static ApiResponse<bool> ReadMultiPlaneOverlay(Func<object?> read)
        {
            try
            {
                return ApiResponse<bool>.Ok(!(read() is int value && value == OverlayTestModeDisabled));
            }
            catch (Exception ex)
            {
                return ApiResponse<bool>.Fail(ex.Message, exception: ex, kind: FailureKind(ex));
            }
        }

        /// <summary>设置宿主机多平面叠加（MPO）开关，供重启宿主机后生效。</summary>
        /// <param name="enabled">true 删除 OverlayTestMode 覆盖值以恢复系统默认启用；false 写入 DWORD 5 以关闭多平面叠加。</param>
        /// <returns>配置写入结果；修改后需重启宿主机生效。</returns>
        /// <remarks>这是宿主机全局显示配置。关闭后可规避与宿主机显示器共用同一张 GPU 分区时的桌面冻结问题，重启宿主机后生效。</remarks>
        public static ApiResponse SetMultiPlaneOverlayEnabled(bool enabled) => ChangePolicy(() =>
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            if (enabled)
            {
                using var key = baseKey.OpenSubKey(DwmPolicyKey, writable: true);
                key?.DeleteValue(OverlayTestModeValue, throwOnMissingValue: false);
            }
            else
            {
                using var key = baseKey.CreateSubKey(DwmPolicyKey, writable: true);
                if (key == null) throw new InvalidOperationException(SR.HostGpu_MultiPlaneOverlayKeyOpenFailed);
                key.SetValue(OverlayTestModeValue, OverlayTestModeDisabled, RegistryValueKind.DWord);
            }
        });

        /// <summary>判断宿主机硬件加速 GPU 计划（HAGS）开关是否满足 Windows build ≥ 19041 的版本条件。</summary>
        /// <param name="buildNumber">待判断的 Windows 构建号；null 使用当前系统构建号。</param>
        /// <returns>构建号至少为 19041 时为 true。</returns>
        /// <remarks>此结果只检查构建号；物理 GPU 驱动是否支持硬件调度由 Windows 决定。</remarks>
        public static bool IsHardwareGpuSchedulingSupported(int? buildNumber = null) =>
            (buildNumber ?? Environment.OSVersion.Version.Build) >= HardwareGpuSchedulingMinBuild;

        internal static void EnsureHardwareGpuSchedulingSupported(int? buildNumber = null)
        {
            if (!IsHardwareGpuSchedulingSupported(buildNumber)) throw new PlatformNotSupportedException();
        }

        /// <summary>读取宿主机硬件加速 GPU 计划（HAGS）的启用配置。</summary>
        /// <returns>成功时 HwSchMode 为 DWORD 2 返回 true，不存在或其他值返回 false；读取异常返回失败。</returns>
        /// <remarks>修改此开关要求 Windows build ≥ 19041，通过 <see cref="HostGpuService.SetHardwareGpuSchedulingEnabled(bool)"/> 提交并于重启宿主机后生效。</remarks>
        public static ApiResponse<bool> IsHardwareGpuSchedulingEnabled() => ReadHardwareGpuScheduling(() =>
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.OpenSubKey(GraphicsDriversKey);
            return key?.GetValue(HardwareGpuSchedulingModeValue);
        });

        internal static ApiResponse<bool> ReadHardwareGpuScheduling(Func<object?> read)
        {
            try
            {
                return ApiResponse<bool>.Ok(read() is int value && value == HardwareGpuSchedulingEnabled);
            }
            catch (Exception ex)
            {
                return ApiResponse<bool>.Fail(ex.Message, exception: ex, kind: FailureKind(ex));
            }
        }

        /// <summary>设置宿主机硬件加速 GPU 计划（HAGS）开关，供重启宿主机后生效。</summary>
        /// <param name="enabled">true 写入 HwSchMode = 2 启用硬件调度；false 写入 HwSchMode = 1 关闭硬件调度。</param>
        /// <returns>配置写入结果；修改后需重启宿主机生效。</returns>
        /// <remarks>可用条件为 Windows build ≥ 19041；Core 在访问注册表前执行检查。不满足时抛出 PlatformNotSupportedException；注册表操作失败通过响应返回。关闭后退回软件调度，可降低 GPU 分区虚拟机关机或重置时触发调度死锁的风险，但无法彻底消除内核锁序缺陷，重启宿主机后生效。</remarks>
        /// <exception cref="PlatformNotSupportedException">当前系统构建号不满足硬件加速 GPU 计划的版本门槛。</exception>
        public static ApiResponse SetHardwareGpuSchedulingEnabled(bool enabled) => ChangeHardwareGpuScheduling(() =>
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = baseKey.CreateSubKey(GraphicsDriversKey, writable: true);
            if (key == null) throw new InvalidOperationException(SR.HostGpu_HardwareGpuSchedulingKeyOpenFailed);
            key.SetValue(
                HardwareGpuSchedulingModeValue,
                enabled ? HardwareGpuSchedulingEnabled : HardwareGpuSchedulingDisabled,
                RegistryValueKind.DWord);
        });

        internal static ApiResponse ChangeHardwareGpuScheduling(Action change, int? buildNumber = null)
        {
            EnsureHardwareGpuSchedulingSupported(buildNumber);
            return ChangePolicy(change);
        }

        internal static ApiResponse ChangePolicy(Action change)
        {
            try
            {
                change();
                return ApiResponse.Ok();
            }
            catch (Exception ex)
            {
                return ApiResponse.Fail(ex.Message, exception: ex, kind: FailureKind(ex));
            }
        }
    }
}
