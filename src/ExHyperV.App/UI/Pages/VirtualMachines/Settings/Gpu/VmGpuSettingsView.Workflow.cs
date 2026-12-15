using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

public sealed partial class VmGpuSettingsView
{
    private readonly StackPanel stepsPanel = new() { Spacing = 8 };
    private readonly ContentControl stepsHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly StackPanel fallbackDecisionPanel = new() { Spacing = 10 };
    private readonly ContentControl fallbackDecisionHost = new() { Visibility = Visibility.Collapsed, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Button cancel = new() { Content = L10n.Get("Pcie_Back") };
    private readonly Button done = new() { Content = L10n.Get("Pcie_Back") };
    private FrameworkElement? decisionHeaderActions;
    private IGpuDeploymentSession? workflow;
    private GpuDeploymentSnapshot? snapshot;
    private bool cancellationRequested;
    private bool returnToListOnCleanCancel;

    private ProgressBar? activeStepProgressBar;
    private TextBlock? activeStepProgressText;
    private string? renderedStructureSignature;

    private UIElement BuildDeploymentPanel()
    {
        cancel.Click += async (_, _) => await CancelDeploymentAndReturnAsync();
        done.Click += async (_, _) => await ReturnFromDeploymentAsync();

        stepsHost.Content = stepsPanel;
        fallbackDecisionHost.Content = fallbackDecisionPanel;

        deployment.Children.Add(stepsHost);
        deployment.Children.Add(fallbackDecisionHost);
        return deployment;
    }

    private Task ReturnFromDeploymentAsync() => RunGpuOperationAsync(async () =>
    {
        if (workflow is { } session && snapshot?.State == GpuDeploymentState.CleanupRequired)
        {
            if (snapshot.AllowedActions.Contains(GpuDeploymentAction.Reconcile))
                await FinishStepAsync(session, await Task.Run(session.ReconcileAsync));
            if (snapshot?.AllowedActions.Contains(GpuDeploymentAction.RetryCleanup) == true)
                await FinishStepAsync(session, await Task.Run(session.RetryCleanupAsync));
        }
        EnsureNoUnfinishedDeployment();
        await RefreshAssignmentsAsync();
        SetHeaderTrailingAction(null);
        overview.Visibility = Visibility.Visible;
        deployment.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
    });

    private async Task StartDeploymentAsync(
        IReadOnlyList<HostGpuInfo> gpus,
        GpuDeploymentMode mode,
        IReadOnlyList<GpuQuotaItem>? requestedQuotas = null,
        Dictionary<string, GpuQuotaDraft>? requestedQuotaDrafts = null)
    {
        EnsureCanMutateGpu();
        var identity = await QueryAsync(VmIdentityFields.Name);
        var name = identity.Get(VmIdentityFields.Name);
        if (!name.HasValue)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(name.Error)
                ? L10n.Get("Gpu_ReadVmNameFailed")
                : CoreMessageResolver.PresentRaw(name.Error).Summary);
        if (closing || IsStopped) return;

        var vmName = name.Value ?? throw new InvalidOperationException(L10n.Get("Gpu_EmptyVmName"));
        activeDeploymentGpus = gpus;
        activeDeploymentMode = mode;
        activeDeploymentRequestedQuotas = requestedQuotaDrafts;
        var session = backend.Settings.CreateGpuDeploymentSession(VmId, vmName, gpus, query, mode, requestedQuotas);
        standaloneQuotaViewActive = false;
        standaloneQuotaWaitingForDecision = false;
        workflow = session;
        snapshot = null;
        cancellationRequested = false;
        renderedStructureSignature = null;
        activeStepProgressBar = null;
        activeStepProgressText = null;
        selectedBundleSource = GpuLinuxBundleSource.Online;
        selectedLocalBundlePath = string.Empty;
        inspectedBundleInfo = null;
        inspectedBundleError = null;
        inspectingBundle = false;
        bundleInspectVersion++;
        bundleInspectCts?.Cancel();
        bundleInspectCts = null;
        fallbackDecisionPanel.Children.Clear();
        fallbackDecisionHost.Visibility = Visibility.Collapsed;

        SetHeaderTrailingAction(null);
        overview.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        deployment.Visibility = Visibility.Visible;
        ApplySnapshot(session, session.GetStatus());

        // Core 可同步调用底层能力；整步在后台执行，通知只排队，不阻塞 Core。
        var result = await Task.Run(() => session.StartAsync(value =>
        {
            if (IsStopped) return;
            DispatcherQueue.TryEnqueue(() => ApplySnapshot(session, value));
        }));
        await FinishStepAsync(session, result);
    }

    private async Task FinishStepAsync(IGpuDeploymentSession session, GpuDeploymentSnapshot result)
    {
        if (result.HasAddedAdapter || result.OutcomeUnknown || result.State is GpuDeploymentState.Completed
            or GpuDeploymentState.Cancelled or GpuDeploymentState.Failed or GpuDeploymentState.CleanupRequired)
            InvalidateAssignments();
        if (!string.IsNullOrEmpty(result.LinuxIsoPath)) SettingsCache.Invalidate(VmId, VmSettingsCache.StorageItems);
        ApplySnapshot(session, result);
        if (result.State == GpuDeploymentState.Completed)
        {
            ApplyCooperativeQuotaResultAfterDeployment(session);
            bool hasQuotaWarning = !IsNpu && session.LastGpuQuotaResult is { } qRes
                && (qRes.Outcome is GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Blocked or GpuQuotaOutcome.Failed or GpuQuotaOutcome.Unknown
                    || (qRes.Outcome == GpuQuotaOutcome.Skipped && (qRes.PreviousQuotaDetected || activeDeploymentRequestedQuotas is { Count: > 0 })));
            bool refreshOk = true;
            try { await RefreshAssignmentsAsync(); }
            catch (Exception ex)
            {
                refreshOk = false;
                Notice(L10n.Format("Gpu_RefreshFailed", CoreMessageResolver.ResolveException(ex)), InfoBarSeverity.Warning);
            }
            NotifyChanged();
            bool hasErrors = !string.IsNullOrWhiteSpace(result.Error) || !string.IsNullOrWhiteSpace(result.CleanupError);
            bool hasLinuxCommand = !string.IsNullOrWhiteSpace(result.GuestSetupCommand);
            if (refreshOk
                && !result.HasPendingCleanup
                && !result.OutcomeUnknown
                && !result.IsDriverSkipped
                && !hasLinuxCommand
                && !hasErrors
                && !closing && !IsStopped && ReferenceEquals(workflow, session))
            {
                SetHeaderTrailingAction(null);
                overview.Visibility = Visibility.Visible;
                deployment.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
                if (!hasQuotaWarning)
                    Notice(L10n.Get("Common_Applied"), InfoBarSeverity.Success);
            }
        }
        else if (result.State is GpuDeploymentState.Cancelled or GpuDeploymentState.Failed or GpuDeploymentState.CleanupRequired)
        {
            try { await RefreshAssignmentsAsync(); }
            catch (OperationCanceledException) when (closing || IsStopped) { return; }
            catch (Exception error)
            {
                Notice(L10n.Format("Gpu_RefreshFailed", CoreMessageResolver.ResolveException(error)), InfoBarSeverity.Warning);
            }
            NotifyChanged();
        }
    }

    private void ApplySnapshot(IGpuDeploymentSession source, GpuDeploymentSnapshot value)
    {
        if (IsStopped || !ReferenceEquals(source, workflow)) return;
        if (snapshot != null && value.Revision <= snapshot.Revision) return;
        snapshot = value;

        bool hasErrors = !string.IsNullOrWhiteSpace(value.Error) || !string.IsNullOrWhiteSpace(value.CleanupError);
        bool suppressCleanCancelNotice = returnToListOnCleanCancel
            && value.State == GpuDeploymentState.Cancelled
            && !hasErrors
            && !value.HasPendingCleanup
            && !value.OutcomeUnknown;
        if (!suppressCleanCancelNotice
            && (value.State is GpuDeploymentState.Failed or GpuDeploymentState.CleanupRequired or GpuDeploymentState.Cancelled || hasErrors))
        {
            var severity = value.State switch
            {
                GpuDeploymentState.Failed or GpuDeploymentState.CleanupRequired => InfoBarSeverity.Error,
                GpuDeploymentState.Cancelled => InfoBarSeverity.Warning,
                _ => InfoBarSeverity.Informational
            };
            var rawErrors = new[] { value.Error, value.CleanupError }.Where(text => !string.IsNullOrWhiteSpace(text)).Distinct().ToArray();
            var presentedErrors = rawErrors.Select(text => CoreMessageResolver.PresentRaw(text)).ToArray();
            string rawDetail = string.Join("\n", rawErrors);
            string? detailText = presentedErrors.Length > 0
                ? string.Join("\n", presentedErrors.Select(p => p.Detail).Distinct())
                : null;
            string summaryText = CoreMessageResolver.ResolveGpuDeployFailureSummary(value, rawDetail);
            Notice(summaryText, severity, detailText);
        }

        RenderTaskSteps(value);

        RefreshActions();
    }

    private void RenderTaskSteps(GpuDeploymentSnapshot value)
    {
        bool showActiveProgress = value.State == GpuDeploymentState.Running
            && value.StepProgressPercent.HasValue
            && value.Steps.Any(s => s.Status == GpuDeploymentStepStatus.Running
                && s.Type is GpuDeploymentStepKind.DownloadBundle or GpuDeploymentStepKind.SynthesizeBundle);

        string structureSignature = string.Join("|", value.Steps.Select(s =>
            $"{s.Type}:{s.Name}:{s.Status}:{value.IsDriverSkipped}"))
            + $"#state={value.State}#prog={showActiveProgress}#dec={value.PendingDecision?.Id}:{value.PendingDecision?.Kind}:{value.PendingDecision?.AllowFullRepositoryFallback}:{value.PendingDecision?.AllowSkipDriver}:{value.PendingDecision?.Message}#cmd={!string.IsNullOrWhiteSpace(value.GuestSetupCommand)}#berr={value.BundleError}";

        if (string.Equals(structureSignature, renderedStructureSignature, StringComparison.Ordinal))
        {
            if (showActiveProgress && activeStepProgressBar != null && activeStepProgressText != null && value.StepProgressPercent is int livePct)
            {
                var runningStep = value.Steps.FirstOrDefault(s => s.Status == GpuDeploymentStepStatus.Running);
                activeStepProgressBar.Value = livePct;
                activeStepProgressText.Text = runningStep?.Description ?? $"{livePct}%";
            }
            return;
        }

        renderedStructureSignature = structureSignature;
        activeStepProgressBar = null;
        activeStepProgressText = null;

        stepsPanel.Children.Clear();
        FrameworkElement? headerDecisionActions = null;
        fallbackDecisionPanel.Children.Clear();
        fallbackDecisionHost.Visibility = Visibility.Collapsed;

        bool placedDecisionCard = false;
        var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
        var activeBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
        var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));

        foreach (GpuDeploymentStep step in value.Steps)
        {
            bool isSkipped = step.Type == GpuDeploymentStepKind.Driver && value.IsDriverSkipped;
            string displayLabel = step.Name;

            bool isActive = step.Status == GpuDeploymentStepStatus.Running;
            bool isDone = !isSkipped && step.Status == GpuDeploymentStepStatus.Success;
            bool isFailed = step.Status == GpuDeploymentStepStatus.Failed;
            bool isPending = !isActive && !isDone && !isSkipped && !isFailed;
            bool hasStepProgress = isActive
                && step.Type is GpuDeploymentStepKind.DownloadBundle or GpuDeploymentStepKind.SynthesizeBundle
                && value.StepProgressPercent.HasValue;

            var cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var mainRow = new Grid
            {
                ColumnSpacing = 14,
                Margin = new Thickness(16, 12, 16, 12)
            };
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement statusIcon = DeviceWorkbench.BuildStepIcon(isSkipped, isDone, isFailed, isActive, ActualTheme);
            var iconHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(statusIcon);
            Grid.SetColumn(iconHost, 0);
            mainRow.Children.Add(iconHost);

            var titleText = new TextBlock
            {
                Text = displayLabel,
                FontSize = 14.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(titleText, 1);
            mainRow.Children.Add(titleText);

            FrameworkElement? rightContent = null;
            if (isSkipped)
            {
                rightContent = new TextBlock
                {
                    Text = L10n.Get("Gpu_Skipped"),
                    FontSize = 12.5,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            else if (hasStepProgress && value.StepProgressPercent is int pctVal)
            {
                var pctLabel = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(step.Description) ? $"{pctVal}%" : step.Description,
                    FontSize = 12.5,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                activeStepProgressText = pctLabel;
                rightContent = pctLabel;
            }
            else if (isActive && value.State == GpuDeploymentState.WaitingForDecision && value.PendingDecision != null)
            {
                headerDecisionActions = BuildInlineStepActions(step, value.PendingDecision);
            }

            if (rightContent != null)
            {
                Grid.SetColumn(rightContent, 2);
                mainRow.Children.Add(rightContent);
            }

            Grid.SetRow(mainRow, 0);
            cardGrid.Children.Add(mainRow);

            if (hasStepProgress && value.StepProgressPercent is int barPct)
            {
                cardGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var bar = new ProgressBar
                {
                    Minimum = 0,
                    Maximum = 100,
                    Value = barPct,
                    IsIndeterminate = false,
                    Height = 2.5,
                    Margin = new Thickness(0),
                    CornerRadius = new CornerRadius(0)
                };
                activeStepProgressBar = bar;
                Grid.SetRow(bar, 1);
                cardGrid.Children.Add(bar);
            }

            var taskCard = new Border
            {
                Background = isActive ? activeBg : defaultBg,
                BorderBrush = isActive ? AccentBorderBrush(0.35) : defaultStroke,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Opacity = isPending ? 0.62 : 1.0,
                Child = cardGrid
            };
            stepsPanel.Children.Add(taskCard);

            bool attachInlineDecision = isActive && value.State == GpuDeploymentState.WaitingForDecision && value.PendingDecision != null
                && ((step.Type == GpuDeploymentStepKind.Driver
                        && (value.PendingDecision.Kind == GpuDecisionKind.SelectPartition
                            || (value.PendingDecision.Kind == GpuDecisionKind.DriverFallback && value.PendingDecision.AllowFullRepositoryFallback)))
                    || (step.Type == GpuDeploymentStepKind.SelectBundle && value.PendingDecision.Kind == GpuDecisionKind.SelectLinuxBundle));
            if (attachInlineDecision)
            {
                var (decisionCard, decisionActions) = BuildDecisionPanel(value.PendingDecision!, value);
                stepsPanel.Children.Add(decisionCard);
                if (decisionActions != null) headerDecisionActions = decisionActions;
                placedDecisionCard = true;
            }
        }

        if (value.State == GpuDeploymentState.WaitingForDecision && value.PendingDecision != null && !placedDecisionCard
            && (value.PendingDecision.Kind is GpuDecisionKind.SelectPartition or GpuDecisionKind.SelectLinuxBundle
                || (value.PendingDecision.Kind == GpuDecisionKind.DriverFallback && value.PendingDecision.AllowFullRepositoryFallback)))
        {
            var (decisionCard, decisionActions) = BuildDecisionPanel(value.PendingDecision, value);
            fallbackDecisionPanel.Children.Add(decisionCard);
            if (decisionActions != null) headerDecisionActions = decisionActions;
            fallbackDecisionHost.Visibility = Visibility.Visible;
        }

        if (value.State == GpuDeploymentState.Completed && !string.IsNullOrWhiteSpace(value.GuestSetupCommand))
        {
            var (completionCard, completionAction) = BuildLinuxCompletionPanel(value.GuestSetupCommand);
            stepsPanel.Children.Insert(0, completionCard);
            headerDecisionActions = completionAction;
        }

        decisionHeaderActions = headerDecisionActions;
    }

    private (UIElement Body, FrameworkElement HeaderAction) BuildLinuxCompletionPanel(string command)
    {
        var stack = new StackPanel { Spacing = 8 };
        stack.Children.Add(new TextBlock
        {
            Text = L10n.Get("Gpu_LinuxGuestRunHint"),
            FontSize = 12.5,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap
        });

        var cmdInnerGrid = new Grid { ColumnSpacing = 6 };
        cmdInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cmdInnerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var cmdScroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new TextBlock
            {
                Text = command,
                FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New"),
                FontSize = 12.5,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                IsTextSelectionEnabled = true,
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        cmdInnerGrid.Children.Add(cmdScroller);

        var copyIcon = new FontIcon
        {
            Glyph = "\uE8C8",
            FontFamily = AppFonts.SegoeFluent,
            FontSize = 13,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
        };
        var copyBtn = new Button
        {
            Content = copyIcon,
            Width = 26,
            Height = 26,
            MinWidth = 26,
            MinHeight = 26,
            Padding = new Thickness(0),
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["VmSelectorButtonStyle"],
            VerticalAlignment = VerticalAlignment.Center
        };
        string copyTip = L10n.Get("Gpu_CopyCommand");
        ToolTipService.SetToolTip(copyBtn, copyTip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(copyBtn, copyTip);
        copyBtn.Click += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            if (!CopyTextToClipboard(command, L10n.Get("Gpu_CommandLabel"))) return;
            copyIcon.Glyph = "\uE73E";
            ToolTipService.SetToolTip(copyBtn, L10n.Get("Dev_Copied"));
            await Task.Delay(1600);
            if (closing || IsStopped) return;
            copyIcon.Glyph = "\uE8C8";
            ToolTipService.SetToolTip(copyBtn, copyTip);
        });
        Grid.SetColumn(copyBtn, 1);
        cmdInnerGrid.Children.Add(copyBtn);

        var cmdBox = new Border
        {
            Background = ThemeHelper.ThemeBrush(this, "VmKvWellBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "VmKvWellBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 6, 6, 6),
            MinHeight = 36,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = cmdInnerGrid
        };

        var finishBtn = new Button
        {
            Content = L10n.Get("Pcie_Back"),
            VerticalAlignment = VerticalAlignment.Center
        };
        finishBtn.Click += async (_, _) => await ReturnFromDeploymentAsync();

        stack.Children.Add(cmdBox);

        var body = new Border
        {
            Background = ThemeHelper.SubtleHighlightBrush(ActualTheme, 10, 8),
            BorderBrush = AccentBorderBrush(0.35),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 2),
            Child = stack
        };
        return (body, finishBtn);
    }

    private void RefreshActions()
    {
        var actions = snapshot?.AllowedActions ?? [];
        bool busy = working || closing || IsBusy;
        bool terminal = snapshot == null || CanReleaseWorkflow();
        bool hasInlineBack = snapshot?.State == GpuDeploymentState.WaitingForDecision
            && snapshot.PendingDecision?.Kind is GpuDecisionKind.PowerOff
                or GpuDecisionKind.SelectPartition
                or GpuDecisionKind.SelectLinuxBundle
                or GpuDecisionKind.DriverFallback;
        bool showCancel = !hasInlineBack && actions.Contains(GpuDeploymentAction.Cancel);
        cancel.IsEnabled = showCancel && !closing && !cancellationRequested;

        bool hasLinuxCompletion = snapshot?.State == GpuDeploymentState.Completed
            && !string.IsNullOrWhiteSpace(snapshot.GuestSetupCommand);
        bool canReturnToList = !hasLinuxCompletion
            && ((terminal && snapshot?.State is GpuDeploymentState.Completed or GpuDeploymentState.Cancelled or GpuDeploymentState.Failed)
                || snapshot?.State == GpuDeploymentState.CleanupRequired);
        done.IsEnabled = !busy && canReturnToList;

        if (deployment.Visibility == Visibility.Visible && !standaloneQuotaViewActive)
        {
            FrameworkElement? trailing = decisionHeaderActions
                ?? (canReturnToList ? done : showCancel ? cancel : null);
            SetHeaderTrailingAction(trailing);
        }
        else if (overview.Visibility == Visibility.Visible)
        {
            SetHeaderTrailingAction(null);
        }

        bool runningStep = (working && !standaloneQuotaWaitingForDecision)
            || snapshot?.State == GpuDeploymentState.Running;
        overview.IsEnabled = !busy;
        selection.IsEnabled = !busy;
        quotaSubpage.IsEnabled = !busy;
        stepsHost.IsEnabled = !busy || standaloneQuotaViewActive;
        fallbackDecisionHost.IsEnabled = !busy;
        UpdateBeginSelectionState();
        SetNestedBusy(false);
        NotifyProgressBar(runningStep);
    }

    private bool CanReleaseWorkflow() => snapshot == null ||
        (snapshot.State is GpuDeploymentState.Completed or GpuDeploymentState.Cancelled or GpuDeploymentState.Failed
        && !snapshot.OutcomeUnknown && !snapshot.HasPendingCleanup);

    private void EnsureNoUnfinishedDeployment()
    {
        if (unconfirmedRemovals.TryGetValue(VmId, out var removal))
            throw new ActionableException(removal.Detail, L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync);
        if (!CanReleaseWorkflow()) throw new InvalidOperationException(L10n.Get("Gpu_UnfinishedDeployment"));
    }

    private async Task CancelDeploymentAndReturnAsync()
    {
        returnToListOnCleanCancel = true;
        try
        {
            await CancelDeploymentAsync();
            if (!closing && !IsStopped
                && snapshot?.State == GpuDeploymentState.Cancelled
                && CanReleaseWorkflow())
            {
                ClearOperationFeedback();
                await ReturnFromDeploymentAsync();
            }
        }
        finally
        {
            returnToListOnCleanCancel = false;
        }
    }

    private async Task CancelDeploymentAsync()
    {
        var session = workflow;
        if (session == null || closing || IsStopped || cancellationRequested ||
            snapshot?.AllowedActions.Contains(GpuDeploymentAction.Cancel) != true) return;
        cancellationRequested = true;
        RefreshActions();
        session.RequestCancellation();
        await operation;
        if (!closing && !IsStopped && ReferenceEquals(workflow, session))
            await RunGpuOperationAsync(async () => await FinishStepAsync(session, await Task.Run(session.CancelAsync)));
    }

    public override async Task StopAsync()
    {
        try { await stopGate.WaitAsync(); }
        catch (ObjectDisposedException) { return; }
        if (IsStopped) { stopGate.Release(); return; }
        gpuStopFailures.Clear();
        closing = true;
        DetachQuotaExtensionHooks();
        standaloneQuotaViewActive = false;
        standaloneQuotaWaitingForDecision = false;
        standaloneQuotaCts?.Cancel();
        gpuReads.Cancel();
        bundleInspectVersion++;
        bundleInspectCts?.Cancel();
        bundleInspectCts = null;
        if (workflow != null && !CanReleaseWorkflow())
        {
            cancellationRequested = true;
            workflow.RequestCancellation();
        }
        RefreshActions();
        try
        {
            try { await operation; }
            catch (OperationCanceledException) when (closing || cancellationRequested || CancellationToken.IsCancellationRequested)
            {
                // In-flight step observed cancellation; inspect final workflow state below.
            }
            try { await bundleInspectTask; }
            catch { }

            if (workflow is { } session && !CanReleaseWorkflow())
            {
                cancellationRequested = true;
                session.RequestCancellation();
                var final = await Task.Run(session.CancelAsync);
                InvalidateAssignments();
                ApplySnapshot(session, final);
                if (final.State == GpuDeploymentState.CleanupRequired || final.OutcomeUnknown || final.HasPendingCleanup)
                {
                    string pendingMsg = L10n.Get("Gpu_CleanupPending");
                    if (gpuStopFailures.Count == 0 && !gpuStopFailures.Contains(pendingMsg))
                        gpuStopFailures.Add(pendingMsg);
                }
            }

            if (gpuStopFailures.Count > 0)
            {
                string failure = string.Join(Environment.NewLine, gpuStopFailures);
                gpuStopFailures.Clear();
                closing = false;
                gpuReads.Dispose();
                gpuReads = new CancellationTokenSource();
                RefreshActions();
                ShowError(L10n.Format("SettingsView_LeavePending", failure));
                throw new InvalidOperationException(failure);
            }

            await base.StopAsync();
            if (IsStopped)
                await query.DisposeAsync();
        }
        finally
        {
            if (closing)
            {
                gpuReads.Dispose();
                if (!IsStopped) gpuReads = new CancellationTokenSource();
                closing = false;
                RefreshActions();
            }
            bool disposeGate = IsStopped;
            stopGate.Release();
            if (disposeGate) stopGate.Dispose();
        }
    }

#if DEBUG
    internal async Task ShowDebugDeploymentSnapshotAsync(string stage)
    {
        await Task.Delay(200);
        for (int i = 0; i < 60 && IsBusy; i++)
            await Task.Delay(50);

        workflow = null;
        renderedStructureSignature = null;
        activeStepProgressBar = null;
        activeStepProgressText = null;
        selectedBundleSource = string.Equals(stage, "vm-gpu-bundle-local", StringComparison.OrdinalIgnoreCase)
            ? GpuLinuxBundleSource.LocalFile
            : GpuLinuxBundleSource.Online;
        selectedLocalBundlePath = string.Empty;
        inspectedBundleInfo = null;
        inspectedBundleError = null;
        inspectingBundle = false;
        ClearOperationFeedback();

        SetHeaderTrailingAction(null);
        overview.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        deployment.Visibility = Visibility.Visible;

        var sessionId = Guid.NewGuid();
        var reqId = Guid.NewGuid();
        string disk0 = L10n.Sample("磁盘 0", "Disk 0");
        string disk1 = L10n.Sample("磁盘 1", "Disk 1");
        string stepPowerOff = L10n.Sample("关闭虚拟机", "Shut down VM");
        string stepWaiting = L10n.Sample("等待确认", "Waiting for confirmation");
        string stepOptimize = L10n.Sample("参数调整", "Adjust parameters");
        string stepAssign = L10n.Get("Gpu_Add");
        string stepPartition = L10n.Sample("选择分区", "Select partition");
        string stepBundle = L10n.Sample("选择部署包", "Select bundle");
        string stepDownload = L10n.Sample("下载驱动", "Download drivers");
        string stepSynthesize = L10n.Sample("合成驱动", "Build drivers");
        string stepMountIso = L10n.Sample("挂载光盘", "Mount ISO");
        string stepInstallDrivers = L10n.Sample("安装驱动", "Install drivers");

        var samplePartitions = Array.AsReadOnly(new[]
        {
            new GpuDeploymentPartition("p1", 1, (ulong)(119.2 * 1024 * 1024 * 1024), OperatingSystemType.Windows, "Windows 11 Pro (C:)", @"C:\Hyper-V\test\Virtual Hard Disks\test.vhdx", disk0, false, false),
            new GpuDeploymentPartition("p2", 2, (ulong)(96.0 * 1024 * 1024 * 1024), OperatingSystemType.Linux, "Ubuntu 24.04.1 LTS (/)", @"C:\Hyper-V\test\Virtual Hard Disks\test.vhdx", disk0, false, false),
            new GpuDeploymentPartition("p3", 1, (ulong)(240.0 * 1024 * 1024 * 1024), OperatingSystemType.Windows, "Windows", @"C:\Hyper-V\NewVM (3)\Virtual Hard Disks\NewVM (3).vhdx", disk1, false, true)
        });
        var bitLockerOnly = Array.AsReadOnly(new[]
        {
            new GpuDeploymentPartition("p3", 3, (ulong)(126.8 * 1024 * 1024 * 1024), OperatingSystemType.Windows, "Windows", @"C:\Hyper-V\NewVM (3)\Virtual Hard Disks\NewVM (3).vhdx", "NewVM (3).vhdx", false, true)
        });

        GpuDeploymentSnapshot previewSnapshot = stage.ToLowerInvariant() switch
        {
            "vm-gpu-poweroff" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.WaitingForDecision,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, stepWaiting, GpuDeploymentStepStatus.Running),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Pending),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Pending),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepPartition, "", GpuDeploymentStepStatus.Pending)
                }),
                new GpuDecisionRequest(reqId, GpuDecisionKind.PowerOff, stepPowerOff, L10n.Sample("请先关闭虚拟机以继续。", "Shut down the VM to continue."), Array.Empty<GpuDeploymentPartition>()),
                Array.AsReadOnly(new[] { GpuDeploymentAction.SubmitDecision, GpuDeploymentAction.Cancel }),
                false, false),

            "vm-gpu-partition-bitlocker" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.WaitingForDecision,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepPartition, "", GpuDeploymentStepStatus.Running)
                }),
                new GpuDecisionRequest(reqId, GpuDecisionKind.SelectPartition, stepPartition, L10n.Sample("检测到目标分区已开启 BitLocker 保护，请先解除 BitLocker 后再继续，或选择跳过驱动。", "BitLocker is enabled on the target partition. Disable BitLocker before continuing, or skip driver installation."), bitLockerOnly),
                Array.AsReadOnly(new[] { GpuDeploymentAction.SubmitDecision, GpuDeploymentAction.Cancel }),
                true, true),

            "vm-gpu-bundle-online" or "vm-gpu-bundle-local" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.WaitingForDecision,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepPartition, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.SelectBundle, stepBundle, "", GpuDeploymentStepStatus.Running),
                    new GpuDeploymentStep(GpuDeploymentStepKind.DownloadBundle, stepDownload, "", GpuDeploymentStepStatus.Pending),
                    new GpuDeploymentStep(GpuDeploymentStepKind.SynthesizeBundle, stepSynthesize, "", GpuDeploymentStepStatus.Pending),
                    new GpuDeploymentStep(GpuDeploymentStepKind.MountIso, stepMountIso, "", GpuDeploymentStepStatus.Pending)
                }),
                new GpuDecisionRequest(reqId, GpuDecisionKind.SelectLinuxBundle, stepBundle, L10n.Sample("请选择 Linux 部署包来源。", "Choose a Linux deployment bundle source."), samplePartitions, CanGoBack: true),
                Array.AsReadOnly(new[] { GpuDeploymentAction.SubmitDecision, GpuDeploymentAction.BackToPartitions, GpuDeploymentAction.Cancel }),
                true, true),

            "vm-gpu-linux-done" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.Completed,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepPartition, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.SelectBundle, stepBundle, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.DownloadBundle, stepDownload, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.SynthesizeBundle, stepSynthesize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.MountIso, stepMountIso, "", GpuDeploymentStepStatus.Success)
                }),
                null,
                Array.Empty<GpuDeploymentAction>(),
                true, false)
            {
                GuestSetupCommand = "sudo mount -L GPUPV /mnt && sudo sh /mnt/setup"
            },

            "vm-gpu-full-fallback" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.WaitingForDecision,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepInstallDrivers, "", GpuDeploymentStepStatus.Running)
                }),
                new GpuDecisionRequest(
                    reqId,
                    GpuDecisionKind.DriverFallback,
                    stepInstallDrivers,
                    ExHyperV.Properties.Resources.Gpu_ConfirmFullDriverFallback,
                    Array.Empty<GpuDeploymentPartition>())
                {
                    AllowFullRepositoryFallback = true,
                    AllowSkipDriver = true,
                    FallbackReasonCode = "DEPENDENCY_AMBIGUOUS"
                },
                Array.AsReadOnly(new[] { GpuDeploymentAction.SubmitDecision, GpuDeploymentAction.Cancel }),
                true, true),

            "vm-gpu-failed" => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.Failed,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepInstallDrivers, "", GpuDeploymentStepStatus.Failed)
                }),
                null,
                Array.Empty<GpuDeploymentAction>(),
                false, false,
                Error: L10n.Get("Err_GenericDefault")),

            _ => new GpuDeploymentSnapshot(
                sessionId, 1, GpuDeploymentState.WaitingForDecision,
                Array.AsReadOnly(new[]
                {
                    new GpuDeploymentStep(GpuDeploymentStepKind.PowerCheck, stepPowerOff, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Optimization, stepOptimize, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Assign, stepAssign, "", GpuDeploymentStepStatus.Success),
                    new GpuDeploymentStep(GpuDeploymentStepKind.Driver, stepPartition, "", GpuDeploymentStepStatus.Running)
                }),
                new GpuDecisionRequest(reqId, GpuDecisionKind.SelectPartition, stepPartition, L10n.Sample("请选择系统分区。", "Select a system partition."), samplePartitions),
                Array.AsReadOnly(new[] { GpuDeploymentAction.SubmitDecision, GpuDeploymentAction.Cancel }),
                true, true)
        };

        snapshot = previewSnapshot;
        if (previewSnapshot.State == GpuDeploymentState.Failed)
        {
            var rawErrors = new[] { previewSnapshot.Error, previewSnapshot.CleanupError }
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .Distinct()
                .ToArray();
            string rawDetail = string.Join("\n", rawErrors);
            string? detailText = rawErrors.Length > 0
                ? string.Join("\n", rawErrors.Select(text => CoreMessageResolver.PresentRaw(text).Detail).Distinct())
                : null;
            Notice(CoreMessageResolver.ResolveGpuDeployFailureSummary(previewSnapshot, rawDetail), InfoBarSeverity.Error, detailText);
        }
        RenderTaskSteps(previewSnapshot);
        RefreshActions();
    }
#endif

}
