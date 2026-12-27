using ExHyperV.App.Backend;
using System.Runtime.InteropServices.WindowsRuntime;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.System;
using Windows.UI.Core;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

/// <summary>虚拟机快照拓扑画布、右键菜单操作与全屏切换。</summary>
public sealed partial class VmCheckpointSettingsView : UserControl
{
    private const double CardWidth = 176;
    private const double CardHeight = 118;
    private const double PitchX = 212;
    private const double PitchY = 136;
    private const double MinZoom = 0.45;
    private const double MaxZoom = 1.85;

    private sealed record PendingWrite(string Detail, BackendErrorKind Kind, CheckpointNode? Mount);
    private static readonly Dictionary<Guid, PendingWrite> PendingWrites = new();
    private static WriteableBitmap? sharedDarkBrandMatte;
    private static WriteableBitmap? sharedLightBrandMatte;

    private readonly Guid vmId;
    private readonly Grid layout = new();
    private readonly Grid viewport = new() { Background = new SolidColorBrush(Colors.Transparent) };
    private readonly RectangleGeometry viewportClip = new();
    private readonly Canvas canvas = new() { Background = new SolidColorBrush(Colors.Transparent), RenderTransformOrigin = new Point(0, 0) };
    private readonly CompositeTransform viewportTransform = new();
    private readonly ContentControl interactiveHost = new() { IsEnabled = false, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel bottomControls = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(0, 0, 12, 12)
    };
    private readonly Border enabledToggleHost = new()
    {
        Visibility = Visibility.Collapsed,
        Background = new SolidColorBrush(Colors.Transparent),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly ToggleSwitch enabledToggle = new()
    {
        OnContent = "",
        OffContent = "",
        MinWidth = 0,
        Padding = new Thickness(0),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Border pendingBanner = new()
    {
        Visibility = Visibility.Collapsed,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Top,
        Margin = new Thickness(16, 16, 16, 0),
        MaxWidth = 560,
        CornerRadius = new CornerRadius(8),
        Padding = new Thickness(16, 12, 16, 12)
    };
    private readonly StackPanel pendingContent = new() { Spacing = 8 };
    private readonly Button fullscreenButton = new()
    {
        Width = 34,
        Height = 34,
        Padding = new Thickness(0),
        CornerRadius = new CornerRadius(4),
        VerticalAlignment = VerticalAlignment.Center
    };
    private readonly FontIcon fullscreenIcon = new()
    {
        FontFamily = AppFonts.SegoeFluent,
        Glyph = "\uE740",
        FontSize = 15
    };

    private IDashboardFeedbackHost? feedbackHost;
    private FloatingNoticeBanner? standaloneNotice;
    private Button? retryButton;
    private readonly Dictionary<string, Point> positions = [];
    private readonly Dictionary<string, (Border Card, Button Host, Border ArtLayer, Image ArtImage, Border? CurrentBadge, bool IsCurrent, bool IsHistoricalDiskMounted)> cardVisuals = [];
    private List<CheckpointNode> nodes = [];
    private CheckpointNode? selected;
    private Task operation = Task.CompletedTask;
    private Task silentOperation = Task.CompletedTask;
    private Task? stopping;
    private CancellationTokenSource readCts = new();
    private readonly List<string> stopFailures = [];
    private ContentDialog? dialog;
    private Border? renameEditor;
    private bool started, stopped, busy, mutating, checkpointsEnabled, syncingEnabledToggle, dragging, pinching, suppressCardClick, stateAvailable, isFullscreen, hasUserTransform, isContextMenuOpen;
    private VmState powerState = VmState.Unknown;
    private bool powerStateKnown;

    private bool CanToggleCheckpointsInState => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running;
    private bool CanCreateSnapshotInState => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running;
    private bool CanApplySnapshotInState => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running or VmState.Saved or VmState.Suspended;
    private bool CanMutateSnapshotInState => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running or VmState.Saved or VmState.Suspended;
    private bool CanCleanupMountInState => powerStateKnown && powerState is VmState.PoweredOff or VmState.Running;
    private string StateBlockedTooltip => powerStateKnown ? L10n.Get("Cp_StateRequired") : L10n.Get("VmList_StateUnavailable");
    private double zoom = 1.0;
    private uint? panPointerId;
    private Point? pointerPosition;
    private readonly Dictionary<uint, Point> activeTouchPointers = [];
    private double lastPinchDistance;
    private Point lastPinchCenter;

    internal event Action<bool>? BusyChanged;
    internal event Action<bool>? FullscreenChanged;
    public event EventHandler? Changed;

    public VmCheckpointSettingsView(Guid vmId)
    {
        this.vmId = vmId;

        canvas.RenderTransform = viewportTransform;
        viewport.Clip = viewportClip;
        viewport.Children.Add(canvas);
        viewport.SizeChanged += (_, args) =>
        {
            viewportClip.Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height);
            if (stateAvailable && !hasUserTransform) CenterView();
        };
        viewport.ManipulationMode = ManipulationModes.None;
        viewport.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PanPressed), handledEventsToo: true);
        viewport.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(PanMoved), handledEventsToo: true);
        viewport.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(PanReleased), handledEventsToo: true);
        viewport.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler(PanCanceled), handledEventsToo: true);
        viewport.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(PanCaptureLost), handledEventsToo: true);
        viewport.PointerWheelChanged += ViewportWheelChanged;

        interactiveHost.Content = viewport;
        layout.Children.Add(interactiveHost);

        InitializeEnabledToggle();

        pendingBanner.Background = Brush("CardBackgroundFillColorDefaultBrush");
        pendingBanner.BorderBrush = Brush("CardStrokeColorDefaultBrush");
        pendingBanner.BorderThickness = new Thickness(1);
        pendingBanner.Child = pendingContent;
        layout.Children.Add(pendingBanner);

        fullscreenButton.Content = fullscreenIcon;
        UpdateFullscreenButtonVisual();
        fullscreenButton.Click += (_, _) => SetFullscreen(!isFullscreen);
        enabledToggleHost.Child = enabledToggle;
        bottomControls.Children.Add(enabledToggleHost);
        bottomControls.Children.Add(fullscreenButton);
        layout.Children.Add(bottomControls);

        Content = layout;
        ProtectedCursor = ContextMenuHelper.CreateArrowCursor();
        PreviewKeyDown += OnPreviewKeyDown;
        ActualThemeChanged += (_, _) => RefreshCardThemes();
        Loaded += (_, _) => { if (!started) { started = true; operation = RunAsync(() => LoadAsync()); } };
        Unloaded += (_, _) => ResetPointerState();
    }

    internal void BindFeedbackHost(IDashboardFeedbackHost host) => feedbackHost = host;

    internal void UpdatePowerState(VmState value)
    {
        bool changed = !powerStateKnown || powerState != value;
        powerState = value;
        powerStateKnown = true;
        if (!changed || stopped || !stateAvailable) return;
        RefreshOverlays();
    }

    public Task StopAsync()
    {
        if (stopping is { IsCompleted: false }) return stopping;
        if (stopped) return Task.CompletedTask;
        return stopping = StopCoreAsync();
    }

    private void InitializeEnabledToggle()
    {
        ToolTipService.SetToolTip(enabledToggle, L10n.Get("Dash_Tab_Checkpoints"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(enabledToggle, L10n.Get("Dash_Tab_Checkpoints"));
        enabledToggle.Toggled += (_, _) =>
        {
            if (syncingEnabledToggle || busy || stopped || !stateAvailable) return;
            bool target = enabledToggle.IsOn;
            if (target == checkpointsEnabled) return;
            if (!CanToggleCheckpointsInState || PendingWrites.ContainsKey(vmId))
            {
                SyncEnabledToggleState();
                return;
            }
            operation = RunAsync(() => MutateAsync(() => AppBackend.Current.Settings.SetCheckpointsEnabledAsync(vmId, target), selected?.Id));
        };
    }

    private async Task StopCoreAsync()
    {
        stopFailures.Clear();
        stopped = true;
        isContextMenuOpen = false;
        readCts.Cancel();
        ResetPointerState();
        SetFullscreen(false);
        CloseRenameEditor();
        dialog?.Hide();
        await operation;
        await UiEvent.WaitBoundedAsync(silentOperation, UiEvent.ShutdownDrainTimeout, "Checkpoints.SilentOperation");
        if (stopFailures.Count == 0) return;

        string failure = string.Join(Environment.NewLine, stopFailures);
        stopFailures.Clear();
        stopped = false;
        readCts.Dispose();
        readCts = new CancellationTokenSource();
        IsEnabled = true;
        if (stateAvailable) { DrawTree(); RefreshOverlays(); }
        ShowError(failure + L10n.Get("SettingsView_PageRetained"));
        throw new InvalidOperationException(failure);
    }

    private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key == VirtualKey.Escape && isFullscreen && dialog == null && renameEditor == null)
        {
            SetFullscreen(false);
            args.Handled = true;
        }
    }

    internal void SetFullscreen(bool value)
    {
        if (isFullscreen == value) return;
        isFullscreen = value;
        UpdateFullscreenButtonVisual();
        FullscreenChanged?.Invoke(value);
    }

    private void UpdateFullscreenButtonVisual()
    {
        fullscreenIcon.Glyph = isFullscreen ? "\uE73F" : "\uE740";
        string tip = L10n.Get(isFullscreen ? "Cp_FullscreenExit" : "Cp_FullscreenEnter");
        ToolTipService.SetToolTip(fullscreenButton, tip);
        AutomationProperties.SetName(fullscreenButton, tip);
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (busy || stopped) return;
        ResetPointerState();
        busy = true;
        IsEnabled = false;
        BusyChanged?.Invoke(true);
        if (retryButton != null) layout.Children.Remove(retryButton);
        retryButton = null;
        standaloneNotice?.Hide();
        feedbackHost?.ClearSettingsNotice();
        try { await action(); }
        catch (OperationCanceledException) when (stopped || readCts.IsCancellationRequested)
        {
            // Leaving the page cancels pending reads cleanly without blocking navigation.
        }
        catch (Exception ex)
        {
            if (stopped && !mutating) return;
            ExHyperV.App.Diagnostics.AppDiagnostics.Failure(nameof(VmCheckpointSettingsView), "OperationFailed", ex);
            ShowError(CoreMessageResolver.PresentException(ex));
        }
        finally
        {
            busy = false;
            IsEnabled = !stopped;
            SyncEnabledToggleState();
            interactiveHost.IsEnabled = stateAvailable && checkpointsEnabled && !stopped;
            BusyChanged?.Invoke(false);
        }
    }

    private async Task LoadAsync(string? selectedId = null)
    {
        stateAvailable = false;
        interactiveHost.IsEnabled = false;
        var token = readCts.Token;
        var configTask = AppBackend.Current.Settings.ReadConfigurationStateAsync(vmId).WaitAsync(token);
        var enabledTask = AppBackend.Current.Settings.GetCheckpointsEnabledAsync(vmId).WaitAsync(token);
        var nodesTask = AppBackend.Current.Settings.GetCheckpointNodesAsync(vmId).WaitAsync(token);
        await Task.WhenAll(configTask, enabledTask, nodesTask).WaitAsync(token);
        var config = await configTask;
        var enabled = await enabledTask;
        if (!enabled.Success || !enabled.HasData)
        {
            if (stopped) return;
            throw new BackendOperationException(BackendResult.FromFailure(enabled));
        }
        var response = await nodesTask;
        if (!response.Success || !response.HasData)
        {
            if (stopped) return;
            throw new BackendOperationException(BackendResult.FromFailure(response));
        }
        if (stopped) return;

        powerStateKnown = config.HasData;
        powerState = config.HasData ? config.Data!.State : VmState.Unknown;
        checkpointsEnabled = enabled.Data;
        nodes = NormalizeCheckpointNodes(response.Data!);

        selected = nodes.FirstOrDefault(node => node.Id == selectedId)
            ?? nodes.FirstOrDefault(node => node.NodeType == CheckpointNodeType.Current)
            ?? nodes.FirstOrDefault();

        stateAvailable = true;
        DrawTree();
        RefreshOverlays();
        if (!hasUserTransform) DispatcherQueue.TryEnqueue(CenterView);
    }

    private bool CanSilentRevalidateCheckpoint =>
        !stopped && started && stateAvailable && !busy && !mutating && !dragging && !pinching &&
        renameEditor == null && dialog == null && !isContextMenuOpen && !PendingWrites.ContainsKey(vmId);

    internal void TrySilentRevalidate()
    {
        if (!CanSilentRevalidateCheckpoint || !silentOperation.IsCompleted) return;
        silentOperation = SilentRevalidateAsync();
    }

    private async Task SilentRevalidateAsync()
    {
        try
        {
            var token = readCts.Token;
            var configTask = AppBackend.Current.Settings.ReadConfigurationStateAsync(vmId).WaitAsync(token);
            var enabledTask = AppBackend.Current.Settings.GetCheckpointsEnabledAsync(vmId).WaitAsync(token);
            var nodesTask = AppBackend.Current.Settings.GetCheckpointNodesAsync(vmId).WaitAsync(token);
            await Task.WhenAll(configTask, enabledTask, nodesTask).WaitAsync(token);
            if (!CanSilentRevalidateCheckpoint) return;

            var config = await configTask;
            var enabled = await enabledTask;
            var response = await nodesTask;
            if (!enabled.Success || !enabled.HasData || !response.Success || !response.HasData) return;

            bool nextPowerKnown = config.HasData;
            VmState nextPower = config.HasData ? config.Data!.State : VmState.Unknown;
            bool nextEnabled = enabled.Data;
            var nextNodes = NormalizeCheckpointNodes(response.Data!);
            if (powerStateKnown == nextPowerKnown && powerState == nextPower &&
                checkpointsEnabled == nextEnabled && AreCheckpointNodesEqual(nodes, nextNodes))
                return;

            string? preferredSelectedId = selected?.Id;
            powerStateKnown = nextPowerKnown;
            powerState = nextPower;
            checkpointsEnabled = nextEnabled;
            nodes = nextNodes;
            selected = nodes.FirstOrDefault(node => node.Id == preferredSelectedId)
                ?? nodes.FirstOrDefault(node => node.NodeType == CheckpointNodeType.Current)
                ?? nodes.FirstOrDefault();

            SyncEnabledToggleState();
            interactiveHost.IsEnabled = stateAvailable && checkpointsEnabled && !stopped;
            DrawTree();
            RefreshOverlays();
        }
        catch (OperationCanceledException) when (stopped || readCts.IsCancellationRequested) { }
        catch (Exception ex)
        {
            ExHyperV.App.Diagnostics.AppDiagnostics.Failure(nameof(VmCheckpointSettingsView), "SilentRevalidateFailed", ex);
        }
    }

    internal static List<CheckpointNode> NormalizeCheckpointNodes(List<CheckpointNode> rawNodes)
    {
        var list = rawNodes;
        var origin = list.FirstOrDefault(node => node.NodeType == CheckpointNodeType.Origin);
        if (origin == null) return list;

        bool hasSnapshot = list.Any(node => node.NodeType == CheckpointNodeType.Snapshot);
        if (!hasSnapshot)
        {
            var current = list.FirstOrDefault(node => node.NodeType == CheckpointNodeType.Current);
            if (current != null)
                current.CreatedDate = origin.CreatedDate;
        }

        foreach (var node in list)
        {
            if (string.Equals(node.ParentId, origin.Id, StringComparison.OrdinalIgnoreCase))
                node.ParentId = null;
        }

        list.Remove(origin);
        return list;
    }

    private static bool AreCheckpointNodesEqual(IReadOnlyList<CheckpointNode> left, IReadOnlyList<CheckpointNode> right)
    {
        if (left.Count != right.Count) return false;
        for (int i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (!string.Equals(a.Id, b.Id, StringComparison.Ordinal) ||
                !string.Equals(a.ParentId, b.ParentId, StringComparison.Ordinal) ||
                !string.Equals(a.Name, b.Name, StringComparison.Ordinal) ||
                a.NodeType != b.NodeType ||
                a.CreatedDate != b.CreatedDate ||
                a.IsHistoricalDiskMounted != b.IsHistoricalDiskMounted)
                return false;
        }
        return true;
    }

    private async Task MutateAsync(Func<Task<BackendResult>> mutation, string? selectedId = null, int settleMilliseconds = 0, CheckpointNode? mount = null)
    {
        if (PendingWrites.ContainsKey(vmId) || stopped) return;
        BackendResult result;
        mutating = true;
        try
        {
            result = await mutation();
            if (result.ErrorKind is BackendErrorKind.OutcomeUnknown or BackendErrorKind.CleanupRequired)
            {
                var detail = string.Join(Environment.NewLine, new[]
                {
                    L10n.Get("Cp_Unresolved"),
                    CoreMessageResolver.ResolveError(result),
                    string.Join(Environment.NewLine, result.Steps.Select(step => $"{step.Name} ({step.State}) {step.ResourceId}"))
                }.Where(line => !string.IsNullOrWhiteSpace(line)));
                PendingWrites[vmId] = new(detail, result.ErrorKind, mount);
            }

            Changed?.Invoke(this, EventArgs.Empty);
            if (!result.Success)
            {
                if (!stopped) { DrawTree(); RefreshOverlays(); }
                ShowError(CoreMessageResolver.PresentError(result));
                return;
            }
        }
        catch
        {
            if (!stopped && stateAvailable)
            {
                DrawTree();
                RefreshOverlays();
            }
            throw;
        }
        finally
        {
            mutating = false;
        }
        if (settleMilliseconds > 0) await Task.Delay(settleMilliseconds);
        if (!stopped) await LoadAsync(selectedId);
    }

    private void RefreshOverlays()
    {
        if (PendingWrites.TryGetValue(vmId, out var pending))
        {
            enabledToggleHost.Visibility = Visibility.Collapsed;
            interactiveHost.Opacity = 1.0;
            pendingContent.Children.Clear();
            pendingContent.Children.Add(new TextBlock { Text = CoreMessageResolver.CleanDisplayText(pending.Detail), TextWrapping = TextWrapping.Wrap, FontSize = 12.5 });
            var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            if (pending is { Kind: BackendErrorKind.CleanupRequired, Mount: { IsHistoricalDiskMounted: true } mount })
            {
                bool canCleanup = CanCleanupMountInState;
                var cleanup = new Button { Content = L10n.Get("Cp_CleanupMount"), IsEnabled = canCleanup };
                cleanup.Click += (_, _) => operation = RunAsync(() => RetryMountCleanupAsync(pending, mount));
                if (!canCleanup)
                {
                    var cleanupHost = new Border { Background = new SolidColorBrush(Colors.Transparent), Child = cleanup };
                    ToolTipService.SetToolTip(cleanupHost, StateBlockedTooltip);
                    btnRow.Children.Add(cleanupHost);
                }
                else
                {
                    btnRow.Children.Add(cleanup);
                }
            }
            var recheck = new Button { Content = L10n.Get("Cp_Recheck") };
            recheck.Click += (_, _) => operation = RunAsync(() => VerifyPendingAsync(pending));
            btnRow.Children.Add(recheck);
            pendingContent.Children.Add(btnRow);
            pendingBanner.Visibility = Visibility.Visible;
            return;
        }

        pendingBanner.Visibility = Visibility.Collapsed;
        SyncEnabledToggleState();
        interactiveHost.Opacity = stateAvailable && !checkpointsEnabled ? 0.42 : 1.0;
        interactiveHost.IsEnabled = stateAvailable && checkpointsEnabled && !busy && !stopped;
    }

    private void SyncEnabledToggleState()
    {
        bool hasPending = PendingWrites.ContainsKey(vmId);
        bool visible = stateAvailable && !hasPending;
        bool canToggle = visible && !busy && !stopped && CanToggleCheckpointsInState;
        syncingEnabledToggle = true;
        try
        {
            enabledToggle.IsOn = checkpointsEnabled;
            enabledToggle.IsEnabled = canToggle;
            enabledToggleHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (canToggle)
            {
                ToolTipService.SetToolTip(enabledToggle, L10n.Get("Dash_Tab_Checkpoints"));
                ToolTipService.SetToolTip(enabledToggleHost, null);
            }
            else
            {
                ToolTipService.SetToolTip(enabledToggle, null);
                ToolTipService.SetToolTip(enabledToggleHost, visible && !CanToggleCheckpointsInState ? StateBlockedTooltip : null);
            }
        }
        finally
        {
            syncingEnabledToggle = false;
        }
    }

    private async Task RetryMountCleanupAsync(PendingWrite pending, CheckpointNode mount)
    {
        if (PendingWrites.GetValueOrDefault(vmId) != pending) return;
        var result = await AppBackend.Current.Settings.DismountHistoricalDiskAsync(vmId, mount);
        if (!result.Success)
        {
            PendingWrites[vmId] = pending with
            {
                Kind = result.ErrorKind,
                Detail = L10n.Get("Cp_Unresolved") + "\n" + CoreMessageResolver.ResolveError(result)
            };
            if (!stopped) RefreshOverlays();
            return;
        }
        PendingWrites.Remove(vmId);
        Changed?.Invoke(this, EventArgs.Empty);
        if (!stopped) await LoadAsync(mount.Id);
    }

    private async Task VerifyPendingAsync(PendingWrite pending)
    {
        if (!await ConfirmAsync(L10n.Get("Cp_Recheck"), pending.Detail, L10n.Get("Cp_Verified"))) return;
        await LoadAsync(selected?.Id);
        if (stopped || !stateAvailable || PendingWrites.GetValueOrDefault(vmId) != pending) return;
        PendingWrites.Remove(vmId);
        RefreshOverlays();
        DrawTree();
    }

    private async Task<bool> ConfirmAsync(string title, string message, string accept)
    {
        if (stopped || XamlRoot == null) return false;
        dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            PrimaryButtonText = accept,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            Content = new ScrollViewer
            {
                MaxHeight = 320,
                Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
            },
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None
        };
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary && !stopped; }
        finally { dialog = null; }
    }

    private static List<CheckpointNode> Descendants(IEnumerable<CheckpointNode> tree, string root)
    {
        var children = tree.Where(n => n.ParentId != null).ToLookup(n => n.ParentId!);
        var visited = new HashSet<string> { root };
        var queue = new Queue<string>();
        queue.Enqueue(root);
        var result = new List<CheckpointNode>();
        while (queue.TryDequeue(out var parent))
            foreach (var child in children[parent])
                if (visited.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                    if (!child.IsLogicalNode) result.Add(child);
                }
        return result;
    }

    private async Task ConfirmHistoricalChangeAsync(CheckpointNode node, string action)
    {
        if (PendingWrites.ContainsKey(vmId)) return;
        await LoadAsync(node.Id);
        if (stopped || selected?.Id != node.Id || PendingWrites.ContainsKey(vmId)) return;
        node = selected;
        if (action == "Cp_Restore" ? !CanApplySnapshotInState : !CanMutateSnapshotInState)
        {
            ShowError(StateBlockedTooltip, severity: InfoBarSeverity.Warning);
            return;
        }
        if (action == "Cp_Merge" && !AppBackend.Current.Settings.CanMergeHistoricalNode(node, nodes)) return;
        if (action == "Cp_Delete" && !AppBackend.Current.Settings.CanMutateHistoricalNode(node, nodes)) return;

        var affected = Descendants(nodes, node.Id);
        if (action == "Cp_Delete")
        {
            var names = string.Join(L10n.Get("Common_ListSeparator"), affected.Take(4).Select(n => L10n.Format("Cp_QuotedName", n.Name)));
            if (affected.Count > 4) names += "…";
            string body = affected.Count > 0
                ? L10n.Format("Cp_DeleteBranchBody", node.Name, affected.Count, names)
                : L10n.Format("Cp_DeleteLeafBody", node.Name);
            if (!await ConfirmAsync(L10n.Get(action), body, L10n.Get("Cp_MenuDelete"))) return;
        }
        else if (action == "Cp_Merge")
        {
            var parent = nodes.FirstOrDefault(n =>
                n.NodeType == CheckpointNodeType.Snapshot &&
                string.Equals(n.Id, node.ParentId, StringComparison.OrdinalIgnoreCase));
            if (parent == null) return;
            string body = affected.Count > 0
                ? L10n.Format("Cp_MergeBranchConfirmBody", node.Name, parent.Name)
                : L10n.Format("Cp_MergeConfirmBody", node.Name, parent.Name);
            if (!await ConfirmAsync(L10n.Get(action), body, L10n.Get("Cp_MenuMerge"))) return;
        }
        else if (action == "Cp_Restore")
        {
            string body = L10n.Format("Cp_RestoreConfirmBody", SnapshotLabel(node));
            if (!await ConfirmAsync(L10n.Get(action), body, L10n.Get("Cp_MenuApply"))) return;
        }

        if (action is "Cp_Delete" or "Cp_Merge")
        {
            await LoadAsync(node.Id);
            if (stopped) return;
            if (selected?.Id != node.Id || !affected.Select(n => n.Id).ToHashSet().SetEquals(Descendants(nodes, node.Id).Select(n => n.Id)))
            {
                ShowError(L10n.Get("Cp_Changed"), severity: InfoBarSeverity.Warning);
                return;
            }
            node = selected;
            if (action == "Cp_Merge" && !AppBackend.Current.Settings.CanMergeHistoricalNode(node, nodes))
            {
                ShowError(L10n.Get("Cp_Changed"), severity: InfoBarSeverity.Warning);
                return;
            }
        }

        string? nextSelectedId = action == "Cp_Merge" ? node.Id : null;
        await MutateAsync(() => action switch
        {
            "Cp_Delete" => AppBackend.Current.Settings.DeleteSnapshotAsync(vmId, node),
            "Cp_Merge" => AppBackend.Current.Settings.MergeSnapshotAsync(vmId, node),
            _ => AppBackend.Current.Settings.ApplySnapshotAsync(node, vmId, nodes)
        }, nextSelectedId);
    }

    private void ShowRenameEditor(CheckpointNode node)
    {
        if (busy || stopped || PendingWrites.ContainsKey(vmId) || !CanMutateSnapshotInState || !cardVisuals.TryGetValue(node.Id, out var card)) return;
        var input = new TextBox { Text = node.Name, Width = 168 };
        AutomationProperties.SetName(input, L10n.Get("Cp_RenameLabel"));
        var save = new Button
        {
            Content = L10n.Get("Cp_SaveAction"),
            Style = (Style)Application.Current.Resources["AccentButtonStyle"]
        };
        var cancel = new Button { Content = L10n.Get("Common_Cancel") };
        CloseRenameEditor();
        var editor = renameEditor = new Border
        {
            Padding = new Thickness(6), CornerRadius = new CornerRadius(4),
            Background = Brush("LayerFillColorDefaultBrush"),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { input, save, cancel } }
        };
        void Commit()
        {
            string name = input.Text.Trim();
            if (name.Length == 0) return;
            CloseRenameEditor();
            if (!stopped && !busy && !PendingWrites.ContainsKey(vmId) && name != node.Name)
                operation = RunAsync(() => MutateAsync(() => AppBackend.Current.Settings.RenameSnapshotAsync(vmId, node, name), node.Id));
        }
        save.Click += (_, _) => Commit();
        cancel.Click += (_, _) => CloseRenameEditor();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == VirtualKey.Enter) { e.Handled = true; Commit(); }
            else if (e.Key == VirtualKey.Escape) { e.Handled = true; CloseRenameEditor(); }
        };
        Canvas.SetLeft(editor, Canvas.GetLeft(card.Host));
        Canvas.SetTop(editor, Canvas.GetTop(card.Host) + CardHeight + 4);
        Canvas.SetZIndex(editor, 200);
        canvas.Children.Add(editor);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (renameEditor == editor) { input.Focus(FocusState.Programmatic); input.SelectAll(); }
        });
    }

    private void CloseRenameEditor()
    {
        if (renameEditor == null) return;
        canvas.Children.Remove(renameEditor);
        renameEditor = null;
    }

    private void DrawTree()
    {
        CloseRenameEditor();
        canvas.Children.Clear();
        positions.Clear();
        cardVisuals.Clear();

        if (nodes.Count == 0) return;

        var byId = nodes.ToDictionary(n => n.Id, n => n, StringComparer.OrdinalIgnoreCase);
        var children = nodes.Where(n => !string.IsNullOrEmpty(n.ParentId) && byId.ContainsKey(n.ParentId))
            .GroupBy(n => n.ParentId!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.CreatedDate).ToList(), StringComparer.OrdinalIgnoreCase);
        var roots = nodes.Where(n => string.IsNullOrEmpty(n.ParentId) || !byId.ContainsKey(n.ParentId))
            .OrderBy(n => n.CreatedDate)
            .ToList();
        if (roots.Count == 0) throw new InvalidOperationException(L10n.Get("Cp_CyclicTree"));

        var currentNode = nodes.FirstOrDefault(n => n.NodeType == CheckpointNodeType.Current);
        var activeChainIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var cursor = currentNode;
        for (int guard = 0; cursor != null && guard < 256; guard++)
        {
            if (!activeChainIds.Add(cursor.Id)) break;
            cursor = cursor.ParentId != null && byId.TryGetValue(cursor.ParentId, out var p) ? p : null;
        }

        var leaves = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int Count(CheckpointNode node)
        {
            if (!visiting.Add(node.Id)) throw new InvalidOperationException(L10n.Get("Cp_CyclicTree"));
            if (leaves.TryGetValue(node.Id, out var cached))
            {
                visiting.Remove(node.Id);
                return cached;
            }
            var count = children.TryGetValue(node.Id, out var list) && list.Count > 0 ? list.Sum(Count) : 1;
            visiting.Remove(node.Id);
            return leaves[node.Id] = count;
        }
        int total = 0;
        foreach (var r in roots) total += Count(r);
        if (leaves.Count < nodes.Count)
        {
            foreach (var n in nodes)
            {
                if (!leaves.ContainsKey(n.Id))
                {
                    total += Count(n);
                    roots.Add(n);
                }
            }
        }
        int Depth(CheckpointNode node) => children.TryGetValue(node.Id, out var list) && list.Count > 0 ? 1 + list.Max(Depth) : 0;
        int maxDepth = roots.Max(Depth);

        double spanY = Math.Max(1, total) * PitchY;
        canvas.Width = Math.Max(1200, maxDepth * PitchX + 360);
        canvas.Height = Math.Max(680, spanY + 240);

        double startX = 140;
        double topY = (canvas.Height - spanY) / 2;
        double rootOffset = topY;
        foreach (var r in roots)
        {
            double sector = leaves[r.Id] * spanY / Math.Max(1, total);
            Draw(r, startX, rootOffset, rootOffset + sector);
            rootOffset += sector;
        }

        if (positions.TryGetValue(CheckpointNode.CurrentId, out var currentPos))
            foreach (var node in nodes.Where(n => n.IsHistoricalDiskMounted))
                if (positions.TryGetValue(node.Id, out var point)) AddBezierEdge(point, currentPos, isActive: false, isHistoricalDiskMounted: true);

        void Draw(CheckpointNode node, double x, double start, double end)
        {
            var point = new Point(x, (start + end) / 2);
            positions[node.Id] = point;
            AddNodeCard(node, point);
            if (!children.TryGetValue(node.Id, out var list)) return;
            var offset = start;
            foreach (var child in list)
            {
                var sector = leaves[child.Id] * (end - start) / leaves[node.Id];
                var childPoint = new Point(x + PitchX, offset + sector / 2);
                bool activeEdge = activeChainIds.Contains(node.Id) && activeChainIds.Contains(child.Id);
                AddBezierEdge(point, childPoint, isActive: activeEdge, isHistoricalDiskMounted: false);
                Draw(child, childPoint.X, offset, offset + sector);
                offset += sector;
            }
        }
    }

    private static string SnapshotLabel(CheckpointNode node) => $"{node.Name} ({node.CreatedDate:yyyy-MM-dd HH:mm:ss})";

    private void AddNodeCard(CheckpointNode node, Point point)
    {
        bool isSelected = selected?.Id == node.Id;
        bool isCurrent = node.NodeType == CheckpointNodeType.Current;
        bool isLight = ActualTheme == ElementTheme.Light;

        var cardGrid = new Grid();
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(64) });
        cardGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var artLayer = new Border
        {
            CornerRadius = new CornerRadius(7, 7, 0, 0),
            Background = new SolidColorBrush(BrandMatteBaseColor(isLight))
        };
        var artImage = new Image
        {
            Source = GetBrandMatteBitmap(isLight),
            Stretch = Stretch.UniformToFill,
            IsHitTestVisible = false
        };
        var artContent = new Grid();
        artContent.Children.Add(artImage);
        artContent.Children.Add(new Image
        {
            Width = 32,
            Height = 32,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Source = new BitmapImage(new Uri("ms-appx:///Assets/AppIcon.png")) { DecodePixelWidth = 64 }
        });
        Border? currentBadge = null;
        if (isCurrent)
        {
            currentBadge = new Border
            {
                Background = new SolidColorBrush(CurrentBadgeColor(isLight)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                Margin = new Thickness(8, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = L10n.Get("Cp_BadgeCurrent"),
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Colors.White)
                }
            };
            artContent.Children.Add(currentBadge);
        }
        artLayer.Child = artContent;
        cardGrid.Children.Add(artLayer);

        var infoPanel = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        infoPanel.Children.Add(new TextBlock
        {
            Text = node.Name,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("TextFillColorPrimaryBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            TextWrapping = TextWrapping.NoWrap
        });
        infoPanel.Children.Add(new TextBlock
        {
            Text = node.CreatedDate.ToString("MM-dd HH:mm"),
            FontSize = 10.5,
            Foreground = Brush("TextFillColorSecondaryBrush")
        });

        var infoBar = new Border
        {
            CornerRadius = new CornerRadius(0, 0, 7, 7),
            Padding = new Thickness(9, 4, 9, 4),
            Background = Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = infoPanel
        };
        Grid.SetRow(infoBar, 1);
        cardGrid.Children.Add(infoBar);

        var cardBorder = new Border
        {
            Width = CardWidth,
            Height = CardHeight,
            CornerRadius = new CornerRadius(8),
            BorderBrush = ResolveCardBorderBrush(isSelected, isCurrent, node.IsHistoricalDiskMounted),
            BorderThickness = new Thickness(isCurrent || node.IsHistoricalDiskMounted ? 2 : isSelected ? 1.5 : 1),
            Child = cardGrid
        };

        var button = new Button
        {
            Content = cardBorder,
            Width = CardWidth,
            Height = CardHeight,
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch
        };
        string label = node.NodeType == CheckpointNodeType.Snapshot ? SnapshotLabel(node) : node.Name;
        AutomationProperties.SetName(button, label);
        if (node.NodeType == CheckpointNodeType.Snapshot || node.Name.Length > 18) ToolTipService.SetToolTip(button, label);

        button.Click += (_, _) =>
        {
            if (dragging || pinching || suppressCardClick || busy || stopped) return;
            SelectNodeInPlace(node);
        };

        if (isCurrent || AppBackend.Current.Settings.CanOperateHistoricalNode(node))
        {
            button.ContextRequested += (_, args) =>
            {
                if (busy || stopped || !checkpointsEnabled) return;
                args.Handled = true;
                var menu = BuildNodeContextMenu(node);
                if (args.TryGetPosition(button, out var pos))
                    ContextMenuHelper.ShowAtPointer(menu, button, pos);
                else
                    menu.ShowAt(button);
            };
        }

        Canvas.SetLeft(button, point.X - CardWidth / 2);
        Canvas.SetTop(button, point.Y - CardHeight / 2);
        Canvas.SetZIndex(button, isSelected ? 100 : isCurrent ? 80 : 50);
        canvas.Children.Add(button);
        cardVisuals[node.Id] = (cardBorder, button, artLayer, artImage, currentBadge, isCurrent, node.IsHistoricalDiskMounted);
    }

    private void RefreshCardThemes()
    {
        if (stopped || cardVisuals.Count == 0) return;
        bool isLight = ActualTheme == ElementTheme.Light;
        var baseBrush = new SolidColorBrush(BrandMatteBaseColor(isLight));
        var matte = GetBrandMatteBitmap(isLight);
        var badgeBrush = new SolidColorBrush(CurrentBadgeColor(isLight));
        foreach (var entry in cardVisuals)
        {
            bool isSel = selected != null && string.Equals(entry.Key, selected.Id, StringComparison.OrdinalIgnoreCase);
            var (card, _, artLayer, artImage, currentBadge, isCur, isMounted) = entry.Value;
            artLayer.Background = baseBrush;
            artImage.Source = matte;
            if (currentBadge != null) currentBadge.Background = badgeBrush;
            card.BorderBrush = ResolveCardBorderBrush(isSel, isCur, isMounted);
        }
    }

    private void SelectNodeInPlace(CheckpointNode node)
    {
        if (selected?.Id == node.Id) return;
        CloseRenameEditor();
        selected = node;
        foreach (var entry in cardVisuals)
        {
            bool isSel = string.Equals(entry.Key, selected.Id, StringComparison.OrdinalIgnoreCase);
            var (card, host, _, _, _, isCur, isMounted) = entry.Value;
            card.BorderBrush = ResolveCardBorderBrush(isSel, isCur, isMounted);
            card.BorderThickness = new Thickness(isCur || isMounted ? 2 : isSel ? 1.5 : 1);
            Canvas.SetZIndex(host, isSel ? 100 : isCur ? 80 : 50);
        }
    }

    private Brush ResolveCardBorderBrush(bool isSelected, bool isCurrent, bool isHistoricalDiskMounted)
    {
        if (isHistoricalDiskMounted) return new SolidColorBrush(Colors.Gold);
        if (isCurrent) return Brush("VmAccentBrush");
        if (isSelected) return Brush("TextFillColorSecondaryBrush");
        return Brush("CardStrokeColorDefaultBrush");
    }

    private MenuFlyout BuildNodeContextMenu(CheckpointNode node)
    {
        var menu = ContextMenuHelper.CreateMenu();
        menu.Opening += (_, _) =>
        {
            isContextMenuOpen = true;
            if (!busy && !stopped) SelectNodeInPlace(node);
        };
        menu.Closed += (_, _) => isContextMenuOpen = false;

        bool blockedByPending = PendingWrites.ContainsKey(vmId);

        if (node.NodeType == CheckpointNodeType.Current)
        {
            bool canCreate = !blockedByPending && CanCreateSnapshotInState && AppBackend.Current.Settings.CanCreateSnapshot(checkpointsEnabled, nodes);
            var createItem = new MenuFlyoutItem
            {
                Text = L10n.Get("Cp_MenuCreate"),
                Icon = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE710" },
                IsEnabled = canCreate
            };
            if (!blockedByPending && !CanCreateSnapshotInState)
                ToolTipService.SetToolTip(createItem, StateBlockedTooltip);
            createItem.Click += (_, _) =>
            {
                if (!CanCreateSnapshotInState) return;
                operation = RunAsync(() =>
                    MutateAsync(() => AppBackend.Current.Settings.CreateSnapshotAsync(vmId), settleMilliseconds: 1000));
            };
            menu.Items.Add(createItem);
            return menu;
        }

        bool canApply = !blockedByPending && CanApplySnapshotInState;
        bool canRename = !blockedByPending && CanMutateSnapshotInState;
        bool canMutateNode = AppBackend.Current.Settings.CanMutateHistoricalNode(node, nodes);
        bool canMergeNode = AppBackend.Current.Settings.CanMergeHistoricalNode(node, nodes);
        bool canMutate = !blockedByPending && CanMutateSnapshotInState && canMutateNode;
        bool canMerge = !blockedByPending && CanMutateSnapshotInState && canMergeNode;

        var applyItem = new MenuFlyoutItem
        {
            Text = L10n.Get("Cp_MenuApply"),
            Icon = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE81C" },
            IsEnabled = canApply
        };
        if (!blockedByPending && !CanApplySnapshotInState)
            ToolTipService.SetToolTip(applyItem, StateBlockedTooltip);
        applyItem.Click += (_, _) => { selected = node; operation = RunAsync(() => ConfirmHistoricalChangeAsync(node, "Cp_Restore")); };
        menu.Items.Add(applyItem);

        var renameItem = new MenuFlyoutItem
        {
            Text = L10n.Get("Cp_MenuRename"),
            Icon = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE70F" },
            IsEnabled = canRename
        };
        if (!blockedByPending && !CanMutateSnapshotInState)
            ToolTipService.SetToolTip(renameItem, StateBlockedTooltip);
        renameItem.Click += (_, _) => { selected = node; ShowRenameEditor(node); };
        menu.Items.Add(renameItem);

        menu.Items.Add(new MenuFlyoutSeparator());

        var mergeItem = new MenuFlyoutItem
        {
            Text = L10n.Get("Cp_MenuMerge"),
            Icon = CreateMergeMenuIcon(),
            IsEnabled = canMerge
        };
        if (!canMerge)
            ToolTipService.SetToolTip(mergeItem, !blockedByPending && !CanMutateSnapshotInState ? StateBlockedTooltip : L10n.Get("Cp_MergeDisabledTooltip"));
        mergeItem.Click += (_, _) => { selected = node; operation = RunAsync(() => ConfirmHistoricalChangeAsync(node, "Cp_Merge")); };
        menu.Items.Add(mergeItem);

        var deleteItem = new MenuFlyoutItem
        {
            Text = L10n.Get("Cp_MenuDelete"),
            Icon = new FontIcon { FontFamily = AppFonts.SegoeFluent, Glyph = "\uE74D" },
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 224, 83, 73)),
            IsEnabled = canMutate
        };
        if (!blockedByPending && !CanMutateSnapshotInState)
            ToolTipService.SetToolTip(deleteItem, StateBlockedTooltip);
        deleteItem.Click += (_, _) => { selected = node; operation = RunAsync(() => ConfirmHistoricalChangeAsync(node, "Cp_Delete")); };
        menu.Items.Add(deleteItem);

        return menu;
    }

    private static IconElement CreateMergeMenuIcon()
        => (IconElement)((DataTemplate)Application.Current.Resources["CheckpointMergeIcon"]).LoadContent();

    private void AddBezierEdge(Point from, Point to, bool isActive, bool isHistoricalDiskMounted)
    {
        double startX = isHistoricalDiskMounted ? from.X : from.X + CardWidth / 2;
        double startY = from.Y;
        double endX = isHistoricalDiskMounted ? to.X : to.X - CardWidth / 2;
        double endY = to.Y;
        double dx = Math.Max(40, Math.Abs(endX - startX));

        var segment = new BezierSegment
        {
            Point1 = new Point(startX + dx * 0.5, startY),
            Point2 = new Point(endX - dx * 0.5, endY),
            Point3 = new Point(endX, endY)
        };
        var figure = new PathFigure { StartPoint = new Point(startX, startY), IsClosed = false, IsFilled = false };
        figure.Segments.Add(segment);
        var geometry = new PathGeometry();
        geometry.Figures.Add(figure);

        var path = new Microsoft.UI.Xaml.Shapes.Path
        {
            Data = geometry,
            Stroke = isHistoricalDiskMounted ? new SolidColorBrush(Colors.Gold) : isActive ? Brush("VmAccentBrush") : Brush("TextFillColorTertiaryBrush"),
            StrokeThickness = isHistoricalDiskMounted ? 3 : isActive ? 2.4 : 1.6,
            Opacity = isHistoricalDiskMounted ? 0.95 : isActive ? 1.0 : 0.7,
            IsHitTestVisible = false
        };
        if (!isActive || isHistoricalDiskMounted)
            path.StrokeDashArray = new DoubleCollection { 5, 4 };

        Canvas.SetZIndex(path, isHistoricalDiskMounted ? 10 : isActive ? 6 : 5);
        canvas.Children.Add(path);
    }

    private void CenterView()
    {
        if (stopped || positions.Count == 0 || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0) return;

        double minX = positions.Values.Min(p => p.X) - CardWidth / 2;
        double maxX = positions.Values.Max(p => p.X) + CardWidth / 2;
        double minY = positions.Values.Min(p => p.Y) - CardHeight / 2;
        double maxY = positions.Values.Max(p => p.Y) + CardHeight / 2;

        double boundsWidth = Math.Max(1, maxX - minX);
        double boundsHeight = Math.Max(1, maxY - minY);
        double fitZoom = Math.Min((viewport.ActualWidth - 48) / boundsWidth, (viewport.ActualHeight - 48) / boundsHeight);
        double targetZoom = boundsWidth <= viewport.ActualWidth - 48 && boundsHeight <= viewport.ActualHeight - 48
            ? 1.0
            : Math.Round(Math.Clamp(fitZoom, 0.72, 1.0), 2);

        double centerX = (minX + maxX) / 2;
        double centerY = (minY + maxY) / 2;
        double focusX = boundsWidth * targetZoom <= viewport.ActualWidth - 32 || selected == null || !positions.TryGetValue(selected.Id, out var selPos)
            ? centerX
            : selPos.X;

        zoom = targetZoom;
        viewportTransform.ScaleX = targetZoom;
        viewportTransform.ScaleY = targetZoom;
        viewportTransform.TranslateX = viewport.ActualWidth / 2 - focusX * targetZoom;
        viewportTransform.TranslateY = viewport.ActualHeight / 2 - centerY * targetZoom;
    }

    private void PanPressed(object sender, PointerRoutedEventArgs args)
    {
        if (IsPointerInsideRenameEditor(args.OriginalSource as DependencyObject)) return;

        var point = args.GetCurrentPoint(viewport);

        // Multi-touch pinch-zoom & pan (also works when a finger starts on a snapshot card)
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch)
        {
            activeTouchPointers[point.PointerId] = point.Position;
            if (activeTouchPointers.Count >= 2)
            {
                panPointerId = null;
                pointerPosition = null;
                dragging = false;
                pinching = true;
                suppressCardClick = true;
                var (first, second) = GetActivePinchPair();
                lastPinchDistance = Math.Max(1.0, double.Hypot(second.X - first.X, second.Y - first.Y));
                lastPinchCenter = new Point((first.X + second.X) / 2.0, (first.Y + second.Y) / 2.0);
                viewport.CapturePointer(args.Pointer);
                args.Handled = true;
                return;
            }

            suppressCardClick = false;
            if (args.Handled) return;

            panPointerId = point.PointerId;
            pointerPosition = point.Position;
            dragging = false;
            viewport.CapturePointer(args.Pointer);
            return;
        }

        if (args.Handled || !point.Properties.IsLeftButtonPressed) return;
        suppressCardClick = false;
        panPointerId = point.PointerId;
        pointerPosition = point.Position;
        dragging = false;
    }

    private void PanMoved(object sender, PointerRoutedEventArgs args)
    {
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Touch && activeTouchPointers.ContainsKey(args.Pointer.PointerId))
        {
            var tpt = args.GetCurrentPoint(viewport);
            activeTouchPointers[args.Pointer.PointerId] = tpt.Position;
            if (activeTouchPointers.Count >= 2)
            {
                var (first, second) = GetActivePinchPair();
                double dist = Math.Max(1.0, double.Hypot(second.X - first.X, second.Y - first.Y));
                var center = new Point((first.X + second.X) / 2.0, (first.Y + second.Y) / 2.0);
                if (lastPinchDistance > 0)
                {
                    double scaleFactor = dist / Math.Max(1.0, lastPinchDistance);
                    double nextZoom = Math.Clamp(zoom * scaleFactor, MinZoom, MaxZoom);
                    double ratio = nextZoom / zoom;
                    viewportTransform.TranslateX = center.X - (lastPinchCenter.X - viewportTransform.TranslateX) * ratio;
                    viewportTransform.TranslateY = center.Y - (lastPinchCenter.Y - viewportTransform.TranslateY) * ratio;
                    viewportTransform.ScaleX = nextZoom;
                    viewportTransform.ScaleY = nextZoom;
                    zoom = nextZoom;
                    hasUserTransform = true;
                }
                lastPinchDistance = dist;
                lastPinchCenter = center;
                args.Handled = true;
                return;
            }
            if (pinching)
            {
                args.Handled = true;
                return;
            }
        }

        if (panPointerId is not uint id || args.Pointer.PointerId != id || pointerPosition is not { } previous) return;
        var point = args.GetCurrentPoint(viewport);
        bool pressed = args.Pointer.PointerDeviceType == PointerDeviceType.Touch
            ? point.IsInContact
            : point.Properties.IsLeftButtonPressed;
        if (!pressed) return;

        var current = point.Position;
        double dx = current.X - previous.X;
        double dy = current.Y - previous.Y;
        if (!dragging && Math.Abs(dx) + Math.Abs(dy) < 4) return;
        dragging = true;
        hasUserTransform = true;
        viewport.CapturePointer(args.Pointer);
        viewportTransform.TranslateX += dx;
        viewportTransform.TranslateY += dy;
        pointerPosition = current;
        args.Handled = true;
    }

    private void PanReleased(object sender, PointerRoutedEventArgs args)
        => EndPointerTracking(args, removeTouch: true);

    private void PanCanceled(object sender, PointerRoutedEventArgs args)
        => EndPointerTracking(args, removeTouch: true);

    private void PanCaptureLost(object sender, PointerRoutedEventArgs args)
    {
        bool removeTouch = ReferenceEquals(args.OriginalSource, viewport) || !args.Pointer.IsInContact;
        EndPointerTracking(args, removeTouch);
    }

    private void EndPointerTracking(PointerRoutedEventArgs args, bool removeTouch)
    {
        bool wasPinching = pinching;
        if (removeTouch && activeTouchPointers.Remove(args.Pointer.PointerId))
        {
            viewport.ReleasePointerCapture(args.Pointer);
            if (activeTouchPointers.Count >= 2)
            {
                var (first, second) = GetActivePinchPair();
                lastPinchDistance = Math.Max(1.0, double.Hypot(second.X - first.X, second.Y - first.Y));
                lastPinchCenter = new Point((first.X + second.X) / 2.0, (first.Y + second.Y) / 2.0);
            }
            else
            {
                lastPinchDistance = 0;
                if (activeTouchPointers.Count == 0)
                {
                    pinching = false;
                    if (suppressCardClick)
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!pinching && activeTouchPointers.Count == 0) suppressCardClick = false;
                        });
                    }
                }
            }
        }

        if (panPointerId == args.Pointer.PointerId)
        {
            panPointerId = null;
            pointerPosition = null;
            viewport.ReleasePointerCapture(args.Pointer);
            if (dragging)
            {
                args.Handled = true;
                dragging = false;
                return;
            }
        }

        if (wasPinching) args.Handled = true;
    }

    private void ViewportWheelChanged(object sender, PointerRoutedEventArgs args)
    {
        if (IsPointerInsideRenameEditor(args.OriginalSource as DependencyObject)) return;
        var point = args.GetCurrentPoint(viewport);
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0) return;

        bool ctrlDown = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        if (point.Properties.IsHorizontalMouseWheel && !ctrlDown)
        {
            viewportTransform.TranslateX -= delta * 0.5;
            hasUserTransform = true;
            args.Handled = true;
            return;
        }

        if (ctrlDown || Math.Abs(delta) < 120)
        {
            double factor = Math.Exp(delta * 0.0022);
            ZoomTo(point.Position, Math.Clamp(zoom * factor, MinZoom, MaxZoom));
        }
        else
        {
            double step = delta > 0 ? 0.1 : -0.1;
            ZoomTo(point.Position, Math.Round(Math.Clamp(zoom + step, MinZoom, MaxZoom), 2));
        }
        args.Handled = true;
    }

    private void ZoomTo(Point center, double nextZoom)
    {
        if (Math.Abs(nextZoom - zoom) < 0.0005) return;
        double ratio = nextZoom / zoom;
        viewportTransform.TranslateX = center.X - (center.X - viewportTransform.TranslateX) * ratio;
        viewportTransform.TranslateY = center.Y - (center.Y - viewportTransform.TranslateY) * ratio;
        viewportTransform.ScaleX = nextZoom;
        viewportTransform.ScaleY = nextZoom;
        zoom = nextZoom;
        hasUserTransform = true;
    }

    private (Point First, Point Second) GetActivePinchPair()
    {
        using var enumerator = activeTouchPointers.Values.GetEnumerator();
        enumerator.MoveNext();
        var first = enumerator.Current;
        enumerator.MoveNext();
        var second = enumerator.Current;
        return (first, second);
    }

    private bool IsPointerInsideRenameEditor(DependencyObject? source)
    {
        if (renameEditor == null) return false;
        for (var current = source; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, renameEditor)) return true;
        }
        return false;
    }

    private void ResetPointerState()
    {
        activeTouchPointers.Clear();
        panPointerId = null;
        pointerPosition = null;
        dragging = false;
        pinching = false;
        suppressCardClick = false;
        lastPinchDistance = 0;
    }

    private static Windows.UI.Color BrandMatteBaseColor(bool isLight) =>
        isLight ? Windows.UI.Color.FromArgb(255, 237, 242, 248) : Windows.UI.Color.FromArgb(255, 17, 20, 26);

    private static Windows.UI.Color CurrentBadgeColor(bool isLight) =>
        isLight ? Windows.UI.Color.FromArgb(255, 16, 124, 65) : Windows.UI.Color.FromArgb(255, 22, 156, 84);

    private static WriteableBitmap GetBrandMatteBitmap(bool isLight)
    {
        ref WriteableBitmap? cache = ref (isLight ? ref sharedLightBrandMatte : ref sharedDarkBrandMatte);
        if (cache != null) return cache;

        const int w = 352;
        const int h = 136;
        const double cx = 176.0;
        const double cy = 67.0;
        var bitmap = new WriteableBitmap(w, h);
        byte[] bgra = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double dx = (x - cx) / 94.0;
                double dy = (y - cy) / 52.0;
                double d2 = dx * dx + dy * dy;
                double halo = Math.Exp(-d2 * 1.25);

                double r, g, b;
                double sdx = (x - cx) / 28.0;
                double sdy = (y - (cy + 31.0)) / 9.0;
                if (isLight)
                {
                    r = 232.0 + halo * 16.0;
                    g = 239.0 + halo * 12.0;
                    b = 247.0 + halo * 8.0;

                    double drop = Math.Exp(-(sdx * sdx + sdy * sdy) * 1.4) * 0.13;
                    r *= 1.0 - drop;
                    g *= 1.0 - drop * 0.92;
                    b *= 1.0 - drop * 0.80;

                    if (x % 14 == 6 && y % 14 == 6)
                    {
                        double dotFade = Math.Exp(-d2 * 0.60) * 0.42;
                        r -= dotFade * 54.0;
                        g -= dotFade * 40.0;
                        b -= dotFade * 22.0;
                    }
                }
                else
                {
                    r = 17.0 + halo * 9.0;
                    g = 20.0 + halo * 22.0;
                    b = 26.0 + halo * 44.0;

                    double drop = Math.Exp(-(sdx * sdx + sdy * sdy) * 1.4) * 0.42;
                    r *= 1.0 - drop;
                    g *= 1.0 - drop;
                    b *= 1.0 - drop;

                    if (x % 14 == 6 && y % 14 == 6)
                    {
                        double dotFade = Math.Exp(-d2 * 0.60) * 0.34;
                        r += dotFade * 70.0;
                        g += dotFade * 116.0;
                        b += dotFade * 168.0;
                    }
                }

                int idx = (y * w + x) * 4;
                bgra[idx] = (byte)Math.Clamp((int)Math.Round(b), 0, 255);
                bgra[idx + 1] = (byte)Math.Clamp((int)Math.Round(g), 0, 255);
                bgra[idx + 2] = (byte)Math.Clamp((int)Math.Round(r), 0, 255);
                bgra[idx + 3] = 255;
            }
        }
        using var stream = bitmap.PixelBuffer.AsStream();
        stream.Write(bgra, 0, bgra.Length);
        bitmap.Invalidate();
        cache = bitmap;
        return bitmap;
    }

    private void ShowError(AppPresentedError presented) => ShowError(presented.Summary, presented.Detail, NoticePolicy.Failure(presented));

    private void ShowError(string error, string? detail = null, InfoBarSeverity severity = InfoBarSeverity.Error)
    {
        string summary = string.IsNullOrWhiteSpace(error)
            ? L10n.Get("Cp_ReadWriteFailed")
            : CoreMessageResolver.CleanDisplayText(error);
        string fullDetail = string.IsNullOrWhiteSpace(detail)
            ? summary
            : CoreMessageResolver.CleanDisplayText(detail);
        if (stopped)
        {
            if (!stopFailures.Contains(summary)) stopFailures.Add(summary);
            return;
        }
        if (retryButton != null) layout.Children.Remove(retryButton);
        retryButton = null;
        if (!stateAvailable)
        {
            retryButton = new Button { Content = L10n.Get("Common_ReadAgain"), Padding = new Thickness(10, 4, 10, 4), FontSize = 12.5 };
            retryButton.HorizontalAlignment = HorizontalAlignment.Center;
            retryButton.VerticalAlignment = VerticalAlignment.Center;
            layout.Children.Add(retryButton);
            retryButton.Click += (_, _) => operation = RunAsync(() => LoadAsync(selected?.Id));
        }
        if (feedbackHost != null)
        {
            feedbackHost.ShowSettingsNotice(summary, severity, fullDetail);
            return;
        }
        standaloneNotice ??= new FloatingNoticeBanner();
        if (!layout.Children.Contains(standaloneNotice)) layout.Children.Add(standaloneNotice);
        standaloneNotice.Show(summary, severity, fullDetail);
    }

    private Brush Brush(string key) => ThemeHelper.ThemeBrush(this, key);
}
