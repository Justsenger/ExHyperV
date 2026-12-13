using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.App.Localization;

internal sealed record AppPresentedError(string Summary, string Detail, string? DiagnosticCode, string ErrorKind);

internal static class CoreMessageResolver
{
    internal static string? ResolveConditionReason(VmModificationCondition condition) =>
        CoreErrorPresenter.ResolveConditionReason(condition, L10n.UiCulture);

    internal static string CombineActionReasons(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first)) return CoreErrorPresenter.CleanDisplayText(second, L10n.UiCulture);
        if (string.IsNullOrWhiteSpace(second)) return CoreErrorPresenter.CleanDisplayText(first, L10n.UiCulture);
        return CoreErrorPresenter.CleanDisplayText(L10n.Format("Cond_CombinedTwoReasons", first, second), L10n.UiCulture);
    }

    private static AppPresentedError ToApp(PresentedError presented) =>
        new(presented.Summary, presented.Detail, presented.DiagnosticCode.ToString(), presented.ErrorKind);

    internal static AppPresentedError PresentError(BackendResult response) =>
        ToApp(CoreErrorPresenter.Present(BackendMapping.ToCore(response), L10n.UiCulture));

    internal static AppPresentedError PresentError<T>(BackendResult<T> response) =>
        ToApp(CoreErrorPresenter.Present(BackendMapping.ToCore(response), L10n.UiCulture));

    internal static AppPresentedError PresentError(ApiResponse response) =>
        ToApp(CoreErrorPresenter.Present(response, L10n.UiCulture));

    internal static AppPresentedError PresentError<T>(ApiResponse<T> response) =>
        ToApp(CoreErrorPresenter.Present(response, L10n.UiCulture));

    internal static AppPresentedError PresentException(Exception exception) =>
        exception is BackendOperationException operation
            ? PresentError(operation.Result)
            : ToApp(CoreErrorPresenter.PresentException(exception, culture: L10n.UiCulture));

    internal static AppPresentedError PresentRaw(string? rawError, BackendErrorKind kind = BackendErrorKind.OperationFailed) =>
        ToApp(CoreErrorPresenter.PresentRaw(rawError, (ApiErrorKind)kind, culture: L10n.UiCulture));

    internal static AppPresentedError PresentRaw(string? rawError, ApiErrorKind kind) =>
        ToApp(CoreErrorPresenter.PresentRaw(rawError, kind, culture: L10n.UiCulture));

    internal static bool IsServiceUnavailable(int code, BackendErrorSource source, Exception? exception) =>
        CoreErrorClassifier.IsServiceUnavailable(code, (ApiErrorSource)source, exception);

    internal static string CleanDisplayText(string? text) =>
        CoreErrorPresenter.CleanDisplayText(text, L10n.UiCulture);

    internal static string FormatWmiText(string? rawText) =>
        CoreErrorPresenter.FormatWmiText(rawText, L10n.UiCulture);

    internal static string ResolveError(ApiResponse response) =>
        PresentError(response).Summary;

    internal static string ResolveError<T>(ApiResponse<T> response) =>
        PresentError(response).Summary;

    internal static string ResolveError(BackendResult response) =>
        PresentError(response).Summary;

    internal static string ResolveError<T>(BackendResult<T> response) =>
        PresentError(response).Summary;

    internal static string ResolveException(Exception exception) =>
        PresentException(exception).Summary;

    internal static string ResolveGpuDeployFailureSummary(GpuDeploymentSnapshot snapshot, string? rawDetail) =>
        GpuDeploymentErrorClassifier.Classify(snapshot, rawDetail) switch
        {
            GpuDeploymentFailureCategory.OutcomeUnknown => L10n.Get("Gpu_OutcomeUnknown"),
            GpuDeploymentFailureCategory.CleanupRequired => L10n.Get("Gpu_CleanupRequired"),
            GpuDeploymentFailureCategory.Cancelled => L10n.Get("Gpu_DeploymentCancelled"),
            GpuDeploymentFailureCategory.RepoMissing => L10n.Get("Gpu_Err_RepoMissing"),
            GpuDeploymentFailureCategory.RepoAbnormal => L10n.Get("Gpu_Err_RepoAbnormal"),
            GpuDeploymentFailureCategory.PrimaryDriverMissing => L10n.Get("Gpu_Err_PrimaryDriverMissing"),
            GpuDeploymentFailureCategory.VmDiskFull => L10n.Get("Gpu_Err_VmDiskFull"),
            GpuDeploymentFailureCategory.NoSystemPartition => L10n.Get("Gpu_Err_NoSystemPartition"),
            GpuDeploymentFailureCategory.PartitionInvalid => L10n.Get("Gpu_Err_PartitionInvalid"),
            GpuDeploymentFailureCategory.LinuxDownloadFailed => L10n.Get("Gpu_Err_LinuxDownloadFailed"),
            GpuDeploymentFailureCategory.LinuxVerifyFailed => L10n.Get("Gpu_Err_LinuxVerifyFailed"),
            GpuDeploymentFailureCategory.LinuxSynthFailed => L10n.Get("Gpu_Err_LinuxSynthFailed"),
            GpuDeploymentFailureCategory.LinuxMountFailed => L10n.Get("Gpu_Err_LinuxMountFailed"),
            GpuDeploymentFailureCategory.DriverWriteFailed => L10n.Get("Gpu_Err_DriverWriteFailed"),
            GpuDeploymentFailureCategory.DriverInstallFailed => L10n.Get("Gpu_Err_DriverInstallFailed"),
            _ => L10n.Get("Gpu_StatusNotice")
        };
}
