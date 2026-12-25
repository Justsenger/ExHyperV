using System.ComponentModel;
using System.Management;
using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using ExHyperV.Services;

namespace ExHyperV.Core.Tests.TestExecution;

internal static partial class HostReadApiCases
{
    internal static bool Supports(string api) => api is "HyperVHostService.GetVmmsStatus()" or "HyperVHostService.IsHypervisorPresent()"
        or "HyperVHostService.IsHyperVWmiNamespaceAvailable()"
        or "HostNvmeService.IsNativeNvmeEnabled()" or "HostOpenHclService.IsFirmwareLoadFromFileEnabled()"
        or "HostGpuService.IsMultiPlaneOverlayEnabled()" or "HostGpuService.IsHardwareGpuSchedulingEnabled()"
        or "HostProductTypeService.GetIovState()" or "HostProductTypeService.SetIovEnabled()"
        or "HostProductTypeService.IsServerSystem()" or "HostProductTypeService.ReadEditionId()"
        or "HostProductTypeService.IsGenuineServerSystem()" or "HostProductTypeService.IsServerSwitchApplicable()"
        or "HostProcessorPlatformService.GetManufacturersAsync()"
        or "HostDiskService.GetHostOpticalDrivesAsync()" or "HyperVHostService.IsIommuEnabled()"
        or "HyperVHostService.IsVirtualizationEnabled()";

    internal static void Run(string api, ApiCaseContext context)
    {
        switch (api)
        {
            case "HostProductTypeService.GetIovState()":
            case "HostProductTypeService.SetIovEnabled()":
            {
                var state = context.Call(HostProductTypeService.GetIovState);
                context.Require(state.HasData && Enum.IsDefined(state.Data), state.Error);
                if (api == "HostProductTypeService.SetIovEnabled()")
                {
                    if (state.Data != HostIovState.NativeServer)
                        throw new ApiCheckSkippedException("客户端写入仅在隔离虚拟机内验证");
                    var result = context.Call(() => HostProductTypeService.SetIovEnabled(true));
                    context.Require(result.Success, result.Error);
                    context.Equal(HostIovState.NativeServer, context.Call(HostProductTypeService.GetIovState).Data, "服务器状态保持不变");
                }
                break;
            }
            case "HostNvmeService.IsNativeNvmeEnabled()":
            {
                bool value = ReadRegistry(@"SYSTEM\CurrentControlSet\Policies\Microsoft\FeatureManagement\Overrides", "1176759950") is int number && number == 1;
                var response = context.Call(HostNvmeService.IsNativeNvmeEnabled);
                context.Require(response.HasData, "读取覆盖值成功：" + response.Error);
                context.Equal(value, response.Data, "NVMe 配置与原始注册表值对照");
                break;
            }
            case "HostGpuService.IsMultiPlaneOverlayEnabled()":
            {
                bool value = !(ReadRegistry(@"SOFTWARE\Microsoft\Windows\Dwm", "OverlayTestMode") is int number && number == 5);
                var response = context.Call(HostGpuService.IsMultiPlaneOverlayEnabled);
                context.Require(response.HasData, "读取多平面叠加配置成功：" + response.Error);
                context.Equal(value, response.Data, "多平面叠加配置与原始注册表值对照");
                break;
            }
            case "HostGpuService.IsHardwareGpuSchedulingEnabled()":
            {
                bool value = ReadRegistry(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") is int number && number == 2;
                var response = context.Call(HostGpuService.IsHardwareGpuSchedulingEnabled);
                context.Require(response.HasData, "读取硬件加速 GPU 计划配置成功：" + response.Error);
                context.Equal(value, response.Data, "硬件加速 GPU 计划配置与原始注册表值对照");
                break;
            }
            case "HostOpenHclService.IsFirmwareLoadFromFileEnabled()":
            {
                bool value = ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Virtualization", "AllowFirmwareLoadFromFile") is int number && number == 1;
                context.Equal(value, context.Call(HostOpenHclService.IsFirmwareLoadFromFileEnabled), "固件加载策略与原始注册表值对照");
                break;
            }
            case "HostProductTypeService.IsServerSystem()":
            {
                var value = ReadRegistry(@"SYSTEM\CurrentControlSet\Control\ProductOptions", "ProductType") as string;
                if (value is null) throw new ApiCheckSkippedException("系统产品类型缺少独立基准。");
                context.Equal(!value.Equals("WinNT", StringComparison.OrdinalIgnoreCase), context.Call(HostProductTypeService.IsServerSystem), "系统产品类型 " + value);
                break;
            }
            case "HostProductTypeService.ReadEditionId()":
            {
                string expected = (ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string)?.Trim() ?? string.Empty;
                context.Equal(expected, context.Call(HostProductTypeService.ReadEditionId), "64 位注册表真实 EditionID 对照");
                break;
            }
            case "HostProductTypeService.IsGenuineServerSystem()":
            {
                string edition = (ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string)?.Trim() ?? string.Empty;
                bool expected = edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase) && !edition.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase);
                context.Equal(expected, context.Call(HostProductTypeService.IsGenuineServerSystem), "原生 Windows Server 判定：" + edition);
                break;
            }
            case "HostProductTypeService.IsServerSwitchApplicable()":
            {
                string edition = (ReadRegistry(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") as string)?.Trim() ?? string.Empty;
                bool genuineServer = edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase) && !edition.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase);
                bool excluded = string.IsNullOrWhiteSpace(edition) || genuineServer
                    || edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase)
                    || edition.Equals("Professional", StringComparison.OrdinalIgnoreCase)
                    || edition.Equals("ProfessionalN", StringComparison.OrdinalIgnoreCase)
                    || edition.Equals("Enterprise", StringComparison.OrdinalIgnoreCase)
                    || edition.Equals("EnterpriseN", StringComparison.OrdinalIgnoreCase);
                context.Equal(!excluded, context.Call(HostProductTypeService.IsServerSwitchApplicable), "系统服务器标识切换适用性：" + edition);
                break;
            }
            case "HostProcessorPlatformService.GetManufacturersAsync()":
            {
                var baseline = Query("root/cimv2", "SELECT Manufacturer FROM Win32_Processor", row => Convert.ToString(row["Manufacturer"])!.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
                var result = context.Call(() => HostProcessorPlatformService.GetManufacturersAsync().GetAwaiter().GetResult());
                context.Require(result.Success, "厂商查询成功：" + result.Error);
                context.Sequence(baseline, result.Data ?? [], "厂商去重与排序");
                break;
            }
            case "HostDiskService.GetHostOpticalDrivesAsync()":
            {
                var baseline = Query("root/cimv2", "SELECT PNPDeviceID,Drive,Caption FROM Win32_CDROMDrive", row => (Id: Convert.ToString(row["PNPDeviceID"]) ?? "", Drive: Convert.ToString(row["Drive"]) ?? "", Name: Convert.ToString(row["Caption"]) ?? ""))
                    .Where(p => p.Id.Length > 0).OrderBy(p => p.Id).ToArray();
                var result = context.Call(() => HostDiskService.GetHostOpticalDrivesAsync().GetAwaiter().GetResult());
                context.Require(result.Success, "光驱查询成功：" + result.Error);
                context.Sequence(baseline, (result.Data ?? []).Select(p => (p.PnpDeviceId, p.Drive, p.Model)).OrderBy(p => p.PnpDeviceId), "光驱身份、盘符与名称，零设备也是有效清单");
                break;
            }
            case "HyperVHostService.IsIommuEnabled()":
            {
                var values = Query("root/Microsoft/Windows/DeviceGuard", "SELECT AvailableSecurityProperties FROM Win32_DeviceGuard", row =>
                    ((Array?)row["AvailableSecurityProperties"])?.Cast<object>().Select(Convert.ToUInt32).ToArray() ?? []);
                context.Equal(values.Any(v => v.Contains(3u)), context.Call(HyperVHostService.IsIommuEnabled), "独立 DeviceGuard 属性代码 3");
                break;
            }
            case "HyperVHostService.IsVirtualizationEnabled()":
            {
                bool expectedValue;
                if (RuntimeInformation.OSArchitecture == Architecture.Arm64)
                    expectedValue = Query("root/cimv2", "SELECT VMMonitorModeExtensions FROM Win32_Processor", row => Convert.ToBoolean(row["VMMonitorModeExtensions"])).Any(v => v);
                else if (System.Runtime.Intrinsics.X86.X86Base.IsSupported)
                {
                    var leaf = System.Runtime.Intrinsics.X86.X86Base.CpuId(1, 0);
                    if ((leaf.Ecx & int.MinValue) == 0)
                        expectedValue = Query("root/cimv2", "SELECT VirtualizationFirmwareEnabled FROM Win32_Processor", row => Convert.ToBoolean(row["VirtualizationFirmwareEnabled"])).Any(v => v);
                    else
                    {
                        var vendor = System.Runtime.Intrinsics.X86.X86Base.CpuId(0x40000000, 0);
                        bool root = vendor.Ebx == 0x7263694D && vendor.Ecx == 0x666F736F && vendor.Edx == 0x76482074
                            && (System.Runtime.Intrinsics.X86.X86Base.CpuId(0x40000003, 0).Ebx & 1) != 0;
                        bool svm = unchecked((uint)System.Runtime.Intrinsics.X86.X86Base.CpuId(unchecked((int)0x80000000), 0).Eax) >= 0x80000001
                            && (System.Runtime.Intrinsics.X86.X86Base.CpuId(unchecked((int)0x80000001), 0).Ecx & 4) != 0;
                        expectedValue = root || (leaf.Ecx & 32) != 0 || svm;
                    }
                }
                else throw new ApiCheckSkippedException("当前进程架构缺少 CPUID 基准，请使用本机架构发布包。");
                context.Equal(expectedValue, context.Call(HyperVHostService.IsVirtualizationEnabled), "系统固件标志与处理器虚拟化权限对照");
                break;
            }
            case "HyperVHostService.GetVmmsStatus()":
            {
                int before = ReadVmms();
                int result = context.Call(HyperVHostService.GetVmmsStatus);
                int after = ReadVmms();
                if (before != after) throw new ApiCheckSkippedException("VMMS 在采样期间改变状态，本项留待复测。");
                context.Equal(before, result, "独立服务控制管理器：运行=1，其他已安装状态=2，缺席=0");
                break;
            }
            case "HyperVHostService.IsHypervisorPresent()":
            {
                bool expected = ReadHypervisor();
                bool actual = context.Call(HyperVHostService.IsHypervisorPresent);
                context.Equal(expected, actual, "系统 HypervisorPresent 与 Core 结果");
                break;
            }
            case "HyperVHostService.IsHyperVWmiNamespaceAvailable()":
            {
                bool baseline = ReadManagementService();
                bool availability = context.Call(HyperVHostService.IsHyperVWmiNamespaceAvailable);
                if (baseline != ReadManagementService()) throw new ApiCheckSkippedException("管理服务在采样期间变化，本项留待复测。");
                context.Equal(baseline, availability, "独立查询管理服务的可访问性");
                break;
            }
        }
    }

    private static object? ReadRegistry(string path, string name)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = root.OpenSubKey(path);
        return key?.GetValue(name);
    }

    private static List<T> Query<T>(string scope, string sql, Func<ManagementObject, T> map)
    {
        using var searcher = new ManagementObjectSearcher(scope, sql);
        using var rows = searcher.Get();
        var result = new List<T>();
        foreach (ManagementObject row in rows) using (row) result.Add(map(row));
        return result;
    }

    private static Dictionary<Guid, string> ReadPowerPlans()
    {
        var result = new Dictionary<Guid, string>();
        foreach (Match match in Regex.Matches(PowerCfg("/list"), @"(?im)([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})\s+\((.*)\)"))
            result.Add(Guid.Parse(match.Groups[1].Value), match.Groups[2].Value);
        if (result.Count == 0) throw new ApiCheckSkippedException("powercfg 未提供可解析的计划基准。");
        return result;
    }

    private static string PowerCfg(string argument)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("powercfg 启动失败。");
        var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10000)) { process.Kill(true); throw new TimeoutException("powercfg 查询超时。"); }
        if (process.ExitCode != 0) throw new IOException(error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult();
    }

    private static bool ReadHypervisor()
    {
        using var query = new ManagementObjectSearcher("root/cimv2", "SELECT HypervisorPresent FROM Win32_ComputerSystem");
        using var rows = query.Get();
        bool found = false, present = false;
        foreach (ManagementObject row in rows) using (row) { found = true; present |= Convert.ToBoolean(row["HypervisorPresent"]); }
        if (!found) throw new ApiCheckSkippedException("独立系统基准返回空清单，保留为待复测。");
        return present;
    }

    private static bool ReadManagementService()
    {
        try
        {
            using var query = new ManagementObjectSearcher("root/virtualization/v2", "SELECT Name FROM Msvm_VirtualSystemManagementService");
            using var rows = query.Get();
            bool found = false;
            foreach (ManagementObject row in rows) using (row) found = true;
            return found;
        }
        catch (ManagementException error) when (error.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass or ManagementStatus.AccessDenied) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static int ReadVmms()
    {
        var manager = OpenSCManager(null, null, 1);
        if (manager == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var service = OpenService(manager, "vmms", 4);
            if (service == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                return error == 1060 ? 0 : throw new Win32Exception(error);
            }
            try
            {
                if (!QueryServiceStatus(service, out var status)) throw new Win32Exception(Marshal.GetLastWin32Error());
                return status.CurrentState == 4 ? 1 : 2;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(manager); }
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceStatus { public uint Type, CurrentState, Accepted, Win32Exit, ServiceExit, Checkpoint, WaitHint; }
    [LibraryImport("advapi32.dll", EntryPoint = "OpenSCManagerW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial IntPtr OpenSCManager(string? machine, string? database, uint access);
    [LibraryImport("advapi32.dll", EntryPoint = "OpenServiceW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)] private static partial IntPtr OpenService(IntPtr manager, string name, uint access);
    [LibraryImport("advapi32.dll", SetLastError = true)][return: MarshalAs(UnmanagedType.Bool)] private static partial bool QueryServiceStatus(IntPtr service, out ServiceStatus status);
    [LibraryImport("advapi32.dll")][return: MarshalAs(UnmanagedType.Bool)] private static partial bool CloseServiceHandle(IntPtr handle);
}
