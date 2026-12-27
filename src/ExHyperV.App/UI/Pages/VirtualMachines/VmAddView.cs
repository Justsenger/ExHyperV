using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Services;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmAddView : UserControl
{
    private readonly ScrollViewer scroll = new()
    {
        HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch
    };
    private readonly Grid pages = new() { Padding = new Thickness(16), RowSpacing = 12 };
    private readonly FloatingNoticeBanner notice = new();
    private readonly Border stepperCard = new() { MinHeight = 44, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Padding = new Thickness(14, 6, 8, 6) };
    private readonly Button[] stepCrumbs = new Button[4];
    private readonly Border[] stepBadges = new Border[4];
    private readonly TextBlock[] stepLabels = new TextBlock[4];
    private readonly FontIcon[] stepSeps = new FontIcon[3];
    private readonly ContentControl[] bodies = new ContentControl[4];
    private readonly StackPanel headerActions = new() { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<Action> refreshTheme = [];
    private readonly PreviewPanel step3Preview, step4Preview;
    private int step = 1, progressPercent;
    private bool creating, ready, partialCreation, more, initialized, snapProgress;
    private string mediaPath = "", creationMessage = "";
    private VmCreationResult? receipt;
    private WindowsInstallMediaProbe? probe;
    private CancellationTokenSource? probeCancel;
    private CancellationTokenSource? loadCts;
    private Task probeTask = Task.CompletedTask;
    private Task loadTask = Task.CompletedTask;
    private CancellationTokenSource? creationCancel;
    private Task createTask = Task.CompletedTask;
    private UIElement? keyRoot;
    private bool showingOptionsWarning;

    public event Action? Closed;
    public event Func<Guid?, Task>? Created;
    internal event Func<Guid, Task>? ConsoleRequested;
    internal bool IsCreating => creating;
    internal Guid? InstallationVm { get; private set; }

    public VmAddView()
    {
        step3Preview = new(BrushFor);
        step4Preview = new(BrushFor);
        step4Preview.LiveToggleRequested += ToggleInstallLivePreview;
        step4Preview.MonitorClicked += HandleInstallMonitorClicked;
        string[] titles = ["Wizard_Media", "Wizard_Config", "VmAdd_CreateButton", "Wizard_Install"];
        pages.RowDefinitions.Add(new() { Height = GridLength.Auto });
        pages.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });

        var stepperRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        var bodyHost = new Grid();
        for (int i = 0; i < titles.Length; i++)
        {
            if (i > 0)
            {
                stepSeps[i - 1] = new FontIcon { Glyph = "\uE76C", FontSize = 10, Opacity = 0.45, VerticalAlignment = VerticalAlignment.Center };
                stepperRow.Children.Add(stepSeps[i - 1]);
            }
            stepBadges[i] = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), VerticalAlignment = VerticalAlignment.Center };
            stepLabels[i] = Label(T(titles[i]), 13);
            var itemContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
            itemContent.Children.Add(stepBadges[i]);
            itemContent.Children.Add(stepLabels[i]);
            stepCrumbs[i] = new Button
            {
                Content = itemContent, Padding = new Thickness(4, 2, 4, 2), MinWidth = 0, MinHeight = 0, CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(0), IsHitTestVisible = false, IsTabStop = false
            };
            stepperRow.Children.Add(stepCrumbs[i]);

            bodies[i] = new()
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = false
            };
            bodyHost.Children.Add(bodies[i]);
        }
        stepCrumbs[0].Click += (_, _) => { if (step == 2) { CancelProbe(); notice.Hide(); step = 1; Render(); } };
        stepCrumbs[1].Click += (_, _) => { if (step == 3 && !creating && !ready && !partialCreation) { notice.Hide(); step = 2; ScheduleProbe(); Render(); } };

        var stepperHeader = new Grid { ColumnSpacing = 12 };
        stepperHeader.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        stepperHeader.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        stepperHeader.Children.Add(stepperRow);
        Grid.SetColumn(headerActions, 1);
        stepperHeader.Children.Add(headerActions);
        stepperCard.Child = stepperHeader;
        pages.Children.Add(stepperCard);
        Grid.SetRow(bodyHost, 1);
        pages.Children.Add(bodyHost);

        refreshTheme.Add(() =>
        {
            stepperCard.Background = BrushFor("VmCardBrush");
            stepperCard.BorderBrush = BrushFor("VmStrokeBrush");
            var transparent = BrushFor("SubtleFillColorTransparentBrush");
            foreach (var crumb in stepCrumbs) crumb.Background = transparent;
        });

        bodies[0].Content = MediaPicker();
        bodies[1].Content = BuildConfiguration();
        scroll.Content = pages;
        scroll.SizeChanged += (_, e) =>
        {
            bool fillHeight = step == 1 || step == 3 || (step == 4 && submitted);
            pages.MinHeight = fillHeight ? e.NewSize.Height : 0;
        };
        var root = new Grid();
        root.Children.Add(scroll);
        root.Children.Add(notice);
        var surface = new Border { Child = root, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1) };
        refreshTheme.Add(() =>
        {
            surface.Background = BrushFor("VmSurfaceBrush");
            surface.BorderBrush = BrushFor("VmStrokeBrush");
        });
        Content = surface;
        PreviewKeyDown += OnWizardKeyDown;
        Loaded += (_, _) =>
        {
            keyRoot = XamlRoot.Content;
            keyRoot.PreviewKeyDown += OnRootKeyDown;
            ApplyTheme();
            SyncInstallLivePreview();
        };
        Unloaded += (_, _) =>
        {
            if (keyRoot != null) keyRoot.PreviewKeyDown -= OnRootKeyDown;
            keyRoot = null;
            StopInstallLivePreview(clearFrame: false);
        };
        ActualThemeChanged += (_, _) => ApplyTheme();
        initialized = true;
        ApplyTheme();
    }

    // Rebuilding the header can briefly move focus to the navigation pane.
    private void OnRootKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (creating) OnWizardKeyDown(sender, e);
    }

    private void OnWizardKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Handled || e.Key != Windows.System.VirtualKey.Escape || Visibility != Visibility.Visible ||
            XamlRoot is not { } root || VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(p => p.IsOpen)) return;
        e.Handled = true;
        RequestCancel();
    }

    private void RequestCancel()
    {
        if (!creating) { Closed?.Invoke(); return; }
        if (creationCancel is not { IsCancellationRequested: false } source) return;
        source.Cancel();
        CancelProbe();
        Render();
    }

    internal async Task ActivateAsync()
    {
        if (creating) return;
        CancelLoadOptions();
        CancelProbe();
        StopInstallLivePreview(clearFrame: true);
        receipt = null;
        InstallationVm = null;
        installStatus = null;
        installError = submitted = false;
        mediaPath = "";
        more = ready = partialCreation = false;
        creationMessage = "";
        step = 1;
        ResetConfiguration();
        password.Password = "";
        notice.Hide();
        scroll.ChangeView(null, 0, null, true);
        await RefreshCreationOptionsAsync();
    }

    private async Task RefreshCreationOptionsAsync()
    {
        if (loadCts != null) return;
        loadingOptions = true;
        Render();
        int current = opening;
        var cts = new CancellationTokenSource();
        loadCts = cts;
        var task = LoadOptionsAsync(cts.Token);
        loadTask = task;
        try { await task; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(loadCts, cts)) loadCts = null;
            cts.Dispose();
            if (opening == current) { loadingOptions = false; Render(); }
        }
    }

    internal void Deactivate()
    {
        opening++;
        CancelLoadOptions();
        CancelProbe();
        StopInstallLivePreview(clearFrame: true);
        password.Password = "";
        InstallationVm = null;
    }

    internal async Task PrepareCloseAsync()
    {
        if (!creating) return;
        await Task.WhenAny(createTask, Task.Delay(150));
        if (creating)
            throw new InvalidOperationException(T("Wizard_CreateInProgressCloseBlocked"));
    }

    internal async Task StopAsync()
    {
        if (creating)
        {
            await Task.WhenAny(createTask, Task.Delay(150));
            if (creating)
                throw new InvalidOperationException(T("Wizard_CreateInProgressCloseBlocked"));
        }
        Deactivate();
        await UiEvent.WaitBoundedAsync(Task.WhenAll(probeTask, loadTask, livePreviewTask), UiEvent.ShutdownDrainTimeout, nameof(VmAddView));
    }

    private void CancelLoadOptions()
    {
        if (loadCts == null) return;
        try { loadCts.Cancel(); } catch { }
        loadCts = null;
    }

    private UIElement MediaPicker()
    {
        var pair = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 12 };
        var pairCards = new List<Border>();
        foreach (var glyph in new[] { "\uE958", "\uEDA2" })
        {
            var card = new Border
            {
                Width = 56, Height = 56, CornerRadius = new CornerRadius(14),
                Background = BrushFor("SubtleFillColorSecondaryBrush"), BorderBrush = BrushFor("VmStrokeBrush"),
                BorderThickness = new Thickness(1), Child = new FontIcon { Glyph = glyph, FontSize = 24 }
            };
            pairCards.Add(card);
            pair.Children.Add(card);
        }
        var formats = Label(T("Wizard_MediaTypes"), 16);
        formats.FontWeight = FontWeights.SemiBold;
        var stack = new StackPanel { Spacing = 12 };
        stack.Children.Add(pair);
        stack.Children.Add(formats);
        var button = new Button
        {
            Content = stack, AllowDrop = true, Padding = new Thickness(24, 28, 24, 28), CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 16),
            Background = BrushFor("VmCardBrush"), BorderBrush = BrushFor("VmStrokeBrush"),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        refreshTheme.Add(() =>
        {
            var subtle = BrushFor("SubtleFillColorSecondaryBrush");
            var stroke = BrushFor("VmStrokeBrush");
            foreach (var card in pairCards) { card.Background = subtle; card.BorderBrush = stroke; }
            button.Background = BrushFor("VmCardBrush");
            button.BorderBrush = stroke;
        });
        ToolTipService.SetToolTip(button, T("Wizard_PickMedia"));
        AutomationProperties.SetName(button, T("Wizard_PickMedia"));
        button.Click += (_, _) => Run(async () =>
        {
            if (await StoragePickers.OpenAsync(".iso", ".vhd", ".vhdx") is { } path) ChooseMedia(path);
        });
        button.DragOver += (_, e) =>
        {
            bool files = e.DataView.Contains(StandardDataFormats.StorageItems);
            e.AcceptedOperation = files ? DataPackageOperation.Copy : DataPackageOperation.None;
            button.BorderBrush = BrushFor(files ? "VmAccentBrush" : "VmStrokeBrush");
        };
        button.DragLeave += (_, _) => button.BorderBrush = BrushFor("VmStrokeBrush");
        button.Drop += async (_, e) => await UiEvent.RunAsync(async () =>
        {
            button.BorderBrush = BrushFor("VmStrokeBrush");
            try
            {
                if (e.DataView.Contains(StandardDataFormats.StorageItems) && await e.DataView.GetStorageItemsAsync() is [Windows.Storage.StorageFile file])
                    ChooseMedia(file.Path);
                else Warn(T("Wizard_InvalidMedia"));
            }
            catch { Warn(T("Wizard_InvalidMedia")); }
        }, Warn);
        return button;
    }

    private void ChooseMedia(string path)
    {
        if (step != 1 || !File.Exists(path) || Path.GetExtension(path).ToLowerInvariant() is not (".iso" or ".vhd" or ".vhdx"))
        { Warn(T("Wizard_InvalidMedia")); return; }
        MoveToConfiguration(path);
    }

    private void MoveToConfiguration(string path)
    {
        var mediaChanged = !string.Equals(mediaPath, path, StringComparison.OrdinalIgnoreCase);
        mediaPath = path;
        if (mediaChanged)
        {
            diskMode.SelectedIndex = 0;
            diffDisk.IsOn = false;
        }
        step = 2;
        notice.Hide();
        ScheduleProbe();
        Render();
    }

    private void CancelProbe()
    {
        probeCancel?.Cancel();
        probeCancel = null;
        probe = null;
    }

    private void ScheduleProbe()
    {
        CancelProbe();
        if (!IsIso || step != 2) { probeTask = Task.CompletedTask; return; }
        var source = new CancellationTokenSource();
        probeCancel = source;
        probeTask = ReadAsync(mediaPath, Generation, source);
    }

    private async Task ReadAsync(string path, int generation, CancellationTokenSource source)
    {
        try
        {
            await Task.Delay(180, source.Token);
            var result = await AppBackend.Current.Lifecycle.ProbeWindowsInstallationMediaAsync(path, generation, source.Token);
            if (ReferenceEquals(source, probeCancel)) { probe = result; RefreshControls(); }
        }
        catch (OperationCanceledException) when (source.IsCancellationRequested) { }
        catch (Exception ex) { AppDiagnostics.Failure("Installation", "MediaProbeFailed", ex, TraceEventType.Warning); }
        finally
        {
            if (ReferenceEquals(source, probeCancel)) probeCancel = null;
            source.Dispose();
        }
    }

    private void SetStep4Visible(bool visible)
    {
        var show = Show(visible);
        stepCrumbs[3].Visibility = show;
        stepSeps[2].Visibility = show;
    }

    private void Render()
    {
        if (!initialized) return;
        bool fourth = step == 4 || (step == 3 && (creating ? CanOfferInstall : ready && receipt != null && allowInstall))
            || (step == 2 && CanOfferInstall);
        SetStep4Visible(fourth);
        headerActions.Children.Clear();
        bool fillStepHeight = step == 1 || step == 3 || (step == 4 && submitted);
        pages.RowDefinitions[1].Height = fillStepHeight
            ? new GridLength(1, GridUnitType.Star)
            : GridLength.Auto;
        pages.VerticalAlignment = fillStepHeight ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        pages.MinHeight = fillStepHeight ? scroll.ActualHeight : 0;
        for (int i = 0; i < 4; i++)
        {
            PaintStep(i, StateOf(i + 1));
            bodies[i].Visibility = Show(step == i + 1);
        }
        bool step1Back = step == 2;
        bool step2Back = step == 3 && !creating && !ready && !partialCreation;
        bool skipped = StateOf(1) == StepState.Skipped;
        stepCrumbs[0].IsHitTestVisible = step1Back || skipped;
        stepCrumbs[0].IsTabStop = step1Back;
        stepCrumbs[1].IsHitTestVisible = stepCrumbs[1].IsTabStop = step2Back;
        ToolTipService.SetToolTip(stepCrumbs[0], skipped ? T("Wizard_Skipped") : step1Back ? T("Wizard_Back") : null);
        AutomationProperties.SetHelpText(stepCrumbs[0], skipped ? T("Wizard_Skipped") : "");
        ToolTipService.SetToolTip(stepCrumbs[1], step2Back ? T("Wizard_EditConfig") : null);

        if (step is 1 or 2 || step2Back || (step == 3 && creating && (creationCancel != null || snapProgress)))
        {
            bool stopping = creationCancel?.IsCancellationRequested == true;
            var cancelButton = ActionButton(stopping ? "VmState_Stopping" : "Common_Cancel", RequestCancel);
            cancelButton.IsEnabled = !stopping;
            if (creating && !stopping && creationCancel != null)
                cancelButton.Loaded += (_, _) =>
                {
                    if (cancelButton.IsLoaded && cancelButton.IsEnabled && creating &&
                        creationCancel is { IsCancellationRequested: false } && Visibility == Visibility.Visible)
                        cancelButton.Focus(FocusState.Programmatic);
                };
        }
        if (step == 1) ActionButton("Wizard_Skip", () => MoveToConfiguration(""), true);
        if (step == 2)
        {
            RefreshControls();
            configurationNext = ActionButton("Wizard_Next", () => Run(CreateAsync), true);
            configurationNext.IsEnabled = !loadingOptions && invalidAmounts.Count == 0;
            if (invalidAmounts.Count > 0) Warn(T("Slider_InvalidInteger"));
        }
        if (step == 3)
        {
            var state = StateOf(3);
            string title = ready
                ? L10n.Format("Wizard_CreatedName", creationName)
                : creating
                    ? (creationMessage.Length > 0 ? creationMessage : T("Wizard_StagePreparing"))
                    : T("Wizard_CreateFailedTitle");
            bool showReason = state == StepState.Error && !partialCreation && !string.IsNullOrWhiteSpace(createError);
            string detail = state != StepState.Error ? ""
                : showReason ? createError
                : partialCreation ? T("Wizard_CreatePartialHint")
                : T("Wizard_CreateRetryHint");
            bodies[2].Content = Preview(step3Preview, title, detail, state,
                state == StepState.Busy ? progressPercent : 100, showReason);
            if (state == StepState.Error && partialCreation)
            {
                string errorText = !string.IsNullOrWhiteSpace(createError)
                    ? $"{createError} {T("Wizard_CheckPartial")}"
                    : T("Wizard_CreateFailedTitle");
                notice.Show(errorText, InfoBarSeverity.Error);
            }
            else
            {
                notice.Hide();
            }
            if (ready)
            {
                ActionButton("Wizard_Done", () => Closed?.Invoke(), !fourth);
                if (fourth) ActionButton("Wizard_Next", ConfigureInstall, true);
            }
            else if (!creating)
            {
                void ReturnToConfig() { notice.Hide(); step = 2; ScheduleProbe(); Render(); }
                if (partialCreation)
                    ActionButton("Wizard_Done", () => Closed?.Invoke());
                else
                    ActionButton("Wizard_Retry", () => { ReturnToConfig(); Run(CreateAsync); }, true);
            }
        }
        if (step == 4) RenderInstall();
    }

    private Button ActionButton(string key, Action click, bool accent = false, StackPanel? target = null)
    {
        var button = ButtonFor(key, click);
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.MinHeight = button.Height = 30;
        button.FontSize = 13;
        button.Padding = new Thickness(12, 0, 12, 0);
        button.CornerRadius = new CornerRadius(5);
        (target ?? headerActions).Children.Add(button);
        return button;
    }

    private void Run(Func<Task> work) => _ = UiEvent.RunAsync(work, Warn);

    private void Warn(string message)
    {
        showingOptionsWarning = false;
        notice.Show(message, InfoBarSeverity.Warning);
    }
    private static string T(string key) => L10n.Get(key);
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    private void ApplyTheme()
    {
        foreach (var apply in refreshTheme) apply();
        Render();
    }

    private Brush BrushFor(string key) =>
        key is "VmAccentBrush" or "AccentFillColorDefaultBrush" or "TextOnAccentFillColorPrimaryBrush" or "VmHeaderCheckedBrush" or "VmHeaderForegroundBrush"
            && Application.Current.Resources.TryGetValue(key, out var live) && live is Brush liveBrush
            ? liveBrush
            : ThemeHelper.ThemeBrush(this, key);
    private static TextBlock Label(string text, double size = 13) => new() { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private Border Card(UIElement child, int padding = 12, bool trackTheme = true)
    {
        var border = new Border
        {
            Child = child, Padding = new Thickness(padding), CornerRadius = new CornerRadius(8),
            Background = BrushFor("VmCardBrush"), BorderBrush = BrushFor("VmStrokeBrush"), BorderThickness = new Thickness(1)
        };
        if (trackTheme) refreshTheme.Add(() => { border.Background = BrushFor("VmCardBrush"); border.BorderBrush = BrushFor("VmStrokeBrush"); });
        return border;
    }
    private static Button ButtonFor(string key, Action action)
    {
        var button = new Button { Content = T(key) };
        button.Click += (_, _) => action();
        return button;
    }
    private static Grid Columns(FrameworkElement left, FrameworkElement right)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.Children.Add(left); Grid.SetColumn(right, 1); grid.Children.Add(right);
        return grid;
    }
    private static Grid Tiles(params FrameworkElement[] tiles)
    {
        var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (int i = 0; i < 2; i++) grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        for (int i = 0; i < tiles.Length; i++)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new() { Height = GridLength.Auto });
            Grid.SetColumn(tiles[i], i % 2); Grid.SetRow(tiles[i], i / 2); grid.Children.Add(tiles[i]);
        }
        return grid;
    }
}
