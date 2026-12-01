
using ExHyperV.App.Localization;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Shared.Controls;

/// <summary>不可修改提示的 3 档文字语义色：硬不支持（红）、操作可解锁（主题蓝）、无需配置（次要灰）。</summary>
internal enum SettingDisabledTone
{
    ActionRequired = 0,
    HardUnsupported = 1,
    NotApplicable = 2
}

/// <summary>说明通过悬停提示或点击浮层显示；编辑器禁用时仍可清晰区分用途说明与不可用原因。</summary>
internal sealed partial class SettingInfoButton : Button
{
    private readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
    private readonly Border reasonDivider = new() { Height = 1, Margin = new Thickness(0, 8, 0, 8), Visibility = Visibility.Collapsed };
    private readonly TextBlock reasonText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 340, FontSize = 12.5, Visibility = Visibility.Collapsed };
    private readonly TextBlock tooltipText = new() { TextWrapping = TextWrapping.Wrap, MaxWidth = 340 };
    private readonly Flyout explanation;
    private readonly ToolTip tooltip = new();
    private SettingDisabledTone currentTone = SettingDisabledTone.ActionRequired;

    public SettingInfoButton(string name, string? text)
    {
        Width = Height = 32;
        MinWidth = MinHeight = 32;
        Padding = new Thickness(0);
        CornerRadius = new CornerRadius(16);
        Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"];
        Content = new FontIcon { Glyph = "\uE946", FontSize = 15 };
        AutomationProperties.SetName(this, L10n.Format("SettingsView_InfoAriaSuffix", name));

        ApplyReasonBrushes();
        ActualThemeChanged += (_, _) => ApplyReasonBrushes();

        var contentPanel = new StackPanel();
        contentPanel.Children.Add(detail);
        contentPanel.Children.Add(reasonDivider);
        contentPanel.Children.Add(reasonText);

        explanation = new Flyout { Content = contentPanel, Placement = FlyoutPlacementMode.Bottom };
        Flyout = explanation;
        tooltip.Content = tooltipText;
        ToolTipService.SetToolTip(this, tooltip);
        explanation.Opening += (_, _) =>
        {
            tooltip.IsOpen = false;
            ApplyReasonBrushes();
        };
        SetDescription(text);
    }

    private void ApplyReasonBrushes()
    {
        if (Application.Current.Resources.TryGetValue("DividerStrokeColorDefaultBrush", out var div) && div is Brush divBrush)
            reasonDivider.Background = divBrush;

        string brushKey = currentTone switch
        {
            SettingDisabledTone.HardUnsupported => "SystemFillColorCriticalBrush",
            SettingDisabledTone.NotApplicable => "TextFillColorSecondaryBrush",
            _ => "AccentTextFillColorPrimaryBrush"
        };
        if (Application.Current.Resources.TryGetValue(brushKey, out var brushObj) && brushObj is Brush brush)
            reasonText.Foreground = brush;
    }

    public void SetDescription(string? text, string? disabledReason = null, bool isHardUnsupported = false)
        => SetDescription(text, disabledReason, isHardUnsupported ? SettingDisabledTone.HardUnsupported : SettingDisabledTone.ActionRequired);

    public void SetDescription(string? text, string? disabledReason, SettingDisabledTone tone)
    {
        bool hasText = !string.IsNullOrWhiteSpace(text);
        bool hasReason = !string.IsNullOrWhiteSpace(disabledReason);
        currentTone = hasReason ? tone : SettingDisabledTone.ActionRequired;
        ApplyReasonBrushes();

        detail.Text = text ?? string.Empty;
        detail.Visibility = hasText ? Visibility.Visible : Visibility.Collapsed;

        string? formattedReason = hasReason
            ? (hasText && string.Equals(text, disabledReason, StringComparison.Ordinal)
                ? null
                : disabledReason!.Trim())
            : null;
        bool showReason = !string.IsNullOrWhiteSpace(formattedReason);
        reasonDivider.Visibility = hasText && showReason ? Visibility.Visible : Visibility.Collapsed;
        reasonText.Text = formattedReason ?? string.Empty;
        reasonText.Visibility = showReason ? Visibility.Visible : Visibility.Collapsed;

        string fullText = string.Join("\n\n", new[] { text, formattedReason }.Where(s => !string.IsNullOrWhiteSpace(s)));
        tooltipText.Text = fullText;
        AutomationProperties.SetHelpText(this, fullText);
        Visibility = string.IsNullOrWhiteSpace(fullText) ? Visibility.Collapsed : Visibility.Visible;
    }
}
