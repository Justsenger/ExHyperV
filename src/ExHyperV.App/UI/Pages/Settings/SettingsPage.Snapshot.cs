#if DEBUG
using ExHyperV.App.Localization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
#endif

namespace ExHyperV.App.UI.Pages.Settings;

#if DEBUG
public sealed partial class SettingsPage
{
    private ContentDialog? debugSnapshotDialog;

    internal async Task ApplyDebugSnapshotTargetAsync(string target)
    {
        if (debugSnapshotDialog != null)
        {
            try { debugSnapshotDialog.Hide(); } catch { }
            debugSnapshotDialog = null;
        }
        ColorFlyout.Hide();
        Notice.Hide();
        Success.Hide();

        string key = target.ToLowerInvariant();
        int catIdx = key switch
        {
            "settings-system" => 1,
            "settings-ext" => 2,
            "settings-logs" or "settings-logs-confirm" => 3,
            "settings-about" => 4,
            _ => 0
        };

        SelectCategoryForSnapshot(catIdx);
        UpdateLayout();
        await Task.Delay(120);

        if (key == "settings-color-picker")
        {
            ColorFlyout.ShouldConstrainToRootBounds = true;
            ColorFlyout.AreOpenCloseAnimationsEnabled = false;
            ColorFlyout.ShowAt(CustomColor);
            await Task.Delay(180);
        }
        else if (key == "settings-logs-confirm" && XamlRoot != null)
        {
            debugSnapshotDialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("Settings_LogManagement"),
                Content = L10n.Get("Settings_ClearConfirm"),
                PrimaryButtonText = L10n.Get("Settings_ClearLogs"),
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            _ = debugSnapshotDialog.ShowAsync();
            await Task.Delay(180);
        }
    }

    internal void ShowDebugFeedbackForSnapshot(string kind, string text, bool openDetails)
    {
        Notice.Hide();
        Success.Hide();
        if (kind == "toast")
        {
            Success.Show(text, elevated: true);
            return;
        }
        var severity = kind switch
        {
            "banner-warning" => InfoBarSeverity.Warning,
            "banner-info" => InfoBarSeverity.Informational,
            _ => InfoBarSeverity.Error
        };
        if (openDetails)
            Notice.ShowDebugDetailsDialog(text, severity);
        else
            Notice.Show(text, severity);
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        Notice.Hide();
        Success.Hide();
    }
}
#endif
