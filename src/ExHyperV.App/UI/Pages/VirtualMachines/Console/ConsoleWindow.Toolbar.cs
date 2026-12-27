using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shared.Appearance;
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
    private static readonly SolidColorBrush LightSelectedFill = new(Color.FromArgb(22, 0, 0, 0));
    private static readonly SolidColorBrush ReadoutForeground = new(Color.FromArgb(184, 255, 255, 255));
    private static readonly SolidColorBrush LightReadoutForeground = new(Color.FromArgb(165, 0, 0, 0));
    private static readonly SolidColorBrush DangerRedBrush = new(Color.FromArgb(255, 232, 17, 35));
    private static readonly SolidColorBrush VideoBackdrop = new(Color.FromArgb(255, 13, 13, 13));
    private static readonly SolidColorBrush TitleChromeBackdrop = new(Color.FromArgb(173, 32, 32, 32));
    private static readonly SolidColorBrush TransparentBackdrop = new(Color.FromArgb(0, 0, 0, 0));
    private SolidColorBrush TitleSelectedFill => Root.ActualTheme == ElementTheme.Light ? LightSelectedFill : SelectedFill;
    private SolidColorBrush TitleReadoutForeground => Root.ActualTheme == ElementTheme.Light ? LightReadoutForeground : ReadoutForeground;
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
        Root.Language = L10n.UiCulture.Name;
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
        Tip(CapsuleGrip, L10n.Get("Console_FsBarGrip"));
        FpsButtonLabel.Text = CapsuleFpsLabel.Text = L10n.Get("Console_Fps");
        ConnectingText.Text = L10n.Get(ResolveConnectingTextKey());
        SwitchConnectingText.Text = L10n.Get("Console_Connecting");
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
        Power.IsEnabled = !busyPower && (ConsoleTransitionPolicy.IsActionableStartState(powerState) || powerState == VmState.Running);
        PowerDrop.IsEnabled = running && !turnOffPending;
        CapsulePower.IsEnabled = running ? PowerDrop.IsEnabled : Power.IsEnabled;
        string powerTip = L10n.Get(!running ? "Dash_Power_Start" : SavePrimary ? "Dash_Power_SaveState" : "Dash_Power_ShutDown");
        Tip(Power, powerTip);
        Tip(CapsulePower, !running ? powerTip : L10n.Get("Console_FsItem_Power"));
        string displayedBackend = connecting ? sessionState.Target.ToString() : (sessionState.ActiveBackend ?? sessionState.Target.ToString());
        bool showingEnhanced = connecting ? TargetEnhanced : IsEnhanced;
        var displayedSize = liveSize ?? (showingEnhanced ? ResolvePreferredEnhancedSize() : (connecting ? switchPreservedSize : null));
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
            ResolutionLabel.Foreground = CapsuleResolutionLabel.Foreground = TitleReadoutForeground;
        }
        else
        {
            ResolutionLabel.ClearValue(TextBlock.ForegroundProperty);
            CapsuleResolutionLabel.ClearValue(TextBlock.ForegroundProperty);
        }
        string resolutionTip = L10n.Get(displayedBackend != "RdpBasic" || displayedSize == null ? "Console_Resolution" : "Console_BasicResolution");
        Tip(Resolution, resolutionTip);
        Tip(CapsuleResolution, resolutionTip);
        bool usesGuestScale = connecting ? (TargetEnhanced || sessionState.Target == ConsoleSessionMode.External) : UsesGuestDesktopScale;
        Zoom.IsEnabled = CapsuleZoom.IsEnabled = connected && !disabled;
        ZoomLabel.Text = CapsuleZoomLabel.Text = ZoomText(usesGuestScale ? desktopScale : zoom);
        string zoomTip = L10n.Get(usesGuestScale ? "Console_EnhancedScale" : "Console_Zoom");
        Tip(Zoom, zoomTip);
        Tip(CapsuleZoom, zoomTip);
        string modeText = L10n.Get(displayedBackend switch
        {
            ConsoleBackendIds.External => "Settings_SuperSession", "RdpEnhanced" => "Settings_Enhanced", _ => "Settings_Basic"
        });
        SessionMode.IsEnabled = CapsuleMode.IsEnabled = running && !disabled;
        SessionModeLabel.Text = CapsuleModeLabel.Text = modeText;
        Tip(SessionMode, L10n.Get("Console_SessionMode"));
        Tip(CapsuleMode, L10n.Get("Console_SessionMode"));
        CapsuleMode.Background = displayedBackend is "RdpEnhanced" or ConsoleBackendIds.External ? TitleSelectedFill : null;
        bool external = sessionState.ActiveBackend == ConsoleBackendIds.External;
        bool basic = sessionState.ActiveBackend == ConsoleBackendIds.RdpBasic;
        Audio.IsEnabled = CapsuleAudio.IsEnabled = connected && playback != null;
        AudioIcon.Glyph = CapsuleAudioIcon.Glyph = PlaybackMuted ? "\uEB4B" : "\uEB43";
        Audio.Background = CapsuleAudio.Background = null;
        string audioTip = L10n.Get(!connected || basic || (external && playback == null) ? "Console_AudioSessionUnavailable"
            : playback == null ? "Console_AudioDisabledInSettings" : PlaybackMuted ? "Console_Unmute" : "Console_Mute");
        Tip(Audio, audioTip);
        Tip(CapsuleAudio, audioTip);
        bool micReady = connected && CanSendMicrophone && capture != null;
        bool micLive = micReady && capture!.IsEnabled;
        Mic.IsEnabled = CapsuleMic.IsEnabled = micReady;
        MicIcon.Glyph = CapsuleMicIcon.Glyph = micLive ? "\uE720" : "\uF781";
        Mic.Background = CapsuleMic.Background = micLive ? TitleSelectedFill : null;
        string micTip = L10n.Get(!connected || basic || (external && !micReady) ? "Console_MicSessionUnavailable"
            : capture == null ? "Console_MicDisabledInSettings" : micLive ? "Console_MicMute" : "Console_MicUnmute");
        Tip(Mic, micTip);
        Tip(CapsuleMic, micTip);
        Fps.IsEnabled = CapsuleFps.IsEnabled = connected && !disabled;
        CapsuleFps.Background = fpsVisible && connected ? TitleSelectedFill : null;
        ApplyFullscreenBarVisibility();
        Sas.IsEnabled = CapsuleSas.IsEnabled = connected && CanOperateInput;
        Screenshot.IsEnabled = CapsuleScreenshot.IsEnabled = connected && sessionState.Allows(ConsoleCapabilities.Video);
        Surface.IsTabStop = Sas.IsEnabled;
        Fullscreen.IsEnabled = fullscreen || (connected && !disabled);
        FullscreenIcon.Glyph = fullscreen ? "\uE688" : "\uE685";
        Tip(Fullscreen, L10n.Get(fullscreen ? "Console_ExitFullscreen" : "Console_Fullscreen"));
        SyncFpsTracking();
        UpdateFpsOverlay(connected);
        Pin.Background = pinned ? TitleSelectedFill : null;
        Scroll.Visibility = ShowWhen(connected || view == View.WaitingForFrame);
        bool freezeCoversConnecting = switchFreezeActive && connecting;
        Overlay.Visibility = ShowWhen(!connected && !freezeCoversConnecting);
        Connecting.Visibility = ShowWhen(connecting && !freezeCoversConnecting);
        Spinner.IsActive = connecting && !freezeCoversConnecting;
        ConnectingText.Text = L10n.Get(ResolveConnectingTextKey());
        bool showingState = !connecting && !connected;
        Viewport.Background = showingState ? TransparentBackdrop : VideoBackdrop;
        Overlay.Background = showingState ? TransparentBackdrop : VideoBackdrop;
        TitleStrip.Background = showingState || Root.ActualTheme == ElementTheme.Light ? TransparentBackdrop : TitleChromeBackdrop;
        StateCard.Visibility = ShowWhen(showingState);
        bool isResumeState = view == View.Stopped && ConsoleTransitionPolicy.IsResumeFromState(powerState);
        StateIcon.Opacity = view == View.Disabled ? 0.45 : 1.0;
        StateTitle.Text = L10n.Get(view switch
        {
            View.Disconnected => "Console_Disconnected",
            View.Disabled => "Console_Disabled",
            _ => ConsoleTransitionPolicy.ResolveStoppedTitleKey(powerState)
        });
        StateActionWrap.Visibility = ShowWhen(view is View.Disconnected or View.Stopped or View.Disabled);
        bool showGuestToolsBtn = view == View.Disconnected && extensionStatus && extensionGuestNotReady &&
            CanUseConsoleGuestTools();
        StateGuestToolsAction.Visibility = ShowWhen(showGuestToolsBtn);
        if (showGuestToolsBtn)
        {
            string guestToolsLabel = L10n.Get(guestToolsMountedHint ? "Console_EjectGuestTools" : "Console_MountGuestTools");
            StateGuestToolsText.Text = guestToolsLabel;
            StateGuestToolsAction.IsEnabled = !guestToolsBusy;
            Tip(StateGuestToolsAction, guestToolsLabel);
            AutomationProperties.SetName(StateGuestToolsAction, guestToolsLabel);
        }
        if (view == View.Disabled)
        {
            var enableCondition = firstGenKnown != null && powerState is { } ps && shieldedKnown is { } sh
                ? backend.Settings.GetConsoleSupportModificationCondition(firstGenKnown == true ? 1 : 2, ps, sh)
                : VmModificationCondition.Denied("");
            StateActionIcon.FontFamily = AppFonts.SegoeFluent;
            StateActionIcon.Glyph = "\uE73E";
            StateActionText.Text = L10n.Get("Console_Enable");
            StateAction.IsEnabled = !busyEnableConsole && !consoleEnablePending && !busyPower && enableCondition.CanModify;
            string enableTip = enableCondition.CanModify
                ? L10n.Get("Console_Enable")
                : CoreMessageResolver.ResolveConditionReason(enableCondition) is { Length: > 0 } reason
                    ? reason
                    : L10n.Get("Console_Enable");
            Tip(StateActionWrap, enableTip);
            AutomationProperties.SetName(StateAction, enableTip);
        }
        else if (view == View.Stopped)
        {
            string actionLabel = L10n.Get(isResumeState ? "Dash_Power_Resume" : "Dash_Power_Start");
            StateActionIcon.FontFamily = AppFonts.FluentFilled;
            StateActionIcon.Glyph = "\uF610";
            StateActionText.Text = actionLabel;
            StateAction.IsEnabled = Power.IsEnabled;
            Tip(StateActionWrap, actionLabel);
            AutomationProperties.SetName(StateAction, actionLabel);
        }
        else
        {
            string reconnectLabel = L10n.Get("Console_Reconnect");
            string disconnectTip = extensionFailureReason ?? (disconnectHint == null ? reconnectLabel : L10n.Get(disconnectHint));
            StateActionIcon.FontFamily = AppFonts.FluentSystem;
            StateActionIcon.Glyph = "\uF13E";
            StateActionText.Text = reconnectLabel;
            StateAction.IsEnabled = true;
            Tip(StateActionWrap, disconnectTip);
            AutomationProperties.SetName(StateAction, reconnectLabel);
        }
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
        Fps.Background = fpsVisible && connected ? TitleSelectedFill : null;
        FpsBadge.Visibility = ShowWhen(!closing && fpsVisible && connected);
        FpsText.Text = !fpsVisible
            ? ""
            : connected && displayedFps is { } fps
                ? L10n.Format("Console_FpsReadout", fps)
                : L10n.Get("Console_FpsIdle");
    }

    private static string ZoomText(int value) => value == 0 ? L10n.Get("Common_Auto") : L10n.Format("Console_Percent", value);

    private sealed record CompactMenuOption(
        string Label,
        bool Selected,
        bool Enabled,
        Action OnClick,
        string? Tooltip = null,
        bool SeparatorAfter = false,
        string? IconGlyph = null,
        FontFamily? IconFontFamily = null,
        bool IsDanger = false);

    private CompactMenuOption AsyncMenuOption(string label, bool selected, bool enabled, Func<Task> onClick, string? tooltip = null, bool separatorAfter = false) =>
        new(label, selected, enabled, () => _ = UiEvent.RunAsync(onClick, Notify), tooltip, separatorAfter);

    private static Style CreateCompactFlyoutPresenterStyle()
    {
        var presenterStyle = new Style(typeof(FlyoutPresenter));
        presenterStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(4)));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0.0));
        presenterStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        return presenterStyle;
    }

    private static StackPanel BuildCompactMenuPanel(IEnumerable<CompactMenuOption> options, Action? dismiss = null, List<ToolTip>? ownedTips = null)
    {
        var panel = new StackPanel { Spacing = 2 };
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var dividerBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Brush;
        foreach (var option in options)
        {
            var labelText = new TextBlock
            {
                Text = option.Label,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center
            };
            FontIcon? leadingIcon = null;
            object buttonContent;
            if (!string.IsNullOrEmpty(option.IconGlyph))
            {
                leadingIcon = new FontIcon
                {
                    Glyph = option.IconGlyph,
                    FontFamily = option.IconFontFamily ?? AppFonts.FluentSystem,
                    FontSize = 15,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var contentPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    VerticalAlignment = VerticalAlignment.Center
                };
                contentPanel.Children.Add(leadingIcon);
                contentPanel.Children.Add(labelText);
                buttonContent = contentPanel;
            }
            else
            {
                buttonContent = labelText;
            }
            var button = new Button
            {
                Content = buttonContent,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(10, 0, 10, 0),
                Background = option.Selected ? SelectedFill : null,
                IsEnabled = option.Enabled,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
            if (option.IsDanger)
            {
                labelText.Foreground = DangerRedBrush;
                if (leadingIcon != null) leadingIcon.Foreground = DangerRedBrush;
            }
            bool showInfoBadge = !option.Enabled && !string.IsNullOrWhiteSpace(option.Tooltip);
            if (!showInfoBadge && !string.IsNullOrWhiteSpace(option.Tooltip)) Tip(button, option.Tooltip);
            button.Click += (_, _) => { dismiss?.Invoke(); option.OnClick(); };
            if (showInfoBadge)
            {
                var row = new Grid { ColumnSpacing = 0 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                button.Padding = new Thickness(10, 0, 2, 0);
                row.Children.Add(button);

                var infoIcon = new FontIcon
                {
                    Glyph = "\uE946",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = 11.5
                };
                var infoBadge = new Border
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(0, 0, 6, 0),
                    CornerRadius = new CornerRadius(9),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Child = infoIcon
                };
                void SyncInfoBrush(bool hovered) => infoIcon.Foreground = ThemeHelper.ThemeBrush(
                    infoBadge, hovered ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                bool infoHovered = false;
                infoBadge.Loaded += (_, _) => SyncInfoBrush(infoHovered);
                infoBadge.ActualThemeChanged += (_, _) => SyncInfoBrush(infoHovered);
                SyncInfoBrush(false);

                var tip = new ToolTip
                {
                    Content = new TextBlock
                    {
                        Text = option.Tooltip!,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 280,
                        FontSize = 12
                    },
                    Placement = PlacementMode.Right
                };
                ownedTips?.Add(tip);
                ToolTipService.SetToolTip(infoBadge, tip);
                AutomationProperties.SetName(infoBadge, option.Tooltip!);
                infoBadge.PointerEntered += (_, _) =>
                {
                    infoHovered = true;
                    infoBadge.Background = SelectedFill;
                    SyncInfoBrush(true);
                };
                infoBadge.PointerExited += (_, _) =>
                {
                    infoHovered = false;
                    infoBadge.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    SyncInfoBrush(false);
                    tip.IsOpen = false;
                };
                infoBadge.PointerPressed += (_, e) =>
                {
                    e.Handled = true;
                    tip.IsOpen = !tip.IsOpen;
                };
                infoBadge.Unloaded += (_, _) => tip.IsOpen = false;
                Grid.SetColumn(infoBadge, 1);
                row.Children.Add(infoBadge);
                panel.Children.Add(row);
            }
            else
            {
                panel.Children.Add(button);
            }
            if (option.SeparatorAfter)
                panel.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 2, 4, 2), Background = dividerBrush });
        }
        return panel;
    }

    private static void ShowCompactFlyout(FrameworkElement anchor, IEnumerable<CompactMenuOption> options, Action? onClosed = null)
    {
        var presenterStyle = CreateCompactFlyoutPresenterStyle();
        var ownedTips = new List<ToolTip>();
        void CloseTips()
        {
            foreach (var tip in ownedTips) tip.IsOpen = false;
        }
        Flyout? flyout = null;
        void Dismiss() { CloseTips(); flyout?.Hide(); }
        var panel = BuildCompactMenuPanel(options, Dismiss, ownedTips);
        flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = presenterStyle,
            Content = panel
        };
        flyout.Closing += (_, _) => CloseTips();
        flyout.Closed += (_, _) => { CloseTips(); onClosed?.Invoke(); };
        flyout.ShowAt(anchor);
    }

    private IConsoleDisplayModes? DisplayModes => connection as IConsoleDisplayModes ?? connection?.Video as IConsoleDisplayModes;
    private bool CanOperateInput => sessionState.CanInput ||
        (sessionState.Allows(ConsoleCapabilities.Input) && ConsoleBackend.GetDesktopControls(connection) is { CanTakeControl: true });
    private bool CanChangeDisplay => sessionState.Allows(ConsoleCapabilities.DisplayResize) &&
        (ConsoleBackend.GetDesktopControls(connection) is { } controls
            ? (sessionState.CanInput && controls.CanSetResolution) || controls.CanTakeControl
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
            catch (Exception ex)
            {
                if (ex is not OperationCanceledException) AppDiagnostics.Failure("Console", "DisplayModesReadFailed", ex, TraceEventType.Warning);
                ResizeRejected(); return;
            }
            var anchor = sender as FrameworkElement ?? Resolution;
            var controls = ConsoleBackend.GetDesktopControls(modes as IConsoleConnection);
            if (controls is { CanDynamicDisplay: true })
            {
                ShowExternalResolutionMenu(controls, choices, anchor);
                return;
            }
            ShowCompactFlyout(anchor, choices.DistinctBy(mode => (mode.Width, mode.Height)).Select(mode => AsyncMenuOption(
                L10n.Format("Console_SizeChoice", mode.Width, mode.Height),
                (mode.Width, mode.Height) == current, true, async () =>
                {
                    if (!CanChangeDisplay || source != connection) return;
                    if (controls is { HasControl: false } && !await TryAcquireInputControlAsync())
                    {
                        ResizeRejected();
                        return;
                    }
                    ConsoleDisplayModeResult result;
                    try
                    {
                        result = controls != null
                            ? await controls.SetResolutionAsync(mode.Id)
                            : await Task.Run(() => modes.SetMode(mode.Id));
                    }
                    catch (Exception ex)
                    {
                        if (ex is not OperationCanceledException) AppDiagnostics.Failure("Console", "ResolutionChangeFailed", ex, TraceEventType.Warning);
                        ResizeRejected(); return;
                    }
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
                var (guestW, guestH, scale) = GuestTarget(target.Width, target.Height);
                if (connection?.Video?.Resize(guestW, guestH, scale) == true)
                {
                    bool scaleChanged = appliedGuestScale != scale;
                    appliedGuestScale = scale;
                    if (scaleChanged) UpdateCursor();
                }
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
                    var (guestW, guestH, scale) = GuestTarget(chosen.Width, chosen.Height);
                    userResizePending = true;
                    if (connection?.Video?.Resize(guestW, guestH, scale) != true) { ResizeRejected(); return; }
                    bool scaleChanged = appliedGuestScale != scale;
                    appliedGuestScale = scale;
                    if (scaleChanged) UpdateCursor();
                    FitWindowToAspect(chosen.Width, chosen.Height);
                    RememberDisplay();
                    Render();
                    FocusGuestSurface();
                }));
        }
        ShowCompactFlyout(sender as FrameworkElement ?? Resolution, menuOptions);
    }

    private async Task<bool> AcquireDisplayControlOnClickAsync(IConsoleDesktopControls controls)
    {
        var source = controls.Connection;
        if (closing || !CanChangeDisplay || source != connection) return false;
        if (controls.HasControl || await TryAcquireInputControlAsync())
            return !closing && source == connection && controls.HasControl && CanChangeDisplay;
        if (source == connection && !closing)
        {
            userResizePending = true;
            ResizeRejected();
        }
        return false;
    }

    private void ShowExternalResolutionMenu(IConsoleDesktopControls controls, IReadOnlyList<ConsoleDisplayMode> choices, FrameworkElement anchor)
    {
        var options = new List<CompactMenuOption>
        {
            AsyncMenuOption(L10n.Get("Common_Auto"), fixedSize == null, true, async () =>
            {
                if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                externalResizeGeneration++;
                externalPendingResize = null;
                fixedSize = null;
                RememberDisplay();
                if (TryGetTargetGuestPixelSize(out int w, out int h))
                {
                    bool matches = !externalResizeInFlight && LiveSizeMatches(w, h);
                    uint scale = EffectiveDesktopScale(w);
                    if (!matches || scale != appliedGuestScale)
                        EnqueueExternalDisplayResize(controls.Connection, matches ? 0 : w, matches ? 0 : h, scale, dynamic: true, userInitiated: true);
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
                if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                ResetWindowFit();
                uint scale = EffectiveDesktopScale(size.Width);
                if (!externalResizeInFlight && liveSize == size && appliedGuestScale == scale)
                {
                    fixedSize = requestedSize = size;
                    FitWindowToAspect(size.Width, size.Height);
                    RememberDisplay();
                    Render();
                }
                else EnqueueExternalDisplayResize(controls.Connection, size.Width, size.Height, scale, dynamic: false, userInitiated: true);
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
                    if (ConsoleBackend.GetDesktopControls(source) is { } controls)
                    {
                        if (!await AcquireDisplayControlOnClickAsync(controls)) return;
                        desktopScale = value;
                        if (zoom != 0) { zoom = 0; SizeSurface(); }
                        RememberDisplay();
                        int refWidth = liveSize?.Width ?? (TryGetTargetGuestPixelSize(out int w, out _) ? w : requestedSize.Width);
                        EnqueueExternalDisplayResize(controls.Connection, 0, 0, EffectiveDesktopScale(refWidth), dynamic: fixedSize == null, userInitiated: true);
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
                    var current = UsesLocalDesktopScale ? ResolvePreferredEnhancedSize() : liveSize ?? ResolvePreferredEnhancedSize();
                    userResizePending = true;
                    var (guestW, guestH, scale) = GuestTarget(current.Width, current.Height);
                    if (connection?.Video?.SupportsResize == true
                        && !connection.Video.Resize(guestW, guestH, scale))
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

    private bool CanSelectExternalSession(out string? disabledReason)
    {
        var snapshot = ConsoleBackend.InspectExtension(vm.Id);
        if (ConsoleBackendIds.CanSelectExtension(ConsoleBackend.ExtensionRegistered && AppBackend.Current.Extensions.Current?.Console?.Allows(Extensions.ExtensionFeatures.Session) == true, snapshot, out string? reasonKey))
        {
            disabledReason = null;
            return true;
        }
        disabledReason = L10n.Get(reasonKey!);
        return false;
    }

    private void OnSessionModeMenu(object sender, RoutedEventArgs args) =>
        ShowCompactFlyout((FrameworkElement)sender, SessionModeOptions());

    private bool CanUseConsoleGuestTools()
    {
        if (!Appearance.Settings.ShowsConsole) return false;
        if (!AppBackend.Current.Extensions.HasConsoleGuestToolsIso) return false;
        if (!ConsoleBackend.ExtensionRegistered) return false;
        if (AppBackend.Current.Extensions.Current?.Console?.Allows(Extensions.ExtensionFeatures.Session) != true) return false;
        var snapshot = ConsoleBackend.InspectExtension(vm.Id);
        return snapshot.Host.Code == ConsoleExtensionStateCode.Ready &&
               snapshot.Authorization.Code == ConsoleExtensionStateCode.Ready;
    }

    private bool guestToolsMountedHint;
    private bool guestToolsBusy;

    private async Task RefreshGuestToolsHintAsync(Guid targetVmId, CancellationToken token)
    {
        try
        {
            var status = await AppBackend.Current.Extensions.GetConsoleGuestToolsStatusAsync(targetVmId, token).ConfigureAwait(false);
            if (token.IsCancellationRequested || closing || !status.Success || status.Data is null) return;
            bool mounted = status.Data.Available && status.Data.Mounted;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (closing || vm.Id != targetVmId) return;
                if (guestToolsMountedHint != mounted)
                {
                    guestToolsMountedHint = mounted;
                    Render();
                }
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { AppDiagnostics.FailureOnce("Console", "GuestToolsStatusFailed", ex, TraceEventType.Warning); }
    }

    private void OnStateGuestToolsAction(object sender, RoutedEventArgs e)
    {
        if (closing || guestToolsBusy) return;
        _ = UiEvent.RunAsync(ToggleConsoleGuestToolsIsoAsync, Notify);
    }

    private async Task ToggleConsoleGuestToolsIsoAsync()
    {
        if (guestToolsBusy) return;
        guestToolsBusy = true;
        Render();
        try
        {
            var ext = AppBackend.Current.Extensions;
            var status = await ext.GetConsoleGuestToolsStatusAsync(vm.Id, CancellationToken.None);
            if (!status.Success || status.Data is null || !status.Data.Available)
            {
                Notify(status.Error ?? L10n.Get("Extension_Missing"), InfoBarSeverity.Warning);
                return;
            }
            if (status.Data.Mounted)
            {
                var eject = await ext.EjectConsoleGuestToolsIsoAsync(vm.Id, CancellationToken.None);
                if (eject.Success)
                {
                    guestToolsMountedHint = false;
                    Notify(L10n.Get("Console_GuestToolsEjected"), InfoBarSeverity.Success);
                }
                else
                {
                    Notify(eject.Error ?? L10n.Get("Extension_Error"), InfoBarSeverity.Error);
                }
                return;
            }
            var mount = await ext.MountConsoleGuestToolsIsoAsync(vm.Id, CancellationToken.None);
            if (mount.Success)
            {
                guestToolsMountedHint = true;
                Notify(L10n.Get("Console_GuestToolsMounted"), InfoBarSeverity.Success);
            }
            else
            {
                Notify(mount.Error ?? L10n.Get("Extension_Error"), InfoBarSeverity.Error);
            }
        }
        finally
        {
            guestToolsBusy = false;
            if (!closing) Render();
        }
    }

    private List<CompactMenuOption> SessionModeOptions()
    {
        bool canEnhanced = powerState == VmState.Running && view != View.Disabled && enhancedAvailable;
        string enhancedUnavailableReason = hostEnhancedEnabled switch
        {
            false => L10n.Get("Console_EnhancedHostDisabled"),
            true => L10n.Get("Console_EnhancedGuestUnavailable"),
            null => L10n.Get("Console_EnhancedUnavailable")
        };
        var options = new List<CompactMenuOption>(4)
        {
            new(L10n.Get("Settings_Basic"), sessionState.ActiveBackend == "RdpBasic", true, () => SwitchSessionMode(ConsoleSessionMode.RdpBasic)),
            new(L10n.Get("Settings_Enhanced"), IsEnhanced, canEnhanced, () => SwitchSessionMode(ConsoleSessionMode.RdpEnhanced),
                canEnhanced ? null : enhancedUnavailableReason),
        };
        if (AppBackend.Current.Extensions.Current?.Console == null || Appearance.Settings.ShowsConsole || sessionState.ActiveBackend == ConsoleBackendIds.External || sessionState.Target == ConsoleSessionMode.External)
        {
            bool activeExternal = sessionState.ActiveBackend == ConsoleBackendIds.External;
            string? externalReason = null;
            bool canExternal = activeExternal || CanSelectExternalSession(out externalReason);
            bool hasGuestIso = CanUseConsoleGuestTools();
            options.Add(new(L10n.Get("Settings_SuperSession"), activeExternal, canExternal,
                () => SwitchSessionMode(ConsoleSessionMode.External), canExternal ? null : externalReason, SeparatorAfter: hasGuestIso));
            if (hasGuestIso)
            {
                options.Add(AsyncMenuOption(
                    L10n.Get(guestToolsMountedHint ? "Console_EjectGuestTools" : "Console_MountGuestTools"),
                    guestToolsMountedHint,
                    !guestToolsBusy,
                    ToggleConsoleGuestToolsIsoAsync));
            }
        }
        return options;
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
        var options = new List<CompactMenuOption>(6);
        void Add(VmPowerAction action, string key, string glyph, bool separatorAfter = false)
        {
            options.Add(new CompactMenuOption(
                Label: L10n.Get(key),
                Selected: false,
                Enabled: CanRunPower(action),
                OnClick: () => RunPower(action),
                SeparatorAfter: separatorAfter,
                IconGlyph: glyph,
                IconFontFamily: AppFonts.FluentSystem,
                IsDanger: action == VmPowerAction.TurnOff));
        }
        if (SavePrimary) Add(VmPowerAction.Stop, "Dash_Power_ShutDown", "\uF60F");
        else Add(VmPowerAction.Save, "Dash_Power_SaveState", "\uF680");
        if (ReferenceEquals(sender, CapsulePower))
        {
            if (SavePrimary) Add(VmPowerAction.Save, "Dash_Power_SaveState", "\uF680");
            else Add(VmPowerAction.Stop, "Dash_Power_ShutDown", "\uF60F");
        }
        Add(VmPowerAction.Restart, "Dash_Power_Restart", "\uF13E");
        Add(VmPowerAction.Suspend, "Dash_Power_Pause", "\uF5A2", separatorAfter: true);
        Add(VmPowerAction.TurnOff, "Dash_Power_ForceTurnOff", "\uF60F");
        ShowCompactFlyout(sender as FrameworkElement ?? PowerDrop, options);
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
        ApplyCapsulePosition();
        ApplyCapsuleOpacity();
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
        AddCapsuleLayoutItems(menu);

        if (args.TryGetPosition(Capsule, out var pos))
            ContextMenuHelper.ShowAtPointer(menu, Capsule, pos);
        else
            menu.ShowAt(Capsule);
    }

    private void OnStateAction(object sender, RoutedEventArgs e)
    {
        if (view == View.Stopped) RunPower(VmPowerAction.Start);
        else if (view == View.Disabled) RunEnableConsole();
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

    private void RunEnableConsole()
    {
        if (closing || !switchWork.IsCompleted || busyEnableConsole || consoleEnablePending || busyPower) return;
        _ = UiEvent.RunAsync(() => EnableConsoleAsync(vm.Id, ++powerGeneration), Notify);
    }

    private async Task EnableConsoleAsync(Guid id, long generation)
    {
        busyEnableConsole = true;
        Render();
        bool CurrentOperation() => generation == powerGeneration && !closing && vm.Id == id;
        try
        {
            var result = await Task.Run(() => backend.Settings.SetConsoleSupportAsync(id, true));
            if (!CurrentOperation()) return;
            if (!result.Success)
            {
                Notify(CoreMessageResolver.ResolveError(result));
                RefreshSoon();
                return;
            }
            cachedSettingsRow = null;
            fastModeSwitch = false;
            reconnect = true;
            retryPending = false;
            retryBudget = StartupRetryLimit;
            sessionState.ResetFallback();
            consoleEnablePending = true;
            RefreshSoon();
        }
        finally
        {
            if (generation == powerGeneration)
            {
                busyEnableConsole = false;
                if (!closing) Render();
            }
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
        activePowerFromState = powerState;
        if (action == VmPowerAction.Start && view != View.Connected)
            SetView(View.Connecting);
        else
            Render();
        bool CurrentOperation() => generation == powerGeneration && !closing && vm.Id == id;
        try
        {
            if (action == VmPowerAction.TurnOff)
            {
                if (Root.XamlRoot is not { } xamlRoot
                    || !await VmPowerFallback.ConfirmTurnOffAsync(xamlRoot, Root.ActualTheme, vm.Name, dialog => confirmation = dialog)
                    || !CurrentOperation()) return;
            }
            var result = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(id, action));
            if (!CurrentOperation()) return;
            bool escalatedRestart = false;
            if (!result.Success)
            {
                if (action == VmPowerAction.Restart)
                {
                    var (escalated, resetResult) = await VmPowerFallback.TryForceResetAsync(backend.Lifecycle, id, result);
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
                    var turnOff = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(id, VmPowerAction.TurnOff));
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
                if (escalatedRestart) Notify(L10n.Get("Dash_Power_RestartEscalated"), InfoBarSeverity.Warning);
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
                activePowerFromState = null;
                if (!closing)
                {
                    Render();
                    RefreshSoon();
                }
            }
        }
    }

    private void OnMute(object sender, RoutedEventArgs args)
    {
        if (!Audio.IsEnabled || playback == null) return;
        bool external = sessionState.ActiveBackend == ConsoleBackendIds.External;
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
            _ = Appearance.Set(Appearance.Settings.WithVmConsoleAudioMuted(vm.Id, nextMuted));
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
                var result = await backend.Lifecycle.SetMetadataAsync(requested.Vm, VmMetadataKeys.ExternalPlayback, requested.Muted ? "Off" : "On");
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
        microphoneEnabled = capture.IsEnabled;
        RememberDisplay();
        _ = Appearance.Set(Appearance.Settings.WithVmConsoleMicrophoneEnabled(vm.Id, microphoneEnabled));
        Render();
        FocusGuestSurface();
    }

    private bool switcherLoading;

    private async void OnSwitcher(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (switcherLoading || !switchWork.IsCompleted || pollLifetime == null) return;
        switcherLoading = true;
        var token = pollLifetime.Token;
        var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name, VmIdentityFields.State, VmMetadataFields.Key, VmMetadataFields.Value]);
        var list = new StackPanel { MinWidth = 220, MaxWidth = 420, Spacing = 2 };
        var flyout = new Flyout
        {
            Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft,
            ShouldConstrainToRootBounds = false,
            FlyoutPresenterStyle = CreateCompactFlyoutPresenterStyle(),
            Content = new ScrollViewer { MaxHeight = 400, Content = list }
        };
        IReadOnlyList<VmQueryRow> rows;
        try { rows = await ReadRowsAsync(request, token); }
        finally { switcherLoading = false; }
        token.ThrowIfCancellationRequested();
        var itemStyle = Application.Current.Resources["VmSelectorButtonStyle"] as Style;
        var ordered = rows
            .OrderBy(r => r.Get(VmIdentityFields.Name).Value, StringComparer.CurrentCultureIgnoreCase)
            .Select(row => (Row: row, Valid: Guid.TryParse(row.Key, out var id), Id: id))
            .Where(x => x.Valid)
            .ToList();
        bool reservePopColumn = ordered.Any(x => !WindowsByVm.ContainsKey(x.Id));
        foreach (var entry in ordered)
        {
            var row = entry.Row;
            var id = entry.Id;
            var state = row.Get(VmIdentityFields.State);
            var target = new VmListItem(id, row.Get(VmIdentityFields.Name).Value ?? row.Key, state.HasValue ? state.Value : null, "")
                { OsIconName = OsIconSource.ReadName(row) };
            bool current = id == vm.Id, open = WindowsByVm.ContainsKey(id);
            var grid = new Grid { ColumnSpacing = 2 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (reservePopColumn)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.Children.Add(new Image { Width = 16, Height = 16, Source = OsIconSource.Get(target.OsIconName), VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBlock { Text = target.Name, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            content.Children.Add(name);
            var status = new TextBlock { FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Opacity = .68,
                Text = current ? L10n.Get("Console_Current") : open ? L10n.Get("Console_Open") : target.State };
            Grid.SetColumn(status, 2);
            content.Children.Add(status);
            var select = new Button
            {
                Content = content,
                Style = itemStyle,
                Height = 30,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(8, 0, 8, 0),
                Background = current ? SelectedFill : null,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            Tip(select, target.Name);
            select.Click += (_, _) => { flyout.Hide(); RequestSwitch(target); };
            grid.Children.Add(select);
            if (!open)
            {
                var pop = new Button
                {
                    Content = new FontIcon { Glyph = "\uE8A7", FontSize = 14, FontFamily = AppFonts.SegoeFluent },
                    Style = itemStyle,
                    Width = 30,
                    Height = 30,
                    MinWidth = 0,
                    MinHeight = 0,
                    Padding = new Thickness(0)
                };
                Tip(pop, L10n.Get("Console_NewWindow"));
                pop.Click += (_, _) => { flyout.Hide(); Open(target); };
                Grid.SetColumn(pop, 1);
                grid.Children.Add(pop);
            }
            list.Children.Add(grid);
        }
        var dividerBrush = Application.Current.Resources["DividerStrokeColorDefaultBrush"] as Brush;
        list.Children.Add(new Border { Height = 1, Margin = new Thickness(4, 2, 4, 2), Background = dividerBrush });
        var openMainContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        openMainContent.Children.Add(new FontIcon { Glyph = "\uE8A9", FontSize = 14, FontFamily = AppFonts.SegoeFluent });
        openMainContent.Children.Add(new TextBlock { Text = L10n.Get("Console_OpenMainWindow"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        var openMain = new Button
        {
            Content = openMainContent,
            Style = itemStyle,
            Height = 30,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(8, 0, 8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        openMain.Click += (_, _) =>
        {
            flyout.Hide();
            ((App)Application.Current).ShowMainWindow();
        };
        list.Children.Add(openMain);
        flyout.ShowAt(sender as FrameworkElement ?? Switcher);
    }, Notify);
}
