using System.Diagnostics;
using System.Runtime.InteropServices;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

/// <summary>宿主机 IOV 启动配置，不代表硬件支持或本次启动已生效。</summary>
public enum HostIovState
{
    /// <summary>当前平台不支持。</summary>
    Unsupported,
    /// <summary>服务器系统原生支持。</summary>
    NativeServer,
    /// <summary>已通过注册表开启。</summary>
    EnabledViaRegistry,
    /// <summary>已通过启动项开启。</summary>
    EnabledViaBcd,
    /// <summary>未开启。</summary>
    Disabled
}

internal enum HostIovPendingKind
{
    None,
    Enable,
    Disable
}

public static partial class HostProductTypeService
{
    private const string HypervisorPath = @"SYSTEM\CurrentControlSet\Control\Hypervisor";
    private const string IovValue = "EnableIov";

    // 当且仅当 x64 宿主机运行于 Hyper-V 根分区且硬件 IOMMU 就绪时，
    // 通过 CPUID 0x40000006 EAX bit 4（DMA Remapping）判断本次启动中系统直通策略是否已生效。
    // 当 IOMMU 不可用、Hyper-V 未运行或平台为 ARM64 时返回 null，避免误判为待重启。
    internal static bool? TryGetIovRuntimeActive(bool iommuAvailable)
    {
        if (!iommuAvailable || RuntimeInformation.OSArchitecture != Architecture.X64 || !CpuId.Supported)
            return null;
        try
        {
            if (!CpuId.HypervisorPresent() || !CpuId.IsHyperVRootPartition())
                return null;
            return CpuId.IsHypervisorDmaRemappingAvailable();
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("IommuProbeFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
    }

    internal static HostIovPendingKind ResolveIovPending(
        HostIovState? configuredState,
        bool? runtimeActive,
        HostIovPendingKind sessionPending)
    {
        return configuredState switch
        {
            HostIovState.EnabledViaRegistry or HostIovState.EnabledViaBcd => runtimeActive switch
            {
                false => HostIovPendingKind.Enable,
                true => HostIovPendingKind.None,
                null => sessionPending == HostIovPendingKind.Enable ? HostIovPendingKind.Enable : HostIovPendingKind.None
            },
            HostIovState.Disabled => runtimeActive switch
            {
                true => HostIovPendingKind.Disable,
                false => HostIovPendingKind.None,
                null => sessionPending == HostIovPendingKind.Disable ? HostIovPendingKind.Disable : HostIovPendingKind.None
            },
            _ => HostIovPendingKind.None
        };
    }

    internal static HostIovState IovRoute(Architecture architecture, bool supportedBuild, bool modernBuild, string? product)
    {
        if (!supportedBuild || architecture is not (Architecture.X64 or Architecture.Arm64))
            return HostIovState.Unsupported;
        if (string.Equals(product, "ServerNT", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(product, "LanmanNT", StringComparison.OrdinalIgnoreCase))
            return HostIovState.NativeServer;
        if (!string.Equals(product, "WinNT", StringComparison.OrdinalIgnoreCase))
            return HostIovState.Unsupported;
        return architecture == Architecture.X64 && modernBuild
            ? HostIovState.EnabledViaRegistry : HostIovState.EnabledViaBcd;
    }

    private static HostIovState CurrentRoute() => IovRoute(RuntimeInformation.OSArchitecture,
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 14393),
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000),
        OperatingSystem.IsWindows() ? ReadProductType() : null);

    /// <summary>读取宿主机 IOV 启动配置，不检查硬件能力。</summary>
    /// <returns>配置来源或平台状态，读取失败时返回错误。</returns>
    public static ApiResponse<HostIovState> GetIovState()
    {
        try
        {
            var route = CurrentRoute();
            if (route is HostIovState.Unsupported or HostIovState.NativeServer)
                return ApiResponse<HostIovState>.Ok(route);
            return ReadIovState(route, route == HostIovState.EnabledViaRegistry ? ReadIovValue() : null, () => BcdStoreClient.ReadString());
        }
        catch (Exception ex)
        {
            var error = FailureFromException(ex);
            return ApiResponse<HostIovState>.Fail(error.Error, error.Code, error.ErrorSource, ex, error.ErrorKind);
        }
    }

    internal static ApiResponse<HostIovState> ReadIovState(HostIovState route, object? registry, Func<ApiResponse<string>> readBcd)
    {
        if (route == HostIovState.EnabledViaRegistry && registry is int value && value != 0)
            return ApiResponse<HostIovState>.Ok(route);
        var bcd = readBcd();
        if (!bcd.Success)
            return ApiResponse<HostIovState>.Fail(bcd.Error, bcd.Code, bcd.ErrorSource, bcd.Exception, bcd.ErrorKind);
        return ApiResponse<HostIovState>.Ok(bcd.HasData && string.Equals(bcd.Data, "ServerNT", StringComparison.OrdinalIgnoreCase)
            ? HostIovState.EnabledViaBcd : HostIovState.Disabled);
    }

    /// <summary>设置宿主机 IOV 启动配置，重启后生效。不会修改系统产品类型或自动重启。</summary>
    /// <param name="enabled">开启时按平台写入注册表或当前启动项，关闭时删除两处配置。</param>
    /// <returns>回读校验结果。服务器系统不写入，清理不完整时返回失败。</returns>
    public static ApiResponse SetIovEnabled(bool enabled)
    {
        try
        {
            var route = CurrentRoute();
            if (route is HostIovState.Unsupported or HostIovState.NativeServer)
                return ChangeIov(route, enabled, WriteIovValue, WriteIovBcd);

            using var mutex = new Mutex(false, @"Global\ExHyperV.HostIov");
            bool acquired;
            try { acquired = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) return ApiResponse.Fail(SR.Common_HostSharedLockAcquireFailed, kind: ApiErrorKind.Conflict);
            try { return ChangeIov(route, enabled, WriteIovValue, WriteIovBcd); }
            finally { mutex.ReleaseMutex(); }
        }
        catch (Exception ex) { return FailureFromException(ex); }
    }

    internal static ApiResponse ChangeIov(HostIovState route, bool enabled, Func<bool, ApiResponse> registry, Func<bool, ApiResponse> bcd)
    {
        if (route == HostIovState.NativeServer) return ApiResponse.Ok();
        if (route is not (HostIovState.EnabledViaRegistry or HostIovState.EnabledViaBcd))
            return ApiResponse.Fail(SR.ProductType_IovUnsupportedPlatform, kind: ApiErrorKind.Unsupported);
        if (enabled) return route == HostIovState.EnabledViaRegistry ? registry(true) : bcd(true);

        var first = registry(false);
        var second = bcd(false);
        if (first.Success && second.Success) return ApiResponse.Ok();
        var failure = first.Success ? second : first;
        return ApiResponse.Fail($"{first.Error} {second.Error}".Trim(), failure.Code, failure.ErrorSource,
            failure.Exception, ApiErrorKind.CleanupRequired);
    }

    private static ApiResponse WriteIovBcd(bool enabled)
        => enabled ? BcdStoreClient.SetString("ServerNT") : BcdStoreClient.Delete();

    private static object? ReadIovValue()
    {
        using var key = Registry.LocalMachine.OpenSubKey(HypervisorPath);
        return key?.GetValue(IovValue, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    private static ApiResponse WriteIovValue(bool enabled)
    {
        try
        {
            using var key = enabled ? Registry.LocalMachine.CreateSubKey(HypervisorPath)
                : Registry.LocalMachine.OpenSubKey(HypervisorPath, writable: true);
            if (enabled) key!.SetValue(IovValue, 1, RegistryValueKind.DWord);
            else key?.DeleteValue(IovValue, throwOnMissingValue: false);
            return (enabled ? ReadIovValue() is 1 : ReadIovValue() == null)
                ? ApiResponse.Ok() : ApiResponse.Fail(SR.ProductType_IovRegistryVerificationFailed, kind: ApiErrorKind.Conflict);
        }
        catch (Exception ex) { return FailureFromException(ex); }
    }
}
