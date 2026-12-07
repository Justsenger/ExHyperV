using ExHyperV.Models;
using ExHyperV.Tools;

namespace ExHyperV.App.Localization;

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

    internal static PresentedError PresentError(ApiResponse response) =>
        CoreErrorPresenter.Present(response);

    internal static PresentedError PresentError<T>(ApiResponse<T> response) =>
        CoreErrorPresenter.Present(response);

    internal static PresentedError PresentException(Exception exception) =>
        CoreErrorPresenter.PresentException(exception);

    internal static PresentedError PresentRaw(string? rawError, ApiErrorKind kind = ApiErrorKind.OperationFailed) =>
        CoreErrorPresenter.PresentRaw(rawError, kind);

    internal static string CleanDisplayText(string? text) =>
        CoreErrorPresenter.CleanDisplayText(text);

    internal static string ResolveError(ApiResponse response) =>
        PresentError(response).Summary;

    internal static string ResolveError<T>(ApiResponse<T> response) =>
        PresentError(response).Summary;

    internal static string ResolveException(Exception exception) =>
        PresentException(exception).Summary;
}
