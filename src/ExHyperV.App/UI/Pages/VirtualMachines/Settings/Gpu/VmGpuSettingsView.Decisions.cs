using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

public sealed partial class VmGpuSettingsView
{
    private FrameworkElement? BuildInlineStepActions(GpuDeploymentStep step, GpuDecisionRequest request)
    {
        if (request.Kind == GpuDecisionKind.PowerOff)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            var backBtn = new Button
            {
                Content = L10n.Get("Pcie_Back")
            };
            backBtn.Click += async (_, _) => await CancelDeploymentAndReturnAsync();
            var powerOffBtn = new Button
            {
                Content = L10n.Get("Gpu_ForceOffContinue"),
                Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
            };
            powerOffBtn.Click += async (_, _) => await SubmitDecisionAsync(new GpuConfirmation(request.Id, true));
            actions.Children.Add(backBtn);
            actions.Children.Add(powerOffBtn);
            return actions;
        }

        if (step.Type == GpuDeploymentStepKind.Driver && request.Kind == GpuDecisionKind.DriverFallback && !request.AllowFullRepositoryFallback)
        {
            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            var backBtn = new Button { Content = L10n.Get("Pcie_Back") };
            backBtn.Click += async (_, _) => await CancelDeploymentAndReturnAsync();
            actions.Children.Add(backBtn);
            if (request.CanGoBack)
            {
                var reselectBtn = new Button { Content = L10n.Get("Gpu_ReselectPartition") };
                reselectBtn.Click += async (_, _) => await SubmitDecisionAsync(new GpuBackToPartitions(request.Id));
                actions.Children.Add(reselectBtn);
            }
            if (request.AllowSkipDriver)
            {
                var skipBtn = new Button { Content = L10n.Get("Gpu_SkipDriver") };
                skipBtn.Click += async (_, _) => await SubmitDecisionAsync(
                    new GpuDriverFallbackSelection(request.Id, GpuDriverFallbackAction.SkipDriver));
                actions.Children.Add(skipBtn);
            }
            return actions;
        }

        return null;
    }

    private (UIElement Body, FrameworkElement? HeaderActions) BuildDecisionPanel(GpuDecisionRequest request, GpuDeploymentSnapshot value) => request.Kind switch
    {
        GpuDecisionKind.SelectPartition => BuildPartitionsDecisionPanel(request),
        GpuDecisionKind.DriverFallback when request.AllowFullRepositoryFallback => BuildFullFallbackDecisionPanel(request),
        _ => (new Border(), null)
    };

    private (UIElement Body, FrameworkElement HeaderActions) BuildFullFallbackDecisionPanel(GpuDecisionRequest request)
    {
        string bannerText = string.IsNullOrWhiteSpace(request.Message)
            ? ExHyperV.Properties.Resources.Gpu_ConfirmFullDriverFallback
            : request.Message;
        var banner = DeviceWorkbench.InlineBanner(this, bannerText, InfoBarSeverity.Warning);
        banner.Margin = new Thickness(0);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        var backBtn = new Button { Content = L10n.Get("Pcie_Back") };
        backBtn.Click += async (_, _) => await CancelDeploymentAndReturnAsync();
        actions.Children.Add(backBtn);

        if (request.AllowSkipDriver)
        {
            var skipBtn = new Button { Content = L10n.Get("Pcie_Skip") };
            skipBtn.Click += async (_, _) => await SubmitDecisionAsync(
                new GpuDriverFallbackSelection(request.Id, GpuDriverFallbackAction.SkipDriver));
            actions.Children.Add(skipBtn);
        }

        var continueBtn = new Button
        {
            Content = L10n.Get("Common_Continue"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
        };
        continueBtn.Click += async (_, _) => await SubmitDecisionAsync(
            new GpuDriverFallbackSelection(request.Id, GpuDriverFallbackAction.FullRepositoryFallback));
        actions.Children.Add(continueBtn);

        return (banner, actions);
    }

    private (UIElement Body, FrameworkElement HeaderActions) BuildPartitionsDecisionPanel(GpuDecisionRequest request)
    {
        var list = new StackPanel { Spacing = 8 };
        GpuDeploymentPartition? selectedPartition = request.Partitions.FirstOrDefault(p =>
            !p.IsBitLocker && p.OsType == OperatingSystemType.Windows)
            ?? request.Partitions.FirstOrDefault();

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var primaryBtn = new Button
        {
            Content = L10n.Get("Common_Continue"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
        };

        static bool CanSelectForDeployment(GpuDeploymentPartition? partition) =>
            partition != null
            && !partition.IsBitLocker
            && partition.OsType == OperatingSystemType.Windows;

        void UpdateActionButtons()
        {
            primaryBtn.IsEnabled = CanSelectForDeployment(selectedPartition);
        }

        var backBtn = new Button
        {
            Content = L10n.Get("Pcie_Back")
        };
        backBtn.Click += async (_, _) => await CancelDeploymentAndReturnAsync();

        primaryBtn.Click += async (_, _) =>
        {
            if (CanSelectForDeployment(selectedPartition))
                await SubmitDecisionAsync(new GpuPartitionSelection(request.Id, selectedPartition!.Id));
        };

        actionRow.Children.Add(backBtn);
        actionRow.Children.Add(primaryBtn);

        var rowSyncActions = new List<(GpuDeploymentPartition Partition, Action<bool> SetSelected)>();
        foreach (GpuDeploymentPartition partition in request.Partitions)
        {
            var radioOuter = new Ellipse
            {
                Width = 16,
                Height = 16,
                Stroke = Brush("TextFillColorTertiaryBrush"),
                StrokeThickness = 1.5
            };
            var radioInner = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Brush("VmAccentBrush"),
                Visibility = Visibility.Collapsed
            };
            var radioHost = new Grid
            {
                Width = 16,
                Height = 16,
                VerticalAlignment = VerticalAlignment.Center
            };
            radioHost.Children.Add(radioOuter);
            radioHost.Children.Add(radioInner);

            var partIcon = new FontIcon
            {
                Glyph = partition.IsBitLocker ? "\uE72E" : "\uEDA2",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 18,
                Foreground = Brush("TextFillColorPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            string partTitle = partition.IsBitLocker
                ? L10n.Get("Gpu_BitLockerPartition")
                : (!string.IsNullOrWhiteSpace(partition.TypeDescription)
                    ? partition.TypeDescription
                    : partition.OsType.ToString());
            var titleText = new TextBlock
            {
                Text = partTitle,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("TextFillColorPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            string diskLabel = !string.IsNullOrWhiteSpace(partition.DiskDisplayName)
                ? partition.DiskDisplayName
                : (!string.IsNullOrWhiteSpace(partition.DiskPath) ? System.IO.Path.GetFileName(partition.DiskPath) : "--");
            string subDesc = L10n.Format("Gpu_PartitionSubtitleFormat", diskLabel, partition.PartitionNumber);
            var subText = new TextBlock
            {
                Text = subDesc,
                FontSize = 12,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            if (!string.IsNullOrWhiteSpace(partition.DiskPath))
                ToolTipService.SetToolTip(subText, partition.DiskPath);
            var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(titleText);
            infoStack.Children.Add(subText);

            var rightMeta = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                VerticalAlignment = VerticalAlignment.Center
            };
            bool isUnsupportedOs = !partition.IsBitLocker &&
                partition.OsType != OperatingSystemType.Windows;
            string? badgeText = partition.IsBitLocker
                ? L10n.Get("Gpu_BitLockerBadge")
                : (isUnsupportedOs ? L10n.Get("Gpu_UnsupportedBadge") : null);
            string? helpText = partition.IsBitLocker
                ? L10n.Get("Gpu_BitLockerHelp")
                : (isUnsupportedOs ? L10n.Get("Gpu_SelectUnsupportedNotice") : null);
            if (!string.IsNullOrEmpty(badgeText))
            {
                var tagWrap = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 4,
                    VerticalAlignment = VerticalAlignment.Center
                };
                tagWrap.Children.Add(new Border
                {
                    Background = ThemeHelper.TryBrush("VmBadgeBrush", Color.FromArgb(14, 255, 255, 255)),
                    BorderBrush = Brush("VmKvWellBorderBrush"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(7, 2, 7, 2),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = badgeText,
                        FontSize = 11,
                        Foreground = Brush("TextFillColorSecondaryBrush")
                    }
                });
                var infoBtn = new SettingInfoButton(badgeText, helpText)
                {
                    Width = 22,
                    Height = 22,
                    MinWidth = 22,
                    MinHeight = 22,
                    CornerRadius = new CornerRadius(11),
                    VerticalAlignment = VerticalAlignment.Center
                };
                if (infoBtn.Content is FontIcon infoIcon)
                {
                    infoIcon.FontFamily = AppFonts.SegoeFluent;
                    infoIcon.FontSize = 13.5;
                    infoIcon.Foreground = Brush("TextFillColorSecondaryBrush");
                }
                tagWrap.Children.Add(infoBtn);
                rightMeta.Children.Add(tagWrap);
            }
            rightMeta.Children.Add(new TextBlock
            {
                Text = ExHyperV.App.UI.Shared.ByteSizeFormatter.FormatFromGiB(partition.SizeGiB, binary: false, decimals: 1, zeroText: "0 B"),
                FontSize = 12.5,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            });

            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            Grid.SetColumn(radioHost, 0);
            rowGrid.Children.Add(radioHost);
            Grid.SetColumn(partIcon, 1);
            rowGrid.Children.Add(partIcon);
            Grid.SetColumn(infoStack, 2);
            rowGrid.Children.Add(infoStack);
            Grid.SetColumn(rightMeta, 3);
            rowGrid.Children.Add(rightMeta);

            var accentBar = new Border
            {
                Width = 3,
                CornerRadius = new CornerRadius(0, 2, 2, 0),
                Background = Brush("VmAccentBrush"),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(-16, 2, 0, 2),
                Visibility = Visibility.Collapsed
            };
            var container = new Grid();
            container.Children.Add(accentBar);
            container.Children.Add(rowGrid);

            var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
            var hoverBg = ThemeHelper.TryBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(14, 255, 255, 255));
            var selectedBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));
            var selectedStroke = AccentBorderBrush(0.35);
            var radioAccentStroke = Brush("VmAccentBrush");

            var rowCard = new Border
            {
                Background = defaultBg,
                BorderBrush = defaultStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(16, 12, 16, 12),
                Child = container
            };

            void SetSelected(bool active)
            {
                rowCard.Background = active ? selectedBg : defaultBg;
                rowCard.BorderBrush = active ? selectedStroke : defaultStroke;
                radioOuter.Stroke = active ? radioAccentStroke : Brush("TextFillColorTertiaryBrush");
                radioInner.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                accentBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            }

            rowSyncActions.Add((partition, SetSelected));
            rowCard.PointerEntered += (_, _) =>
            {
                if (!ReferenceEquals(partition, selectedPartition)) rowCard.Background = hoverBg;
            };
            rowCard.PointerExited += (_, _) =>
            {
                rowCard.Background = ReferenceEquals(partition, selectedPartition) ? selectedBg : defaultBg;
            };
            rowCard.PointerCanceled += (_, _) =>
            {
                rowCard.Background = ReferenceEquals(partition, selectedPartition) ? selectedBg : defaultBg;
            };
            rowCard.PointerPressed += (_, _) =>
            {
                selectedPartition = partition;
                foreach (var entry in rowSyncActions)
                    entry.SetSelected(ReferenceEquals(entry.Partition, selectedPartition));
                UpdateActionButtons();
            };

            list.Children.Add(rowCard);
        }

        foreach (var entry in rowSyncActions)
            entry.SetSelected(ReferenceEquals(entry.Partition, selectedPartition));
        UpdateActionButtons();

        if (request.Partitions.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = L10n.Get("Gpu_SelectUnsupportedNotice"),
                FontSize = 12,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        var body = new Border
        {
            Background = ThemeHelper.SubtleHighlightBrush(ActualTheme, 6, 5),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 2, 0, 4),
            Child = list
        };
        return (body, actionRow);
    }

    private Task SubmitDecisionAsync(GpuDeploymentDecision decision)
    {
        if (workflow == null) return Task.CompletedTask;
        var session = workflow;
        return RunGpuOperationAsync(async () =>
        {
            var next = await Task.Run(() => session.SubmitDecisionAsync(decision));
            await FinishStepAsync(session, next);
        });
    }

}
