using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

// 查询本机 Windows Hypervisor Platform 的运行可用性，不读取下次启动的 BCD 配置。
// ARM64 公开支持起点为 Windows 11 24H2 26100.3915，旧系统或缺少组件时保留未知。
internal static class HypervisorPlatformInfo
{
    internal static bool? Read()
    {
        // 跨架构转译进程（如 ARM64 Windows 上运行 x64 进程）无法加载原生 WinHvPlatform.dll，直接回退 WMI。
        if (RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture)
            return TryReadWmiHypervisorPresent();
        if (RuntimeInformation.OSArchitecture == Architecture.Arm64 &&
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100, 3915))
            return null;
        return Read(Query, TryReadWmiHypervisorPresent);
    }

    internal static bool? Read(Func<(int Status, uint Written, ulong Value)> query)
        => Read(query, fallback: null);

    internal static bool? Read(Func<(int Status, uint Written, ulong Value)> query, Func<bool?>? fallback)
    {
        try
        {
            var result = query();
            // HypervisorPresent 输出为 Windows BOOL（4 字节），其他长度或值不作推断。
            if (result.Status != 0 || result.Written != sizeof(int) || result.Value > 1)
                return null;
            return result.Value == 1;
        }
        catch (Exception error) when (error is BadImageFormatException or DllNotFoundException)
        {
            CoreDiagnostics.Report("PlatformQueryUnavailable", error: error);
            return fallback?.Invoke();
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("PlatformQueryUnavailable", error: error);
            return null;
        }
    }

    private static bool? TryReadWmiHypervisorPresent()
    {
        try
        {
            var response = WmiApi.QueryAsync(
                "SELECT HypervisorPresent FROM Win32_ComputerSystem",
                obj => obj["HypervisorPresent"] as bool?,
                WmiScope.CimV2).GetAwaiter().GetResult();
            if (!response.Success || response.Data is null)
                return null;
            foreach (bool? present in response.Data)
            {
                if (present.HasValue)
                    return present.Value;
            }
            return null;
        }
        catch (Exception error)
        {
            CoreDiagnostics.Report("PlatformQueryUnavailable", error: error);
            return null;
        }
    }

    private static (int, uint, ulong) Query()
    {
        ulong value = 0;
        int status = WHvGetCapability(0, ref value, sizeof(ulong), out uint written);
        return (status, written, value);
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("WinHvPlatform.dll", ExactSpelling = true)]
    private static extern int WHvGetCapability(int capabilityCode, ref ulong capabilityBuffer,
        uint capabilityBufferSizeInBytes, out uint writtenSizeInBytes);
}
