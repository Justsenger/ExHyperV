using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;

public sealed partial class VmStorageSettingsView
{
    private sealed class StorageTask(string title, string[] steps, string? returnDevice)
    {
        public readonly string Title = title;
        public readonly string[] Steps = steps;
        public readonly string? ReturnDevice = returnDevice;
        public int Step;
        public int? Percent;
        public string Message = "";
        public bool Finished;
        public bool Success;
        public string? ReadbackError;
    }

    private Task RunSingleAsync(string title, Func<Task<BackendResult>> write, string? returnDevice = null, bool openList = false)
        => RunStorageTaskAsync(title, [title], (_, _) => write(), returnDevice, openList);

    private async Task RunStorageTaskAsync(string title, string[] steps,
        Func<IProgress<(int StepIndex, int Percent, string Message)>, CancellationToken, Task<BackendResult>> write,
        string? returnDevice = null, bool openList = false, DetailDraft? inlineEdit = null)
    {
        if (!CanWrite) return;
        var ct = CancellationToken;
        ct.ThrowIfCancellationRequested();
        draftProbe.Cancel();
        editing?.Cancel();
        var state = new StorageTask(title, steps, returnDevice);
        bool stayOnPage = openList || inlineEdit != null;
        bool fromList = adding == null && editing == null;
        snapshotKnown = false;
        if (!stayOnPage)
        {
            taskView = state;
            adding = null;
            editing = null;
            Render();
            scroll.ChangeView(null, 0, null, true);
        }
        var progress = new Progress<(int StepIndex, int Percent, string Message)>(p =>
        {
            if (IsStopped || taskView != state || state.Finished || p.StepIndex < state.Step) return;
            state.Step = Math.Clamp(p.StepIndex, 0, steps.Length - 1);
            state.Percent = p.Percent < 0 ? null : Math.Clamp(p.Percent, 0, 100);
            state.Message = Clean(p.Message);
            UpdateTaskRows(state);
        });
        BackendResult result;
        // Once submitted, the base view waits for the real result even if navigation cancels its read token.
        try { result = await Task.Run(() => write(progress, ct)); }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested && ex.CancellationToken == ct) { return; }
        catch (Exception ex) { result = BackendResult.Fail(CoreMessageResolver.ResolveException(ex), exception: ex, kind: BackendErrorKind.OutcomeUnknown); }

        SettingsCache.Invalidate(VmId, VmSettingsCache.StorageItems);
        NotifyChanged();
        state.Success = result.Success;
        state.Finished = true;
        var presented = result.Success ? null : CoreMessageResolver.PresentError(result);
        state.Message = result.Success ? L10n.Get("Common_Completed") : presented!.Summary;
        if (result.ErrorKind is BackendErrorKind.OutcomeUnknown or BackendErrorKind.CleanupRequired)
        {
            string reason = result.ErrorKind == BackendErrorKind.OutcomeUnknown ? L10n.Get("Storage_OutcomeUnknown") : L10n.Get("Storage_RemainingResources");
            unresolvedChanges[VmId] = L10n.Format("Storage_UnconfirmedTask", reason, state.Message);
        }
        if (!result.Success)
        {
            if (unresolvedChanges.TryGetValue(VmId, out var unresolvedWarning))
                ShowError(unresolvedWarning, L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync, presented!.Detail);
            else
                ShowError(presented!);
        }
        if (IsStopped) return;

        try { await ReadSnapshotAsync(); }
        catch (OperationCanceledException) when (IsStopped) { return; }
        catch (Exception ex)
        {
            state.ReadbackError = L10n.Get("Storage_ReadBackFailed") + Clean(CoreMessageResolver.ResolveException(ex));
            ShowError(state.ReadbackError);
        }
        if (IsStopped) return;
        if (result.Success && state.ReadbackError == null)
        {
            ShowAppliedToast(title + L10n.Get("Common_Completed"));
            if (openList)
            {
                if (fromList) Render();
                else ShowList();
                return;
            }
            if (!stayOnPage)
            {
                var device = snapshotKnown && state.ReturnDevice != null
                    ? attachments.FirstOrDefault(d => d.DeviceToken == state.ReturnDevice) : null;
                if (device != null) await OpenDetailsAsync(device);
                else if (snapshotKnown) ShowList();
                else await LoadAsync();
                return;
            }
        }
        if (stayOnPage)
        {
            if (state.ReadbackError == null && inlineEdit != null)
            {
                var slot = result.Success && inlineEdit.SlotDirty ? inlineEdit.Slot : null;
                var device = slot == null
                    ? attachments.FirstOrDefault(item => item.DeviceToken == inlineEdit.Item.DeviceToken)
                    : attachments.FirstOrDefault(item => item.ControllerType == slot.Type && item.ControllerNumber == slot.Number && item.ControllerLocation == slot.Location);
                if (device != null) await OpenDetailsAsync(device, inlineEdit.PathsTab);
                else ShowList();
            }
            else if (state.ReadbackError == null) ShowList();
            else
            {
                adding = null;
                editing = null;
                page.Children.Clear();
                if (unresolvedChanges.TryGetValue(VmId, out var readbackWarning))
                    page.Children.Add(UnresolvedChangesBanner(readbackWarning));
                page.Children.Add(Banner(state.ReadbackError, InfoBarSeverity.Error));
                pivot.Content = null;
                pivot.Visibility = Visibility.Collapsed;
                SetHeaderTrailingAction(Command(L10n.Get("Storage_Rescan"), () => _ = RunAsync(LoadAsync)));
            }
            return;
        }
        Render();
    }

    private readonly List<(Border Card, ContentControl Icon, ProgressBar Bar, TextBlock Pct)> taskRows = [];
    private (int Step, bool Finished)? drawnStep;

    private void RenderTask(StorageTask state)
    {
        taskRows.Clear();
        drawnStep = null;
        var list = new StackPanel { Spacing = 8 };
        foreach (var step in state.Steps)
        {
            var icon = new ContentControl { Width = 28, Height = 28, HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
            var label = new TextBlock
            {
                Text = step, FontSize = 14.5, FontWeight = FontWeights.SemiBold,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            };
            var pct = new TextBlock
            {
                FontSize = 12.5,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            var mainRow = new Grid { ColumnSpacing = 14, Margin = new(16, 12, 16, 12) };
            mainRow.ColumnDefinitions.Add(new() { Width = new(28) });
            mainRow.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            mainRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            mainRow.Children.Add(icon);
            Grid.SetColumn(label, 1);
            mainRow.Children.Add(label);
            Grid.SetColumn(pct, 2);
            mainRow.Children.Add(pct);

            var bar = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Height = 2.5, Margin = new(0),
                CornerRadius = new(0), Visibility = Visibility.Collapsed
            };
            var cardGrid = new Grid();
            cardGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            cardGrid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            cardGrid.Children.Add(mainRow);
            Grid.SetRow(bar, 1);
            cardGrid.Children.Add(bar);

            var card = new Border
            {
                Background = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush"),
                BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
                BorderThickness = new(1),
                CornerRadius = new(6),
                Child = cardGrid
            };
            taskRows.Add((card, icon, bar, pct));
            list.Children.Add(card);
        }
        page.Children.Add(list);
        UpdateTaskRows(state);
        if (!state.Finished) return;
        if (!state.Success && !unresolvedChanges.ContainsKey(VmId)) page.Children.Add(Banner(state.Message, InfoBarSeverity.Error));
        if (state.ReadbackError != null) page.Children.Add(Banner(state.ReadbackError, InfoBarSeverity.Warning));
        var device = snapshotKnown && state.ReturnDevice != null
            ? attachments.FirstOrDefault(d => d.DeviceToken == state.ReturnDevice) : null;
        var done = Command(device == null ? L10n.Get("Storage_BackToList") : L10n.Get("Storage_BackToEdit"), () => _ = RunAsync(async () =>
        {
            if (device != null) await OpenDetailsAsync(device);
            else if (snapshotKnown) ShowList();
            else await LoadAsync();
        }));
        SetHeaderTrailingAction(done);
    }

    private void UpdateTaskRows(StorageTask state)
    {
        if (drawnStep != (state.Step, state.Finished))
        {
            var defaultBg = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush");
            var activeBg = ThemeHelper.SubtleHighlightBrush(ActualTheme, 12, 10);
            var defaultStroke = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush");
            Microsoft.UI.Xaml.Media.Brush activeStroke = defaultStroke;
            if (Brush("VmAccentBrush") is Microsoft.UI.Xaml.Media.SolidColorBrush accent)
                activeStroke = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(90, accent.Color.R, accent.Color.G, accent.Color.B));

            for (int i = 0; i < taskRows.Count; i++)
            {
                bool active = !state.Finished && i == state.Step;
                bool done = (state.Finished && state.Success) || i < state.Step;
                bool failed = state.Finished && !state.Success && i == state.Step;
                bool pending = !active && !done && !failed;
                taskRows[i].Icon.Content = BuildStepIcon(false, done, failed, active);
                taskRows[i].Bar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                taskRows[i].Pct.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                taskRows[i].Card.Background = active ? activeBg : defaultBg;
                taskRows[i].Card.BorderBrush = active ? activeStroke : defaultStroke;
                taskRows[i].Card.Opacity = pending ? 0.62 : 1.0;
            }
            drawnStep = (state.Step, state.Finished);
        }
        if (!state.Finished && state.Step >= 0 && state.Step < taskRows.Count)
        {
            var (_, _, bar, pct) = taskRows[state.Step];
            bar.IsIndeterminate = state.Percent == null;
            bar.Value = state.Percent ?? 0;
            pct.Text = state.Percent.HasValue ? $"{state.Percent}%" : "";
        }
    }
}
