using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.Settings;

public sealed partial class SettingsPage
{
    private Button ActionButton(string key, Func<Task> action, string? glyph = null, double fontSize = 13.5, double spacing = 7, bool medium = true)
    {
        string title = L10n.Get(key);
        var button = new Button { Content = glyph == null ? title : AboutIconLabel(glyph, title, fontSize, spacing, medium) };
        AutomationProperties.SetName(button, title);
        button.Click += async (_, _) =>
        {
            int category = Categories.SelectedIndex;
            button.IsEnabled = false;
            try
            {
                await UiEvent.RunAsync(action, message =>
                {
                    if (button.IsLoaded && Categories.SelectedIndex == category)
                        Notice.Show(message);
                });
            }
            finally { button.IsEnabled = button != exportLogs || appearance.Settings.LoggingEnabled; }
        };
        return button;
    }

    private static StackPanel AboutIconLabel(string glyph, string text, double fontSize = 13.5, double spacing = 7, bool medium = true)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = spacing, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontFamily = AppFonts.SegoeFluent, FontSize = 13 });
        panel.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = fontSize,
            FontWeight = medium ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        });
        return panel;
    }

    private async Task ExportLogsAsync()
    {
        if (!appearance.Settings.LoggingEnabled) return;
        string? path = await StoragePickers.SaveAsync($"ExHyperV-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            L10n.Get("Settings_ZipType"), ".zip");
        if (path == null || !appearance.Settings.LoggingEnabled) return;
        await AppDiagnostics.ExportAsync(path, appearance.Settings);
        ShowSuccess(L10n.Get("Settings_Exported"));
    }

    private void BuildAbout()
    {
        VersionBadge.Text = AppUpdates.CurrentVersion;
        AutoUpdateLabel.Text = L10n.Get("Settings_AutoUpdate");
        AutomationProperties.SetName(AutoUpdateChip, AutoUpdateLabel.Text);

        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var chipHoverBg = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush");
        var chipHoverBorder = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush");
        AutoUpdateChip.Resources["ButtonBackground"] = transparent;
        AutoUpdateChip.Resources["ButtonBorderBrush"] = transparent;
        AutoUpdateChip.Resources["ButtonBackgroundPointerOver"] = chipHoverBg;
        AutoUpdateChip.Resources["ButtonBorderBrushPointerOver"] = chipHoverBorder;
        AutoUpdateChip.Resources["ButtonBackgroundPressed"] = chipHoverBg;
        AutoUpdateChip.Resources["ButtonBorderBrushPressed"] = chipHoverBorder;

        var check = ActionButton("Settings_CheckUpdate", CheckUpdateAsync, "\uE72C");
        check.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        check.Height = 36;
        check.CornerRadius = new(18);
        check.Padding = new(22, 0, 22, 0);
        check.HorizontalAlignment = HorizontalAlignment.Center;
        AboutCheckUpdateHost.Child = check;

        BindAboutBadge(AboutDocsButton, AboutDocsLabel, "Settings_Docs", "https://exhyperv.com");
        BindAboutBadge(AboutGithubButton, AboutGithubLabel, "Settings_GitHub", AppUpdates.Repository);
        BindAboutBadge(AboutFeedbackButton, AboutFeedbackLabel, "Settings_Feedback", AppUpdates.Repository + "/issues");
        BindAboutBadge(AboutSponsorButton, AboutSponsorLabel, "Settings_Sponsor", "https://afdian.com/a/saniye");
        RefreshAboutTheme();
    }

    private void BindAboutBadge(Button button, TextBlock label, string key, string url)
    {
        string title = L10n.Get(key);
        label.Text = title;
        AutomationProperties.SetName(button, title);
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await UiEvent.RunAsync(() => AppUpdates.OpenLinkAsync(url), message => Notice.Show(message)); }
            finally { button.IsEnabled = button != exportLogs || appearance.Settings.LoggingEnabled; }
        };
    }

    private void RefreshAboutTheme()
    {
        bool light = ActualTheme == ElementTheme.Light;
        AboutDocsIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0x00, 0x67, 0xC0) : Windows.UI.Color.FromArgb(0xFF, 0x58, 0xB8, 0xFF));
        AboutFeedbackIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00) : Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xB8, 0x4C));
        AboutSponsorIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x4B) : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x5C, 0x6C));

        var chipHoverBg = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush");
        var chipHoverBorder = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush");
        AutoUpdateChip.Resources["ButtonBackgroundPointerOver"] = chipHoverBg;
        AutoUpdateChip.Resources["ButtonBorderBrushPointerOver"] = chipHoverBorder;
        AutoUpdateChip.Resources["ButtonBackgroundPressed"] = chipHoverBg;
        AutoUpdateChip.Resources["ButtonBorderBrushPressed"] = chipHoverBorder;

        bool autoOn = appearance.Settings.AutoCheckUpdate;
        Brush accentFill = appearance.TryGetBrush("AccentFillColorDefaultBrush", out var fillBrush) && fillBrush != null
            ? fillBrush
            : ThemeHelper.ThemeBrush(this, "AccentFillColorDefaultBrush");
        Brush onAccent = appearance.TryGetBrush("TextOnAccentFillColorPrimaryBrush", out var fgBrush) && fgBrush != null
            ? fgBrush
            : ThemeHelper.ThemeBrush(this, "TextOnAccentFillColorPrimaryBrush");
        AutoUpdateDot.Background = autoOn ? accentFill : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        AutoUpdateDot.BorderBrush = autoOn ? accentFill : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        AutoUpdateCheck.Foreground = onAccent;
        AutoUpdateCheck.Visibility = autoOn ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(AutoUpdateChip, L10n.Get(autoOn ? "Settings_Selected" : "Settings_Unselected"));

        var glow = new RadialGradientBrush
        {
            Center = new Windows.Foundation.Point(0.5, 0.5),
            GradientOrigin = new Windows.Foundation.Point(0.5, 0.5),
            RadiusX = 0.5,
            RadiusY = 0.5
        };
        var tint = light ? Windows.UI.Color.FromArgb(0x24, 0x00, 0x78, 0xD4) : Windows.UI.Color.FromArgb(0x28, 0x38, 0x98, 0xFF);
        var mid = light ? Windows.UI.Color.FromArgb(0x08, 0x00, 0x78, 0xD4) : Windows.UI.Color.FromArgb(0x0A, 0x38, 0x98, 0xFF);
        var clear = light ? Windows.UI.Color.FromArgb(0x00, 0x00, 0x78, 0xD4) : Windows.UI.Color.FromArgb(0x00, 0x38, 0x98, 0xFF);
        glow.GradientStops.Add(new GradientStop { Color = tint, Offset = 0.0 });
        glow.GradientStops.Add(new GradientStop { Color = mid, Offset = 0.5 });
        glow.GradientStops.Add(new GradientStop { Color = clear, Offset = 0.85 });
        AboutLogoGlow.Fill = glow;
    }

    private async Task CheckUpdateAsync()
    {
        string? update;
        try { update = await AppUpdates.CheckAsync(); }
        catch (OperationCanceledException) { throw new TimeoutException(L10n.Get("Settings_UpdateTimeout")); }
        if (!IsLoaded || AboutSection.Visibility != Visibility.Visible) return;
        if (update == null) Notice.Show(L10n.Get("Settings_UpToDate"), InfoBarSeverity.Informational);
        else Notice.Show(L10n.Format("Settings_UpdateFound", update), InfoBarSeverity.Informational);
    }
}
