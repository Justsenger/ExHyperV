using System.Globalization;
using ExHyperV.Models;

namespace ExHyperV.Tools;

/// <summary>跨宿主共享的 Core 结构化错误码与修改前置条件多语言消息解析器。</summary>
internal static class CoreErrorMessageResolver
{
    private static CultureInfo EffectiveUiCulture => SR.Culture ?? CultureInfo.CurrentUICulture;

    public static string? ResolveConditionReason(VmModificationCondition condition)
    {
        if (condition.CanModify) return null;
        return condition.ReasonCode switch
        {
            ConditionReasonCode.PoweredOffRequired => SR.Cond_PoweredOff,
            ConditionReasonCode.DynamicMemoryRunningStartupLocked => SR.Cond_DynRamStartup,
            ConditionReasonCode.HostSettingMissing => SR.Cond_HostSettingMissing,
            ConditionReasonCode.HostOsVersionTooLow => condition.ReasonArgs.Count >= 2
                ? SR.Common_OsBuildRequired(condition.ReasonArgs[1],condition.ReasonArgs[0])
                : SR.Cond_HostSettingMissing,
            ConditionReasonCode.VmConfigVersionTooLow => condition.ReasonArgs.Count >= 2
                ? SR.Common_VmConfigVersionRequiredWithCurrent(condition.ReasonArgs[0],condition.ReasonArgs[1])
                : condition.ReasonArgs.Count >= 1
                    ? SR.Common_VmConfigVersionRequired(condition.ReasonArgs[0])
                    : SR.Cond_UnsupportedVmVersion,
            ConditionReasonCode.UnsupportedVmVersion => SR.Cond_UnsupportedVmVersion,
            ConditionReasonCode.RequiresGeneration2 => SR.Common_Gen2VmOnly,
            ConditionReasonCode.RequiresGeneration1 => SR.Common_Gen1VmOnly,
            ConditionReasonCode.RequiresX64 => SR.Cond_RequiresX64,
            ConditionReasonCode.RequiresArm64 => SR.Cond_RequiresArm64,
            ConditionReasonCode.RequiresIntel => SR.Cond_RequiresIntel,
            ConditionReasonCode.RequiresAmd => SR.Query_AmdPlatformOnly,
            ConditionReasonCode.RequiresHardwareIsolation => SR.Cond_RequiresHardwareIsolation,
            ConditionReasonCode.NestedVirtualizationUnsupportedOnArm64 => SR.Common_Arm64NestedVirtualizationUnsupported,
            ConditionReasonCode.RequiresPerfmonPmu => SR.Cond_RequiresPerfmonPmu,
            ConditionReasonCode.RequiresPerfmonPmuAndPoweredOff => SR.Common_CommaPairFormat(SR.Cond_RequiresPerfmonPmu,SR.Cond_PoweredOff),
            ConditionReasonCode.UnknownSetting => SR.Cond_UnknownSetting,
            ConditionReasonCode.UnsupportedBackingTypeHybrid => SR.Cond_UnsupportedBackingTypeHybrid,
            ConditionReasonCode.UnsupportedTrackingPerNuma => SR.Cond_UnsupportedTrackingPerNuma,
            _ => string.IsNullOrWhiteSpace(condition.Reason)
                ? SR.Cond_UnsupportedVmVersion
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
                return SR.Err_VmmsCrashedCxlRecovered;
            case CoreErrorCode.VmmsCrashedRecovered:
                return SR.Err_VmmsCrashedRecovered;
            case CoreErrorCode.VmmsCrashedVnumaUnrestored:
                return SR.Err_VmmsCrashedVnumaUnrestored;
            case CoreErrorCode.VmmsRecoveryFailed:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0])
                    ? string.Format(EffectiveUiCulture, SR.Err_VmmsRecoveryFailedWithDetail, args[0])
                    : SR.Err_VmmsRecoveryFailed;
            case CoreErrorCode.VmmsRecoveredOutcomeUnknown:
                return SR.Err_VmmsRecoveredOutcomeUnknown;
            case CoreErrorCode.VmmsUnavailableOrShuttingDown:
                return SR.Err_VmmsUnavailable;
            case CoreErrorCode.AccessDenied:
                return SR.Err_AccessDenied;
            case CoreErrorCode.NotFound:
                return SR.Err_NotFound;
            case CoreErrorCode.Unsupported:
                return !string.IsNullOrWhiteSpace(rawError)
                    ? rawError.Trim()
                    : SR.Err_Unsupported;
            case CoreErrorCode.InvalidState:
                return SR.Err_InvalidState;
            case CoreErrorCode.OperationTimedOut:
                return SR.Err_TimedOut;
            case CoreErrorCode.OperationCancelled:
                return SR.Err_Cancelled;
            case CoreErrorCode.ReadBackUnavailable:
                return SR.Err_ReadBackUnavailable;
            case CoreErrorCode.ReadBackMismatch:
                return args.Count >= 3
                    ? string.Format(EffectiveUiCulture, SR.Err_ReadBackMismatch, args[0], args[1], args[2])
                    : Innermost(rawError, exception);
            case CoreErrorCode.InsufficientMemory:
                return ResolveInsufficientMemoryMessage(args);
            case CoreErrorCode.FileInUse:
                return SR.Err_FileInUse;
            case CoreErrorCode.FileNotFound:
                return !string.IsNullOrWhiteSpace(rawError)
                    ? rawError.Trim()
                    : SR.Err_FileNotFound;
            case CoreErrorCode.DiskFull:
                return SR.Err_DiskFull;
            case CoreErrorCode.DifferencingParentNotFound:
                return SR.Err_DifferencingParentNotFound;
            case CoreErrorCode.VirtualSwitchNotFound:
                return SR.Err_VirtualSwitchNotFound;
            case CoreErrorCode.StartFailedProcessorTopology:
                return args.Count >= 2 && !string.IsNullOrWhiteSpace(args[0]) && !string.IsNullOrWhiteSpace(args[1])
                    ? string.Format(EffectiveUiCulture, SR.Err_StartFailedProcessorTopology, args[0], args[1])
                    : SR.Err_StartFailedUnsupported;
            case CoreErrorCode.RuntimeMemoryResizeFailed:
                return SR.Err_RuntimeMemoryResizeFailed;
            case CoreErrorCode.StartFailedGen1OnArm64:
                return SR.Err_StartFailedGen1OnArm64;
            case CoreErrorCode.StartUnsupportedWithSuspects:
                if (args.Count > 0)
                {
                    string list = string.Join(SR.Common_ListSeparator,
                        args.Where(a => !string.IsNullOrWhiteSpace(a)).Select(ResolveSuspectName));
                    if (!string.IsNullOrWhiteSpace(list))
                        return string.Format(EffectiveUiCulture, SR.Err_StartUnsupportedWithSuspects, list);
                }
                return SR.Err_StartFailedUnsupported;
            case CoreErrorCode.StartFailedUnsupported:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0])
                    ? $"{SR.Err_StartFailedUnsupported}\n{args[0]}"
                    : SR.Err_StartFailedUnsupported;
            case CoreErrorCode.PartialVnumaDisableFailed:
                return string.Format(EffectiveUiCulture, SR.Err_PartialVnumaDisable,
                    args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : Innermost(rawError, exception));
            case CoreErrorCode.PartialVnumaRestoreFailed:
                return string.Format(EffectiveUiCulture, SR.Err_PartialVnumaRestore,
                    args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) ? args[0] : Innermost(rawError, exception));
            case CoreErrorCode.GuardianMetadataRequired:
                return SR.Err_GuardianMetadataRequired;
            case CoreErrorCode.InvalidParameter:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) && !ContainsCjkWhenNonChinese(args[0])
                    ? args[0]
                    : (!string.IsNullOrWhiteSpace(rawError) && !ContainsCjkWhenNonChinese(rawError) ? rawError : SR.Err_InvalidParameter);
            case CoreErrorCode.MethodFailed:
                return args.Count > 0 && !string.IsNullOrWhiteSpace(args[0]) && !ContainsCjkWhenNonChinese(args[0])
                    ? args[0]
                    : (!string.IsNullOrWhiteSpace(rawError) && !ContainsCjkWhenNonChinese(rawError) ? rawError : SR.Err_MethodFailed);
            default:
                return Innermost(rawError, exception);
        }
    }

    private static bool ContainsCjkWhenNonChinese(string text)
    {
        if (EffectiveUiCulture.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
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
                return string.Format(EffectiveUiCulture, SR.Err_InsufficientMemoryExceedsTotal, Math.Max(1L, deficitMiB), availableMiB, totalMiB);
            if (deficitMiB > 0)
                return string.Format(EffectiveUiCulture, SR.Err_InsufficientMemoryDeficit, deficitMiB, availableMiB, totalMiB);
            return string.Format(EffectiveUiCulture, SR.Err_InsufficientMemoryOverhead, availableMiB, totalMiB);
        }

        return args.Count > 0
            && long.TryParse(args[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long configuredMiB)
            && configuredMiB > 0
            ? string.Format(EffectiveUiCulture, SR.Err_InsufficientMemoryWithSize, configuredMiB)
            : SR.Err_InsufficientMemory;
    }

    private static string ResolveSuspectName(string token) => token switch
    {
        "SGX" => SR.Suspect_SGX,
        "CXL" => SR.Suspect_CXL,
        "HugePages1Gb" => SR.Suspect_HugePages1Gb,
        "MemEncryption" => SR.Suspect_MemEncryption,
        "IntelPerfmon" => SR.Suspect_IntelPerfmon,
        "HwIsolation" => SR.Suspect_HwIsolation,
        "ApicMode" => SR.Suspect_ApicMode,
        "LpiMode" => SR.Suspect_LpiMode,
        "NestedVirt" => SR.Suspect_NestedVirt,
        _ => token
    };

    private static string Innermost(string? rawError, Exception? exception)
    {
        if (!string.IsNullOrWhiteSpace(rawError)) return rawError.Trim();
        var ex = exception;
        while (ex?.InnerException != null) ex = ex.InnerException;
        if (!string.IsNullOrWhiteSpace(ex?.Message)) return ex.Message.Trim();
        return SR.Err_GenericDefault;
    }
}
