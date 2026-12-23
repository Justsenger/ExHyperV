using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ExHyperV.Tools;

// 查询本机 Windows Hypervisor Platform 的运行可用性，不读取下次启动的 BCD 配置。
// ARM64 的 WHP 接口从 26100.3915 起受支持。较早的系统仍可查询 WMI。
internal static class HypervisorPlatformInfo
{
    internal static bool LegacyArm64 => RuntimeInformation.OSArchitecture == Architecture.Arm64 &&
        !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100, 3915);

    // 来宾也可能报告 HypervisorPresent。管理能力仍须由 VMMS 和 WMI 分别确认。
    internal static bool? Read() => Read(
        !LegacyArm64 && RuntimeInformation.OSArchitecture == RuntimeInformation.ProcessArchitecture,
        Query, TryReadWmiHypervisorPresent);

    internal static bool? Read(bool canUseWhp, Func<(int Status, uint Written, ulong Value)> query,
        Func<bool?> fallback) => canUseWhp ? Read(query, fallback) : fallback();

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
