using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.System;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private sealed class AppTileState(ConsoleGuestApp app, Grid root, Button tile, Button shortcutButton, Grid iconHost, ConsoleDotsRing spinner)
    {
        internal ConsoleGuestApp App = app;
        internal Grid Root { get; } = root;
        internal Button Tile { get; } = tile;
        internal Button ShortcutButton { get; } = shortcutButton;
        internal Grid IconHost { get; } = iconHost;
        internal ConsoleDotsRing Spinner { get; } = spinner;
        internal bool IsHovered;
        internal bool MenuOpen;
        internal bool IsLaunching;
        internal long LaunchToken;

        internal void SyncShortcutVisibility()
        {
            bool visible = IsHovered || MenuOpen;
            ShortcutButton.Opacity = visible ? 1.0 : 0.0;
            ShortcutButton.IsHitTestVisible = visible;
        }
    }

    private enum AppCatalogScope { All, Installed, BuiltIn, SystemTools }

    private static AppCatalogScope lastAppScope = AppCatalogScope.All;

    private Button appsRefresh = null!;
    private bool appCatalogBusy, appCatalogFailed;
    private AppCatalogScope appScope = lastAppScope;
    private CancellationTokenSource? appListRequest;
    private Task appListWork = Task.CompletedTask;
#if DEBUG
    private Action<ConsoleGuestApp>? debugLaunchAppOverride;
#endif
    private ConsoleGuestApp? firstMatch;
    private readonly List<AppTileState> appTiles = [];
    private readonly Dictionary<string, AppTileState> appTilesById = new(StringComparer.OrdinalIgnoreCase);

    private void InitializeLauncher()
    {
        appsRefresh = SettingsActionButton.Create(L10n.Get("Console_AppsRefresh"), "\uE72C", size: 34, iconSize: 14);
        appsRefresh.Click += (_, _) => RefreshApps();
        AppsRefreshHost.Children.Add(appsRefresh);
    }

    private void LocalizeLauncher()
    {
        UpdateAppsScopeHeading();
        Tip(AppsScope, L10n.Get("Console_AppsScopeTip"));
        AppsSearch.PlaceholderText = L10n.Get("Console_AppsSearch");
        AutomationProperties.SetName(AppsSearch, AppsSearch.PlaceholderText);
        Tip(appsRefresh, L10n.Get("Console_AppsRefresh"));
        string shortcutTip = L10n.Get("Console_AppShortcutTip");
        foreach (var state in appTiles)
        {
            Tip(state.ShortcutButton, shortcutTip);
            AutomationProperties.SetName(state.ShortcutButton, shortcutTip);
        }
        FilterApps();
    }

    private void UpdateAppsScopeHeading()
    {
        AppsHeading.Text = L10n.Get(appScope switch
        {
            AppCatalogScope.Installed => "Console_AppsInstalled",
            AppCatalogScope.BuiltIn => "Console_AppsBuiltIn",
            AppCatalogScope.SystemTools => "Console_AppsSystemTools",
            _ => "Console_AppsAll"
        });
    }

    private void OnAppsScopeMenu(object sender, RoutedEventArgs e)
    {
        if (closing || appCatalogBusy || appCatalogFailed) return;
        ShowCompactFlyout(AppsScope, new CompactMenuOption[]
        {
            new(L10n.Get("Console_AppsAll"), appScope == AppCatalogScope.All, true, () => SelectAppScope(AppCatalogScope.All)),
            new(L10n.Get("Console_AppsInstalled"), appScope == AppCatalogScope.Installed, true, () => SelectAppScope(AppCatalogScope.Installed)),
            new(L10n.Get("Console_AppsBuiltIn"), appScope == AppCatalogScope.BuiltIn, true, () => SelectAppScope(AppCatalogScope.BuiltIn)),
            new(L10n.Get("Console_AppsSystemTools"), appScope == AppCatalogScope.SystemTools, true, () => SelectAppScope(AppCatalogScope.SystemTools))
        });
    }

    private void SelectAppScope(AppCatalogScope scope)
    {
        if (appScope == scope) return;
        appScope = scope;
        lastAppScope = scope;
        UpdateAppsScopeHeading();
        FilterApps();
    }

    private void RefreshApps()
    {
        if (closing || !IsAppSession || appSessionLaunching || appCatalogBusy) return;
        EnterAppSession(forcePrompt: appCatalogFailed, refresh: true);
    }

    private void ClearLauncher()
    {
        if (appCatalogBusy || IsAppSession) ClearSwitchFreeze();
        appListRequest?.Cancel();
        appListRequest = null;
        CancelBackgroundCatalogRefresh();
#if DEBUG
        debugLaunchAppOverride = null;
#endif
        firstMatch = null;
        appCatalogBusy = appCatalogFailed = false;
        appScope = lastAppScope;
        UpdateAppsScopeHeading();
        ClearLaunchingTiles();
        appTiles.Clear();
        appTilesById.Clear();
        AppTiles.Children.Clear();
        AppsSearch.Text = "";
        PageContent.Visibility = Visibility.Collapsed;
    }

    private void DisplayApps(IReadOnlyList<ConsoleGuestApp> apps, bool failed = false)
    {
        bool reveal = appCatalogBusy;
        appCatalogFailed = failed;
        appCatalogBusy = false;
        ClearLaunchingTiles();
        appTiles.Clear();
        appTilesById.Clear();
        AppTiles.Children.Clear();
        foreach (var app in apps)
        {
            var iconHost = new Grid { Width = 44, Height = 44, HorizontalAlignment = HorizontalAlignment.Center };
            iconHost.Children.Add(AppImage(app));
            var spinner = new ConsoleDotsRing(32.0, ThemeHelper.ThemeBrush(Root, "TextFillColorPrimaryBrush"))
            {
                IsActive = false,
                Visibility = Visibility.Collapsed
            };
            spinner.ActualThemeChanged += (_, _) => spinner.SetDotBrush(ThemeHelper.ThemeBrush(spinner, "TextFillColorPrimaryBrush"));
            iconHost.Children.Add(spinner);
            var content = new StackPanel { Spacing = 8, Width = 104 };
            content.Children.Add(iconHost);
            content.Children.Add(new TextBlock
            {
                Text = app.Name, FontSize = 13, TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
                LineHeight = 18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal
            });
            var tile = new Button
            {
                Tag = app, Content = content, Width = 112, Height = 104,
                Padding = new Thickness(4, 10, 4, 0), BorderThickness = new Thickness(0),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                CornerRadius = new CornerRadius(8), VerticalContentAlignment = VerticalAlignment.Top,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            var shortcutIcon = new FontIcon
            {
                FontFamily = AppFonts.SegoeFluent,
                Glyph = "\uE8A7",
                FontSize = 11
            };
            var shortcutButton = new Button
            {
                Content = shortcutIcon,
                Width = 24,
                Height = 24,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(0),
                Margin = new Thickness(0, 4, 4, 0),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(5),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Opacity = 0.0,
                IsHitTestVisible = false,
                OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(120) }
            };
            void SyncShortcutBrush() => shortcutIcon.Foreground = ThemeHelper.ThemeBrush(shortcutButton, "TextFillColorSecondaryBrush");
            shortcutButton.Loaded += (_, _) => SyncShortcutBrush();
            shortcutButton.ActualThemeChanged += (_, _) => SyncShortcutBrush();
            SyncShortcutBrush();

            string shortcutTip = L10n.Get("Console_AppShortcutTip");
            Tip(shortcutButton, shortcutTip);
            AutomationProperties.SetName(shortcutButton, shortcutTip);

            var tileRoot = new Grid { Width = 112, Height = 104 };
            tileRoot.Children.Add(tile);
            tileRoot.Children.Add(shortcutButton);

            var state = new AppTileState(app, tileRoot, tile, shortcutButton, iconHost, spinner);
            Tip(tile, app.Name);
            tile.Click += (_, _) => LaunchApp(state.App);
            shortcutButton.Click += (_, _) => ShowAppShortcutMenu(state, shortcutButton);
            tileRoot.PointerEntered += (_, _) =>
            {
                state.IsHovered = true;
                state.SyncShortcutVisibility();
            };
            tileRoot.PointerExited += (_, _) =>
            {
                state.IsHovered = false;
                state.SyncShortcutVisibility();
            };
            tileRoot.RightTapped += (_, e) =>
            {
                e.Handled = true;
                ShowAppShortcutMenu(state, shortcutButton);
            };
            appTiles.Add(state);
            appTilesById[app.Id] = state;
        }
        FilterApps();
        if (reveal)
        {
            Render();
            RevealSwitchTarget();
        }
    }

    private void ApplyAppIcons(IReadOnlyList<ConsoleGuestApp> apps)
    {
        // Leave search, scroll position, focus and in-flight launches untouched.
        for (int i = 0; i < apps.Count && i < appTiles.Count; i++)
        {
            var state = appTiles[i];
            var current = state.App;
            if (apps[i].Icon == null || current.Id != apps[i].Id) continue;
            if (current.Icon != null && current.Icon.AsSpan().SequenceEqual(apps[i].Icon)) continue;
            state.App = apps[i];
            state.Tile.Tag = apps[i];
            var img = AppImage(apps[i]);
            if (state.IsLaunching) img.Opacity = 0.35;
            if (state.IconHost.Children.Count > 0) state.IconHost.Children[0] = img;
            else state.IconHost.Children.Insert(0, img);
        }
    }

    private void UpdateAppsInPlace(IReadOnlyList<ConsoleGuestApp> apps)
    {
        if (apps.Count == appTiles.Count)
        {
            bool sameCatalog = true;
            for (int i = 0; i < apps.Count; i++)
            {
                var current = appTiles[i].App;
                if (!string.Equals(current.Id, apps[i].Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(current.Name, apps[i].Name, StringComparison.Ordinal) ||
                    current.Category != apps[i].Category)
                {
                    sameCatalog = false;
                    break;
                }
            }
            if (sameCatalog)
            {
                ApplyAppIcons(apps);
                return;
            }
        }
        DisplayApps(apps);
    }

    private static FrameworkElement AppImage(ConsoleGuestApp app)
    {
        if (app.Icon is { } bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes).AsRandomAccessStream();
                var bitmap = new BitmapImage();
                bitmap.SetSource(stream);
                return new Image { Source = bitmap, Width = 44, Height = 44, Stretch = Stretch.Uniform };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Diagnostics.AppDiagnostics.Write("Rail", "IconDecodeFailed", $"error={ex.GetType().Name}");
            }
        }
        return new FontIcon
        {
            FontFamily = AppFonts.SegoeFluent, Width = 44, Height = 44, FontSize = 32,
            Glyph = app.Id.Contains("Photos_", StringComparison.OrdinalIgnoreCase) ? "\uEB9F" : "\uECAA"
        };
    }

    private void OnAppsSearch(object sender, TextChangedEventArgs args)
    {
        if (AppTiles != null && appsRefresh != null) FilterApps();
    }

    private void FilterApps()
    {
        string query = AppsSearch.Text.Trim();
        int count = 0;
        firstMatch = null;
        // WrapPanel accounts for spacing between children even if collapsed.
        // Reuse decoded icons but lay out only the current result set.
        AppTiles.Children.Clear();
        foreach (var state in appTiles)
        {
            var app = state.App;
            bool inScope = appScope switch
            {
                AppCatalogScope.Installed => app.Category == ConsoleGuestAppCategory.Installed,
                AppCatalogScope.BuiltIn => app.Category == ConsoleGuestAppCategory.BuiltIn,
                AppCatalogScope.SystemTools => app.Category == ConsoleGuestAppCategory.SystemTool,
                _ => true
            };
            if (!inScope) continue;
            bool match = app.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
                         app.Id.Contains(query, StringComparison.OrdinalIgnoreCase);
            if (!match) continue;
            AppTiles.Children.Add(state.Root);
            firstMatch ??= app;
            count++;
        }
        AppsCount.Text = appCatalogBusy ? "" : count.ToString(L10n.UiCulture);
        AppsScope.IsEnabled = !appCatalogBusy && !appCatalogFailed;
        AppsSearch.IsEnabled = !appCatalogBusy && !appCatalogFailed;
        appsRefresh.IsEnabled = !appCatalogBusy && appListRequest == null;
        AppsMessage.Visibility = ShowWhen(!appCatalogBusy && !appCatalogFailed && count == 0);
        AppsMessage.Text = L10n.Get(appTiles.Count == 0
            ? "Console_AppsNone"
            : query.Length > 0 ? "Console_AppsMissing" : "Console_AppsCategoryEmpty");
        AppsScroll.Visibility = ShowWhen(!appCatalogBusy && count != 0);
        AppsScroll.ChangeView(null, 0, null, true);
    }

    private void OnAppsSearchKey(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && firstMatch is { } app) LaunchApp(app);
        else if (e.Key == VirtualKey.Escape) AppsSearch.Text = "";
        else return;
        e.Handled = true;
    }

    private bool TryBeginTileLaunch(ConsoleGuestApp app)
    {
        if (!appTilesById.TryGetValue(app.Id, out var state)) return true;
        if (state.IsLaunching) return false;
        state.IsLaunching = true;
        long token = ++state.LaunchToken;
        if (state.IconHost.Children.Count > 0) state.IconHost.Children[0].Opacity = 0.35;
        state.Spinner.Visibility = Visibility.Visible;
        state.Spinner.IsActive = true;
        _ = ClearLaunchingTileAfterDelayAsync(state, token);
        return true;
    }

    private async Task ClearLaunchingTileAfterDelayAsync(AppTileState state, long token)
    {
        try { await Task.Delay(4000, closingToken); }
        catch (OperationCanceledException) { return; }
        if (closing || state.LaunchToken != token || !state.IsLaunching) return;
        StopTileSpinner(state);
    }

    private void ClearLaunchingTile(string appId)
    {
        if (appTilesById.TryGetValue(appId, out var state)) StopTileSpinner(state);
    }

    private void ClearLaunchingTiles()
    {
        foreach (var state in appTiles) StopTileSpinner(state);
    }

    private static void StopTileSpinner(AppTileState state)
    {
        state.LaunchToken++;
        if (!state.IsLaunching) return;
        state.IsLaunching = false;
        if (state.IconHost.Children.Count > 0) state.IconHost.Children[0].Opacity = 1.0;
        state.Spinner.IsActive = false;
        state.Spinner.Visibility = Visibility.Collapsed;
    }

    private void LaunchApp(ConsoleGuestApp app)
    {
        if (closing || !IsAppSession || appCatalogFailed || appCatalogBusy ||
            (appSessionLaunching && appListRequest == null)) return;
        if (!TryBeginTileLaunch(app)) return;
#if DEBUG
        if (debugLaunchAppOverride is { } debugLaunch)
        {
            debugLaunchAppOverride = null;
            debugLaunch(app);
            return;
        }
#endif
        LaunchInAppSession(app);
    }

    private CompactMenuOption[] BuildAppShortcutOptions(ConsoleGuestApp app) =>
        new CompactMenuOption[]
        {
            new(
                L10n.Get("Console_AppShortcutDesktop"),
                Selected: false,
                Enabled: true,
                OnClick: () => CreateAppShortcut(() => ConsoleAppShortcutService.CreateDesktopShortcut(vm.Id, vm.Name, app), app.Name),
                IconGlyph: "\uE7F4",
                IconFontFamily: AppFonts.SegoeFluent),
            new(
                L10n.Get("Console_AppShortcutSaveAs"),
                Selected: false,
                Enabled: true,
                OnClick: () => _ = UiEvent.RunAsync(() => SaveAppShortcutAsAsync(app), _ => Notify(L10n.Get("Console_AppShortcutFailed"))),
                IconGlyph: "\uE8B7",
                IconFontFamily: AppFonts.SegoeFluent)
        };

    private void ShowAppShortcutMenu(AppTileState state, FrameworkElement anchor)
    {
        if (closing || appCatalogBusy || appCatalogFailed) return;
        state.MenuOpen = true;
        state.SyncShortcutVisibility();
        ShowCompactFlyout(anchor, BuildAppShortcutOptions(state.App), onClosed: () =>
        {
            state.MenuOpen = false;
            state.SyncShortcutVisibility();
        });
    }

    private void CreateAppShortcut(Func<string> createAction, string appName)
    {
        try
        {
            _ = createAction();
            Notify(L10n.Format("Console_AppShortcutCreated", appName), InfoBarSeverity.Success);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Diagnostics.AppDiagnostics.Write("Rail", "ShortcutCreateFailed", $"error={ex.GetType().Name}");
            Notify(L10n.Get("Console_AppShortcutFailed"));
        }
    }

    private async Task SaveAppShortcutAsAsync(ConsoleGuestApp app)
    {
        nint owner = WinRT.Interop.WindowNative.GetWindowHandle(this);
        string defaultName = ConsoleAppShortcutService.BuildDefaultShortcutName(app.Name, vm.Name);
        string? path = await ConsoleAppShortcutService.PickShortcutSavePathAsync(owner, defaultName, L10n.Get("Console_AppShortcutFilter"));
        if (closing || string.IsNullOrWhiteSpace(path)) return;
        CreateAppShortcut(() => ConsoleAppShortcutService.CreateShortcut(path, vm.Id, vm.Name, app), app.Name);
    }
}
