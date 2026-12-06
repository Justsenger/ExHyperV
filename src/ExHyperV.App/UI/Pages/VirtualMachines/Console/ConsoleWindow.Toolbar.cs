using ExHyperV.App.Localization;
using ExHyperV.ConsoleIpc;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

public sealed partial class ConsoleWindow
{
    private ContentDialog? confirmation;
    private static readonly (int Width, int Height)[] Resolutions =
        [(3840, 2160), (2560, 1440), (1920, 1080), (1600, 900), (1280, 720), (1024, 768), (800, 600)];
    private static readonly SolidColorBrush SelectedFill = new(Color.FromArgb(38, 150, 150, 150));
    private static readonly SolidColorBrush ReadoutForeground = new(Color.FromArgb(184, 255, 255, 255));
    private bool SavePrimary => Appearance.Settings.DefaultPowerAction == "Save";
    private VmPowerAction PrimaryPower => powerState != VmState.Running ? VmPowerAction.Start :
        SavePrimary ? VmPowerAction.Save : VmPowerAction.Stop;

    private static void Tip(FrameworkElement control, string text)
    {
        ToolTipService.SetToolTip(control, text);
        AutomationProperties.SetName(control, text);
    }

    private void Localize()
    {
        Root.Language = System.Globalization.CultureInfo.CurrentUICulture.Name;
        Tip(PowerDrop, L10n.Get("Dash_MorePowerActions"));
        Tip(Resolution, L10n.Get("Console_Resolution"));
        Tip(CapsuleResolution, L10n.Get("Console_Resolution"));
        Tip(Zoom, L10n.Get("Console_Zoom"));
        Tip(CapsuleZoom, L10n.Get("Console_Zoom"));
        Tip(SessionMode, L10n.Get("Console_SessionMode"));
        Tip(CapsuleMode, L10n.Get("Console_SessionMode"));
        Tip(CapsulePower, L10n.Get("Console_FsItem_Power"));
        Tip(Sas, L10n.Get("Console_SendSas"));
        Tip(CapsuleSas, L10n.Get("Console_SendSas"));
        Tip(Screenshot, L10n.Get("Console_Capture"));
        Tip(CapsuleScreenshot, L10n.Get("Console_Capture"));
        Tip(LeaveFullscreen, L10n.Get("Console_ExitFullscreen"));
        Tip(Fps, L10n.Get("Console_FpsTip"));
        Tip(CapsuleFps, L10n.Get("Console_FpsTip"));
        Tip(Pin, L10n.Get("Console_Pin"));
        FpsButtonLabel.Text = CapsuleFpsLabel.Text = L10n.Get("Console_Fps");
        ConnectingText.Text = L10n.Get("Console_Connecting");
    }

    private void Render()
    {
        if (closing) return;
        bool running = powerState == VmState.Running;
        bool disabled = view == View.Disabled;
        bool connected = view == View.Connected && connection != null;
        bool connecting = view is View.Connecting or View.WaitingForFrame;
        Title = L10n.Format("Console_Title", vm.Name);
        SwitchName.Text = CapsuleName.Text = vm.Name;
        SwitchIcon.Source = StateIcon.Source = OsIconSource.Get(vm.OsIconName);
        Tip(Switcher, vm.Name);
        Tip(CapsuleSwitcher, vm.Name);
        PowerIcon.FontFamily = CapsulePowerIcon.FontFamily = running ? AppFonts.FluentSystem : AppFonts.FluentFilled;
        PowerIcon.Glyph = CapsulePowerIcon.Glyph = !running ? "\uF610" : SavePrimary ? "\uF680" : "\uF60F";
        bool turnOffPending = busyPower && activePowerAction == VmPowerAction.TurnOff;
        Power.IsEnabled = !busyPower && powerState is VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.Running;
        PowerDrop.IsEnabled = running && !turnOffPending;
        CapsulePower.IsEnabled = running ? PowerDrop.IsEnabled : Power.IsEnabled;
        string powerTip = L10n.Get(!running ? "Dash_Power_Start" : SavePrimary ? "Dash_Power_SaveState" : "Dash_Power_ShutDown");
        Tip(Power, powerTip);
        Tip(CapsulePower, !running ? powerTip : L10n.Get("Console_FsItem_Power"));
        var displayedSize = connected ? liveSize ?? (IsEnhanced ? ResolvePreferredEnhancedSize() : null) : (IsEnhanced ? ResolvePreferredEnhancedSize() : null);
        if (displayedSize is { } size)
        {
            ResolutionLabel.Text = CapsuleResolutionLabel.Text = L10n.Format("Console_Size", size.Width, size.Height);
            ResolutionLabel.Visibility = CapsuleResolutionLabel.Visibility = Visibility.Visible;
        }
        else
        {
            ResolutionLabel.Text = CapsuleResolutionLabel.Text = "";
            ResolutionLabel.Visibility = CapsuleResolutionLabel.Visibility = Visibility.Collapsed;
        }
        bool canResize = running && connected && CanChangeDisplay && (DisplayModes != null || connection?.Video?.SupportsResize == true);
        Resolution.IsEnabled = CapsuleResolution.IsEnabled = canResize;
        if (!canResize && displayedSize != null)
        {
            ResolutionLabel.Foreground = CapsuleResolutionLabel.Foreground = ReadoutForeground;
        }
        else
        {
            ResolutionLabel.ClearValue(TextBlock.ForegroundProperty);
            CapsuleResolutionLabel.ClearValue(TextBlock.ForegroundProperty);
        }
        string resolutionTip = L10n.Get(sessionState.ActiveBackend != "RdpBasic" || displayedSize == null ? "Console_Resolution" : "Console_BasicResolution");
        Tip(Resolution, resolutionTip);
        Tip(CapsuleResolution, resolutionTip);
        ZoomLabel.Text = CapsuleZoomLabel.Text = ZoomText(UsesGuestDesktopScale ? desktopScale : zoom);
        string zoomTip = L10n.Get(UsesGuestDesktopScale ? "Console_EnhancedScale" : "Console_Zoom");
        Tip(Zoom, zoomTip);
        Tip(CapsuleZoom, zoomTip);
        string modeText = L10n.Get((sessionState.ActiveBackend ?? sessionState.Target.ToString()) switch
        {
            ConsoleExtensionCatalog.External => "Settings_SuperSession", "RdpEnhanced" => "Settings_Enhanced", _ => "Settings_Basic"
        });
        SessionMode.IsEnabled = CapsuleMode.IsEnabled = running && !disabled;
        SessionModeLabel.Text = CapsuleModeLabel.Text = modeText;
        Tip(SessionMode, L10n.Get("Console_SessionMode") + " / " + modeText);
        Tip(CapsuleMode, L10n.Get("Console_SessionMode") + " / " + modeText);
        CapsuleMode.Background = sessionState.ActiveBackend is "RdpEnhanced" or ConsoleExtensionCatalog.External ? SelectedFill : null;
        bool external = sessionState.ActiveBackend == ConsoleExtensionCatalog.External;
        bool basic = sessionState.ActiveBackend == ConsoleService.RdpBasicBackendId;
        Audio.IsEnabled = CapsuleAudio.IsEnabled = connected && playback != null;
        AudioIcon.Glyph = CapsuleAudioIcon.Glyph = PlaybackMuted ? "\uEB4B" : "\uEB43";
        Audio.Background = CapsuleAudio.Background = Audio.IsEnabled && !PlaybackMuted ? SelectedFill : null;
        string audioTip = L10n.Get(!connected || basic || (external && playback == null) ? "Console_AudioSessionUnavailable"
            : playback == null ? "Console_AudioDisabledInSettings" : PlaybackMuted ? "Console_Unmute" : "Console_Mute");
        Tip(Audio, audioTip);
        Tip(CapsuleAudio, audioTip);
        bool micReady = connected && CanSendMicrophone && capture != null;
        bool micLive = micReady && capture!.IsEnabled;
        Mic.IsEnabled = CapsuleMic.IsEnabled = micReady;
        MicIcon.Glyph = CapsuleMicIcon.Glyph = micLive ? "\uE720" : "\uF781";
        Mic.Background = CapsuleMic.Background = micLive ? SelectedFill : null;
        string micTip = L10n.Get(!connected || basic || (external && !micReady) ? "Console_MicSessionUnavailable"
            : capture == null ? "Console_MicDisabledInSettings" : micLive ? "Console_MicMute" : "Console_MicUnmute");
        Tip(Mic, micTip);
        Tip(CapsuleMic, micTip);
        CapsuleFps.Background = fpsVisible ? SelectedFill : null;
        ApplyFullscreenBarVisibility();
        Sas.IsEnabled = CapsuleSas.IsEnabled = connected && CanOperateInput;
        Screenshot.IsEnabled = CapsuleScreenshot.IsEnabled = connected && sessionState.Allows(ConsoleCapabilities.Video);
        Surface.IsTabStop = Sas.IsEnabled;
        FullscreenIcon.Glyph = fullscreen ? "\uE688" : "\uE685";
        Tip(Fullscreen, L10n.Get(fullscreen ? "Console_ExitFullscreen" : "Console_Fullscreen"));
        SyncFpsTracking();
        UpdateFpsOverlay(connected);
        Pin.Background = pinned ? SelectedFill : null;
        Scroll.Visibility = ShowWhen(connected || view == View.WaitingForFrame);
        Overlay.Visibility = ShowWhen(!connected);
        Connecting.Visibility = ShowWhen(connecting);
        Spinner.IsActive = connecting;
        StateCard.Visibility = ShowWhen(!connecting && !connected);
        StateTitle.Text = L10n.Get(view switch
        {
            View.Disconnected => "Console_Disconnected", View.Disabled => "Console_Disabled", _ => "Console_Stopped"
        });
        StateHint.Text = view == View.Disabled ? L10n.Get("Console_DisabledHint") :
            extensionFailureReason ?? (disconnectHint == null ? "" : L10n.Get(disconnectHint));
        StateHint.Visibility = ShowWhen(view == View.Disabled || (view == View.Disconnected && disconnectHint != null));
        StateAction.Visibility = ShowWhen(view is View.Disconnected or View.Stopped);
        StateAction.Content = L10n.Get(view == View.Stopped ? "Console_StartConnect" : "Console_Reconnect");
        StateAction.IsEnabled = view != View.Stopped || Power.IsEnabled;
    }

    private int fpsTracking;
    private int presentedFrameCounter;
    private int prevFpsCount;
    private double prevFpsDt;
    private long fpsSampleTimestamp;
    private bool fpsVisible;
    private int? displayedFps;

    internal void RecordPresentedFrame()
    {
        if (Volatile.Read(ref fpsTracking) != 0)
            Interlocked.Increment(ref presentedFrameCounter);
    }

    private void OnFpsToggle(object sender, RoutedEventArgs e)
    {
        fpsVisible = !fpsVisible;
        SyncFpsTracking();
        UpdateFpsOverlay(view == View.Connected && connection != null);
        if (view == View.Connected) FocusGuestSurface();
    }

    private void SyncFpsTracking()
    {
        bool shouldTrack = !closing && fpsVisible && view == View.Connected && connection != null;
        if (shouldTrack)
        {
            Volatile.Write(ref fpsTracking, 1);
            if (!fpsTimer.IsEnabled)
            {
                Interlocked.Exchange(ref presentedFrameCounter, 0);
                fpsSampleTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
                prevFpsCount = 0;
                prevFpsDt = 0;
                displayedFps = null;
                fpsTimer.Start();
            }
        }
        else
        {
            Volatile.Write(ref fpsTracking, 0);
            if (fpsTimer.IsEnabled) fpsTimer.Stop();
            prevFpsCount = 0;
            prevFpsDt = 0;
            displayedFps = null;
        }
    }

    private void UpdateFpsReadout()
    {
        if (closing || !fpsVisible || view != View.Connected || connection == null)
        {
            SyncFpsTracking();
            UpdateFpsOverlay(false);
            return;
        }
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        int count = Interlocked.Exchange(ref presentedFrameCounter, 0);
        double dt = System.Diagnostics.Stopwatch.GetElapsedTime(fpsSampleTimestamp, now).TotalSeconds;
        fpsSampleTimestamp = now;
        if (dt > 0.05)
        {
            double totalDt = prevFpsDt + dt;
            int totalFrames = prevFpsCount + count;
            displayedFps = totalDt > 0 ? Math.Max(0, (int)Math.Round(totalFrames / totalDt)) : 0;
            prevFpsCount = count;
            prevFpsDt = dt;
        }
        UpdateFpsOverlay(true);
    }

    private void UpdateFpsOverlay(bool connected)
    {
        Fps.Background = fpsVisible ? SelectedFill : null;
        FpsBadge.Visibility = ShowWhen(!closing && fpsVisible && connected);
        FpsText.Text = !fpsVisible
            ? ""
            : connected && displayedFps is { } fps
                ? L10n.Format("Console_FpsReadout", fps)
                : L10n.Get("Console_FpsIdle");
    }

    private static string ZoomText(int value) => value == 0 ? L10n.Get("Common_Auto") : L10n.Format("Console_Percent", value);

    private sealed record CompactMenuOption(string Label, bool Selected, bool Enabled, Action OnClick, string? Tooltip = null, bool SeparatorAfter = false);

    private CompactMenuOption AsyncMenuOption(string label, bool selected, bool enabled, Func<Task> onClick, string? tooltip = null, bool separatorAfter = false) =>
        new(label, selected, enabled, () => _ = UiEvent.RunAsync(onClick, Notify), tooltip, separatorAfter);

    private static StackPanel BuildCompactMenuPanel(IEnumerable<CompactMenuOption> options, Action? dismiss = null)
    {
        var panel = new StackPanel { Spacing = 2 };
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var dividerBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Brush;
        foreach (var option in options)
        {
            var button = new Button
            {
                Content = new TextBlock
                {
                    Text = option.Label,
                    FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center
                },
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(12, 0, 12, 0),
                Background = option.Selected ? SelectedFill : null,
                IsEnabled = option.Enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            if (!string.IsNullOrWhiteSpace(option.Tooltip)) Tip(button, option.Tooltip);
            button.Click += (_, _) => { dismiss?.Invoke(); option.OnClick(); };
            panel.Children.Add(button);
            if (option.SeparatorAfter)
                panel.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 2, 4, 2), Background = dividerBrush });
        }
        return panel;
    }

    private static void ShowCompactFlyout(FrameworkElement anchor, IEnumerable<CompactMenuOption> options)
    {
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        Flyout? flyout = null;
        flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = presenterStyle,
            Content = BuildCompactMenuPanel(options, () => flyout?.Hide())
        };
        flyout.ShowAt(anchor);
    }

    private IConsoleDisplayModes? DisplayModes => connection as IConsoleDisplayModes ?? connection?.Video as IConsoleDisplayModes;
    private bool CanOperateInput => sessionState.CanInput ||
        (sessionState.Allows(ConsoleCapabilities.Input) && connection is ConsoleIpcSession { CanTakeControl: true });
    private bool CanChangeDisplay => sessionState.Allows(ConsoleCapabilities.DisplayResize) &&
        (connection is ConsoleIpcSession ipc
            ? (sessionState.CanInput && ipc.CanSetResolution) || ipc.CanTakeControl
            : sessionState.CanInput && Granted(ConsoleCapabilities.Input) && Granted(ConsoleCapabilities.DisplayResize));

    private void OnResolutionMenu(object sender, RoutedEventArgs args)
    {
        if (!CanChangeDisplay) return;
        var current = liveSize ?? requestedSize;
        var source = connection;
        if (DisplayModes is { } modes)
        {
            IReadOnlyList<ConsoleDisplayMode> choices;
            try { choices = modes.GetModes(); }
            catch (Exception) { ResizeRejected(); return; }
            var anchor = sender as FrameworkElement ?? Resolution;
            if (modes is ConsoleIpcSession { CanDynamicDisplay: true } dynamicSession)
            {
                ShowExternalResolutionMenu(dynamicSession, choices, anchor);
                return;
            }
            ShowCompactFlyout(anchor, choices.DistinctBy(mode => (mode.Width, mode.Height)).Select(mode => AsyncMenuOption(
                L10n.Format("Console_SizeChoice", mode.Width, mode.Height),
                (mode.Width, mode.Height) == current, true, async () =>
                {
                    if (!CanChangeDisplay || source != connection) return;
                    if (modes is ConsoleIpcSession ipcSession && !ipcSession.HasControl && !await TryAcquireInputControlAsync())
                    {
                        ResizeRejected();
                        return;
                    }
                    ConsoleDisplayModeResult result;
                    try { result = await Task.Run(() => modes is ConsoleIpcSession ipc ? ipc.SetResolution(mode.Id) : modes.SetMode(mode.Id)); }
                    catch (Exception) { ResizeRejected(); return; }
                    if (source != connection) return;
                    if (!result.Accepted || result.ActiveMode is not { } applied) { ResizeRejected(); return; }
                    requestedSize = (applied.Width, applied.Height);
                    ResetWindowFit();
                    SetFrameSize(applied.Width, applied.Height);
                    RememberDisplay();
                    Render();
                    FocusGuestSurface();
                })));
            return;
        }
        var menuOptions = new List<CompactMenuOption>(Resolutions.Length + 1)
        {
            new(L10n.Get("Common_Auto"), fixedSize == null, true, () =>
            {
                if (!CanChangeDisplay || source != connection) return;
                fixedSize = null;
                requestedSize = (1280, 720);
                ResetWindowFit();
                if (!fullscreen && windowed.State == Microsoft.UI.Windowing.OverlappedPresenterState.Restored)
                    FitWindowToAspect();
                var target = ResolvePreferredEnhancedSize();
                requestedSize = target;
                RememberDisplay();
                userResizePending = false;
                uint scale = EffectiveDesktopScale(target.Width);
                if (connection?.Video?.Resize(target.Width, target.Height, scale) == true)
                    appliedGuestScale = scale;
                else
                    ScheduleAutoGuestResize();
                Render();
                FocusGuestSurface();
            }, SeparatorAfter: true)
        };
        foreach (var size in Resolutions)
        {
            var chosen = size;
            menuOptions.Add(new(
                L10n.Format("Console_SizeChoice", chosen.Width, chosen.Height),
                fixedSize == chosen,
                true,
                () =>
                {
                    if (!CanChangeDisplay || source != connection) return;
                    fixedSize = chosen;
                    requestedSize = chosen;
                    ResetWindowFit();
                    uint scale = EffectiveDesktopScale(chosen.Width);
                    userResizePending = true;
                    if (connection?.Video?.Resize(chosen.Width, chosen.Height, scale) != true) { ResizeRejected(); return; }
                    appliedGuestScale = scale;
                    FitWindowToAspect(chosen.Width, chosen.Height);
                    RememberDisplay();
                    Render();
                    FocusGuestSurface();
                }));
        }
        ShowCompactFlyout(sender as FrameworkElement ?? Resolution, menuOptions);
    }

    private async Task<bool> AcquireDisplayControlOnClickAsync(ConsoleIpcSession source)
    {
        if (closing || !CanChangeDisplay || source != connection) return false;
        if (source.HasControl || await TryAcquireInputControlAsync())
            return !closing && source == connection && source.HasControl && CanChangeDisplay;
        if (source == connection && !closing)
        {
            userResizePending = true;
            ResizeRejected();
        }
        return false;
    }

    private void ShowExternalResolutionMenu(ConsoleIpcSession ipc, IReadOnlyList<ConsoleDisplayMode> choices, FrameworkElement anchor)
    {
        var options = new List<CompactMenuOption>
        {
            AsyncMenuOption(L10n.Get("Common_Auto"), fixedSize == null, true, async () =>
            {
                if (!await AcquireDisplayControlOnClickAsync(ipc)) return;
                externalResizeGeneration++;
                externalPendingResize = null;
                fixedSize = null;
                RememberDisplay();
                if (TryGetTargetGuestPixelSize(out int w, out int h))
                {
                    bool matches = !externalResizeInFlight && LiveSizeMatches(w, h);
                    uint scale = EffectiveDesktopScale(w);
                    if (!matches || scale != appliedGuestScale)
                        EnqueueExternalDisplayResize(ipc, matches ? 0 : w, matches ? 0 : h, scale, dynamic: true, userInitiated: true);
                    else SizeSurface();
                }
                else ScheduleAutoGuestResize(immediate: true);
                Render();
                FocusGuestSurface();
            }, separatorAfter: true)
        };
        foreach (var mode in choices.DistinctBy(mode => (mode.Width, mode.Height)))
        {
            var size = (mode.Width, mode.Height);
            options.Add(AsyncMenuOption(L10n.Format("Console_SizeChoice", size.Width, size.Height), fixedSize == size, true, async () =>
            {
                if (!await AcquireDisplayControlOnClickAsync(ipc)) return;
                ResetWindowFit();
                uint scale = EffectiveDesktopScale(size.Width);
                if (!externalResizeInFlight && liveSize == size && appliedGuestScale == scale)
                {
                    fixedSize = requestedSize = size;
                    FitWindowToAspect(size.Width, size.Height);
                    RememberDisplay();
                    Render();
                }
                else EnqueueExternalDisplayResize(ipc, size.Width, size.Height, scale, dynamic: false, userInitiated: true);
                FocusGuestSurface();
            }));
        }
        ShowCompactFlyout(anchor, options);
    }

    private void OnZoomMenu(object sender, RoutedEventArgs args)
    {
        if (UsesGuestDesktopScale)
        {
            var source = connection;
            ShowCompactFlyout(sender as FrameworkElement ?? Zoom, ((int[])[0, 300, 250, 200, 175, 150, 125, 100]).Select(value => AsyncMenuOption(
                ZoomText(value),
                value == desktopScale,
                true,
                async () =>
                {
                    if (source is ConsoleIpcSession ipc)
                    {
                        if (!await AcquireDisplayControlOnClickAsync(ipc)) return;
                        desktopScale = value;
                        if (zoom != 0) { zoom = 0; SizeSurface(); }
                        RememberDisplay();
                        int refWidth = liveSize?.Width ?? (TryGetTargetGuestPixelSize(out int w, out _) ? w : requestedSize.Width);
                        EnqueueExternalDisplayResize(ipc, 0, 0, EffectiveDesktopScale(refWidth), dynamic: fixedSize == null, userInitiated: true);
                        if (value == 0) ScheduleAutoGuestResize();
                        UpdateCursor();
                        Render();
                        FocusGuestSurface();
                        return;
                    }
                    if (!CanChangeDisplay || source != connection) return;
                    desktopScale = value;
                    RememberDisplay();
                    if (zoom != 0) { zoom = 0; SizeSurface(); }
                    var current = liveSize ?? ResolvePreferredEnhancedSize();
                    userResizePending = true;
                    uint scale = EffectiveDesktopScale(current.Width);
                    if (connection?.Video?.SupportsResize == true
                        && !connection.Video.Resize(current.Width, current.Height, scale))
                    {
                        ResizeRejected();
                    }
                    else
                    {
                        appliedGuestScale = scale;
                    }
                    if (value == 0) ScheduleAutoGuestResize();
                    UpdateCursor();
                    Render();
                    FocusGuestSurface();
                },
                separatorAfter: value == 0)));
            return;
        }
        ShowCompactFlyout(sender as FrameworkElement ?? Zoom, ((int[])[0, 200, 150, 125, 100, 75, 50]).Select(value => new CompactMenuOption(
            ZoomText(value),
            value == zoom,
            true,
            () => { zoom = value; RememberDisplay(); if (value == 0) { ResetWindowFit(); FitWindowToAspect(); } SizeSurface(); Render(); FocusGuestSurface(); },
            SeparatorAfter: value == 0)));
    }

    private void OnSessionModeMenu(object sender, RoutedEventArgs args)
    {
        bool canEnhanced = powerState == VmState.Running && view != View.Disabled && firstGenKnown != true && enhancedAvailable;
        var options = new List<CompactMenuOption>(3)
        {
            new(L10n.Get("Settings_Basic"), sessionState.ActiveBackend == "RdpBasic", true, () => SwitchSessionMode(ConsoleSessionMode.RdpBasic)),
            new(L10n.Get("Settings_Enhanced"), IsEnhanced, canEnhanced, () => SwitchSessionMode(ConsoleSessionMode.RdpEnhanced),
                canEnhanced ? null : L10n.Get("Console_EnhancedUnavailable"))
        };
        if (Appearance.Settings.ShowExtensionEntries || sessionState.ActiveBackend == ConsoleExtensionCatalog.External || sessionState.Target == ConsoleSessionMode.External)
        {
            options.Add(new(L10n.Get("Settings_SuperSession"), sessionState.ActiveBackend == ConsoleExtensionCatalog.External, true,
                () => SwitchSessionMode(ConsoleSessionMode.External)));
        }
        ShowCompactFlyout((FrameworkElement)sender, options);
    }


    private bool CanRunPower(VmPowerAction action) =>
        !busyPower || (activePowerAction != VmPowerAction.TurnOff
            && action != activePowerAction
            && action is VmPowerAction.TurnOff or VmPowerAction.Restart);

    private void OnPowerMenu(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, CapsulePower) && powerState != VmState.Running)
        {
            RunPower(VmPowerAction.Start);
            return;
        }
        var menu = new MenuFlyout();
        void Add(VmPowerAction action, string key, string glyph, bool filled = false)
        {
            var icon = new FontIcon { Glyph = glyph, FontFamily = filled ? AppFonts.FluentFilled : AppFonts.FluentSystem, FontSize = 16 };
            var item = new MenuFlyoutItem { Text = L10n.Get(key), Icon = icon, IsEnabled = CanRunPower(action) };
            if (action == VmPowerAction.TurnOff) item.Foreground = icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 232, 17, 35));
            item.Click += (_, _) => RunPower(action);
            menu.Items.Add(item);
        }
        if (SavePrimary) Add(VmPowerAction.Stop, "Dash_Power_ShutDown", "\uF60F");
        else Add(VmPowerAction.Save, "Dash_Power_SaveState", "\uF680");
        if (ReferenceEquals(sender, CapsulePower))
        {
            if (SavePrimary) Add(VmPowerAction.Save, "Dash_Power_SaveState", "\uF680");
            else Add(VmPowerAction.Stop, "Dash_Power_ShutDown", "\uF60F");
        }
        Add(VmPowerAction.Restart, "Dash_Power_Restart", "\uF13E");
        Add(VmPowerAction.Suspend, "Dash_Power_Pause", "\uF5AC", true);
        menu.Items.Add(new MenuFlyoutSeparator());
        Add(VmPowerAction.TurnOff, "Dash_Power_ForceTurnOff", "\uF60F");
        menu.ShowAt(sender as FrameworkElement ?? PowerDrop);
    }

    private void ApplyFullscreenBarVisibility()
    {
        var items = Appearance.Settings.FullscreenBarItems;
        bool showName = items.HasFlag(ConsoleFullscreenBarItems.VmName);
        CapsuleSwitcher.Visibility = ShowWhen(showName);
        CapsuleSep.Visibility = ShowWhen(showName);
        CapsulePower.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Power));
        CapsuleResolution.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Resolution));
        CapsuleZoom.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Zoom));
        CapsuleMode.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.SessionMode));
        CapsuleAudio.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Audio));
        CapsuleMic.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Mic));
        CapsuleSas.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Sas));
        CapsuleFps.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Fps));
        CapsuleScreenshot.Visibility = ShowWhen(items.HasFlag(ConsoleFullscreenBarItems.Screenshot));
    }

    private void OnCapsuleContextRequested(object sender, Microsoft.UI.Xaml.Input.ContextRequestedEventArgs args)
    {
        args.Handled = true;
        var current = Appearance.Settings.FullscreenBarItems;
        var menu = ContextMenuHelper.CreateMenu();
        menu.Opened += (_, _) => capsuleTimer.Stop();
        menu.Closed += (_, _) =>
        {
            if (fullscreen && !pinned && !capsuleTimer.IsEnabled)
                capsuleTimer.Start();
        };

        void AddToggle(ConsoleFullscreenBarItems flag, string labelKey)
        {
            var item = new ToggleMenuFlyoutItem
            {
                Text = L10n.Get(labelKey),
                IsChecked = current.HasFlag(flag)
            };
            item.Click += (_, _) =>
            {
                var latest = Appearance.Settings.FullscreenBarItems;
                var next = latest.HasFlag(flag) ? latest & ~flag : latest | flag;
                Appearance.Set(Appearance.Settings with { ConsoleFullscreenBarMask = (int)next });
            };
            menu.Items.Add(item);
        }

        AddToggle(ConsoleFullscreenBarItems.VmName, "Console_FsItem_VmName");
        AddToggle(ConsoleFullscreenBarItems.Power, "Console_FsItem_Power");
        AddToggle(ConsoleFullscreenBarItems.Resolution, "Console_FsItem_Resolution");
        AddToggle(ConsoleFullscreenBarItems.Zoom, "Console_FsItem_Zoom");
        AddToggle(ConsoleFullscreenBarItems.SessionMode, "Console_FsItem_SessionMode");
        AddToggle(ConsoleFullscreenBarItems.Audio, "Console_FsItem_Audio");
        AddToggle(ConsoleFullscreenBarItems.Mic, "Console_FsItem_Mic");
        AddToggle(ConsoleFullscreenBarItems.Sas, "Console_Sas");
        AddToggle(ConsoleFullscreenBarItems.Fps, "Console_Fps");
        AddToggle(ConsoleFullscreenBarItems.Screenshot, "Console_FsItem_Screenshot");

        if (args.TryGetPosition(Capsule, out var pos))
            ContextMenuHelper.ShowAtPointer(menu, Capsule, pos);
        else
            menu.ShowAt(Capsule);
    }

    private void OnStateAction(object sender, RoutedEventArgs e)
    {
        if (view == View.Stopped) RunPower(VmPowerAction.Start);
        else
        {
            BeginManualSwitch(sessionState.Preference);
            reconnect = true;
            retryPending = false;
            retryBudget = StartupRetryLimit;
            sessionState.ResetFallback();
            ResetWindowFit();
            SetView(View.Connecting);
            RefreshSoon();
        }
    }

    private void OnPrimaryPower(object sender, RoutedEventArgs e) => RunPower(PrimaryPower);

    private void RunPower(VmPowerAction action)
    {
        if (closing || !switchWork.IsCompleted || !CanRunPower(action)) return;
        _ = UiEvent.RunAsync(() => ChangePowerAsync(vm.Id, action, ++powerGeneration), Notify);
    }

    private async Task ChangePowerAsync(Guid id, VmPowerAction action, long generation)
    {
        busyPower = true;
        activePowerAction = action;
        Render();
        bool CurrentOperation() => generation == powerGeneration && !closing && vm.Id == id;
        try
        {
            if (action == VmPowerAction.TurnOff)
            {
                string label = L10n.Get("Dash_Power_ForceTurnOff");
                confirmation = new ContentDialog
                {
                    XamlRoot = Root.XamlRoot, RequestedTheme = Root.ActualTheme,
                    Title = L10n.Format("Dash_PowerConfirmTitle", label, vm.Name),
                    Content = L10n.Get("Dash_PowerConfirm_TurnOffBody"),
                    PrimaryButtonText = label,
                    PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                    CloseButtonText = L10n.Get("Common_Cancel"),
                    DefaultButton = ContentDialogButton.None
                };
                var decision = await confirmation.ShowAsync();
                if (!CurrentOperation() || decision != ContentDialogResult.Primary) return;
            }
            var result = await Task.Run(() => VmPowerService.ExecuteControlActionAsync(id, action));
            if (!CurrentOperation()) return;
            bool escalatedRestart = false;
            if (!result.Success)
            {
                if (action == VmPowerAction.Restart)
                {
                    var (escalated, resetResult) = await VmPowerFallback.TryForceResetAsync(id, result);
                    if (!CurrentOperation()) return;
                    escalatedRestart = escalated;
                    if (!escalated) { Notify(CoreMessageResolver.ResolveError(resetResult)); RefreshSoon(); return; }
                }
                else if (action == VmPowerAction.Stop && VmPowerFallback.CanEscalate(result))
                {
                    string reason = CoreMessageResolver.ResolveError(result);
                    if (!await VmPowerFallback.ConfirmForceTurnOffAsync(Root.XamlRoot, Root.ActualTheme, vm.Name, reason, d => confirmation = d)
                        || !CurrentOperation())
                    {
                        if (CurrentOperation()) RefreshSoon();
                        return;
                    }
                    var turnOff = await Task.Run(() => VmPowerService.ExecuteControlActionAsync(id, VmPowerAction.TurnOff));
                    if (!CurrentOperation()) return;
                    if (!turnOff.Success) Notify(CoreMessageResolver.ResolveError(turnOff));
                    RefreshSoon();
                    return;
                }
                else
                {
                    Notify(CoreMessageResolver.ResolveError(result));
                    RefreshSoon();
                    return;
                }
            }
            if (action is VmPowerAction.Start or VmPowerAction.Restart)
            {
                await DropConnectionAsync();
                if (!CurrentOperation()) return;
                reconnect = true;
                retryPending = false;
                retryBudget = StartupRetryLimit;
                sessionState.ResetFallback();
                ResetWindowFit();
                SetView(View.Connecting);
                if (escalatedRestart) Notify(L10n.Get("Dash_Power_RestartEscalated"));
            }
            RefreshSoon();
        }
        finally
        {
            if (generation == powerGeneration)
            {
                confirmation = null;
                busyPower = false;
                activePowerAction = null;
                if (!closing) Render();
            }
        }
    }

    private void OnMute(object sender, RoutedEventArgs args)
    {
        if (!Audio.IsEnabled || playback == null) return;
        bool external = sessionState.ActiveBackend == ConsoleExtensionCatalog.External;
        bool nextMuted = !PlaybackMuted;
        if (external)
        {
            externalMuted = nextMuted;
            pendingExternalMute = (vm.Id, nextMuted);
        }
        else
        {
            muted = nextMuted;
            RememberDisplay();
        }
        playback.SetMuted(nextMuted);
        Render();
        FocusGuestSurface();
        if (external && externalMuteSave.IsCompleted)
            externalMuteSave = SaveExternalMuteAsync();
    }

    private async Task SaveExternalMuteAsync()
    {
        while (pendingExternalMute is { } requested)
        {
            string? error = null;
            try
            {
                var result = await VmMetadataService.SetAsync(requested.Vm, VmMetadataService.ExternalPlaybackKey, requested.Muted ? "Off" : "On");
                if (!result.Success) error = CoreMessageResolver.ResolveError(result);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                error = L10n.Get("Console_PlaybackSaveFailed");
            }
            if (pendingExternalMute != requested) continue;
            pendingExternalMute = null;
            if (error != null && !closing && vm.Id == requested.Vm) Notify(error);
        }
    }

    private bool CanSendMicrophone => sessionState.CanInput && Granted(ConsoleCapabilities.AudioInput) && Granted(ConsoleCapabilities.Input);

    private void OnMicToggle(object sender, RoutedEventArgs args)
    {
        if (!CanSendMicrophone || capture == null) return;
        capture.SetEnabled(!capture.IsEnabled);
        Render();
        FocusGuestSurface();
    }

    private async void OnSwitcher(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (pollLifetime == null) return;
        var token = pollLifetime.Token;
        var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name, VmIdentityFields.State, VmMetadataFields.Key, VmMetadataFields.Value]);
        var list = new StackPanel { MinWidth = 220, MaxWidth = 420, Spacing = 2 };
        var flyout = new Flyout { Content = new ScrollViewer { MaxHeight = 400, Content = list } };
        Switcher.IsEnabled = false;
        IReadOnlyList<VmQueryRow> rows;
        try { rows = await ReadRowsAsync(request, token); }
        finally { if (!closing) Switcher.IsEnabled = true; }
        token.ThrowIfCancellationRequested();
        foreach (var row in rows.OrderBy(r => r.Get(VmIdentityFields.Name).Value, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!Guid.TryParse(row.Key, out var id)) continue;
            var state = row.Get(VmIdentityFields.State);
            var target = new VmListItem(id, row.Get(VmIdentityFields.Name).Value ?? row.Key, state.HasValue ? state.Value : null, "")
                { OsIconName = OsIconSource.ReadName(row) };
            bool current = id == vm.Id, open = WindowsByVm.ContainsKey(id);
            var grid = new Grid { ColumnSpacing = 2 };
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition());
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(new Image { Width = 16, Height = 16, Source = OsIconSource.Get(target.OsIconName) });
            var name = new TextBlock { Text = target.Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            content.Children.Add(name);
            var status = new TextBlock { FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Opacity = .7,
                Text = current ? L10n.Get("Console_Current") : open ? L10n.Get("Console_Open") : target.State };
            Grid.SetColumn(status, 2);
            content.Children.Add(status);
            var select = new Button { Content = content, Padding = new Thickness(6, 3, 6, 3), Background = current ? SelectedFill : null,
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            Tip(select, target.Name);
            select.Click += (_, _) => { flyout.Hide(); switchWork = SwitchAsync(target); };
            grid.Children.Add(select);
            if (!open)
            {
                var pop = new Button { Content = new FontIcon { Glyph = "\uE8A7", FontSize = 16, FontFamily = AppFonts.SegoeFluent }, Padding = new Thickness(5) };
                Tip(pop, L10n.Get("Console_NewWindow"));
                pop.Click += (_, _) => { flyout.Hide(); Open(target); };
                Grid.SetColumn(pop, 1);
                grid.Children.Add(pop);
            }
            list.Children.Add(grid);
        }
        flyout.ShowAt(sender as FrameworkElement ?? Switcher);
    }, Notify);
}
