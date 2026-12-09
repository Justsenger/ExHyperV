using System.Globalization;
using ExHyperV.Models;
using R = ExHyperV.Properties.Resources;

namespace ExHyperV.Tools;

/// <summary>跨宿主共享的 Core 结构化错误码与修改前置条件多语言消息解析器。</summary>
internal static class CoreErrorMessageResolver
{
    public static string? ResolveConditionReason(VmModificationCondition condition)
    {
        if (condition.CanModify) return null;
        return condition.ReasonCode switch
        {
            ConditionReasonCode.PoweredOffRequired => R.Cond_PoweredOff,
            ConditionReasonCode.DynamicMemoryRunningStartupLocked => R.Cond_DynRamStartup,
            ConditionReasonCode.HostSettingMissing => R.Cond_HostSettingMissing,
            ConditionReasonCode.HostOsVersionTooLow => condition.ReasonArgs.Count >= 2
                ? SR.Common_OsBuildRequired(condition.ReasonArgs[1],condition.ReasonArgs[0])
                : R.Cond_HostSettingMissing,
            ConditionReasonCode.VmConfigVersionTooLow => condition.ReasonArgs.Count >= 2
                ? SR.Common_VmConfigVersionRequiredWithCurrent(condition.ReasonArgs[0],condition.ReasonArgs[1])
                : condition.ReasonArgs.Count >= 1
                    ? SR.Common_VmConfigVersionRequired(condition.ReasonArgs[0])
                    : R.Cond_UnsupportedVmVersion,
            ConditionReasonCode.UnsupportedVmVersion => R.Cond_UnsupportedVmVersion,
            ConditionReasonCode.RequiresGeneration2 => SR.Common_Gen2VmOnly,
            ConditionReasonCode.RequiresGeneration1 => SR.Common_Gen1VmOnly,
            ConditionReasonCode.RequiresX64 => R.Cond_RequiresX64,
            ConditionReasonCode.RequiresArm64 => R.Cond_RequiresArm64,
            ConditionReasonCode.RequiresIntel => R.Cond_RequiresIntel,
            ConditionReasonCode.RequiresAmd => SR.Query_AmdPlatformOnly,
            ConditionReasonCode.RequiresHardwareIsolation => R.Cond_RequiresHardwareIsolation,
            ConditionReasonCode.NestedVirtualizationUnsupportedOnArm64 => SR.Common_Arm64NestedVirtualizationUnsupported,
            ConditionReasonCode.RequiresPerfmonPmu => R.Cond_RequiresPerfmonPmu,
            ConditionReasonCode.RequiresPerfmonPmuAndPoweredOff => SR.Common_CommaPairFormat(R.Cond_RequiresPerfmonPmu,R.Cond_PoweredOff),
            ConditionReasonCode.UnknownSetting => R.Cond_UnknownSetting,
            ConditionReasonCode.UnsupportedBackingTypeHybrid => R.Cond_UnsupportedBackingTypeHybrid,
            ConditionReasonCode.UnsupportedTrackingPerNuma => R.Cond_UnsupportedTrackingPerNuma,
            _ => string.IsNullOrWhiteSpace(condition.Reason)
                ? R.Cond_UnsupportedVmVersion
                : condition.Reason
        };
    }

    public static string ResolveError(ApiResponse response)
        => ResolveDiagnostic(response.DiagnosticCode, response.DiagnosticArgs, response.Exception, response.Error);

    public static string ResolveError<T>(ApiResponse<T> response)
        => ResolveDiagnostic(response.DiagnosticCode, response.DiagnosticArgs, response.Exception, response.Error);

    public static string ResolveException(Exception exception)
    {
        if (exception is CoreOperationException core)
            return ResolveError(core.Result);
        var code = CoreErrorClassifier.ClassifyException(exception);
        return ResolveDiagnostic(code, Array.Empty<string>(), exception, exception.Message);
    }

    public static string ResolveDiagnostic(
        CoreErrorCode diagnosticCode,
        IReadOnlyList<string> args,
        Exception? exception,
        string? rawError)
    {
        switch (diagnosticCode)
        {
            case CoreErrorCode.VmmsCrashedCxlRecovered:
                return R.Err_VmmsCrashedCxlRecovered;
            case CoreErrorCode.VmmsCrashedRecovered:
                return R.Err_VmmsCrashedRecovered;
            case CoreErrorCode.VmmsCrashedVnumaUnrestored:
                return R.Err_VmmsCrashedVnumaUnrestored;
            case CoreErrorCode.VmmsRecoveryFailed:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0])
                    ? string.Format(CultureInfo.CurrentUICulture, R.Err_VmmsRecoveryFailedWithDetail, args[0])
                    : R.Err_VmmsRecoveryFailed;
            case CoreErrorCode.VmmsRecoveredOutcomeUnknown:
                return R.Err_VmmsRecoveredOutcomeUnknown;
            case CoreErrorCode.VmmsUnavailableOrShuttingDown:
                return R.Err_VmmsUnavailable;
            case CoreErrorCode.AccessDenied:
                return R.Err_AccessDenied;
            case CoreErrorCode.NotFound:
                return R.Err_NotFound;
            case CoreErrorCode.Unsupported:
                return !string.IsNullOrWhiteSpace(rawError)
                    ? rawError.Trim()
                    : R.Err_Unsupported;
            case CoreErrorCode.InvalidState:
                return R.Err_InvalidState;
            case CoreErrorCode.OperationTimedOut:
                return R.Err_TimedOut;
            case CoreErrorCode.OperationCancelled:
                return R.Err_Cancelled;
            case CoreErrorCode.ReadBackUnavailable:
                return R.Err_ReadBackUnavailable;
            case CoreErrorCode.ReadBackMismatch:
                return args.Count >= 3
                    ? string.Format(CultureInfo.CurrentUICulture, R.Err_ReadBackMismatch, args[0], args[1], args[2])
                    : Innermost(rawError, exception);
            case CoreErrorCode.InsufficientMemory:
                return ResolveInsufficientMemoryMessage(args);
            case CoreErrorCode.FileInUse:
                return R.Err_FileInUse;
            case CoreErrorCode.FileNotFound:
                return !string.IsNullOrWhiteSpace(rawError)
                    ? rawError.Trim()
                    : R.Err_FileNotFound;
            case CoreErrorCode.DiskFull:
                return R.Err_DiskFull;
            case CoreErrorCode.DifferencingParentNotFound:
                return R.Err_DifferencingParentNotFound;
            case CoreErrorCode.VirtualSwitchNotFound:
                return R.Err_VirtualSwitchNotFound;
            case CoreErrorCode.StartFailedProcessorTopology:
                return args.Count >= 2 && !string.IsNullOrWhiteSpace(args[0]) && !string.IsNullOrWhiteSpace(args[1])
                    ? string.Format(CultureInfo.CurrentUICulture, R.Err_StartFailedProcessorTopology, args[0], args[1])
                    : R.Err_StartFailedUnsupported;
            case CoreErrorCode.RuntimeMemoryResizeFailed:
                return R.Err_RuntimeMemoryResizeFailed;
            case CoreErrorCode.StartFailedGen1OnArm64:
                return R.Err_StartFailedGen1OnArm64;
            case CoreErrorCode.StartUnsupportedWithSuspects:
                if (args.Count > 0)
                {
                    string list = string.Join(R.Common_ListSeparator,
                        args.Where(a => !string.IsNullOrWhiteSpace(a)).Select(ResolveSuspectName));
                    if (!string.IsNullOrWhiteSpace(list))
                        return string.Format(CultureInfo.CurrentUICulture, R.Err_StartUnsupportedWithSuspects, list);
                }
                return R.Err_StartFailedUnsupported;
            case CoreErrorCode.StartFailedUnsupported:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0])
                    ? $"{R.Err_StartFailedUnsupported}\n{args[0]}"
                    : R.Err_StartFailedUnsupported;
            case CoreErrorCode.PartialVnumaDisableFailed:
                return string.Format(CultureInfo.CurrentUICulture, R.Err_PartialVnumaDisable,
                    args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : Innermost(rawError, exception));
            case CoreErrorCode.PartialVnumaRestoreFailed:
                return string.Format(CultureInfo.CurrentUICulture, R.Err_PartialVnumaRestore,
                    args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : Innermost(rawError, exception));
            case CoreErrorCode.GuardianMetadataRequired:
                return R.Err_GuardianMetadataRequired;
            case CoreErrorCode.InvalidParameter:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) && !ContainsCjkWhenNonChinese(args[0])
                    ? args[0]
                    : (!string.IsNullOrWhiteSpace(rawError) && !ContainsCjkWhenNonChinese(rawError) ? rawError : R.Err_InvalidParameter);
            case CoreErrorCode.MethodFailed:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) && !ContainsCjkWhenNonChinese(args[0])
                    ? args[0]
                    : (!string.IsNullOrWhiteSpace(rawError) && !ContainsCjkWhenNonChinese(rawError) ? rawError : R.Err_MethodFailed);
            default:
                return Innermost(rawError, exception);
        }
    }

    private static bool ContainsCjkWhenNonChinese(string text)
    {
        if (CultureInfo.CurrentUICulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return false;
        foreach (char ch in text)
        {
            if (ch is >= '\u4E00' and <= '\u9FFF')
                return true;
        }
        return false;
    }

    private static string ResolveInsufficientMemoryMessage(IReadOnlyList<string> args)
    {
        if (args.Count >= 4
            && long.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long requiredMiB)
            && long.TryParse(args[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long availableMiB)
            && long.TryParse(args[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long totalMiB)
            && long.TryParse(args[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out long deficitMiB)
            && totalMiB > 0)
        {
            if (requiredMiB > totalMiB)
                return string.Format(CultureInfo.CurrentUICulture, R.Err_InsufficientMemoryExceedsTotal, Math.Max(1L, deficitMiB), availableMiB, totalMiB);
            if (deficitMiB > 0)
                return string.Format(CultureInfo.CurrentUICulture, R.Err_InsufficientMemoryDeficit, deficitMiB, availableMiB, totalMiB);
            return string.Format(CultureInfo.CurrentUICulture, R.Err_InsufficientMemoryOverhead, availableMiB, totalMiB);
        }

        return args.Count > 0
            && long.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long configuredMiB)
            && configuredMiB > 0
            ? string.Format(CultureInfo.CurrentUICulture, R.Err_InsufficientMemoryWithSize, configuredMiB)
            : R.Err_InsufficientMemory;
    }

    private static string ResolveSuspectName(string token) => token switch
    {
        "SGX" => R.Suspect_SGX,
        "CXL" => R.Suspect_CXL,
        "HugePages1Gb" => R.Suspect_HugePages1Gb,
        "MemEncryption" => R.Suspect_MemEncryption,
        "IntelPerfmon" => R.Suspect_IntelPerfmon,
        "HwIsolation" => R.Suspect_HwIsolation,
        "ApicMode" => R.Suspect_ApicMode,
        "LpiMode" => R.Suspect_LpiMode,
        "NestedVirt" => R.Suspect_NestedVirt,
        _ => token
    };

    private static string Innermost(string? rawError, Exception? exception)
    {
        if (!string.IsNullOrWhiteSpace(rawError)) return rawError.Trim();
        var ex = exception;
        while (ex?.InnerException != null) ex = ex.InnerException;
        if (!string.IsNullOrWhiteSpace(ex?.Message)) return ex.Message.Trim();
        return R.Err_GenericDefault;
    }
}
