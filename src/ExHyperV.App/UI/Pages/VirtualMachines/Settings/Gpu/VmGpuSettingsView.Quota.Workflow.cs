using System.Collections.Concurrent;
using System.Globalization;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Extensions;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;

public sealed partial class VmGpuSettingsView
{
    private string FormatQuotaOutcomeWarning(GpuQuotaExecutionResult result, GpuDeploymentMode mode, string action)
    {
        bool isStandaloneApply = mode == GpuDeploymentMode.AddWithDrivers && string.Equals(action, "standalone-apply", StringComparison.Ordinal);
        bool isUpdate = mode == GpuDeploymentMode.UpdateDrivers;
        string diag = result.DiagnosticId ?? string.Empty;

        return result.Outcome switch
        {
            GpuQuotaOutcome.Unconfirmed => isStandaloneApply
                ? L10n.Get("GpuQuota_WarnApplyUnconfirmed")
                : (isUpdate && result.PreviousQuotaDetected
                    ? L10n.Get("GpuQuota_WarnUpdateUnconfirmed")
                    : L10n.Get("GpuQuota_WarnDeployUnconfirmed")),
            GpuQuotaOutcome.Skipped => isUpdate && result.PreviousQuotaDetected
                ? L10n.Get("GpuQuota_WarnUpdatePrevNotCarried")
                : (isStandaloneApply ? L10n.Get("GpuQuota_WarnApplyDenied") : L10n.Get("GpuQuota_WarnDeployDenied")),
            GpuQuotaOutcome.Unknown => string.IsNullOrWhiteSpace(diag)
                ? L10n.Get("GpuQuota_WarnUnknown")
                : L10n.Format("GpuQuota_WarnUnknownDiag", diag),
            GpuQuotaOutcome.None => L10n.Get("GpuQuota_NeedInstall"),
            GpuQuotaOutcome.Blocked => string.IsNullOrWhiteSpace(diag)
                ? (string.IsNullOrWhiteSpace(result.Message) ? L10n.Get("GpuQuota_WarnBlocked") : CoreMessageResolver.CleanDisplayText(result.Message))
                : L10n.Format("GpuQuota_WarnBlockedDiag", diag),
            _ => !string.IsNullOrWhiteSpace(result.Message)
                ? CoreMessageResolver.CleanDisplayText(result.Message)
                : (string.IsNullOrWhiteSpace(diag)
                    ? (action == "remove" ? L10n.Get("GpuQuota_RemoveFailed") : L10n.Get("GpuQuota_WarnApplyFailed"))
                    : L10n.Format("GpuQuota_WarnApplyFailedDiag", diag))
        };
    }

    private void ApplyCooperativeQuotaResultAfterDeployment(IGpuDeploymentSession session)
    {
        if (IsNpu) return;
        var qResult = session.LastGpuQuotaResult;
        if (qResult == null || qResult.Outcome == GpuQuotaOutcome.None) return;

        var targetKeys = new List<string>();
        if (activeDeploymentRequestedQuotas is { Count: > 0 })
            targetKeys.AddRange(activeDeploymentRequestedQuotas.Keys);
        else if (activeDeploymentGpus is { Count: > 0 })
            targetKeys.AddRange(activeDeploymentGpus.Select(ResolveGpuQuotaAdapterKey).Where(k => !string.IsNullOrEmpty(k)));

        bool appliedOk = qResult.Outcome == GpuQuotaOutcome.Completed
            && string.Equals(qResult.Authorization, "granted", StringComparison.OrdinalIgnoreCase);

        if (appliedOk)
        {
            if (activeDeploymentRequestedQuotas != null)
            {
                foreach (var (key, draft) in activeDeploymentRequestedQuotas)
                {
                    var next = draft.Clone();
                    next.Status = next.HasActiveLimit ? "applied" : "none";
                    next.PreviousQuotaDetected = false;
                    next.DiagnosticId = string.Empty;
                    SetSavedGpuQuota(key, next);
                }
            }
            return;
        }

        string statusText = qResult.Outcome switch
        {
            GpuQuotaOutcome.Skipped => "skipped",
            GpuQuotaOutcome.Unconfirmed => "unconfirmed",
            GpuQuotaOutcome.Unknown => "unknown",
            _ => "failed"
        };

        foreach (string key in targetKeys)
        {
            var existing = GetSavedGpuQuota(key);
            existing.Status = statusText;
            existing.PreviousQuotaDetected |= qResult.PreviousQuotaDetected;
            existing.DiagnosticId = qResult.DiagnosticId ?? string.Empty;
            SetSavedGpuQuota(key, existing);
        }

        bool shouldWarn = qResult.Outcome is GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Blocked or GpuQuotaOutcome.Failed or GpuQuotaOutcome.Unknown
            || (qResult.Outcome == GpuQuotaOutcome.Skipped && (qResult.PreviousQuotaDetected || activeDeploymentRequestedQuotas is { Count: > 0 }));
        if (shouldWarn)
        {
            string warnMsg = FormatQuotaOutcomeWarning(qResult, activeDeploymentMode, "apply");
            Notice(warnMsg, InfoBarSeverity.Warning);
        }
    }

    private async Task RunStandaloneQuotaWorkflowAsync(VmGpuAssignment gpu, GpuQuotaDraft requestedDraft, string action)
    {
        EnsureCanMutateGpu();
        standaloneQuotaCts?.Cancel();
        standaloneQuotaCts?.Dispose();
        standaloneQuotaCts = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        var ct = standaloneQuotaCts.Token;
        standaloneQuotaRunning = true;
        standaloneQuotaViewActive = true;
        standaloneQuotaWaitingForDecision = false;

        string adapterKey = ResolveGpuQuotaAdapterKey(gpu);
        string stepPowerTitle = ExHyperV.Properties.Resources.Task_Gpu_Power;
        string stepPartTitle = ExHyperV.Properties.Resources.Task_Gpu_DetectPartition;
        string stepQuotaTitle = action == "remove" ? L10n.Get("GpuQuota_RemoveStep") : L10n.Get("GpuQuota_ApplyStep");

        var stepStatuses = new[]
        {
            GpuDeploymentStepStatus.Running,
            GpuDeploymentStepStatus.Pending,
            GpuDeploymentStepStatus.Pending
        };
        string? quotaRightBadge = null;
        bool quotaStepCaution = false;
        bool quotaStepSkipped = false;
        UIElement? inlineBanner = null;
        UIElement? inlineDecision = null;
        FrameworkElement? headerActions = null;

        void RenderStandaloneSteps()
        {
            stepsPanel.Children.Clear();
            fallbackDecisionPanel.Children.Clear();
            fallbackDecisionHost.Visibility = Visibility.Collapsed;

            if (inlineBanner != null)
                stepsPanel.Children.Add(inlineBanner);

            string[] labels = [stepPowerTitle, stepPartTitle, stepQuotaTitle];
            var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
            var activeBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));

            for (int i = 0; i < 3; i++)
            {
                bool isQuotaStep = i == 2;
                bool isSkipped = isQuotaStep && quotaStepSkipped;
                bool isCaution = isQuotaStep && quotaStepCaution;
                bool isActive = stepStatuses[i] == GpuDeploymentStepStatus.Running;
                bool isDone = !isSkipped && !isCaution && stepStatuses[i] == GpuDeploymentStepStatus.Success;
                bool isFailed = stepStatuses[i] == GpuDeploymentStepStatus.Failed;
                bool isPending = !isActive && !isDone && !isSkipped && !isCaution && !isFailed;

                var mainRow = new Grid { ColumnSpacing = 14, Margin = new Thickness(16, 12, 16, 12) };
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                mainRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                FrameworkElement statusIcon = isCaution
                    ? FloatingNoticeBanner.CreateNoticeBadge(ActualTheme, InfoBarSeverity.Warning)
                    : DeviceWorkbench.BuildStepIcon(isSkipped, isDone, isFailed, isActive, ActualTheme);
                var iconHost = new Grid { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(statusIcon);
                mainRow.Children.Add(iconHost);

                var titleText = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 14.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(titleText, 1);
                mainRow.Children.Add(titleText);

                if (isQuotaStep && !string.IsNullOrWhiteSpace(quotaRightBadge))
                {
                    var badge = new TextBlock
                    {
                        Text = quotaRightBadge,
                        FontSize = 12.5,
                        Foreground = isCaution
                            ? ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush")
                            : ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(badge, 2);
                    mainRow.Children.Add(badge);
                }

                stepsPanel.Children.Add(new Border
                {
                    Background = isActive ? activeBg : defaultBg,
                    BorderBrush = isActive ? AccentBorderBrush(0.35) : defaultStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Opacity = isPending ? 0.62 : 1.0,
                    Child = mainRow
                });

                if (i == 1 && inlineDecision != null)
                    stepsPanel.Children.Add(inlineDecision);
            }

            SetHeaderTrailingAction(headerActions);
        }

        Button CreateBackButton()
        {
            var btn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
            btn.Click += (_, _) =>
            {
                standaloneQuotaCts?.Cancel();
                standaloneQuotaRunning = false;
                standaloneQuotaViewActive = false;
                standaloneQuotaWaitingForDecision = false;
                activeQuotaAssignment = null;
                activeQuotaSubpageDraft = null;
                ShowOverview();
            };
            return btn;
        }

        overview.Visibility = selection.Visibility = quotaSubpage.Visibility = Visibility.Collapsed;
        deployment.Visibility = Visibility.Visible;
        renderedStructureSignature = null;
        workflow = null;
        snapshot = null;
        headerActions = CreateBackButton();
        RenderStandaloneSteps();

        try
        {
            // Step 1: Check VM power state (and confirm TurnOff if running)
            var stateResp = await backend.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(ct);
            if (!stateResp.HasData)
            {
                stepStatuses[0] = GpuDeploymentStepStatus.Failed;
                headerActions = CreateBackButton();
                RenderStandaloneSteps();
                Notice(CoreMessageResolver.PresentError(stateResp), InfoBarSeverity.Error);
                return;
            }

            if (!stateResp.Data!.IsPoweredOff)
            {
                var powerDecision = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reg = ct.Register(() => powerDecision.TrySetCanceled(ct));
                var backBtn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
                backBtn.Click += (_, _) => powerDecision.TrySetResult(false);
                var offBtn = new Button
                {
                    Content = L10n.Get("Gpu_ForceOffContinue"),
                    Height = 32,
                    Style = (Style)Application.Current.Resources["AccentButtonStyle"]
                };
                offBtn.Click += (_, _) => powerDecision.TrySetResult(true);
                headerActions = DeviceWorkbench.Actions(backBtn, offBtn);
                standaloneQuotaWaitingForDecision = true;
                RenderStandaloneSteps();
                RefreshActions();

                bool accepted;
                try { accepted = await powerDecision.Task; }
                finally { standaloneQuotaWaitingForDecision = false; }

                if (!accepted || ct.IsCancellationRequested)
                {
                    activeQuotaAssignment = null;
                    activeQuotaSubpageDraft = null;
                    ShowOverview(force: true);
                    return;
                }

                headerActions = CreateBackButton();
                RenderStandaloneSteps();
                RefreshActions();

                var recheck = await backend.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(ct);
                if (!recheck.HasData || !recheck.Data!.IsPoweredOff)
                {
                    var offResult = await Task.Run(() => backend.Lifecycle.ExecuteControlActionAsync(VmId, VmPowerAction.TurnOff), ct);
                    if (!offResult.Success)
                    {
                        stepStatuses[0] = GpuDeploymentStepStatus.Failed;
                        RenderStandaloneSteps();
                        Notice(CoreMessageResolver.PresentError(offResult), InfoBarSeverity.Error);
                        return;
                    }
                    for (int i = 0; i < 30; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var poll = await backend.Settings.ReadConfigurationStateAsync(VmId).WaitAsync(ct);
                        if (poll.HasData && poll.Data!.IsPoweredOff) break;
                        await Task.Delay(350, ct);
                    }
                }
            }

            stepStatuses[0] = GpuDeploymentStepStatus.Success;
            stepStatuses[1] = GpuDeploymentStepStatus.Running;
            headerActions = CreateBackButton();
            RenderStandaloneSteps();

            // Step 2: Scan VM partitions & select unencrypted Windows partition
            var scan = await Task.Run(() => backend.Extensions.ScanVmPartitionsForGpuQuotaAsync(VmId, ct), ct);
            if (!scan.Success)
            {
                stepStatuses[1] = GpuDeploymentStepStatus.Failed;
                RenderStandaloneSteps();
                string rawErr = string.Join(Environment.NewLine, scan.Errors.Concat(scan.CleanupErrors));
                var presented = CoreMessageResolver.PresentRaw(rawErr);
                Notice(scan.OutcomeUnknown ? L10n.Get("Gpu_OutcomeUnknown") : presented.Summary, InfoBarSeverity.Error, presented.Detail);
                return;
            }

            var windowsPartitions = scan.Partitions
                .Where(p => p.OsType == OperatingSystemType.Windows && !p.IsBitLocker)
                .ToArray();
            string? selectedPartitionSelector = null;

            if (windowsPartitions.Length == 1)
            {
                selectedPartitionSelector = windowsPartitions[0].PartitionGuid != Guid.Empty
                    ? windowsPartitions[0].PartitionGuid.ToString("D")
                    : windowsPartitions[0].PartitionNumber.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var partDecision = new TaskCompletionSource<DiskPartitionInfo?>(TaskCreationOptions.RunContinuationsAsynchronously);
                using var reg = ct.Register(() => partDecision.TrySetCanceled(ct));
                var (partBody, partActions) = BuildStandaloneQuotaPartitionPicker(scan.Partitions, partDecision);
                inlineDecision = partBody;
                headerActions = partActions;
                standaloneQuotaWaitingForDecision = true;
                RenderStandaloneSteps();
                RefreshActions();

                DiskPartitionInfo? chosen;
                try { chosen = await partDecision.Task; }
                finally { standaloneQuotaWaitingForDecision = false; }

                inlineDecision = null;
                if (chosen == null || ct.IsCancellationRequested)
                {
                    activeQuotaAssignment = null;
                    activeQuotaSubpageDraft = null;
                    ShowOverview(force: true);
                    return;
                }
                selectedPartitionSelector = chosen.PartitionGuid != Guid.Empty
                    ? chosen.PartitionGuid.ToString("D")
                    : chosen.PartitionNumber.ToString(CultureInfo.InvariantCulture);
            }

            stepStatuses[1] = GpuDeploymentStepStatus.Success;
            stepStatuses[2] = GpuDeploymentStepStatus.Running;
            headerActions = CreateBackButton();
            RenderStandaloneSteps();
            RefreshActions();

            // Step 3: Execute standalone apply or remove via Core extension coordinator
            BackendResult<GpuQuotaExecutionResult> resp;
            if (action == "remove")
            {
                resp = await Task.Run(() => backend.Extensions.RemoveGpuQuotaAsync(VmId, selectedPartitionSelector, ct), ct);
            }
            else
            {
                string deviceRef = string.IsNullOrWhiteSpace(gpu.HostDeviceInstanceId)
                    ? (gpu.PartitionableGpuPath ?? adapterKey)
                    : gpu.HostDeviceInstanceId;
                string vendor = InferGpuQuotaVendor(gpu.HostDeviceInstanceId, gpu.Manu, gpu.Vendor, gpu.Name);
                GpuQuotaItem[] quotaItems = [BuildGpuQuotaItem(deviceRef, vendor, requestedDraft)];
                resp = await Task.Run(() => backend.Extensions.ApplyGpuQuotaAsync(VmId, selectedPartitionSelector, quotaItems, ct), ct);
            }

            if (!resp.Success || resp.Data == null)
            {
                stepStatuses[2] = GpuDeploymentStepStatus.Failed;
                RenderStandaloneSteps();
                var presented = CoreMessageResolver.PresentError(resp);
                string summary = resp.ErrorKind == BackendErrorKind.OutcomeUnknown
                    ? L10n.Get("Gpu_OutcomeUnknown")
                    : resp.ErrorKind == BackendErrorKind.CleanupRequired
                        ? L10n.Get("Gpu_CleanupRequired")
                        : presented.Summary;
                Notice(summary, InfoBarSeverity.Error, presented.Detail);
                return;
            }

            var qResult = resp.Data;
            bool appliedOk = qResult.Outcome == GpuQuotaOutcome.Completed
                && (action == "remove" || string.Equals(qResult.Authorization, "granted", StringComparison.OrdinalIgnoreCase));

            if (appliedOk)
            {
                if (action == "remove")
                {
                    SetSavedGpuQuota(adapterKey, new GpuQuotaDraft());
                }
                else
                {
                    var savedNext = requestedDraft.Clone();
                    savedNext.Status = savedNext.HasActiveLimit ? "applied" : "none";
                    savedNext.PreviousQuotaDetected = false;
                    savedNext.DiagnosticId = string.Empty;
                    SetSavedGpuQuota(adapterKey, savedNext);
                }

                InvalidateAssignments();
                try { await RefreshAssignmentsAsync(); }
                catch (Exception ex) { Notice(L10n.Get("Gpu_RefreshFailed"), InfoBarSeverity.Error, CoreMessageResolver.ResolveException(ex)); }
                NotifyChanged();
                activeQuotaAssignment = null;
                activeQuotaSubpageDraft = null;
                ShowOverview(force: true);
                Notice(L10n.Format(action == "remove" ? "GpuQuota_RemovedToast" : "GpuQuota_AppliedToast", NoticeVmName), InfoBarSeverity.Success);
                return;
            }

            // Non-completed outcome (Skipped / Unconfirmed / Unknown / Blocked / Failed / None)
            var existingSaved = GetSavedGpuQuota(adapterKey);
            existingSaved.Status = qResult.Outcome switch
            {
                GpuQuotaOutcome.Skipped => "skipped",
                GpuQuotaOutcome.Unconfirmed => "unconfirmed",
                GpuQuotaOutcome.Unknown => "unknown",
                _ => "failed"
            };
            existingSaved.PreviousQuotaDetected |= qResult.PreviousQuotaDetected;
            existingSaved.DiagnosticId = qResult.DiagnosticId ?? string.Empty;
            SetSavedGpuQuota(adapterKey, existingSaved);

            string warningText = FormatQuotaOutcomeWarning(
                qResult,
                GpuDeploymentMode.AddWithDrivers,
                action == "remove" ? "remove" : "standalone-apply");
            var bannerSeverity = qResult.Outcome is GpuQuotaOutcome.Failed or GpuQuotaOutcome.Blocked
                ? InfoBarSeverity.Error
                : InfoBarSeverity.Warning;
            inlineBanner = DeviceWorkbench.InlineBanner(this, warningText, bannerSeverity);

            if (qResult.Outcome is GpuQuotaOutcome.Skipped or GpuQuotaOutcome.None)
            {
                quotaStepSkipped = true;
                quotaRightBadge = L10n.Get("Gpu_Skipped");
                stepStatuses[2] = GpuDeploymentStepStatus.Success;
            }
            else if (qResult.Outcome is GpuQuotaOutcome.Unconfirmed or GpuQuotaOutcome.Unknown)
            {
                quotaStepCaution = true;
                quotaRightBadge = qResult.Outcome == GpuQuotaOutcome.Unknown
                    ? L10n.Get("GpuQuota_NeedsVerification")
                    : L10n.Get("Extension_UnknownGrant");
                stepStatuses[2] = GpuDeploymentStepStatus.Success;
            }
            else
            {
                stepStatuses[2] = GpuDeploymentStepStatus.Failed;
            }

            headerActions = CreateBackButton();
            RenderStandaloneSteps();
            NotifyChanged();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            if (!closing && !IsStopped)
            {
                activeQuotaAssignment = null;
                activeQuotaSubpageDraft = null;
                ShowOverview(force: true);
            }
        }
        finally
        {
            standaloneQuotaRunning = false;
            standaloneQuotaWaitingForDecision = false;
        }
    }

    private (UIElement Body, FrameworkElement HeaderActions) BuildStandaloneQuotaPartitionPicker(
        IReadOnlyList<DiskPartitionInfo> partitions,
        TaskCompletionSource<DiskPartitionInfo?> decisionSource)
    {
        static bool IsEligible(DiskPartitionInfo? p) =>
            p != null && !p.IsBitLocker && p.OsType == OperatingSystemType.Windows;

        DiskPartitionInfo? selected = partitions.FirstOrDefault(IsEligible) ?? partitions.FirstOrDefault();

        var backBtn = new Button { Content = L10n.Get("Pcie_Back"), Height = 32 };
        backBtn.Click += (_, _) => decisionSource.TrySetResult(null);

        var nextBtn = new Button
        {
            Content = L10n.Get("Common_Continue"),
            Height = 32,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            IsEnabled = IsEligible(selected)
        };
        nextBtn.Click += (_, _) =>
        {
            if (IsEligible(selected)) decisionSource.TrySetResult(selected);
        };

        var list = new StackPanel { Spacing = 8 };
        if (partitions.Count == 0)
        {
            list.Children.Add(new TextBlock
            {
                Text = L10n.Get("GpuQuota_WindowsOnlyEmpty"),
                FontSize = 12.5,
                Foreground = Brush("TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }
        else
        {
            var rowSyncs = new List<(DiskPartitionInfo Part, Action<bool> SetSelected)>();
            var defaultBg = ThemeHelper.TryBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(13, 255, 255, 255));
            var selectedBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255));
            var selectedStroke = AccentBorderBrush(0.35);

            foreach (var part in partitions)
            {
                var radioOuter = new Ellipse { Width = 16, Height = 16, Stroke = Brush("TextFillColorTertiaryBrush"), StrokeThickness = 1.5 };
                var radioInner = new Ellipse { Width = 8, Height = 8, Fill = Brush("VmAccentBrush"), Visibility = Visibility.Collapsed };
                var radioHost = new Grid { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
                radioHost.Children.Add(radioOuter);
                radioHost.Children.Add(radioInner);

                var partIcon = new FontIcon
                {
                    Glyph = part.IsBitLocker ? "\uE72E" : "\uEDA2",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = 18,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };

                string partTitle = part.IsBitLocker
                    ? L10n.Get("Gpu_BitLockerPartition")
                    : (!string.IsNullOrWhiteSpace(part.TypeDescription) ? part.TypeDescription : part.OsType.ToString());
                string diskLabel = !string.IsNullOrWhiteSpace(part.DiskDisplayName)
                    ? part.DiskDisplayName
                    : (!string.IsNullOrWhiteSpace(part.DiskPath) ? System.IO.Path.GetFileName(part.DiskPath) : "--");
                string subtitle = L10n.Format("Gpu_PartitionSubtitleFormat", diskLabel, part.PartitionNumber);

                var textStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock
                {
                    Text = partTitle,
                    FontSize = 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brush("TextFillColorPrimaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                textStack.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    FontSize = 12,
                    Foreground = Brush("TextFillColorSecondaryBrush"),
                    TextTrimming = TextTrimming.CharacterEllipsis
                });

                var rightStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                bool unsupported = !part.IsBitLocker && part.OsType != OperatingSystemType.Windows;
                if (part.IsBitLocker || unsupported)
                {
                    string badgeText = part.IsBitLocker ? L10n.Get("Gpu_BitLockerBadge") : L10n.Get("GpuQuota_WindowsOnlyBadge");
                    string helpText = part.IsBitLocker ? L10n.Get("Gpu_BitLockerHelp") : L10n.Get("GpuQuota_WindowsOnlyHelp");
                    rightStack.Children.Add(new Border
                    {
                        Background = ThemeHelper.TryBrush("VmBadgeBrush", Color.FromArgb(14, 255, 255, 255)),
                        BorderBrush = Brush("VmKvWellBorderBrush"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(7, 2, 7, 2),
                        Child = new TextBlock { Text = badgeText, FontSize = 11, Foreground = Brush("TextFillColorSecondaryBrush") }
                    });
                    var infoBtn = new SettingInfoButton(badgeText, helpText) { Width = 24, Height = 24, MinWidth = 24, MinHeight = 24 };
                    rightStack.Children.Add(infoBtn);
                }
                rightStack.Children.Add(new TextBlock
                {
                    Text = ByteSizeFormatter.FormatBytes(part.SizeInBytes, binary: true, maxDecimals: 1),
                    FontSize = 12,
                    Foreground = Brush("TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                });

                var rowGrid = new Grid { ColumnSpacing = 12 };
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                Grid.SetColumn(radioHost, 0);
                Grid.SetColumn(partIcon, 1);
                Grid.SetColumn(textStack, 2);
                Grid.SetColumn(rightStack, 3);
                rowGrid.Children.Add(radioHost);
                rowGrid.Children.Add(partIcon);
                rowGrid.Children.Add(textStack);
                rowGrid.Children.Add(rightStack);

                var rowCard = new Border
                {
                    Background = defaultBg,
                    BorderBrush = defaultStroke,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 10, 14, 10),
                    Child = rowGrid
                };

                void SetRowSelected(bool isSel)
                {
                    rowCard.Background = isSel ? selectedBg : defaultBg;
                    rowCard.BorderBrush = isSel ? selectedStroke : defaultStroke;
                    radioOuter.Stroke = isSel ? Brush("VmAccentBrush") : Brush("TextFillColorTertiaryBrush");
                    radioInner.Visibility = isSel ? Visibility.Visible : Visibility.Collapsed;
                }

                rowSyncs.Add((part, SetRowSelected));
                SetRowSelected(ReferenceEquals(part, selected));

                var captured = part;
                rowCard.PointerPressed += (_, _) =>
                {
                    selected = captured;
                    foreach (var (p, sync) in rowSyncs) sync(ReferenceEquals(p, selected));
                    nextBtn.IsEnabled = IsEligible(selected);
                };
                list.Children.Add(rowCard);
            }
        }

        var container = new Border
        {
            Background = ThemeHelper.TryBrush("LayerOnMicaBaseAltFillColorDefaultBrush", Color.FromArgb(10, 255, 255, 255)),
            BorderBrush = ThemeHelper.TryBrush("CardStrokeColorDefaultBrush", Color.FromArgb(20, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = list
        };

        return (container, DeviceWorkbench.Actions(backBtn, nextBtn));
    }
}
