using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.App.Localization;

internal sealed record AppPresentedError(string Summary, string Detail, string? DiagnosticCode, string ErrorKind);

internal static class CoreMessageResolver
{
    internal static string? ResolveConditionReason(VmModificationCondition condition) =>
        CoreErrorPresenter.ResolveConditionReason(condition);

    internal static string CombineActionReasons(string first, string second)
    {
        if (string.IsNullOrWhiteSpace(first)) return CoreErrorPresenter.CleanDisplayText(second);
        if (string.IsNullOrWhiteSpace(second)) return CoreErrorPresenter.CleanDisplayText(first);
        return CoreErrorPresenter.CleanDisplayText(L10n.Format("Cond_CombinedTwoReasons", first, second));
    }

    private static AppPresentedError ToApp(PresentedError presented) =>
        new(presented.Summary, presented.Detail, presented.DiagnosticCode.ToString(), presented.ErrorKind);

    internal static AppPresentedError PresentError(BackendResult response) =>
        ToApp(CoreErrorPresenter.Present(BackendMapping.ToCore(response)));

    internal static AppPresentedError PresentError<T>(BackendResult<T> response) =>
        ToApp(CoreErrorPresenter.Present(BackendMapping.ToCore(response)));

    internal static AppPresentedError PresentError(ApiResponse response) =>
        ToApp(CoreErrorPresenter.Present(response));

    internal static AppPresentedError PresentError<T>(ApiResponse<T> response) =>
        ToApp(CoreErrorPresenter.Present(response));

    internal static AppPresentedError PresentException(Exception exception) =>
        exception is BackendOperationException operation
            ? PresentError(operation.Result)
            : ToApp(CoreErrorPresenter.PresentException(exception));

    internal static AppPresentedError PresentRaw(string? rawError, BackendErrorKind kind = BackendErrorKind.OperationFailed) =>
        ToApp(CoreErrorPresenter.PresentRaw(rawError, (ApiErrorKind)kind));

    internal static AppPresentedError PresentRaw(string? rawError, ApiErrorKind kind) =>
        ToApp(CoreErrorPresenter.PresentRaw(rawError, kind));

    internal static bool IsServiceUnavailable(int code, BackendErrorSource source, Exception? exception) =>
        CoreErrorClassifier.IsServiceUnavailable(code, (ApiErrorSource)source, exception);

    internal static string CleanDisplayText(string? text) =>
        CoreErrorPresenter.CleanDisplayText(text);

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
}
