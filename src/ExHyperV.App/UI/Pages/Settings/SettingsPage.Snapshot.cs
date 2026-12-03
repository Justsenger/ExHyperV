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
            "settings-prefs" => 2,
            "settings-ext" => 3,
            "settings-logs" or "settings-logs-confirm" => 4,
            "settings-about" => 5,
            _ => 0
        };

        SelectCategoryForSnapshot(catIdx);
        UpdateLayout();
        await Task.Delay(120);

        if (key == "settings-color-picker")
        {
            ColorFlyout.ShouldConstrainToRootBounds = true;
            ColorFlyout.ShowAt(CustomColor);
            await Task.Delay(160);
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
}
#endif
