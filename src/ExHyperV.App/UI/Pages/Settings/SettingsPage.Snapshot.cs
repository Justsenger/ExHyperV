#if DEBUG
using ExHyperV.App.Localization;
using ExHyperV.Extensions;
using ExHyperV.App.Backend;
using ExHyperV.App.Backend.Local;
using System.Text.Json;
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
            "settings-ext" or "settings-ext-open" or "settings-ext-empty" or "settings-ext-error"
                or "settings-ext-single" or "settings-ext-installed" or "settings-ext-mixed" => 2,
            "settings-logs" or "settings-logs-confirm" => 3,
            "settings-about" => 4,
            _ => 0
        };

        fixtureModules = null;
        expandedSlots.Clear();
        if (catIdx == 2)
        {
            using var stream = typeof(SettingsPage).Assembly.GetManifestResourceStream("ExHyperV.Extensions.Fixture.json")!;
            using var doc = JsonDocument.Parse(stream);
            var samples = doc.RootElement.GetProperty("modules").EnumerateArray().Select(m =>
                new ExtensionModule(m.GetProperty("slotId").GetString()!, m.GetProperty("name").GetString()!,
                    m.GetProperty("description").GetString()!, m.GetProperty("version").GetString()!,
                    m.GetProperty("service").GetString()!, m.GetProperty("authorization").GetString()!,
                    m.GetProperty("capabilities").EnumerateArray().Select(c => c.GetString()!).ToArray(), [], null, null)).ToArray();
            fixtureModules = key switch
            {
                "settings-ext-installed" => [samples[0]],
                "settings-ext-mixed" or "settings-ext-open" or "settings-ext-error" => samples,
                _ => []
            };
            var products = ExtensionCatalogClient.Parse(doc.RootElement.GetProperty("catalog"),
                L10n.UiCulture.TwoLetterISOLanguageName == "en", ["https://example.invalid"]);
            offers = key switch
            {
                "settings-ext-single" => new(CatalogState.Ready, [products[0]]),
                "settings-ext-mixed" or "settings-ext-open" => new(CatalogState.Ready, products),
                "settings-ext-error" => new(CatalogState.Failed, []),
                _ => new(CatalogState.Disabled, [])
            };
            if (key == "settings-ext-open") expandedSlots.Add(ExtensionFeatures.ConsoleSlot);
        }
        SelectCategoryForSnapshot(catIdx);
        if (catIdx == 2) RenderExtensions();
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
