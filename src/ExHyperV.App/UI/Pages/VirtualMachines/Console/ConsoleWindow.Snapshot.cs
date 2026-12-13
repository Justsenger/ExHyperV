#if DEBUG
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
#endif

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

#if DEBUG
public sealed partial class ConsoleWindow
{
    private bool isDebugSnapshotInstance;

    internal FrameworkElement DebugSnapshotRoot => Root;

    internal static async Task<ConsoleWindow> CreateDebugSnapshotWindowAsync(ElementTheme? theme)
    {
        var dummyVm = new VmListItem(
            new Guid("b3880814-dc25-4902-81a6-cd583543441b"),
            "Windows 11 Dev",
            VmState.Running,
            "02:18:45")
        {
            OsIconName = "Windows"
        };

        var win = new ConsoleWindow(dummyVm) { isDebugSnapshotInstance = true };
        if (theme is { } explicitTheme)
            win.Root.RequestedTheme = explicitTheme;
        win.AppWindow.Resize(new SizeInt32(1040, 680));
        win.Activate();
        await Task.Delay(180);
        double scale = win.Root.XamlRoot?.RasterizationScale ?? 1.0;
        win.AppWindow.Resize(new SizeInt32(
            Math.Max(640, (int)Math.Round(1040 * scale)),
            Math.Max(480, (int)Math.Round(680 * scale))));
        await Task.Delay(100);
        return win;
    }

    internal async Task ApplyDebugSnapshotStageAsync(string stage, ElementTheme? theme)
    {
        if (theme is { } explicitTheme)
            Root.RequestedTheme = explicitTheme;

        capsuleTimer.Stop();
        noticeTimer.Stop();
        fpsTimer.Stop();
        manualHandshake.Stop();
        firstFrameTimer.Stop();

        TitleStrip.Visibility = Visibility.Visible;
        Capsule.Visibility = Visibility.Collapsed;
        Notice.Visibility = Visibility.Collapsed;
        FpsBadge.Visibility = Visibility.Collapsed;
        Screen.Visibility = Visibility.Collapsed;
        GpuScreen.Visibility = Visibility.Collapsed;

        string key = stage.ToLowerInvariant();
        ClearLauncher();
        if (key == "console-apps-switching")
        {
            powerState = VmState.Running;
            appCatalogBusy = true;
            ShowSwitchFreeze(CreateDebugConsoleFrameBitmap(960, 540));
            SetView(View.AppSession);
            if (SwitchFreeze.Source == null || SwitchSpinner.IsActive || PageContent.Visibility == Visibility.Visible)
                throw new InvalidOperationException("Switching must preserve the desktop before the spinner delay.");
            await Task.Delay(520);
            if (!SwitchSpinner.IsActive || SwitchOverlay.Visibility != Visibility.Visible ||
                !SessionMode.IsEnabled || TitleStrip.Visibility != Visibility.Visible)
                throw new InvalidOperationException("App loading must use the interactive console switch overlay.");
            DisplayApps(new[] { new Backend.ConsoleGuestApp("test", "test", null) });
            await Task.Delay(450);
            if (switchFreezeActive || SwitchSpinner.IsActive || SwitchFreeze.Source != null ||
                PageContent.Visibility != Visibility.Visible || !AppsSearch.IsEnabled)
                throw new InvalidOperationException("The first app batch must reveal the launcher and release the previous frame.");

            // Capture the same overlay without a video source for a reproducible reference.
            ClearLauncher();
            appCatalogBusy = true;
            ShowSwitchFreeze(null);
            Render();
            await Task.Delay(700);
            if (!SwitchSpinner.IsActive || SwitchConnectingText.Text != L10n.Get("Console_Connecting"))
                throw new InvalidOperationException("No-frame fallback must show the connecting animation.");
            return;
        }
        if (key is "console-apps" or "console-apps-filtered" or "console-apps-empty" or "console-apps-opening" or "console-apps-shortcut-menu")
        {
            powerState = VmState.Running;
            if (key == "console-apps-opening") VerifyAppModeNavigation();
            view = View.AppSession;
            liveSize = null;
            string[] sample = ["计算器", "记事本", "画图", "截图工具", "文件资源管理器", "设置", "时钟", "照片",
                "Microsoft Edge", "Microsoft Store", "Microsoft To Do", "便笺", "控制面板", "任务管理器", "终端", "相机"];
            if (key == "console-apps-opening") sample[^1] = "录音机";
            var apps = sample.Select(name => new Backend.ConsoleGuestApp(name, name, null)).ToArray();
            DisplayApps(apps);
            AppsSearch.Text = key switch { "console-apps-filtered" => "Microsoft", "console-apps-empty" => "xyzxyz", _ => "" };
            FilterApps();
            Render();
            if (key == "console-apps-opening")
            {
                // Exercise the same tile launch and render paths without connecting
                // a VM or invoking the Windows credentials dialog in a snapshot.
                debugLaunchAppOverride = app =>
                {
                    appLaunchQueue.Begin(app);
                };
                LaunchApp(apps[^1]);
                Render();
                await Task.Delay(500);
                var activeTile = appTiles[^1];
                if (debugLaunchAppOverride != null || PageContent.Visibility != Visibility.Visible ||
                    TitleStrip.Visibility != Visibility.Visible || !SessionMode.IsEnabled ||
                    SessionModeLabel.Text != L10n.Get("Settings_AppSession") ||
                    Overlay.Visibility == Visibility.Visible || AppTiles.Children.Count != apps.Length ||
                    !AppsSearch.IsEnabled || Notice.Visibility == Visibility.Visible ||
                    !activeTile.IsLaunching || !activeTile.Spinner.IsActive ||
                    activeTile.Spinner.Visibility != Visibility.Visible)
                    throw new InvalidOperationException("Opening a guest app must show the tile dots ring without bottom notice text.");
                appLaunchQueue.Clear();
                noticeTimer.Stop();
            }
            else if (key == "console-apps-shortcut-menu" && appTiles.Count > 2)
            {
                Activate();
                Root.UpdateLayout();
                var target = appTiles[2];
                target.IsHovered = true;
                target.MenuOpen = true;
                target.SyncShortcutVisibility();
                target.Tile.Background = SelectedFill;
                Root.UpdateLayout();
                var panel = BuildCompactMenuPanel(BuildAppShortcutOptions(target.App));
                var menuTheme = theme ?? Root.ActualTheme;
                var card = new Border
                {
                    RequestedTheme = menuTheme,
                    Background = new SolidColorBrush(menuTheme == ElementTheme.Light
                        ? Microsoft.UI.Colors.White : Windows.UI.Color.FromArgb(255, 44, 44, 44)),
                    BorderBrush = new SolidColorBrush(menuTheme == ElementTheme.Light
                        ? Windows.UI.Color.FromArgb(31, 0, 0, 0) : Windows.UI.Color.FromArgb(38, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(4),
                    Child = panel
                };
                var anchorPos = target.ShortcutButton.TransformToVisual(Root)
                    .TransformPoint(new Windows.Foundation.Point(0, target.ShortcutButton.ActualHeight + 4));
                var popup = new Popup
                {
                    XamlRoot = Root.XamlRoot,
                    IsLightDismissEnabled = false,
                    HorizontalOffset = anchorPos.X,
                    VerticalOffset = anchorPos.Y,
                    Child = card,
                    IsOpen = true
                };
                _ = popup;
                await Task.Delay(180);
            }
            return;
        }
        if (key == "console-connecting")
        {
            powerState = VmState.Running;
            view = View.Connecting;
            liveSize = null;
            Render();
            return;
        }

        if (key == "console-stopped")
        {
            powerState = VmState.PoweredOff;
            view = View.Stopped;
            liveSize = null;
            Render();
            return;
        }

        // Connected desktop presentation with deterministic synthetic frame
        powerState = VmState.Running;
        view = View.Connected;
        liveSize = (1920, 1080);
        Render();

        Scroll.Visibility = Visibility.Visible;
        Overlay.Visibility = Visibility.Collapsed;
        Connecting.Visibility = Visibility.Collapsed;
        Spinner.IsActive = false;
        StateCard.Visibility = Visibility.Collapsed;

        ResolutionLabel.Text = L10n.Format("Console_Size", 1920, 1080);
        ResolutionLabel.Visibility = Visibility.Visible;
        Resolution.IsEnabled = true;
        ZoomLabel.Text = L10n.Get("Common_Auto");
        SessionMode.IsEnabled = true;
        SessionModeLabel.Text = L10n.Get("Settings_Enhanced");
        Sas.IsEnabled = true;
        Screenshot.IsEnabled = true;
        Audio.IsEnabled = true;
        AudioIcon.Glyph = "\uEB43";

        Screen.Source = CreateDebugConsoleFrameBitmap(960, 540);
        Screen.Width = 960;
        Screen.Height = 540;
        Screen.Visibility = Visibility.Visible;

        if (key == "console-fps-notice")
        {
            TitleStrip.Visibility = Visibility.Collapsed;
            FpsBadge.Visibility = Visibility.Visible;
            FpsText.Text = L10n.Format("Console_FpsReadout", 60);
            NoticeText.Text = L10n.Get("Console_Copied");
            Notice.Visibility = Visibility.Visible;
            Capsule.Visibility = Visibility.Visible;
        }
        else if (key == "console-session-menu")
        {
            Activate();
            Root.UpdateLayout();
            // Use the live menu order. Only availability and selection are simulated.
            var panel = BuildCompactMenuPanel(SessionModeOptions().Select(option => option with
            {
                Selected = option.Label == L10n.Get("Settings_Enhanced"),
                Enabled = true,
                Tooltip = null,
                OnClick = static () => { }
            }));
            // The snapshot can request a theme different from the running app.
            // Its detached popup cannot inherit the console's themed resources.
            var menuTheme = theme ?? Root.ActualTheme;
            var card = new Border
            {
                RequestedTheme = menuTheme,
                Background = new SolidColorBrush(menuTheme == ElementTheme.Light
                    ? Microsoft.UI.Colors.White : Windows.UI.Color.FromArgb(255, 44, 44, 44)),
                BorderBrush = new SolidColorBrush(menuTheme == ElementTheme.Light
                    ? Windows.UI.Color.FromArgb(31, 0, 0, 0) : Windows.UI.Color.FromArgb(38, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(4),
                Child = panel
            };
            var anchorPos = SessionMode.TransformToVisual(Root).TransformPoint(new Windows.Foundation.Point(0, SessionMode.ActualHeight + 4));
            var popup = new Popup
            {
                XamlRoot = Root.XamlRoot,
                IsLightDismissEnabled = false,
                HorizontalOffset = anchorPos.X,
                VerticalOffset = anchorPos.Y,
                Child = card,
                IsOpen = true
            };
            _ = popup;
            await Task.Delay(140);
        }
        else if (key == "console-power-confirm" && Root.XamlRoot != null)
        {
            string label = L10n.Get("Dash_Power_ForceTurnOff");
            var dlg = new ContentDialog
            {
                XamlRoot = Root.XamlRoot,
                RequestedTheme = Root.ActualTheme,
                Title = L10n.Format("Dash_PowerConfirmTitle", label, vm.Name),
                Content = L10n.Get("Dash_PowerConfirm_TurnOffBody"),
                PrimaryButtonText = label,
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            _ = dlg.ShowAsync();
            await Task.Delay(180);
        }
    }

    internal void ShowDebugFeedbackForSnapshot(string text)
    {
        noticeTimer.Stop();
        NoticeText.Text = text;
        Notice.Visibility = Visibility.Visible;
    }

    private void VerifyAppModeNavigation()
    {
        // The snapshot window has no VM monitor. Exercise the real menu callbacks
        // up to the point where the monitor would start a desktop connection.
        if (!isDebugSnapshotInstance) throw new InvalidOperationException();
        var preference = sessionState.Preference;
        bool available = enhancedAvailable;
        try
        {
            enhancedAvailable = true;
            foreach (var mode in new[] { ConsoleSessionMode.RdpBasic, ConsoleSessionMode.RdpEnhanced })
            {
                view = View.AppSession;
                appHasSavedCredentials = mode == ConsoleSessionMode.RdpEnhanced;
                DisplayApps(new[] { new Backend.ConsoleGuestApp("test", "test", null) });
                if (mode == ConsoleSessionMode.RdpBasic)
                {
                    appCatalogBusy = true;
                    ShowSwitchFreeze(null);
                }
                Render();
                var choices = SessionModeOptions();
                int external = choices.FindIndex(item => item.Label == L10n.Get("Settings_SuperSession"));
                int apps = choices.FindIndex(item => item.Label == L10n.Get("Settings_AppSession"));
                if (apps != 2 || (external >= 0 && external != 3))
                    throw new InvalidOperationException("App session must be third, followed by the optional external session.");
                var key = mode == ConsoleSessionMode.RdpBasic ? "Settings_Basic" : "Settings_Enhanced";
                var choice = choices.Single(item => item.Label == L10n.Get(key));
                if (!choice.Enabled || !SessionMode.IsEnabled || TitleStrip.Visibility != Visibility.Visible ||
                    !choices.Single(item => item.Label == L10n.Get("Settings_AppSession")).Selected ||
                    choices.Any(item => item.Label == L10n.Get("Console_AppSessionChangeCreds")) ||
                    choices.Any(item => item.Label == L10n.Get("Console_AppSessionForgetCreds")))
                    throw new InvalidOperationException("Unexpected app session menu.");
                choice.OnClick();
                if (view != View.Connecting || sessionState.Target != mode ||
                    PageContent.Visibility == Visibility.Visible || switchFreezeActive || switchSpinnerTimer.IsEnabled || !reconnect)
                    throw new InvalidOperationException($"Cannot return to {mode} from the application launcher.");
            }
        }
        finally
        {
            manualHandshake.Stop();
            Preferences.Remove(vm.Id);
            sessionState.Preference = preference;
            enhancedAvailable = available;
            reconnect = appHasSavedCredentials = false;
            ClearLauncher();
        }
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        noticeTimer.Stop();
        Notice.Visibility = Visibility.Collapsed;
    }

    internal async Task ShutdownDebugSnapshotWindowAsync()
    {
        if (!isDebugSnapshotInstance) return;
        closing = true;
        capsuleTimer.Stop();
        noticeTimer.Stop();
        autoResizeTimer.Stop();
        fpsTimer.Stop();
        await StopMonitoringAsync();
        AppWindow.Closing -= OnClosing;
        Close();
    }

    private static WriteableBitmap CreateDebugConsoleFrameBitmap(int width, int height)
    {
        var dst = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            double ny = (double)y / height;
            for (int x = 0; x < width; x++)
            {
                double nx = (double)x / width;
                byte b = (byte)Math.Clamp(52 + (int)(nx * 44) + (int)(Math.Sin(ny * Math.PI) * 34), 0, 255);
                byte g = (byte)Math.Clamp(26 + (int)(nx * 26) + (int)(Math.Sin(ny * Math.PI) * 20), 0, 255);
                byte r = (byte)Math.Clamp(12 + (int)(nx * 14), 0, 255);

                if (x >= 120 && x < width - 120 && y >= 64 && y < height - 96)
                {
                    if (y < 98) { r = 32; g = 38; b = 52; }
                    else { r = 20; g = 24; b = 34; }
                    if (x == 120 || x == width - 121 || y == 64 || y == height - 97)
                    {
                        r = 76; g = 194; b = 255;
                    }
                    else if (y >= 124 && y < 132 && x >= 152 && x < 480)
                    {
                        r = 230; g = 234; b = 240;
                    }
                    else if ((y >= 156 && y < 162 || y >= 180 && y < 186 || y >= 204 && y < 210) && x >= 152 && x < 560)
                    {
                        r = 96; g = 165; b = 250;
                    }
                }
                else if (y >= height - 42)
                {
                    r = 18; g = 20; b = 26;
                }

                int off = (y * width + x) * 4;
                dst[off] = b;
                dst[off + 1] = g;
                dst[off + 2] = r;
                dst[off + 3] = 255;
            }
        }
        var wb = new WriteableBitmap(width, height);
        using (var stream = wb.PixelBuffer.AsStream())
            stream.Write(dst, 0, dst.Length);
        wb.Invalidate();
        return wb;
    }
}
#endif
