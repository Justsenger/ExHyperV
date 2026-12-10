using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Shared.Feedback;

/// <summary>桌面端虚拟机电源降级协助逻辑，保留 Core 显式安全契约。</summary>
internal static class VmPowerFallback
{
    internal static bool CanEscalate(BackendResult? response) =>
        response is { Success: false }
        && response.ErrorKind is not (BackendErrorKind.OutcomeUnknown or BackendErrorKind.Cancelled)
        && response.DiagnosticCode is not (
            BackendDiagnosticCodes.AccessDenied
            or BackendDiagnosticCodes.NotFound
            or BackendDiagnosticCodes.VmmsUnavailableOrShuttingDown);

    internal static async Task<(bool Escalated, BackendResult Result)> TryForceResetAsync(
        IVmLifecycleBackend lifecycle, Guid vmId, BackendResult failure)
    {
        if (!CanEscalate(failure)) return (false, failure);
        var turnOff = await Task.Run(() => lifecycle.ExecuteControlActionAsync(vmId, VmPowerAction.TurnOff));
        if (!turnOff.Success) return (false, turnOff);
        var start = await Task.Run(() => lifecycle.ExecuteControlActionAsync(vmId, VmPowerAction.Start));
        return (start.Success, start);
    }

    internal static Task<bool> ConfirmTurnOffAsync(
        XamlRoot xamlRoot,
        ElementTheme theme,
        string vmName,
        Action<ContentDialog?>? trackDialog = null)
    {
        string label = L10n.Get("Dash_Power_ForceTurnOff");
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = theme,
            Title = L10n.Format("Dash_PowerConfirmTitle", label, vmName),
            Content = L10n.Get("Dash_PowerConfirm_TurnOffBody"),
            PrimaryButtonText = label,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        return ShowConfirmationAsync(dialog, trackDialog);
    }

    internal static async Task<bool> ConfirmForceTurnOffAsync(
        XamlRoot xamlRoot,
        ElementTheme theme,
        string vmName,
        string failureReason,
        Action<ContentDialog?>? trackDialog = null)
    {
        var body = new StackPanel { Spacing = 6 };
        foreach (string paragraph in L10n.Format("Dash_Power_StopFallbackBody", failureReason)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            body.Children.Add(new TextBlock { Text = paragraph, TextWrapping = TextWrapping.Wrap });
        }

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = theme,
            Title = L10n.Format("Dash_Power_StopFallbackTitle", vmName),
            Content = body,
            PrimaryButtonText = L10n.Get("Dash_Power_ForceTurnOff"),
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None
        };
        return await ShowConfirmationAsync(dialog, trackDialog);
    }

    private static async Task<bool> ShowConfirmationAsync(ContentDialog dialog, Action<ContentDialog?>? trackDialog)
    {
        trackDialog?.Invoke(dialog);
        try
        {
            return await dialog.ShowAsync() == ContentDialogResult.Primary;
        }
        finally
        {
            trackDialog?.Invoke(null);
        }
    }
}
