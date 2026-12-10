using ExHyperV.App.Backend;
using System.Text.RegularExpressions;
using ExHyperV.App.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;

public sealed partial class VmPcieSettingsView
{
    private readonly Queue<PcieDeviceInfo> queue = new();
    private readonly List<string> failures = [];
    private ILookup<PcieDeviceInfo, PcieDeviceInfo>? confirmedRelated;
    private int activeStep, assigned, skipped;
    private bool powerStepSkipped, needsStaticConfig;

    private async Task<bool> NeedsStaticConfigAsync()
    {
        var token = CancellationToken;
        var mmio = Data(await Task.Run(() => AppBackend.Current.Settings.CheckMmioSpaceAsync(VmId), token).WaitAsync(token));
        token.ThrowIfCancellationRequested();
        if (mmio == MmioCheckResultType.NeedsExpansion) return true;
        var ready = Data(await Task.Run(async () =>
        {
            await using var query = AppBackend.Current.Query.CreateScope();
            return await AppBackend.Current.Settings.CheckVmForGpuAsync(query, VmId);
        }, token).WaitAsync(token));
        token.ThrowIfCancellationRequested();
        return !ready;
    }

    private Task RunFlowSegmentAsync(Func<Task> action) => RunAsync(async () =>
    {
        try { await action(); }
        catch (OperationCanceledException) when (IsStopped)
        {
            // A stopped view no longer presents this workflow segment.
        }
        catch (Exception ex)
        {
            failures.Add(CoreMessageResolver.ResolveException(ex));
            await FinishFlowAsync();
        }
    });

    private async Task StartFlowAsync()
    {
        if (page != Page.Picker || selected.Count == 0) return;
        queue.Clear();
        failures.Clear();
        confirmedRelated = null;
        assigned = skipped = activeStep = 0;
        powerStepSkipped = false;
        needsStaticConfig = false;
        foreach (var c in pool.Where(c => c.Selectable && selected.Contains(c.Device))) queue.Enqueue(c.Device);
        RenderSteps();
        power = (await ReadContextAsync()).State;
        if (IsStopped) return;
        needsStaticConfig = await NeedsStaticConfigAsync();
        if (IsStopped) return;
        if (power != VmState.PoweredOff)
        {
            if (needsStaticConfig)
            {
                RenderSteps(hasHeaderAction: true);
                SetHeaderTrailingAction(Actions(Command(T("Back"), RenderPicker),
                    Command(L10n.Get("Gpu_ForceOffContinue"), () => _ = RunFlowSegmentAsync(PowerOffAndPrepareAsync), true)));
                return;
            }
            powerStepSkipped = true;
        }
        await PrepareAsync();
    }

    private async Task PowerOffAndPrepareAsync()
    {
        RenderSteps();
        var state = (await ReadContextAsync()).State;
        if (state != VmState.PoweredOff)
        {
            CancellationToken.ThrowIfCancellationRequested();
            RequireSuccess(await AppBackend.Current.Lifecycle.ExecuteControlActionAsync(VmId, VmPowerAction.TurnOff));
            NotifyChanged();
        }
        await EnsureOffAsync(VmId);
        await PrepareAsync();
    }

    private async Task PrepareAsync()
    {
        activeStep = 1;
        RenderSteps();
        if (needsStaticConfig)
        {
            await EnsureOffAsync(VmId);
            RequireSuccess(await Task.Run(() => AppBackend.Current.Settings.UpdateMmioSpaceAsync(VmId)));
            NotifyChanged();
            needsStaticConfig = false;
        }
        CancellationToken.ThrowIfCancellationRequested();
        activeStep = 2;
        var related = FindRelated();
        if (related.Count > 0)
        {
            var (decisionCard, decisionActions) = RelatedDecision(related);
            RenderSteps(below: decisionCard, hasHeaderAction: true);
            SetHeaderTrailingAction(decisionActions);
            return;
        }
        await DrainQueueAsync();
    }

    private List<(PcieDeviceInfo Device, PcieDeviceInfo Source)> FindRelated()
    {
        // The final PCI node encodes the slot in its first byte and the function in its second.
        // Keep the entire upstream path so equal slot numbers on different buses stay distinct.
        static string? Slot(string path)
        {
            var match = Regex.Match(path, @"#PCI\([0-9a-f]{4}\)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return match.Success ? path[..^3] : null;
        }
        var sources = new Dictionary<string, PcieDeviceInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var device in queue)
            if (Slot(device.Path) is { } slot) sources.TryAdd(slot, device);
        var result = new List<(PcieDeviceInfo, PcieDeviceInfo)>();
        var seen = queue.Select(d => d.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var candidate in pool.Where(c => c.Selectable))
        {
            var d = candidate.Device;
            if (Slot(d.Path) is { } slot && sources.TryGetValue(slot, out var source) && seen.Add(d.Path))
                result.Add((d, source));
        }
        return result;
    }

    private (Border Body, FrameworkElement HeaderActions) RelatedDecision(IReadOnlyList<(PcieDeviceInfo Device, PcieDeviceInfo Source)> related)
    {
        var panel = new StackPanel { Spacing = 8, Padding = new(16, 12, 16, 12) };
        panel.Children.Add(new TextBlock { Text = F("RelatedPrompt", targetName), FontSize = 13, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        foreach (var (device, _) in related)
        {
            var row = Split(Identity(device.FriendlyName, device.ClassType), Badge(this, T("Related")));
            row.Padding = new(12, 8, 12, 8);
            panel.Children.Add(CardShell(this, row));
        }
        var actions = Actions(Command(T("Skip"), () => _ = RunFlowSegmentAsync(() => DrainQueueAsync())),
            Command(L10n.Get("Common_Confirm"), () => _ = RunFlowSegmentAsync(async () =>
            {
                confirmedRelated = related.ToLookup(item => item.Source, item => item.Device);
                await DrainQueueAsync();
            }), true));
        return (CardShell(this, panel), actions);
    }

    private async Task EnsureOffAsync(Guid id)
    {
        var state = Data(await AppBackend.Current.Settings.ReadConfigurationStateAsync(id).WaitAsync(CancellationToken));
        if (!state.IsPoweredOff)
            throw new InvalidOperationException(id == VmId ? T("AddOff") : T("SourceChanged"));
        CancellationToken.ThrowIfCancellationRequested();
    }

    private async Task DrainQueueAsync(IPcieAssignmentSession? resumed = null, PcieAssignmentDecision? answer = null)
    {
        RenderSteps();
        while (queue.TryPeek(out var d) && !IsStopped)
        {
            try
            {
                var session = resumed;
                if (session == null)
                {
                    var inventory = Data(await AppBackend.Current.Host.GetPCIeInfoAsync().WaitAsync(CancellationToken));
                    var current = inventory.Devices.SingleOrDefault(c => SameId(c.InstanceId, d.InstanceId)
                        && SameId(c.Path, d.Path) && c.Assignment == d.Assignment);
                    if (current == null) throw new InvalidOperationException(T("IdentityChanged"));
                    session = AppBackend.Current.Settings.CreatePcieAssignmentSession(current, inventory.Devices, PcieAssignmentTarget.ForVirtualMachine(VmId, targetName));
                }
                while (!session.State.IsFinished)
                {
                    CancellationToken.ThrowIfCancellationRequested();
                    var state = await Task.Run(() => session.AdvanceAsync(answer));
                    answer = null;
                    if (state.RefreshRequired || state.Step == PcieAssignmentStep.Completed)
                    {
                        InvalidateAssignment(d.Assignment.VirtualMachineId);
                        NotifyChanged();
                    }
                    if (!state.RequiresDecision) continue;
                    Guid request = state.RequestId!.Value;
                    switch (state.Step)
                    {
                        case PcieAssignmentStep.ConfirmLastGpu:
                        case PcieAssignmentStep.ConfirmOfflineDisks:
                            void Continue(bool approve) => _ = RunFlowSegmentAsync(() => DrainQueueAsync(session, new(request, approve)));
                            var panel = new StackPanel { Padding = new(16, 12, 16, 12), Spacing = 8 };
                            panel.Children.Add(new TextBlock { Text = state.Message, TextWrapping = TextWrapping.Wrap });
                            var actions = Actions(Command(T("Skip"), () => Continue(false)), Command(L10n.Get("Common_Confirm"), () => Continue(true), true));
                            RenderSteps(below: CardShell(this, panel), hasHeaderAction: true);
                            SetHeaderTrailingAction(actions);
                            return;
                        case PcieAssignmentStep.ConfirmMmio:
                            answer = new(request, true);
                            break;
                        case PcieAssignmentStep.ConfirmCompanions:
                            // Confirmed related functions have their own queue entries and independent results.
                            answer = new(request, false);
                            break;
                        default:
                            throw new InvalidOperationException(CoreMessageResolver.PresentRaw(state.Message).Summary);
                    }
                }
                if (session.State.Step == PcieAssignmentStep.Completed)
                {
                    assigned++;
                    if (confirmedRelated != null)
                        foreach (var related in confirmedRelated[d]) queue.Enqueue(related);
                }
                else if (session.State.Step == PcieAssignmentStep.Cancelled) skipped++;
                else failures.Add(F("DeviceError", d.FriendlyName, CoreMessageResolver.PresentRaw(session.State.Message).Summary));
            }
            catch (OperationCanceledException) when (IsStopped) { break; }
            catch (Exception ex) { failures.Add(F("DeviceError", d.FriendlyName, CoreMessageResolver.ResolveException(ex))); }
            queue.Dequeue();
            resumed = null;
            answer = null;
        }
        NotifyChanged();
        await FinishFlowAsync();
    }

    private async Task FinishFlowAsync()
    {
        if (IsStopped) return;
        bool failed = failures.Count != 0;
        if (!failed && skipped == 0)
        {
            try
            {
                await LoadAsync();
                if (!IsStopped) ShowAppliedToast(L10n.Get("Common_Applied"));
                return;
            }
            catch (OperationCanceledException) when (IsStopped) { return; }
            catch (Exception ex)
            {
                failures.Add(CoreMessageResolver.ResolveException(ex));
                failed = true;
            }
        }
        string? status = failed ? (assigned == 0 ? T("Failed") : F("Partial", assigned))
            : skipped > 0 ? F("SkippedCount", assigned, skipped) : null;
        RenderSteps(finished: true, failed: failed, right: status == null ? null : new TextBlock
        {
            Text = status, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Foreground = Brush("TextFillColorSecondaryBrush")
        });
        if (failed) ShowError(string.Join(Environment.NewLine, failures));
    }

    private void RenderSteps(bool finished = false, bool failed = false, FrameworkElement? right = null, UIElement? below = null, bool hasHeaderAction = false)
    {
        BeginPage(Page.Workflow);
        SetHeaderTrailingAction(null);
        var defaultBg = ExHyperV.App.UI.Shared.Appearance.ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush");
        var activeBg = ExHyperV.App.UI.Shared.Appearance.ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
        var defaultStroke = ExHyperV.App.UI.Shared.Appearance.ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush");
        Microsoft.UI.Xaml.Media.Brush activeStroke = defaultStroke;
        if (Brush("VmAccentBrush") is Microsoft.UI.Xaml.Media.SolidColorBrush accent)
            activeStroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(90, accent.Color.R, accent.Color.G, accent.Color.B));

        string[] labels = [T("PowerOff"), T("Adjust"), T("AddDevices")];
        for (int i = 0; i < labels.Length; i++)
        {
            bool current = i == activeStep;
            bool isSkipped = i == 0 && powerStepSkipped && !current;
            bool isActive = current && !finished;
            bool isDone = !isSkipped && (i < activeStep || (current && finished && !failed));
            bool isFailed = current && failed;
            bool isPending = !isSkipped && !isActive && !isDone && !isFailed;
            var icon = BuildStepIcon(isSkipped: isSkipped, isDone: isDone, isFailed: isFailed, isActive: isActive, explicitTheme: ActualTheme);
            var iconHost = new Grid { Width = 28, Height = 28, Children = { icon } };
            var title = new TextBlock { Text = labels[i], FontSize = 14.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid { ColumnSpacing = 14, Padding = new(16, 12, 16, 12) };
            row.ColumnDefinitions.Add(new() { Width = new(28) });
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(iconHost);
            Grid.SetColumn(title, 1);
            row.Children.Add(title);
            if (current && right != null) { Grid.SetColumn(right, 2); row.Children.Add(right); }
            var card = new Border
            {
                Background = isActive ? activeBg : defaultBg,
                BorderBrush = isActive ? activeStroke : defaultStroke,
                BorderThickness = new(1),
                CornerRadius = new(6),
                Opacity = isPending ? 0.62 : 1.0,
                Child = row
            };
            body.Children.Add(card);
            if (current && below != null) body.Children.Add(below);
        }
        if (!hasHeaderAction && (finished || below == null))
        {
            var back = Command(T("BackList"), () => _ = RunAsync(LoadAsync));
            back.IsEnabled = finished;
            SetHeaderTrailingAction(back);
        }
    }
}
