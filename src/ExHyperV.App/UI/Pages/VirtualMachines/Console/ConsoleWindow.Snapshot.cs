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
        fpsTimer.Stop();
        manualHandshake.Stop();
        firstFrameTimer.Stop();

        TitleStrip.Visibility = Visibility.Visible;
        Capsule.Visibility = Visibility.Collapsed;
        Notice.Hide();
        FpsBadge.Visibility = Visibility.Collapsed;
        Screen.Visibility = Visibility.Collapsed;
        GpuScreen.Visibility = Visibility.Collapsed;

        string key = stage.ToLowerInvariant();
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
            Notify(L10n.Get("Console_Copied"), InfoBarSeverity.Success);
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
        Notify(text, InfoBarSeverity.Informational);
    }

    internal void ClearDebugFeedbackForSnapshot()
    {
        Notice.Hide();
    }

    internal async Task ShutdownDebugSnapshotWindowAsync()
    {
        if (!isDebugSnapshotInstance) return;
        closing = true;
        capsuleTimer.Stop();
        Notice.Hide();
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
