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
    internal async Task ApplyDebugSnapshotTargetAsync(string target)
    {
        ColorFlyout.Hide();
        Notice.Hide();

        string key = target.ToLowerInvariant();
        var section = key switch
        {
            "settings-ext" or "settings-ext-open" or "settings-ext-empty" or "settings-ext-error"
                or "settings-ext-single" or "settings-ext-installed" or "settings-ext-mixed" => ExtensionsSection,
            "settings-about" => AboutSection,
            _ => GeneralSection
        };

        fixtureModules = null;
        if (section == ExtensionsSection)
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
        }
        Categories.SelectedIndex = sections.IndexOf(section);
        if (section == GeneralSection)
        {
            updating = true;
            language.SelectedIndex = 0;
            theme.SelectedValue = ElementTheme.Default;
            startup.SelectedValue = UI.Shared.Appearance.StartupMode.Off;
            close.SelectedValue = UI.Shared.Appearance.WindowCloseBehavior.Exit;
            logging.SelectedValue = LoggingMode.Basic;
            exportLogs.IsEnabled = true;
            updating = false;
        }
        if (section == ExtensionsSection) RenderExtensions();
        UpdateLayout();
        await Task.Delay(120);

        if (key == "settings-color-picker")
        {
            ColorFlyout.ShouldConstrainToRootBounds = true;
            ColorFlyout.AreOpenCloseAnimationsEnabled = false;
            ColorFlyout.ShowAt(CustomColor);
            await Task.Delay(180);
        }
    }

    internal void ShowDebugFeedbackForSnapshot(string kind, string text, bool openDetails)
    {
        Notice.Hide();
        if (kind == "toast")
        {
            Notice.ShowSuccess(text);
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
    }
}
#endif
