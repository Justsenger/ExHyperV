using System.Numerics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI;

namespace ExHyperV.App.UI.Shared.Feedback;

internal static class NoticePolicy
{
    // Match WoW notice-modal.js. Do not infer outcomes from translated text.
    internal static InfoBarSeverity Failure(AppPresentedError error) => error.ErrorKind switch
    {
        "InvalidArgument" or "InvalidState" or "Conflict" or "AmbiguousTarget"
            or "CleanupRequired" or "OutcomeUnknown" => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };
}

internal interface IDashboardFeedbackHost
{
    bool HasSettingsError { get; }
    void ShowSuccessToast(string? text = null);
    void HideSuccessToast();
    void ShowSettingsNotice(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, string? detail = null);
    void ClearSettingsNotice();
    void SetPageTabsTrailingAction(UIElement? content) { }
}

/// <summary>Page-local source. Only the window presenter draws a banner.</summary>
internal sealed partial class FloatingNoticeBanner : UserControl
{
    private WindowNoticePresenter? host;
    private readonly NoticeQueue<FloatingNoticeBanner> pending = new();
    private readonly List<(UIElement Element, long Token)> ancestors = [];
    private bool detached;
    private NoticeQueue<FloatingNoticeBanner> Queue => host?.Queue ?? pending;
    public bool IsOpen => Queue.FirstFor(this) != null;
    public InfoBarSeverity Severity => ToSeverity(Queue.FirstFor(this)?.Priority ?? NoticePriority.Error);
    public event EventHandler? Closed;

    public FloatingNoticeBanner()
    {
        Width = Height = 0;
        IsHitTestVisible = false;
        IsTabStop = false;
        Loaded += Connect;
        Unloaded += (_, _) =>
        {
            detached = true;
            foreach (var (element, token) in ancestors)
                element.UnregisterPropertyChangedCallback(VisibilityProperty, token);
            ancestors.Clear();
            Hide();
            host = null;
        };
    }

    private void Connect(object sender, RoutedEventArgs args)
    {
        detached = false;
        for (DependencyObject? node = VisualTreeHelper.GetParent(this); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (WindowNoticePresenter.Find(node) is { } presenter)
            {
                host = presenter;
                break;
            }
            if (node is UIElement element)
                ancestors.Add((element, element.RegisterPropertyChangedCallback(VisibilityProperty, (target, _) =>
                {
                    if (((UIElement)target).Visibility == Visibility.Collapsed) Hide();
                })));
        }
        if (host == null) return;
        while (pending.Current is { } item)
        {
            pending.Remove(item);
            if (InScope) host.Queue.Enqueue(this, item.Priority, item.Text, item.Detail);
        }
        host.Refresh();
    }

    private bool InScope => !detached && !ancestors.Exists(a => a.Element.Visibility == Visibility.Collapsed);
    internal void NotifyClosed() => Closed?.Invoke(this, EventArgs.Empty);

    internal static InfoBarSeverity ToSeverity(NoticePriority priority) => priority switch
    {
        NoticePriority.Success => InfoBarSeverity.Success,
        NoticePriority.Information => InfoBarSeverity.Informational,
        NoticePriority.Warning => InfoBarSeverity.Warning,
        _ => InfoBarSeverity.Error
    };

    public void Show(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, string? detail = null)
    {
        if (!InScope) return;
        var priority = severity switch
        {
            InfoBarSeverity.Success => NoticePriority.Success,
            InfoBarSeverity.Informational => NoticePriority.Information,
            InfoBarSeverity.Warning => NoticePriority.Warning,
            _ => NoticePriority.Error
        };
        Queue.Enqueue(this, priority, text ?? "", detail ?? "");
        host?.Refresh();
    }

    internal void Show(AppPresentedError presented, InfoBarSeverity? severity = null) =>
        Show(presented.Summary, severity ?? NoticePolicy.Failure(presented), presented.Detail);

    public void ShowSuccess(string? text = null) =>
        Show(string.IsNullOrWhiteSpace(text) ? L10n.Get("Common_Applied") : text, InfoBarSeverity.Success);

    internal void Clear(NoticePriority priority)
    {
        Queue.Clear(this, priority);
        host?.Refresh();
    }

    public void HideSuccess() => Clear(NoticePriority.Success);

    public void Hide()
    {
        Queue.Clear(this);
        host?.Refresh();
    }

#if DEBUG
    internal void ShowDebugDetailsDialog(string detailText, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        Show(detailText, severity);
        host?.OpenDebugDetails(this);
    }
#endif
    internal static (string BackgroundKey, string AccentKey, string Glyph, double GlyphFontSize) ResolveBannerAppearance(InfoBarSeverity severity) => severity switch
    {
        InfoBarSeverity.Warning => ("InfoBarWarningSeverityBackgroundBrush", "SystemFillColorCautionBrush", "\uF13C", 18),
        InfoBarSeverity.Informational => ("InfoBarInformationalSeverityBackgroundBrush", "SystemFillColorAttentionBrush", "\uE946", 10),
        InfoBarSeverity.Success => ("InfoBarSuccessSeverityBackgroundBrush", "SystemFillColorSuccessBrush", "\uE73E", 10),
        _ => ("InfoBarErrorSeverityBackgroundBrush", "SystemFillColorCriticalBrush", "\uE711", 10)
    };

    internal static void ApplyNoticeBadgeStyle(Border targetBadge, FontIcon targetIcon, ElementTheme theme, InfoBarSeverity severity, double size = 18)
    {
        bool light = theme == ElementTheme.Light;
        var (_, accentKey, glyph, glyphFontSize) = ResolveBannerAppearance(severity);
        Color fallback = severity switch
        {
            InfoBarSeverity.Warning => light ? Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00) : Color.FromArgb(0xFF, 0xFC, 0xE1, 0x00),
            InfoBarSeverity.Informational => light ? Color.FromArgb(0xFF, 0x00, 0x5F, 0xB8) : Color.FromArgb(0xFF, 0x60, 0xCD, 0xFF),
            InfoBarSeverity.Success => light ? Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F) : Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F),
            _ => light ? Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4)
        };
        Color accentColor = ThemeHelper.ThemeColor(theme, accentKey, fallback);
        targetBadge.Width = size;
        targetBadge.Height = size;
        targetBadge.CornerRadius = new CornerRadius(size / 2);
        targetBadge.VerticalAlignment = VerticalAlignment.Center;
        targetBadge.Background = new SolidColorBrush(accentColor);

        targetIcon.Glyph = glyph;
        targetIcon.FontFamily = AppFonts.SegoeFluent;
        targetIcon.HorizontalAlignment = HorizontalAlignment.Center;
        targetIcon.VerticalAlignment = VerticalAlignment.Center;
        targetIcon.FontSize = severity == InfoBarSeverity.Warning ? size : glyphFontSize * (size / 18.0);
        targetIcon.Margin = severity == InfoBarSeverity.Warning ? new Thickness(0, 0, 0, size * 0.045) : new Thickness(0);
        targetIcon.Foreground = new SolidColorBrush(ThemeHelper.ReadableForeground(accentColor));
    }

    internal static Border CreateNoticeBadge(ElementTheme theme, InfoBarSeverity severity, double size = 18)
    {
        var targetIcon = new FontIcon();
        var targetBadge = new Border { Child = targetIcon };
        void UpdateBadge(Border badge) =>
            ApplyNoticeBadgeStyle(badge, (FontIcon)badge.Child, badge.ActualTheme, severity, size);
        ApplyNoticeBadgeStyle(targetBadge, targetIcon, theme, severity, size);
        targetBadge.Loaded += (sender, _) => UpdateBadge((Border)sender);
        targetBadge.ActualThemeChanged += (sender, _) => UpdateBadge((Border)sender);
        return targetBadge;
    }

    internal static Grid CreateCautionCircleIcon(ElementTheme theme, double size = 20)
    {
        Color fallback = theme == ElementTheme.Light ? Color.FromArgb(255, 157, 93, 0) : Color.FromArgb(255, 252, 225, 0);
        Color cautionColor = ThemeHelper.ThemeColor(theme, "SystemFillColorCautionBrush", fallback);
        var shift = new TranslateTransform { Y = -size * 0.0625 };
        return new Grid
        {
            Width = size,
            Height = size,
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new FontIcon
                {
                    Glyph = "\uF136",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = size,
                    Foreground = new SolidColorBrush(cautionColor),
                    RenderTransform = shift
                },
                new FontIcon
                {
                    Glyph = "\uF13C",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = size,
                    Foreground = new SolidColorBrush(ThemeHelper.ReadableForeground(cautionColor)),
                    RenderTransform = new TranslateTransform { Y = -size * 0.0625 }
                }
            }
        };
    }

}

internal sealed partial class WindowNoticePresenter : UserControl
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, WindowNoticePresenter> Hosts = new();
    internal static WindowNoticePresenter? Find(DependencyObject root) => Hosts.TryGetValue(root, out var host) ? host : null;
    internal NoticeQueue<FloatingNoticeBanner> Queue { get; } = new();
    private NoticeQueue<FloatingNoticeBanner>.Item? shown;
    private readonly Window window;
    private bool closed;
    private InfoBarSeverity Severity { get; set; } = InfoBarSeverity.Error;

    internal static void Install(Window window, Grid root)
    {
        // The presenter is installed once per root, including separate console windows.
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        void SyncSettingsTheme(FrameworkElement source)
        {
            if (Application.Current is App app && app.MainWindowHwnd == hwnd)
                ThemeHelper.UpdateResourceTheme(source.ActualTheme);
        }
        root.Loaded += (sender, _) => SyncSettingsTheme((FrameworkElement)sender);
        root.ActualThemeChanged += (sender, _) => SyncSettingsTheme(sender);

        var presenter = new WindowNoticePresenter(window);
        Hosts.Add(root, presenter);
        Grid.SetRowSpan(presenter, Math.Max(1, root.RowDefinitions.Count));
        root.Children.Add(presenter);
    }

    private void WindowChanged(Microsoft.UI.Windowing.AppWindow sender, Microsoft.UI.Windowing.AppWindowChangedEventArgs args)
    {
        if (args.DidVisibilityChange || args.DidPresenterChange || args.DidSizeChange) Refresh();
    }

    // A pointer can stay still while a banner appears or changes width. Enter/exit
    // events alone are insufficient, notably on remote and virtual desktops.
    private bool PointerOverBanner()
    {
        if (shown == null || ActualWidth <= 0 || XamlRoot == null || !GetCursorPos(out var point)) return false;
        nint hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        if (GetAncestor(WindowFromPoint(point), 2) != hwnd || !ScreenToClient(hwnd, ref point)) return false;
        var origin = TransformToVisual(window.Content).TransformPoint(default);
        double scale = XamlRoot.RasterizationScale;
        double x = point.X / scale - origin.X, y = point.Y / scale - origin.Y;
        return x >= 0 && x < ActualWidth && y >= 0 && y < ActualHeight;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out CursorPoint point);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool ScreenToClient(nint window, ref CursorPoint point);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint WindowFromPoint(CursorPoint point);
    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    private static partial nint GetAncestor(nint window, uint flags);

    internal void Refresh()
    {
        if (closed) return;
        bool visible = IsLoaded && window.AppWindow.IsVisible &&
            window.AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter
                { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized };
        var previous = shown;
        Queue.Schedule(Environment.TickCount64, visible && !dialogOpen && !PointerOverBanner());
        shown = Queue.Current;
        if (shown != previous)
        {
            if (previous != null && detailsDialog != null)
            {
                try { detailsDialog.Hide(); }
                catch (System.Runtime.InteropServices.COMException) { }
            }
            if (shown == null)
            {
                Visibility = Visibility.Collapsed;
            }
            else Render(shown.Text, FloatingNoticeBanner.ToSeverity(shown.Priority), shown.Detail);
            if (previous?.Remaining == 0) previous.Source.NotifyClosed();
        }
        bool ticking = visible && !dialogOpen && shown?.Remaining != null;
        if (ticking && !dismissTimer.IsEnabled) dismissTimer.Start();
        else if (!ticking && dismissTimer.IsEnabled) dismissTimer.Stop();
    }

    private void Dismiss()
    {
        if (shown == null) return;
        var item = shown;
        Queue.Remove(item);
        Refresh();
        item.Source.NotifyClosed();
    }
    private readonly Border outerBorder = new()
    {
        CornerRadius = new CornerRadius(15),
        Shadow = new ThemeShadow(),
        Translation = new Vector3(0, 0, 24)
    };
    private readonly Border innerBorder = new()
    {
        CornerRadius = new CornerRadius(15),
        BorderThickness = new Thickness(1),
        Height = 30,
        Padding = new Thickness(10, 0, 6, 0)
    };
    private readonly Border badge = new()
    {
        Width = 16,
        Height = 16,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly FontIcon badgeIcon = new() { FontSize = 10 };
    private readonly TextBlock messageBlock = new()
    {
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button detailsButton = new()
    {
        Content = L10n.Get("Action_ViewDetails"),
        Height = 22,
        MinHeight = 22,
        Padding = new Thickness(8, 0, 8, 0),
        FontSize = 11.5,
        CornerRadius = new CornerRadius(11),
        Visibility = Visibility.Collapsed,
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button closeButton = new()
    {
        Width = 22,
        Height = 22,
        MinWidth = 22,
        MinHeight = 22,
        Padding = new Thickness(0),
        BorderThickness = new Thickness(0),
        CornerRadius = new CornerRadius(11),
        VerticalAlignment = VerticalAlignment.Center,
        Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }
    };

    private readonly DispatcherTimer dismissTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly StackPanel actions = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private string fullText = string.Empty;
    private bool explicitOverflow;
    private bool dialogOpen;
    private ContentDialog? detailsDialog;

    private WindowNoticePresenter(Window owner)
    {
        Visibility = Visibility.Collapsed;
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Bottom;
        Margin = new Thickness(20, 0, 20, 18);
        MaxWidth = 780;

        window = owner;
        window.AppWindow.Changed += WindowChanged;
        window.Activated += (_, _) => Refresh();
        window.Closed += (_, _) =>
        {
            closed = true;
            dismissTimer.Stop();
            window.AppWindow.Changed -= WindowChanged;
        };
        dismissTimer.Tick += (_, _) => Refresh();
        Loaded += (_, _) => { ApplyThemeBrushes(); Refresh(); };
        Unloaded += (_, _) => Refresh();

        badge.Child = badgeIcon;
        messageBlock.IsTextTrimmedChanged += (_, _) => UpdateDetailsButtonVisibility();

        detailsButton.Click += async (_, _) => await UiEvent.RunAsync(() => OpenDetailsDialogAsync());
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(closeButton, L10n.Get("Common_Close"));
        closeButton.Click += (_, _) => Dismiss();

        actions.Children.Add(detailsButton);
        actions.Children.Add(closeButton);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(badge, 0);
        Grid.SetColumn(messageBlock, 1);
        Grid.SetColumn(actions, 2);
        row.Children.Add(badge);
        row.Children.Add(messageBlock);
        row.Children.Add(actions);

        innerBorder.Child = row;
        outerBorder.Child = innerBorder;
        Content = outerBorder;

        ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
    }

    private void Render(string text, InfoBarSeverity severity, string detail)
    {
        Severity = severity;
        string rawSummary = string.IsNullOrWhiteSpace(text) ? L10n.Get("Err_NoValidData") : text.Trim();
        string cleanedSummary;
        string cleanedDetail;

        if (!string.IsNullOrWhiteSpace(detail))
        {
            cleanedSummary = CoreMessageResolver.CleanDisplayText(rawSummary);
            string formattedDetail = CoreMessageResolver.FormatWmiText(detail);
            cleanedDetail = string.IsNullOrWhiteSpace(formattedDetail)
                ? CoreMessageResolver.CleanDisplayText(detail)
                : formattedDetail;
        }
        else if (severity == InfoBarSeverity.Error && (rawSummary.Contains("%%", StringComparison.Ordinal) || rawSummary.Contains('\n')))
        {
            var presented = CoreMessageResolver.PresentRaw(rawSummary);
            cleanedSummary = presented.Summary;
            cleanedDetail = presented.Detail;
        }
        else
        {
            cleanedSummary = CoreMessageResolver.CleanDisplayText(rawSummary);
            cleanedDetail = cleanedSummary;
        }

        if (string.IsNullOrWhiteSpace(cleanedSummary))
            cleanedSummary = CoreMessageResolver.CleanDisplayText(L10n.Get("Err_NoValidData"));
        if (string.IsNullOrWhiteSpace(cleanedDetail))
            cleanedDetail = cleanedSummary;

        fullText = cleanedDetail;

        string[] summaryLines = cleanedSummary.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string[] detailLines = cleanedDetail.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        string singleLineSummary = summaryLines.Length > 0 ? string.Join(" ", summaryLines) : cleanedSummary;
        explicitOverflow = !string.Equals(singleLineSummary, cleanedDetail, StringComparison.Ordinal)
            || detailLines.Length > 1;
        messageBlock.Text = singleLineSummary;

        bool passive = Severity is InfoBarSeverity.Success or InfoBarSeverity.Informational;
        badge.Visibility = Severity == InfoBarSeverity.Informational ? Visibility.Collapsed : Visibility.Visible;
        badge.Margin = new Thickness(0, 0, 7, 0);
        closeButton.Visibility = passive ? Visibility.Collapsed : Visibility.Visible;
        innerBorder.Padding = new Thickness(10, 0, passive ? 10 : 6, 0);
        detailsButton.Content = L10n.Get("Action_ViewDetails");

        ApplyThemeBrushes();
        UpdateDetailsButtonVisibility();
        Visibility = Visibility.Visible;
    }

    private void UpdateDetailsButtonVisibility()
    {
        detailsButton.Visibility = explicitOverflow || messageBlock.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
        actions.Margin = new Thickness(detailsButton.Visibility == Visibility.Visible || closeButton.Visibility == Visibility.Visible ? 7 : 0, 0, 0, 0);
    }

    private void ApplyThemeBrushes()
    {
        bool light = ActualTheme == ElementTheme.Light;
        outerBorder.Background = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C));
        innerBorder.BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, "ControlStrokeColorDefaultBrush");
        innerBorder.Background = ThemeHelper.ThemeBrush(ActualTheme, FloatingNoticeBanner.ResolveBannerAppearance(Severity).BackgroundKey);
        FloatingNoticeBanner.ApplyNoticeBadgeStyle(badge, badgeIcon, ActualTheme, Severity, size: 16);
        messageBlock.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        if (closeButton.Content is FontIcon closeIcon)
        {
            closeIcon.Foreground = messageBlock.Foreground;
            closeIcon.Opacity = 0.75;
        }
        closeButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

#if DEBUG
    internal void OpenDebugDetails(FloatingNoticeBanner source)
    {
        if (shown?.Source == source) _ = OpenDetailsDialogAsync();
    }
#endif

    private async Task OpenDetailsDialogAsync()
    {
        if (dialogOpen || XamlRoot == null || string.IsNullOrWhiteSpace(fullText)) return;
        dialogOpen = true;
        Refresh();
        try
        {
            var body = new TextBlock
            {
                Text = fullText,
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush")
            };
            var scroll = new ScrollViewer
            {
                MaxHeight = 320,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = body
            };
            var container = new Border
            {
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12),
                Background = ThemeHelper.ThemeBrush(ActualTheme, "CardBackgroundFillColorSecondaryBrush"),
                BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, "CardStrokeColorDefaultBrush"),
                Child = scroll
            };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("Dialog_ErrorDetailsTitle"),
                Content = container,
                PrimaryButtonText = L10n.Get("Action_CopyAll"),
                CloseButtonText = L10n.Get("Common_Close"),
                DefaultButton = ContentDialogButton.Close
            };
            dialog.PrimaryButtonClick += (_, args) =>
            {
                args.Cancel = true;
                var package = new DataPackage();
                package.SetText(body.Text);
                try
                {
                    Clipboard.SetContent(package);
                    dialog.PrimaryButtonText = L10n.Get("Dev_Copied");
                }
                catch (System.Runtime.InteropServices.COMException)
                {
                }
            };
            detailsDialog = dialog;
            await dialog.ShowAsync();
        }
        finally
        {
            detailsDialog = null;
            dialogOpen = false;
            Refresh();
        }
    }
}
