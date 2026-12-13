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
    private GpuLinuxBundleSource selectedBundleSource = GpuLinuxBundleSource.Online;
    private string selectedLocalBundlePath = string.Empty;
    private LinuxGpuPvBundleInfo? inspectedBundleInfo;
    private string? inspectedBundleError;
    private bool inspectingBundle;
    private int bundleInspectVersion;
    private CancellationTokenSource? bundleInspectCts;
    private Task bundleInspectTask = Task.CompletedTask;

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
        GpuDecisionKind.SelectLinuxBundle => BuildLinuxBundleDecisionPanel(request, value),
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
            !p.IsBitLocker && p.OsType is OperatingSystemType.Windows or OperatingSystemType.Linux)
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
            && partition.OsType is OperatingSystemType.Windows or OperatingSystemType.Linux;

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
                partition.OsType is not (OperatingSystemType.Windows or OperatingSystemType.Linux);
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

    private (UIElement Body, FrameworkElement HeaderActions) BuildLinuxBundleDecisionPanel(GpuDecisionRequest request, GpuDeploymentSnapshot value)
    {
        var decisionBody = new StackPanel { Spacing = 10 };

        if (!string.IsNullOrWhiteSpace(value.BundleError))
        {
            Notice(CoreMessageResolver.PresentRaw(value.BundleError), InfoBarSeverity.Error);
        }

        var list = new StackPanel { Spacing = 8 };
        var localPickerSub = new StackPanel { Spacing = 8 };

        var pathBox = new TextBox
        {
            Text = selectedLocalBundlePath,
            PlaceholderText = @"D:\Downloads\linuxpv-bundle-x86_64-v0.1.1.zip",
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
            FontSize = 12.5
        };
        var browseBtn = new Button { Content = L10n.Get("Gpu_BundleBrowse") };
        var pickerGrid = new Grid { ColumnSpacing = 8 };
        pickerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pickerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        pickerGrid.Children.Add(pathBox);
        Grid.SetColumn(browseBtn, 1);
        pickerGrid.Children.Add(browseBtn);
        localPickerSub.Children.Add(pickerGrid);

        var inspectHost = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        localPickerSub.Children.Add(inspectHost);

        var actionRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        var backBtn = new Button
        {
            Content = L10n.Get("Pcie_Back")
        };
        var continueBtn = new Button
        {
            Content = L10n.Get("Common_Continue"),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["AccentButtonStyle"]
        };

        void SyncBundleStateUi()
        {
            bool isLocal = selectedBundleSource == GpuLinuxBundleSource.LocalFile;
            localPickerSub.Visibility = isLocal ? Visibility.Visible : Visibility.Collapsed;

            string trimmed = selectedLocalBundlePath.Trim();
            bool hasPath = trimmed.Length > 0;
            bool isZip = trimmed.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
            bool hasMatchedValid = inspectedBundleInfo != null && PathsEqualNormalized(inspectedBundleInfo.FilePath, trimmed);

            if (!isLocal || !hasPath)
            {
                inspectHost.Content = null;
                inspectHost.Visibility = Visibility.Collapsed;
            }
            else if (!isZip)
            {
                inspectHost.Content = null;
                inspectHost.Visibility = Visibility.Collapsed;
                Notice(L10n.Get("Gpu_BundleMustBeZip"), InfoBarSeverity.Error);
            }
            else if (inspectingBundle)
            {
                inspectHost.Content = DeviceWorkbench.InlineBanner(this, L10n.Get("Gpu_BundleChecking"), InfoBarSeverity.Informational);
                inspectHost.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrWhiteSpace(inspectedBundleError))
            {
                inspectHost.Content = null;
                inspectHost.Visibility = Visibility.Collapsed;
                Notice(inspectedBundleError, InfoBarSeverity.Error);
            }
            else if (hasMatchedValid)
            {
                inspectHost.Content = DeviceWorkbench.InlineBanner(
                    this,
                    L10n.Format(
                        "Gpu_BundleValidFormat",
                        inspectedBundleInfo!.Architecture,
                        inspectedBundleInfo.Version,
                        inspectedBundleInfo.KernelCount),
                    InfoBarSeverity.Success);
                inspectHost.Visibility = Visibility.Visible;
            }
            else
            {
                inspectHost.Content = null;
                inspectHost.Visibility = Visibility.Collapsed;
            }

            continueBtn.IsEnabled = !isLocal || (isZip && !inspectingBundle && hasMatchedValid);
        }

        async Task InspectSelectedLocalBundleAsync(string path)
        {
            int version = ++bundleInspectVersion;
            selectedLocalBundlePath = path;
            var previousCts = bundleInspectCts;
            bundleInspectCts = null;
            if (previousCts != null)
            {
                try { previousCts.Cancel(); } catch { }
            }
            var previousTask = bundleInspectTask;
            try { await previousTask; }
            catch { }
            if (version != bundleInspectVersion || closing || IsStopped) return;

            inspectedBundleInfo = null;
            inspectedBundleError = null;
            inspectingBundle = false;

            string trimmed = path.Trim();
            if (trimmed.Length == 0 || !trimmed.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                SyncBundleStateUi();
                return;
            }

            var cts = new CancellationTokenSource();
            bundleInspectCts = cts;
            inspectingBundle = true;
            SyncBundleStateUi();

            async Task RunInspectionCoreAsync()
            {
                try
                {
                    var result = await Task.Run(() => AppBackend.Current.Settings.InspectLinuxGpuPvBundleAsync(trimmed, cts.Token), cts.Token).WaitAsync(cts.Token);
                    if (cts.IsCancellationRequested || version != bundleInspectVersion || closing || IsStopped) return;
                    if (!string.Equals(selectedLocalBundlePath.Trim(), trimmed, StringComparison.OrdinalIgnoreCase)) return;

                    inspectingBundle = false;
                    if (result.HasData)
                    {
                        inspectedBundleInfo = result.Data;
                        inspectedBundleError = null;
                    }
                    else
                    {
                        inspectedBundleInfo = null;
                        inspectedBundleError = CoreMessageResolver.ResolveError(result);
                    }
                    SyncBundleStateUi();
                }
                catch (OperationCanceledException) when (cts.IsCancellationRequested)
                {
                    // Ignored when replaced by a newer path selection or page close.
                }
                catch (Exception ex)
                {
                    if (cts.IsCancellationRequested || version != bundleInspectVersion || closing || IsStopped) return;
                    inspectingBundle = false;
                    inspectedBundleInfo = null;
                    inspectedBundleError = CoreMessageResolver.ResolveException(ex);
                    SyncBundleStateUi();
                }
                finally
                {
                    if (ReferenceEquals(bundleInspectCts, cts)) bundleInspectCts = null;
                    cts.Dispose();
                }
            }

            var currentTask = RunInspectionCoreAsync();
            bundleInspectTask = currentTask;
            await currentTask;
        }

        pathBox.TextChanged += async (_, _) =>
        {
            string current = pathBox.Text ?? string.Empty;
            if (string.Equals(current, selectedLocalBundlePath, StringComparison.Ordinal)) return;
            await InspectSelectedLocalBundleAsync(current);
        };

        browseBtn.Click += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            string? picked = await StoragePickers.OpenAsync(".zip");
            if (string.IsNullOrWhiteSpace(picked) || closing || IsStopped) return;
            if (string.Equals(pathBox.Text, picked, StringComparison.Ordinal))
            {
                await InspectSelectedLocalBundleAsync(picked);
            }
            else
            {
                // 设置 pathBox.Text 会触发 TextChanged 校验，避免重复并发执行两次 SHA-256 校验。
                pathBox.Text = picked;
            }
        });

        backBtn.Click += async (_, _) =>
        {
            if (request.CanGoBack)
                await SubmitDecisionAsync(new GpuBackToPartitions(request.Id));
            else
                await CancelDeploymentAndReturnAsync();
        };
        continueBtn.Click += async (_, _) =>
        {
            string? localPath = selectedBundleSource == GpuLinuxBundleSource.LocalFile
                ? selectedLocalBundlePath.Trim()
                : null;
            await SubmitDecisionAsync(new GpuLinuxBundleSelection(request.Id, selectedBundleSource, localPath));
        };

        actionRow.Children.Add(backBtn);
        actionRow.Children.Add(continueBtn);

        var rowSyncActions = new List<(GpuLinuxBundleSource Source, Action<bool> SetSelected)>();
        var sources = new (GpuLinuxBundleSource Source, string Glyph, string Title, string Desc)[]
        {
            (GpuLinuxBundleSource.Online, "\uE753", L10n.Get("Gpu_BundleOnline"), L10n.Get("Gpu_BundleOnlineDesc")),
            (GpuLinuxBundleSource.LocalFile, "\uE8B7", L10n.Get("Gpu_BundleLocal"), L10n.Get("Gpu_BundleLocalDesc"))
        };

        var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
        var hoverBg = ThemeHelper.TryBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(14, 255, 255, 255));
        var selectedBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
        var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));
        var selectedStroke = AccentBorderBrush(0.35);
        var radioAccentStroke = Brush("VmAccentBrush");

        foreach (var item in sources)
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

            var optionIcon = new FontIcon
            {
                Glyph = item.Glyph,
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 18,
                Foreground = Brush("TextFillColorPrimaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            };

            var infoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            infoStack.Children.Add(new TextBlock
            {
                Text = item.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("TextFillColorPrimaryBrush")
            });
            infoStack.Children.Add(new TextBlock
            {
                Text = item.Desc,
                FontSize = 12,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var rowGrid = new Grid { ColumnSpacing = 12 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Grid.SetColumn(radioHost, 0);
            rowGrid.Children.Add(radioHost);
            Grid.SetColumn(optionIcon, 1);
            rowGrid.Children.Add(optionIcon);
            Grid.SetColumn(infoStack, 2);
            rowGrid.Children.Add(infoStack);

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

            rowSyncActions.Add((item.Source, SetSelected));
            rowCard.PointerEntered += (_, _) =>
            {
                if (selectedBundleSource != item.Source) rowCard.Background = hoverBg;
            };
            rowCard.PointerExited += (_, _) =>
            {
                rowCard.Background = selectedBundleSource == item.Source ? selectedBg : defaultBg;
            };
            rowCard.PointerCanceled += (_, _) =>
            {
                rowCard.Background = selectedBundleSource == item.Source ? selectedBg : defaultBg;
            };
            rowCard.PointerPressed += (_, _) =>
            {
                selectedBundleSource = item.Source;
                foreach (var entry in rowSyncActions)
                    entry.SetSelected(entry.Source == selectedBundleSource);
                SyncBundleStateUi();
            };

            list.Children.Add(rowCard);
        }

        foreach (var entry in rowSyncActions)
            entry.SetSelected(entry.Source == selectedBundleSource);
        SyncBundleStateUi();

        decisionBody.Children.Add(list);
        decisionBody.Children.Add(localPickerSub);

        var body = new Border
        {
            Background = ThemeHelper.SubtleHighlightBrush(ActualTheme, 6, 5),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 2, 0, 4),
            Child = decisionBody
        };
        return (body, actionRow);
    }


    private static bool PathsEqualNormalized(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
        string a = left.Trim();
        string b = right.Trim();
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(a), System.IO.Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
        }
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
