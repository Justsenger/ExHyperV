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
using Windows.ApplicationModel.DataTransfer;

namespace ExHyperV.App.UI.Pages.Settings;

public sealed partial class SettingsPage
{
    private void BuildLogs()
    {
        LogsSection.Children.Add(Card("Settings_EnableLogging", "Settings_LoggingHelp", logging));
        var verboseRow = Card("Settings_VerboseDiagnostics", "Settings_VerboseHelp", verbose, out var verboseInfo);
        void SyncVerboseState()
        {
            verboseRow.Opacity = verbose.IsEnabled ? 1 : .55;
            verboseInfo.SetDescription(L10n.Get("Settings_VerboseHelp"), verbose.IsEnabled ? null : L10n.Get("Settings_VerboseRequiresLogging"));
        }
        verbose.IsEnabledChanged += (_, _) => SyncVerboseState();
        SyncVerboseState();
        LogsSection.Children.Add(verboseRow);
        var actions = new WrapPanel { Spacing = 8 };
        actions.Children.Add(LogActionButton("Settings_ExportLogs", ExportLogsAsync));
        actions.Children.Add(LogActionButton("Settings_OpenLogs", () => OpenDirectoryAsync(AppDiagnostics.DirectoryPath)));
        actions.Children.Add(LogActionButton("Settings_ClearLogs", ClearLogsAsync));
        LogsSection.Children.Add(Card("Settings_LogManagement", "Settings_LogHelp", actions));

        var location = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 10,
            VerticalAlignment = VerticalAlignment.Center
        };
        var path = new TextBlock
        {
            Text = @"%LocalAppData%\ExHyperV",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
            IsTextSelectionEnabled = true
        };
        ToolTipService.SetToolTip(path, AppDiagnostics.DataDirectory);
        location.Children.Add(path);
        location.Children.Add(LogActionButton("Settings_OpenLogs", () => OpenDirectoryAsync(AppDiagnostics.DataDirectory)));
        LogsSection.Children.Add(Card("Settings_DataFolder", "Settings_DataHelp", location));
    }

    private Button LogActionButton(string key, Func<Task> action)
    {
        var button = ActionButton(key, action);
        button.Height = 32;
        button.Padding = new(12, 0, 12, 0);
        button.FontSize = 14;
        button.CornerRadius = new(4);
        return button;
    }

    private Button ActionButton(string key, Func<Task> action, string? glyph = null)
    {
        string title = L10n.Get(key);
        var button = new Button { Content = glyph == null ? title : AboutIconLabel(glyph, title) };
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
            finally { button.IsEnabled = true; }
        };
        return button;
    }

    private static StackPanel AboutIconLabel(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 13 });
        panel.Children.Add(new TextBlock { Text = text, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static Task OpenDirectoryAsync(string path)
        => FileShell.OpenOrCreateDirectoryAsync(path, L10n.Format("Dev_OpenFolderFailed", path));

    private async Task ExportLogsAsync()
    {
        string? path = await StoragePickers.SaveAsync($"ExHyperV-Diagnostics-{DateTime.Now:yyyyMMdd-HHmmss}.zip",
            L10n.Get("Settings_ZipType"), ".zip");
        if (path == null) return;
        await AppDiagnostics.ExportAsync(path, appearance.Settings);
        ShowSuccess(L10n.Get("Settings_Exported"));
    }

    private async Task ClearLogsAsync()
    {
        var dialog = new ContentDialog { XamlRoot = XamlRoot, RequestedTheme = ActualTheme,
            Title = L10n.Get("Settings_LogManagement"), Content = L10n.Get("Settings_ClearConfirm"),
            PrimaryButtonText = L10n.Get("Settings_ClearLogs"),
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        await AppDiagnostics.ClearAsync();
        ShowSuccess(L10n.Get("Settings_Cleared"));
    }

    private void BuildAbout()
    {
        VersionBadge.Text = AppUpdates.CurrentVersion;
        ToolTipService.SetToolTip(VersionCopyButton, L10n.Get("Settings_CopyVersionTip"));
        AutomationProperties.SetName(VersionCopyButton, L10n.Get("Settings_CopyVersionTip"));
        AutoUpdateLabel.Text = L10n.Get("Settings_AutoUpdate");
        AutomationProperties.SetName(AutoUpdate, AutoUpdateLabel.Text);

        var check = ActionButton("Settings_CheckUpdate", CheckUpdateAsync, "\uE72C");
        check.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        check.Height = 32;
        check.CornerRadius = new(16);
        check.Padding = new(16, 0, 16, 0);
        var updateActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        updateActions.Children.Add(ActionButton("Settings_ViewRelease", () => AppUpdates.OpenLinkAsync(AppUpdates.ReleasePage)));
        updateActions.Children.Add(check);
        AboutCheckUpdateHost.Child = updateActions;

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
            finally { button.IsEnabled = true; }
        };
    }

    private void RefreshAboutTheme()
    {
        bool light = ActualTheme == ElementTheme.Light;
        AboutDocsIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0x00, 0x67, 0xC0) : Windows.UI.Color.FromArgb(0xFF, 0x58, 0xB8, 0xFF));
        AboutFeedbackIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00) : Windows.UI.Color.FromArgb(0xFF, 0xF6, 0xB8, 0x4C));
        AboutSponsorIcon.Foreground = new SolidColorBrush(light ? Windows.UI.Color.FromArgb(0xFF, 0xD1, 0x34, 0x4B) : Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x5C, 0x6C));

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

    private void OnCopyVersion(object sender, RoutedEventArgs e)
    {
        var package = new DataPackage();
        package.SetText($"ExHyperV {AppUpdates.CurrentVersion}");
        try
        {
            Clipboard.SetContent(package);
            ShowSuccess(L10n.Get("Settings_VersionCopied"));
        }
        catch (System.Runtime.InteropServices.COMException)
        {
        }
    }

    private async Task CheckUpdateAsync()
    {
        string? update;
        try { update = await AppUpdates.CheckAsync(); }
        catch (OperationCanceledException) { throw new TimeoutException(L10n.Get("Settings_UpdateTimeout")); }
        if (!IsLoaded || AboutSection.Visibility != Visibility.Visible) return;
        if (update == null) Notice.Show(L10n.Format("Settings_UpToDate", AppUpdates.CurrentVersion), InfoBarSeverity.Informational);
        else Notice.Show(L10n.Format("Settings_UpdateFound", update), InfoBarSeverity.Informational);
    }
}
