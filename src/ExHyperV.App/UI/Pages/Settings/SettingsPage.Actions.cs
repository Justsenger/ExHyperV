using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.Settings;

public sealed partial class SettingsPage
{
    internal Func<(Guid Id, string? Name)>? ExtensionTarget { get; init; }

    private void UpdateSessionOptions(AppearanceSettings prefs)
    {
        bool includeExternal = prefs.ShowExtensionEntries || prefs.DefaultConsoleSession == ConsoleSessionMode.External;
        if (includeExternal == sessionIncludesExternal) return;
        sessionIncludesExternal = includeExternal;
        SettingOption[] modes = includeExternal
            ? [Option(ConsoleSessionMode.RdpBasic, "Settings_Basic"), Option(ConsoleSessionMode.RdpEnhanced, "Settings_Enhanced"),
                Option(ConsoleSessionMode.External, "Settings_SuperSession")]
            : [Option(ConsoleSessionMode.RdpBasic, "Settings_Basic"), Option(ConsoleSessionMode.RdpEnhanced, "Settings_Enhanced")];
        session.SetOptions(modes);
        session.Width = includeExternal ? 288 : 220;
    }

    private void RefreshExtensions()
    {
        var target = ExtensionTarget?.Invoke() ?? (Guid.Empty, null);
        ExtensionStatusHost.Child = new ConsoleExtensionPanel(target.Item1, target.Item2);
    }

    private void BuildLogs()
    {
        LogsSection.Children.Add(Card("Settings_EnableLogging", "Settings_LoggingHelp", logging));
        var verboseRow = Card("Settings_VerboseDiagnostics", "Settings_VerboseHelp", verbose);
        verbose.IsEnabledChanged += (_, _) => verboseRow.Opacity = verbose.IsEnabled ? 1 : .55;
        LogsSection.Children.Add(verboseRow);
        var actions = new WrapPanel { Spacing = 8 };
        actions.Children.Add(LogActionButton("Settings_ExportLogs", ExportLogsAsync));
        actions.Children.Add(LogActionButton("Settings_OpenLogs", () => OpenDirectoryAsync(AppDiagnostics.DirectoryPath)));
        actions.Children.Add(LogActionButton("Settings_ClearLogs", ClearLogsAsync));
        LogsSection.Children.Add(Card("Settings_LogManagement", "Settings_LogHelp", actions));

        var location = new WrapPanel { Spacing = 8 };
        var path = new TextBlock
        {
            Text = @"%LocalAppData%\ExHyperV",
            FontFamily = new FontFamily("Consolas"),
            FontSize = 13,
            Margin = new(0, 7, 0, 0),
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
            button.IsEnabled = false;
            try { await UiEvent.RunAsync(action, message => Notice.Show(message)); }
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
        AboutDescription.Text = L10n.Get("Settings_AboutDescription");
        AutoUpdateLabel.Text = L10n.Get("Settings_AutoUpdate");
        AutomationProperties.SetName(AutoUpdate, AutoUpdateLabel.Text);

        var check = ActionButton("Settings_CheckUpdate", CheckUpdateAsync, "\uE72C");
        check.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        AboutActions.Children.Add(check);
        foreach (var (key, glyph, url) in new[] {
            ("Settings_Docs", "\uE8A7", "https://exhyperv.com"),
            ("Settings_Feedback", "\uE71B", AppUpdates.Repository + "/issues"),
            ("Settings_GitHub", "\uE943", AppUpdates.Repository),
            ("Settings_Sponsor", "\uEB52", "https://afdian.com/a/saniye") })
        {
            var button = ActionButton(key, () => AppUpdates.OpenLinkAsync(url), glyph);
            button.Background = ThemeHelper.ThemeBrush(this, "HostTopologyIconPlateBrush");
            button.BorderBrush = ThemeHelper.ThemeBrush(this, "HostOverviewStrokeBrush");
            button.BorderThickness = new(1);
            if (key == "Settings_Sponsor" && button.Content is StackPanel content && content.Children[0] is FontIcon heart)
                heart.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x4A, 0x4A));
            AboutActions.Children.Add(button);
        }
        foreach (Button button in AboutActions.Children)
        {
            button.Height = 34;
            button.CornerRadius = new(4);
            button.Padding = new(16, 0, 16, 0);
        }
    }

    private async Task CheckUpdateAsync()
    {
        string? update;
        try { update = await AppUpdates.CheckAsync(); }
        catch (OperationCanceledException) { throw new TimeoutException(L10n.Get("Settings_UpdateTimeout")); }
        if (!IsLoaded) return;
        if (update == null) ShowSuccess(L10n.Format("Settings_UpToDate", AppUpdates.CurrentVersion));
        else Notice.Show(L10n.Format("Settings_UpdateFound", update), InfoBarSeverity.Informational,
            ActionButton("Settings_ViewRelease", () => AppUpdates.OpenLinkAsync(AppUpdates.ReleasePage)));
    }
}
