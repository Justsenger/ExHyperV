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
                Notice(L10n.Get("Gpu_RefreshFailed"), InfoBarSeverity.Error, CoreMessageResolver.ResolveException(ex));
            }
            NotifyChanged();
            bool hasErrors = !string.IsNullOrWhiteSpace(result.Error) || !string.IsNullOrWhiteSpace(result.CleanupError);
            if (refreshOk
                && !result.HasPendingCleanup
                && !result.OutcomeUnknown
                && !result.IsDriverSkipped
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
                Notice(L10n.Get("Gpu_RefreshFailed"), InfoBarSeverity.Error, CoreMessageResolver.ResolveException(error));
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
                GpuDeploymentState.Failed => InfoBarSeverity.Error,
                GpuDeploymentState.CleanupRequired => InfoBarSeverity.Warning,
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
        string structureSignature = string.Join("|", value.Steps.Select(s =>
            $"{s.Type}:{s.Name}:{s.Status}:{value.IsDriverSkipped}"))
            + $"#state={value.State}#dec={value.PendingDecision?.Id}:{value.PendingDecision?.Kind}:{value.PendingDecision?.AllowFullRepositoryFallback}:{value.PendingDecision?.AllowSkipDriver}:{value.PendingDecision?.Message}";

        if (string.Equals(structureSignature, renderedStructureSignature, StringComparison.Ordinal))
        {
            return;
        }

        renderedStructureSignature = structureSignature;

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
                && step.Type == GpuDeploymentStepKind.Driver
                && (value.PendingDecision.Kind == GpuDecisionKind.SelectPartition
                    || (value.PendingDecision.Kind == GpuDecisionKind.DriverFallback && value.PendingDecision.AllowFullRepositoryFallback));
            if (attachInlineDecision)
            {
                var (decisionCard, decisionActions) = BuildDecisionPanel(value.PendingDecision!, value);
                stepsPanel.Children.Add(decisionCard);
                if (decisionActions != null) headerDecisionActions = decisionActions;
                placedDecisionCard = true;
            }
        }

        if (value.State == GpuDeploymentState.WaitingForDecision && value.PendingDecision != null && !placedDecisionCard
            && (value.PendingDecision.Kind == GpuDecisionKind.SelectPartition
                || (value.PendingDecision.Kind == GpuDecisionKind.DriverFallback && value.PendingDecision.AllowFullRepositoryFallback)))
        {
            var (decisionCard, decisionActions) = BuildDecisionPanel(value.PendingDecision, value);
            fallbackDecisionPanel.Children.Add(decisionCard);
            if (decisionActions != null) headerDecisionActions = decisionActions;
            fallbackDecisionHost.Visibility = Visibility.Visible;
        }

        decisionHeaderActions = headerDecisionActions;
    }

    private void RefreshActions()
    {
        var actions = snapshot?.AllowedActions ?? [];
        bool busy = working || closing || IsBusy;
        bool terminal = snapshot == null || CanReleaseWorkflow();
        bool hasInlineBack = snapshot?.State == GpuDeploymentState.WaitingForDecision
            && snapshot.PendingDecision?.Kind is GpuDecisionKind.PowerOff
                or GpuDecisionKind.SelectPartition
                or GpuDecisionKind.DriverFallback;
        bool showCancel = !hasInlineBack && actions.Contains(GpuDeploymentAction.Cancel);
        cancel.IsEnabled = showCancel && !closing && !cancellationRequested;

        bool canReturnToList = (terminal && snapshot?.State is GpuDeploymentState.Completed or GpuDeploymentState.Cancelled or GpuDeploymentState.Failed)
            || snapshot?.State == GpuDeploymentState.CleanupRequired;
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
        if (unconfirmedRemovals.TryGetValue(RemovalStateKey, out var removal))
            throw new ActionableException(removal.Detail, L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync);
        if (!CanReleaseWorkflow()) throw new ArgumentException(L10n.Get("Gpu_UnfinishedDeployment"));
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
