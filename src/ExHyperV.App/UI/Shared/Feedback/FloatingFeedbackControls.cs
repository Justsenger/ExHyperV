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

/// <summary>Dashboard 统一通知宿主契约：合并成功胶囊与底部限高提示条。</summary>
internal interface IDashboardFeedbackHost
{
    bool HasSettingsError { get; }
    void ShowSuccessToast(string? text = null);
    void HideSuccessToast();
    void ShowSettingsNotice(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, Button? actionButton = null);
    void ShowSettingsNotice(string? text, InfoBarSeverity severity, Button? actionButton, string? detail) =>
        ShowSettingsNotice(text, severity, actionButton);
    void ClearSettingsNotice();
    void SetPageTabsTrailingAction(UIElement? content) { }
}

/// <summary>底部居中的单行成功提示，允许点击下方的页面内容。</summary>
internal sealed partial class FloatingSuccessToast : UserControl
{
    private readonly Border outerBorder = new() { CornerRadius = new CornerRadius(14) };
    private readonly Border innerBorder = new()
    {
        CornerRadius = new CornerRadius(14),
        BorderThickness = new Thickness(1),
        Height = 28,
        Padding = new Thickness(9, 0, 12, 0)
    };
    private readonly Border badge = new()
    {
        Width = 16,
        Height = 16,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly FontIcon checkIcon = new() { Glyph = "\uE73E", FontSize = 10 };
    private readonly TextBlock label = new()
    {
        FontSize = 12.5,
        FontWeight = FontWeights.SemiBold,
        TextWrapping = TextWrapping.NoWrap,
        MaxLines = 1,
        TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center
    };
    private bool elevated;

    public FloatingSuccessToast()
    {
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Bottom;
        HorizontalAlignment = HorizontalAlignment.Center;
        MaxWidth = 780;

        badge.Child = checkIcon;
        var row = new Grid { ColumnSpacing = 7 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(label, 1);
        row.Children.Add(badge);
        row.Children.Add(label);
        innerBorder.Child = row;
        outerBorder.Child = innerBorder;
        Content = outerBorder;

        ApplyThemeBrushes();
        ActualThemeChanged += (_, _) => ApplyThemeBrushes();
    }

    public bool IsOpen { get; private set; }

    public void Show(string? text, bool elevated)
    {
        this.elevated = elevated;
        label.Text = string.IsNullOrWhiteSpace(text) ? L10n.Get("Common_Applied") : text.Trim();
        outerBorder.Shadow = elevated ? new ThemeShadow() : null;
        outerBorder.Translation = elevated ? new Vector3(0, 0, 16) : Vector3.Zero;
        ApplyThemeBrushes();
        Visibility = Visibility.Visible;
        IsOpen = true;
    }

    public void Hide()
    {
        IsOpen = false;
        Visibility = Visibility.Collapsed;
    }

    private void ApplyThemeBrushes()
    {
        bool light = ActualTheme == ElementTheme.Light;
        outerBorder.Background = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C));
        innerBorder.Background = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xDF, 0xF6, 0xDD) : Color.FromArgb(0xFF, 0x39, 0x3D, 0x1B));
        innerBorder.BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, elevated ? "ControlStrokeColorDefaultBrush" : "CardStrokeColorDefaultBrush");
        badge.Background = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F) : Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F));
        checkIcon.Foreground = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x00, 0x00, 0x00));
        label.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
    }
}

/// <summary>底部悬浮胶囊通知：与成功轻提示统一视觉语言，最多 2 行摘要，长文本自动显示“查看详情”弹窗看全文与复制。</summary>
internal sealed partial class FloatingNoticeBanner : UserControl
{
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
    private readonly ContentControl actionHost = new() { Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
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

    private string fullText = string.Empty;
    private bool explicitOverflow;
    private bool dialogOpen;
    private ContentDialog? detailsDialog;

    public FloatingNoticeBanner()
    {
        Visibility = Visibility.Collapsed;
        HorizontalAlignment = HorizontalAlignment.Center;
        MaxWidth = 780;

        badge.Child = badgeIcon;
        messageBlock.IsTextTrimmedChanged += (_, _) => UpdateDetailsButtonVisibility();

        detailsButton.Click += async (_, _) => await UiEvent.RunAsync(() => OpenDetailsDialogAsync());
        closeButton.Click += (_, _) =>
        {
            Hide();
            Closed?.Invoke(this, EventArgs.Empty);
        };

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 4,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(actionHost);
        actions.Children.Add(detailsButton);
        actions.Children.Add(closeButton);

        var row = new Grid { ColumnSpacing = 7 };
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

    public bool IsOpen { get; private set; }
    public InfoBarSeverity Severity { get; private set; } = InfoBarSeverity.Error;
    public event EventHandler? Closed;

    public void Show(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, Button? actionButton = null, string? detail = null)
    {
        Severity = severity;
        string rawSummary = string.IsNullOrWhiteSpace(text) ? L10n.Get("Err_NoValidData") : text.Trim();
        string cleanedSummary;
        string cleanedDetail;

        if (!string.IsNullOrWhiteSpace(detail))
        {
            cleanedSummary = CoreMessageResolver.CleanDisplayText(rawSummary);
            string formattedDetail = ExHyperV.Tools.CoreErrorPresenter.FormatWmiText(detail);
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
            || detailLines.Length > 1
            || singleLineSummary.Length > 60;
        messageBlock.Text = singleLineSummary;

        actionHost.Content = actionButton;
        actionHost.Visibility = actionButton != null ? Visibility.Visible : Visibility.Collapsed;
        detailsButton.Content = L10n.Get("Action_ViewDetails");

        ApplyThemeBrushes();
        UpdateDetailsButtonVisibility();
        Visibility = Visibility.Visible;
        IsOpen = true;
    }

    internal void Show(ExHyperV.Tools.PresentedError presented, InfoBarSeverity severity = InfoBarSeverity.Error, Button? actionButton = null)
        => Show(presented.Summary, severity, actionButton, presented.Detail);

    public void Hide()
    {
        IsOpen = false;
        Visibility = Visibility.Collapsed;
        actionHost.Content = null;
        actionHost.Visibility = Visibility.Collapsed;
        var openDialog = detailsDialog;
        detailsDialog = null;
        if (openDialog != null)
        {
            try { openDialog.Hide(); }
            catch (System.Runtime.InteropServices.COMException) { }
        }
    }

    private void UpdateDetailsButtonVisibility()
    {
        detailsButton.Visibility = explicitOverflow || messageBlock.IsTextTrimmed ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyThemeBrushes()
    {
        bool light = ActualTheme == ElementTheme.Light;
        outerBorder.Background = new SolidColorBrush(light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C));
        innerBorder.BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, "ControlStrokeColorDefaultBrush");
        innerBorder.Background = new SolidColorBrush(ResolveSeverityBackgroundColor(Severity, light));
        ApplyNoticeBadgeStyle(badge, badgeIcon, ActualTheme, Severity, size: 16);
        messageBlock.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorPrimaryBrush");
        if (closeButton.Content is FontIcon closeIcon)
            closeIcon.Foreground = ThemeHelper.ThemeBrush(ActualTheme, "TextFillColorSecondaryBrush");
        closeButton.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private static Color ResolveSeverityBackgroundColor(InfoBarSeverity severity, bool light) => severity switch
    {
        InfoBarSeverity.Warning => light ? Color.FromArgb(0xFF, 0xFF, 0xF4, 0xCE) : Color.FromArgb(0xFF, 0x43, 0x35, 0x19),
        InfoBarSeverity.Informational => light ? Color.FromArgb(0xFF, 0xF4, 0xF4, 0xF4) : Color.FromArgb(0xFF, 0x27, 0x27, 0x27),
        InfoBarSeverity.Success => light ? Color.FromArgb(0xFF, 0xDF, 0xF6, 0xDD) : Color.FromArgb(0xFF, 0x39, 0x3D, 0x1B),
        _ => light ? Color.FromArgb(0xFF, 0xFD, 0xE7, 0xE9) : Color.FromArgb(0xFF, 0x44, 0x27, 0x26)
    };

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
        var (_, _, glyph, glyphFontSize) = ResolveBannerAppearance(severity);
        Color accentColor = severity switch
        {
            InfoBarSeverity.Warning => light ? Color.FromArgb(0xFF, 0x9D, 0x5D, 0x00) : Color.FromArgb(0xFF, 0xFC, 0xE1, 0x00),
            InfoBarSeverity.Informational => light ? Color.FromArgb(0xFF, 0x00, 0x5F, 0xB8) : Color.FromArgb(0xFF, 0x60, 0xCD, 0xFF),
            InfoBarSeverity.Success => light ? Color.FromArgb(0xFF, 0x0F, 0x7B, 0x0F) : Color.FromArgb(0xFF, 0x6C, 0xCB, 0x5F),
            _ => light ? Color.FromArgb(0xFF, 0xC4, 0x2B, 0x1C) : Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4)
        };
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
        ApplyNoticeBadgeStyle(targetBadge, targetIcon, theme, severity, size);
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

#if DEBUG
    internal void ShowDebugDetailsDialog(string detailText, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        Show(detailText, severity);
        _ = OpenDetailsDialogAsync();
    }
#endif

    private async Task OpenDetailsDialogAsync()
    {
        if (dialogOpen || XamlRoot == null || string.IsNullOrWhiteSpace(fullText)) return;
        dialogOpen = true;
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
                package.SetText(fullText);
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
        }
    }
}
