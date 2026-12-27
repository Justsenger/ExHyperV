using System.Diagnostics;
using System.ComponentModel;
using ExHyperV.Tools;
using Microsoft.Win32;

namespace ExHyperV.Services;

/// <summary>读取宿主 Windows 产品类型与版本，管理 IOV 启动配置。</summary>
public static partial class HostProductTypeService
{
    private static string? ReadProductType()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions");
        return key?.GetValue("ProductType")?.ToString();
    }

    /// <summary>读取宿主是否属于服务器产品类型。</summary>
    /// <returns>ProductType 为非 WinNT 值时返回 true；工作站、未取得或读取失败时返回 false。</returns>
    public static bool IsServerSystem()
    {
        try
        {
            string? type = ReadProductType();
            return type != null && !type.Equals("WinNT", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("HostProductTypeProbeFailed", TraceEventType.Verbose, error: ex);
            return false;
        }
    }

    /// <summary>读取宿主真实系统版本标识（EditionID），不受 ProductType 切换影响。</summary>
    /// <returns>64 位注册表中的 EditionID；无法读取时返回空字符串。</returns>
    public static string ReadEditionId()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("EditionID")?.ToString()?.Trim() ?? string.Empty;
        }
        catch (Exception ex)
        {
            CoreDiagnostics.Report("HostEditionProbeFailed", TraceEventType.Verbose, error: ex);
            return string.Empty;
        }
    }

    /// <summary>判断宿主是否为原生 Windows Server（排除企业多会话客户端 ServerRdsh）。</summary>
    /// <returns>真实 EditionID 属于原生 Windows Server 时返回 true，否则返回 false。</returns>
    public static bool IsGenuineServerSystem() => IsGenuineServerEdition(ReadEditionId());

    internal static bool IsGenuineServerEdition(string edition) =>
        edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase) &&
        !edition.Equals("ServerRdsh", StringComparison.OrdinalIgnoreCase);

    private static ApiResponse FailureFromException(Exception error)
    {
        var native = error as Win32Exception;
        return ApiResponse.Fail(error.Message, native?.NativeErrorCode ?? -1,
            native == null ? ApiErrorSource.None : ApiErrorSource.Win32, error,
            error is UnauthorizedAccessException or System.Security.SecurityException || native?.NativeErrorCode is 5 or 1300 or 1314
                ? ApiErrorKind.AccessDenied : ApiErrorKind.OperationFailed);
    }
}
