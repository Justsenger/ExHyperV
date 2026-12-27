
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ExHyperV.App.UI.Pages.Settings;

public sealed partial class SettingsPage : Page
{
    private readonly AppAppearance appearance = ((App)Application.Current).Appearance;
    private readonly ComboBox language = new() { Width = 220 };
    private readonly SettingsSegmentedPill theme = new() { MinWidth = 264 };
    private enum LoggingMode { Off, Basic, Detailed }
    private readonly SettingsSegmentedPill logging = new() { MinWidth = 264 };
    private readonly SettingsSegmentedPill startup = new() { MinWidth = 264 }, close = new() { MinWidth = 220 };
    private readonly Button exportLogs;
    private Button graySwatch = null!;
    private FontIcon grayCheck = null!;
    private readonly List<(string Hex, Button Button, FontIcon Check)> colors = [];
    private readonly List<StackPanel> sections = [];
    private bool updating = true;
    private bool startupUnavailable;
    private int startupReadVersion;
    internal Func<Task>? PrepareLanguageChange { get; init; }

    public SettingsPage()
    {
        InitializeComponent();
        AddCategory("Settings_General", "\uE9E9", GeneralSection);
        AddCategory("Settings_Extensions", "\uE74C", ExtensionsSection);
        AddCategory("Settings_About", "\uE946", AboutSection);
        AutomationProperties.SetName(Categories, L10n.Get("Settings_Title"));
        Categories.SelectedIndex = 0;

        foreach (string key in new[] { "Settings_Language_System", "Settings_Language_ZhCn", "Settings_Language_En" })
            language.Items.Add(L10n.Get(key));
        theme.SetOptions((SettingOption[])[Option(ElementTheme.Default, "Settings_Theme_System"),
            Option(ElementTheme.Light, "Settings_Theme_Light"), Option(ElementTheme.Dark, "Settings_Theme_Dark")]);
        AppearanceTitle.Text = L10n.Get("Settings_Appearance");
        SystemTitle.Text = L10n.Get("Settings_System");
        LogsTitle.Text = L10n.Get("Settings_Diagnostics");
        BuildPalette();
        AppearanceSection.Children.Clear();
        AppearanceSection.Children.Add(Card("Settings_Language", "Settings_LanguageHelp", language));
        AppearanceSection.Children.Add(Card("Settings_Theme", "Settings_ThemeHelp", theme));
        AppearanceSection.Children.Add(Card("Settings_Accent", "Settings_ColorHint", Palette));

        startup.SetOptions((SettingOption[])[Option(StartupMode.Off, "Common_Off"), Option(StartupMode.Normal, "Settings_NormalStart"),
            Option(StartupMode.Silent, "Settings_SilentStart")]);
        close.SetOptions((SettingOption[])[Option(WindowCloseBehavior.Exit, "Settings_Exit"), Option(WindowCloseBehavior.Tray, "Settings_ToTray")]);
        SystemSection.Children.Add(Card("Settings_AutoStart", "Settings_AutoStartHelp", startup));
        SystemSection.Children.Add(Card("Settings_OnClose", "Settings_OnCloseHelp", close));
        logging.SetOptions((SettingOption[])[Option(LoggingMode.Off, "Common_Off"), Option(LoggingMode.Basic, "Settings_LogBasic"),
            Option(LoggingMode.Detailed, "Settings_LogDetailed")]);
        exportLogs = ActionButton("Settings_ExportLogs", ExportLogsAsync, "\uE896", fontSize: 13, spacing: 6, medium: false);
        exportLogs.MinWidth = 0;
        exportLogs.Height = 38;
        exportLogs.CornerRadius = new(6);
        exportLogs.Padding = new(14, 0, 14, 0);
        ToolTipService.SetToolTip(exportLogs, L10n.Get("Settings_LogExportHelp"));
        var logControls = new WrapPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        logControls.Children.Add(logging);
        logControls.Children.Add(exportLogs);
        LogsSection.Children.Add(Card("Settings_EnableLogging", "Settings_LoggingHelp", logControls));
        AutomationProperties.SetName(logging, L10n.Get("Settings_EnableLogging"));
        BuildAbout();

        language.SelectionChanged += OnLanguageChanged;
        theme.SelectionChanged += value => Apply(appearance.Settings with { Theme = (ElementTheme)value! });
        startup.SelectionChanged += value =>
        {
            if (updating) return;
            startupReadVersion++;
            var next = appearance.Settings with { AutoStart = (StartupMode)value! };
            Notice.Hide();
            if (appearance.Set(next, repairStartup: startupUnavailable && next.AutoStart != StartupMode.Off) is { } error)
                Notice.Show(error);
            else
                startupUnavailable = false;
            Refresh();
        };
        close.SelectionChanged += value => Apply(appearance.Settings with { CloseBehavior = (WindowCloseBehavior)value! });
        logging.SelectionChanged += value => Apply(appearance.Settings with
        {
            LoggingEnabled = value is not LoggingMode.Off,
            VerboseDiagnostics = value is LoggingMode.Detailed
        });

        Unloaded += (_, _) => StopExtensions();
        Loaded += (_, _) => { Refresh(); if (GeneralSection.Visibility == Visibility.Visible) CheckStartup(); if (ExtensionsSection.Visibility == Visibility.Visible) StartExtensions(); };
        ActualThemeChanged += (_, _) => { RefreshPalette(); RefreshAboutTheme(); if (extensionSource != null) RenderExtensions(); };
        Refresh();
    }

    private static ToggleSwitch Switch() => new() { OnContent = "", OffContent = "", MinWidth = 0 };
    private static SettingOption Option(object value, string key) => new(value, L10n.Get(key));

    private void AddCategory(string key, string glyph, StackPanel section)
    {
        Categories.Resources["ListViewItemCornerRadius"] = new CornerRadius(4);
        var title = L10n.Get(key);
        var item = new ListViewItem
        {
            Content = IconLabel(glyph, title),
            MinHeight = 44,
            Margin = new(0, 1, 0, 1),
            CornerRadius = new(4),
            Padding = new(14, 6, 8, 6)
        };
        AutomationProperties.SetName(item, title);
        AutomationProperties.SetAutomationId(item, "settings-nav-" + key);
        sections.Add(section);
        Categories.Items.Add(item);
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        Notice.Hide();
        for (int i = 0; i < sections.Count; i++)
            sections[i].Visibility = i == Categories.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        if (ExtensionsSection.Visibility == Visibility.Visible && IsLoaded) StartExtensions();
        else StopExtensions();
        if (GeneralSection.Visibility == Visibility.Visible && IsLoaded) CheckStartup();
        Body.ChangeView(null, 0, null, true);
    }

    private static StackPanel IconLabel(string glyph, string text)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(new FontIcon { Glyph = glyph, FontFamily = AppFonts.SegoeFluent, FontSize = 16, Width = 18 });
        panel.Children.Add(new TextBlock { Text = text, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        return panel;
    }

    private static Grid Row(string key, string help, FrameworkElement editor, out SettingInfoButton info)
    {
        string title = L10n.Get(key);
        var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
        info = new SettingInfoButton(title, L10n.Get(help));
        label.Children.Add(info);
        AutomationProperties.SetName(editor, title);

        var grid = new Grid { ColumnSpacing = 12, MinHeight = 32, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
        grid.Children.Add(label);
        grid.Children.Add(editor);
        editor.VerticalAlignment = VerticalAlignment.Center;
        editor.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(editor, 1);
        // Stack the editor under its label when translated text would overlap.
        double MeasureSingleLineWidth()
        {
            label.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            editor.Measure(new(double.PositiveInfinity, double.PositiveInfinity));
            return label.DesiredSize.Width + editor.DesiredSize.Width + grid.ColumnSpacing;
        }
        double singleLineWidth = MeasureSingleLineWidth();
        void UpdateRowLayout(double availableWidth)
        {
            if (availableWidth <= 0) return;
            bool stacked = availableWidth < singleLineWidth;
            Grid.SetColumn(editor, stacked ? 0 : 1);
            Grid.SetRow(editor, stacked ? 1 : 0);
            Grid.SetColumnSpan(label, stacked ? 2 : 1);
            Grid.SetColumnSpan(editor, stacked ? 2 : 1);
            grid.RowSpacing = stacked ? 8 : 0;
            editor.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        }
        grid.Loaded += (_, _) =>
        {
            singleLineWidth = MeasureSingleLineWidth();
            UpdateRowLayout(grid.ActualWidth);
        };
        grid.SizeChanged += (_, e) => UpdateRowLayout(e.NewSize.Width);
        return grid;
    }

    private static Grid Row(string key, string help, FrameworkElement editor) =>
        Row(key, help, editor, out _);

    private static Border Card(string key, string help, FrameworkElement editor) =>
        Card(key, help, editor, out _);

    private static Border Card(string key, string help, FrameworkElement editor, out SettingInfoButton info) => new()
    {
        Style = (Style)Application.Current.Resources["SectionBorderStyle"], Padding = new(16, 12, 16, 12),
        MinHeight = 64, VerticalAlignment = VerticalAlignment.Center, Child = Row(key, help, editor, out info)
    };

    private async void CheckStartup() => await UiEvent.RunAsync(async () =>
    {
        int version = ++startupReadVersion;
        try
        {
            bool enabled = await Task.Run(StartupRegistration.IsEnabled);
            if (version != startupReadVersion || !IsLoaded) return;
            startupUnavailable = !enabled;
        }
        catch (Exception error)
        {
            if (version != startupReadVersion || !IsLoaded) return;
            startupUnavailable = false;
            AppDiagnostics.Failure("Settings", "StartupReadFailed", error);
            if (GeneralSection.Visibility == Visibility.Visible)
                Notice.Show(L10n.Get("Settings_StartupReadFailed"));
        }
        Refresh();
    });

    private void Refresh()
    {
        updating = true;
        var prefs = appearance.Settings;
        language.SelectedIndex = prefs.Language switch { "zh-CN" => 1, "en" => 2, _ => 0 };
        theme.SelectedValue = prefs.Theme;
        startup.SelectedValue = startupUnavailable ? StartupMode.Off : prefs.AutoStart;
        close.SelectedValue = prefs.CloseBehavior;
        logging.SelectedValue = !prefs.LoggingEnabled ? LoggingMode.Off
            : prefs.VerboseDiagnostics ? LoggingMode.Detailed : LoggingMode.Basic;
        exportLogs.IsEnabled = prefs.LoggingEnabled;
        RefreshPalette();
        RefreshAboutTheme();
        updating = false;
    }

    private void Apply(AppearanceSettings next)
    {
        if (updating || next == appearance.Settings) return;
        Notice.Hide();
        if (appearance.Set(next) is { } error) Notice.Show(error);
        Refresh();
    }

    private async void OnLanguageChanged(object sender, SelectionChangedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (updating) return;
        string preference = language.SelectedIndex switch { 1 => "zh-CN", 2 => "en", _ => "system" };
        if (preference == appearance.Settings.Language) return;
        try
        {
            if (PrepareLanguageChange != null) await PrepareLanguageChange();
            Apply(appearance.Settings with { Language = preference });
        }
        catch (OperationCanceledException)
        {
            // 用户在未保存草稿或活动操作确认框中主动取消了语言切换，静默还原下拉框即可。
        }
        catch (Exception error)
        {
            AppDiagnostics.Failure("Settings", "LanguageChangeFailed", error);
            Notice.Show(CoreMessageResolver.ResolveException(error));
        }
        finally { Refresh(); }
    });

    private void OnAutoUpdate(object sender, RoutedEventArgs e) =>
        Apply(appearance.Settings with { AutoCheckUpdate = !appearance.Settings.AutoCheckUpdate });

    private void ShowSuccess(string text)
    {
        Notice.ShowSuccess(text);
    }

    private void BuildPalette()
    {
        grayCheck = new FontIcon { Glyph = "\uE73E", FontSize = 14 };
        graySwatch = new Button
        {
            Content = grayCheck, Width = 30, Height = 30, MinWidth = 0, MinHeight = 0,
            CornerRadius = new(15), Padding = new(0), BorderThickness = new(1)
        };
        graySwatch.Click += (_, _) => Apply(appearance.Settings with { AccentEnabled = false });
        NameButton(graySwatch, "Settings_Gray");
        Swatches.Children.Insert(0, graySwatch);

        foreach (var (name, hex) in new[] { ("Blue", "#4CC2FF"), ("Purple", "#B69CFF"), ("Pink", "#F39BC1"),
            ("Orange", "#FFB36B"), ("Yellow", "#F2D66D"), ("Green", "#7BDCB5"), ("Cyan", "#64D8E4") })
        {
            AppearanceSettings.TryParseColor(hex, out var color);
            var fill = new SolidColorBrush(color);
            var check = new FontIcon { Glyph = "\uE73E", FontSize = 14, Foreground = new SolidColorBrush(Microsoft.UI.Colors.Black) };
            var button = new Button { Content = check, Width = 30, Height = 30, MinWidth = 0, MinHeight = 0,
                CornerRadius = new(15), Padding = new(0), BorderThickness = new(1), Background = fill };
            button.Resources["ButtonBackgroundPointerOver"] = fill;
            button.Resources["ButtonBackgroundPressed"] = fill;
            button.Click += (_, _) => Apply(appearance.Settings with { AccentEnabled = true, AccentColor = hex });
            NameButton(button, "Settings_Color_" + name);
            Swatches.Children.Insert(1 + colors.Count, button);
            colors.Add((hex, button, check));
        }
        AutomationProperties.SetName(Swatches, L10n.Get("Settings_ColorPaletteName"));
        NameButton(CustomColor, "Settings_CustomColor");
        CancelColor.Content = L10n.Get("Common_Cancel");
        ApplyColor.Content = L10n.Get("Common_Apply");
    }

    private static void NameButton(Button button, string key)
    {
        string title = L10n.Get(key);
        AutomationProperties.SetName(button, title);
        ToolTipService.SetToolTip(button, title);
    }

    private void RefreshPalette()
    {
        var prefs = appearance.Settings;
        bool isLight = ActualTheme == ElementTheme.Light;
        var outline = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush");
        var subtleStroke = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(0x24, 0, 0, 0)
            : Windows.UI.Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF));

        var grayFill = new SolidColorBrush(isLight
            ? Windows.UI.Color.FromArgb(0xFF, 0x5A, 0x5A, 0x5A)
            : Windows.UI.Color.FromArgb(0xFF, 0xBE, 0xBE, 0xBE));
        bool graySelected = !prefs.AccentEnabled;
        graySwatch.Background = grayFill;
        graySwatch.Resources["ButtonBackgroundPointerOver"] = grayFill;
        graySwatch.Resources["ButtonBackgroundPressed"] = grayFill;
        graySwatch.BorderBrush = graySelected ? outline : subtleStroke;
        graySwatch.BorderThickness = new(graySelected ? 2 : 1);
        grayCheck.Foreground = new SolidColorBrush(isLight ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black);
        grayCheck.Visibility = graySelected ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetItemStatus(graySwatch, L10n.Get(graySelected ? "Settings_Selected" : "Settings_Unselected"));

        bool preset = false;
        foreach (var (hex, button, check) in colors)
        {
            bool match = hex.Equals(prefs.AccentColor, StringComparison.OrdinalIgnoreCase);
            preset |= match;
            bool selected = prefs.AccentEnabled && match;
            AppearanceSettings.TryParseColor(hex, out var swatchRaw);
            var swatchDisplay = ThemeHelper.AdaptAccent(swatchRaw, !isLight);
            var swatchFill = new SolidColorBrush(swatchDisplay);
            button.Background = swatchFill;
            button.Resources["ButtonBackgroundPointerOver"] = swatchFill;
            button.Resources["ButtonBackgroundPressed"] = swatchFill;
            check.Foreground = new SolidColorBrush(ThemeHelper.AccentForeground(swatchDisplay, !isLight));
            button.BorderBrush = selected ? outline : subtleStroke;
            button.BorderThickness = new(selected ? 2 : 1);
            check.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetItemStatus(button, L10n.Get(selected ? "Settings_Selected" : "Settings_Unselected"));
        }
        AppearanceSettings.TryParseColor(prefs.AccentColor, out var color);
        var adapted = ThemeHelper.AdaptAccent(color, !isLight);
        var fill = new SolidColorBrush(adapted);
        bool customSelected = prefs.AccentEnabled && !preset;
        CustomColor.BorderBrush = customSelected ? outline : subtleStroke;
        CustomColor.BorderThickness = new(customSelected ? 2 : 1);
        Brush customBg = customSelected ? fill : CustomGradient();
        CustomColor.Background = customBg;
        CustomColor.Resources["ButtonBackgroundPointerOver"] = customBg;
        CustomColor.Resources["ButtonBackgroundPressed"] = customBg;
        CustomGlyph.Foreground = new SolidColorBrush(customSelected ? ThemeHelper.AccentForeground(adapted, !isLight) : Microsoft.UI.Colors.White);
        AutomationProperties.SetItemStatus(CustomColor, L10n.Get(customSelected ? "Settings_Selected" : "Settings_Unselected"));
        Hex.Text = prefs.AccentEnabled ? AppearanceSettings.ToHex(adapted) : L10n.Get("Settings_Gray");
        ColorDot.Fill = prefs.AccentEnabled ? fill : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
    }

    private static LinearGradientBrush CustomGradient()
    {
        var brush = new LinearGradientBrush { EndPoint = new(1, 1) };
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = Microsoft.UI.Colors.Coral });
        brush.GradientStops.Add(new GradientStop { Offset = .5, Color = Microsoft.UI.Colors.MediumPurple });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = Microsoft.UI.Colors.DeepSkyBlue });
        return brush;
    }

    private void OnChooseColor(object sender, object e)
    {
        AppearanceSettings.TryParseColor(appearance.Settings.AccentColor, out var color);
        AccentPicker.Color = ThemeHelper.AdaptAccent(color, ActualTheme != ElementTheme.Light);
    }

    private void OnApplyColor(object sender, RoutedEventArgs e)
    {
        Apply(appearance.Settings with { AccentEnabled = true, AccentColor = AppearanceSettings.ToHex(AccentPicker.Color) });
        ColorFlyout.Hide();
    }

    private void OnCancelColor(object sender, RoutedEventArgs e) => ColorFlyout.Hide();
}
