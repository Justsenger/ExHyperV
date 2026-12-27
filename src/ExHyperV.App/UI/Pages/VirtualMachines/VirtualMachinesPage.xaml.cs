using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;

namespace ExHyperV.App.UI.Pages.VirtualMachines;

public sealed partial class VmSidebarTemplateSelector : DataTemplateSelector
{
    public DataTemplate? GroupTemplate { get; set; }
    public DataTemplate? ItemTemplate { get; set; }

    protected override DataTemplate? SelectTemplateCore(object item) => item switch
    {
        VmGroupSidebarEntry => GroupTemplate,
        VmItemSidebarEntry => ItemTemplate,
        _ => base.SelectTemplateCore(item)
    };

    protected override DataTemplate? SelectTemplateCore(object item, DependencyObject container)
        => SelectTemplateCore(item);
}

public sealed partial class VirtualMachinesPage : Page
{
    public VirtualMachinesPageViewModel ViewModel { get; } = new();
    private bool loadedOnce;
    private bool restoringSelection;
    private bool syncingListSelection;
    private bool refreshingWizard;
    private bool dashboardPaused;
    private bool stopped;
    private int selectionVersion;
    private VmItemSidebarEntry? pointerDragCandidate;
    private FrameworkElement? pointerDragSourceElement;
    private Point pointerDragStartPoint;
    private bool pointerDragging;
    private bool hasValidDropTarget;
    private Guid? currentDropTargetGroupId;
    private Grid? highlightedGroupGrid;
    private TextBox? activeRenameBox;
    private TextBlock? activeRenameLabel;
    private DateTime inlineRenameOpenedAtUtc;
    private bool committingRename;
    private readonly HashSet<Guid> deletingVmIds = [];
    private static readonly TimeSpan SidebarSyncInterval = TimeSpan.FromSeconds(5);
    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer sidebarSyncTimer;
    private CancellationTokenSource? silentSyncCts;
    private Task silentSyncTask = Task.CompletedTask;
    private bool pageActive;
    private bool windowVisible = true;

    internal event Action<bool>? ImmersiveRequested;

    internal void SetWindowVisible(bool visible)
    {
        if (windowVisible == visible) return;
        windowVisible = visible;
        Dashboard.SetWindowVisible(visible);
        if (!visible) silentSyncCts?.Cancel();
        SyncSidebarTimerState();
    }

    internal void NotifyWindowFocused()
    {
        if (!pageActive || !windowVisible || stopped) return;
        if (CanSyncSidebar)
        {
            sidebarSyncTimer.Stop();
            SyncSidebarTimerState();
            StartSilentSidebarSync();
            if (!dashboardPaused && AddVmView.Visibility != Visibility.Visible)
                Dashboard.NotifyWindowFocused();
        }
    }

    public VirtualMachinesPage()
    {
        InitializeComponent();
        ProtectedCursor = ContextMenuHelper.CreateArrowCursor();
        NoMatchVmHint.Text = L10n.Get("VmList_NoMatchingVm");
        SearchBox.PlaceholderText = L10n.Get("VmList_SearchPlaceholder");
        SearchBox.Loaded += (_, _) => CenterTextBoxContent(SearchBox, hideDeleteButton: false);
        AutomationProperties.SetName(SearchBox, L10n.Get("VmList_SearchAria"));
        AutomationProperties.SetName(AddVmButton, L10n.Get("VmList_AddVmButton"));
        ToolTipService.SetToolTip(AddVmButtonHost, L10n.Get("VmList_AddVmButton"));
        AutomationProperties.SetName(VmList, L10n.Get("VmList_ListAria"));
        VmList.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(OnVmListPointerMoved), true);
        VmList.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(OnVmListPointerReleased), true);
        VmList.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(OnVmListPointerCaptureLost), true);
        Dashboard.SetCache(ViewModel.Cache);
        Dashboard.ImmersiveRequested += SetImmersiveMode;
        Dashboard.VmRemoved += OnDashboardVmRemoved;
        ViewModel.SelectedVmMissing += vm =>
        {
            Dashboard.ClearRemovedVm(vm.Id);
            if (AddVmView.Visibility == Visibility.Visible && AddVmView.InstallationVm == vm.Id)
                CloseAddVmView();
            if (!deletingVmIds.Contains(vm.Id))
                ShowNotice(L10n.Format("Dash_VmRemoved", vm.Name), InfoBarSeverity.Warning);
        };
        AddVmView.Closed += CloseAddVmView;
        AddVmView.Created += OnVmCreatedAsync;
        AddVmView.ConsoleRequested += OpenInstallConsoleAsync;
        ViewModel.ErrorOccurred += ShowNotice;
        ViewModel.SearchCleared += () =>
        {
            // Let the list process the restored rows before locating the selection.
            var id = ViewModel.Selected?.Id;
            if (id == null) return;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (stopped || !IsLoaded || ViewModel.Selected?.Id != id ||
                    !string.IsNullOrWhiteSpace(ViewModel.Filter)) return;
                SyncListSelectionToViewModel();
                if (VmList.SelectedItem is VmItemSidebarEntry item && item.Vm.Id == id)
                    VmList.ScrollIntoView(item, ScrollIntoViewAlignment.Default);
            });
        };
        sidebarSyncTimer = DispatcherQueue.CreateTimer();
        sidebarSyncTimer.Interval = SidebarSyncInterval;
        sidebarSyncTimer.Tick += (_, _) =>
        {
            if (!pageActive || !windowVisible || stopped) return;
            StartSilentSidebarSync();
        };
        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            pageActive = false;
            sidebarSyncTimer.Stop();
            silentSyncCts?.Cancel();
            WindowsInstallCoordinator.Changed -= OnInstallChanged;
            ViewModel.Cancel();
            Dashboard.PauseWithGrace();
        };
        ViewModel.PropertyChanged += async (_, args) => await UiEvent.RunAsync(async () =>
        {
            if (stopped) return;
            if (args.PropertyName == nameof(ViewModel.IsEmptyHost))
            {
                loadedOnce |= ViewModel.HasLoadedOnce;
                if (ViewModel.ListIssue != null)
                {
                    if (!dashboardPaused) Dashboard.Stop();
                    dashboardPaused = true;
                    SyncRightPaneVisibility();
                    return;
                }
                bool resume = dashboardPaused;
                dashboardPaused = false;
                SyncRightPaneVisibility();
                if (!resume || !IsLoaded || AddVmView.Visibility == Visibility.Visible || refreshingWizard) return;
                if (ReferenceEquals(ViewModel.Selected, Dashboard.SelectedVm))
                {
                    if (ViewModel.Selected is { } vm) Dashboard.ResumeMonitoring(vm.Id);
                    return;
                }
            }
            else if (args.PropertyName != nameof(ViewModel.Selected) || !IsLoaded || restoringSelection) return;
            SyncListSelectionToViewModel();
            SyncRightPaneVisibility();
            if (dashboardPaused || refreshingWizard || AddVmView.Visibility == Visibility.Visible) return;
            int version = ++selectionVersion;
            if (!await Dashboard.SelectAsync(ViewModel.Selected) && version == selectionVersion && !stopped)
            {
                if (Dashboard.SelectedVm is { } existing && ViewModel.ContainsVm(existing.Id))
                {
                    restoringSelection = true;
                    try { ViewModel.Selected = existing; SyncListSelectionToViewModel(); }
                    finally { restoringSelection = false; }
                }
            }
        }, ShowNotice);
    }

    private void ShowNotice(string message) => ShowNotice(message, InfoBarSeverity.Error);

    private void ShowNotice(string message, InfoBarSeverity severity) => ListNoticeBanner.Show(message, severity);

    private void ShowNotice(AppPresentedError presented, InfoBarSeverity? severity = null) =>
        ListNoticeBanner.Show(presented, severity);

    private void SyncRightPaneVisibility()
    {
        bool addOpen = AddVmView.Visibility == Visibility.Visible;
        bool showHint = ViewModel.IsEmptyHost || ViewModel.ListIssue != null;
        EmptyVmHint.Text = ViewModel.ListIssue ?? L10n.Get("VmList_EmptyHint");
        EmptyVmView.Visibility = !addOpen && showHint ? Visibility.Visible : Visibility.Collapsed;
        Dashboard.Visibility = !addOpen && !showHint && !dashboardPaused ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncListSelectionToViewModel()
    {
        if (syncingListSelection) return;
        syncingListSelection = true;
        try
        {
            var target = ViewModel.Selected == null
                ? null
                : ViewModel.SidebarEntries.OfType<VmItemSidebarEntry>().FirstOrDefault(e => e.Vm.Id == ViewModel.Selected.Id);
            if (!ReferenceEquals(VmList.SelectedItem, target))
                VmList.SelectedItem = target;
        }
        finally { syncingListSelection = false; }
    }

    private void OnVmListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingListSelection || refreshingWizard || stopped || activeRenameBox?.Visibility == Visibility.Visible) return;
        if (VmList.SelectedItem is VmGroupSidebarEntry groupEntry)
        {
            syncingListSelection = true;
            try { ViewModel.ToggleGroupCollapsed(groupEntry.Id); }
            finally { syncingListSelection = false; }
            SyncListSelectionToViewModel();
            return;
        }
        if (VmList.SelectedItem is VmItemSidebarEntry itemEntry)
        {
            if (AddVmView.IsCreating) { SyncListSelectionToViewModel(); return; }
            if (AddVmView.Visibility == Visibility.Visible)
                CloseAddVmView();
            ViewModel.Selected = itemEntry.Vm;
            if (WindowsInstallCoordinator.Current(itemEntry.Vm.Id) is { } session && WindowsInstallCoordinator.Active(session.Status))
                OpenSession(session);
            else _ = RecoverSelectionAsync(itemEntry.Vm.Id);
        }
    }

    private async void OnAddVmClick(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (stopped) return;
        ListNoticeBanner.Hide();
        Dashboard.Stop();
        AddVmView.Visibility = Visibility.Visible;
        SyncRightPaneVisibility();
        await AddVmView.ActivateAsync();
    }, ShowNotice);

    private void CloseAddVmView()
    {
        if (AddVmView.Visibility != Visibility.Visible) return;
        AddVmView.Deactivate();
        AddVmView.Visibility = Visibility.Collapsed;
        SyncRightPaneVisibility();
        if (!stopped && !dashboardPaused && !ViewModel.IsEmptyHost &&
            (ViewModel.Selected == null || ViewModel.ContainsVm(ViewModel.Selected.Id))) _ = UiEvent.RunAsync(async () =>
        {
            if (!stopped) await Dashboard.SelectAsync(ViewModel.Selected);
        }, ShowNotice);
    }

    private async Task RecoverSelectionAsync(Guid vm)
    {
        await WindowsInstallCoordinator.RecoverAsync((Guid[])[vm]);
        if (!stopped && IsLoaded && ViewModel.Selected?.Id == vm && AddVmView.Visibility != Visibility.Visible &&
            WindowsInstallCoordinator.Current(vm) is { } s && WindowsInstallCoordinator.Active(s.Status)) OpenSession(s);
    }

    private async Task OnVmCreatedAsync(Guid? createdVmId)
    {
        refreshingWizard = true;
        try
        {
            await (ViewModel.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
            await ViewModel.RefreshCommand.ExecuteAsync(null);
            if (createdVmId is { } id && ViewModel.Items.FirstOrDefault(x => x.Id == id) is { } item) ViewModel.Selected = item;
            SyncListSelectionToViewModel();
        }
        finally { refreshingWizard = false; SyncRightPaneVisibility(); }
    }

    private async Task OpenInstallConsoleAsync(Guid vm)
    {
        await OnVmCreatedAsync(vm);
        if (ViewModel.Items.FirstOrDefault(m => m.Id == vm) is { } target) ConsoleWindow.Open(target);
        else ShowNotice(L10n.Get("Wizard_VmMissing"), InfoBarSeverity.Warning);
    }

    private void OpenSession(WindowsInstallCoordinator.Snapshot snapshot)
    {
        Dashboard.Stop();
        AddVmView.Visibility = Visibility.Visible;
        AddVmView.ShowSession(snapshot, ViewModel.Items.FirstOrDefault(m => m.Id == snapshot.VmId)?.Name);
        SyncRightPaneVisibility();
    }

    private void OnInstallChanged(WindowsInstallCoordinator.Snapshot snapshot) =>
        DispatcherQueue.TryEnqueue(async () => await UiEvent.RunAsync(async () =>
        {
            if (stopped || !IsLoaded) return;
            if (AddVmView.Visibility == Visibility.Visible && AddVmView.InstallationVm == snapshot.VmId)
                AddVmView.ShowSession(WindowsInstallCoordinator.Current(snapshot.VmId) ?? snapshot);
            if (snapshot.Status?.Phase is WindowsInstallPhase.Completed or WindowsInstallPhase.Exited)
                await ViewModel.RefreshCommand.ExecuteAsync(null);
        }, ShowNotice));

    private void OnGroupDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Grid grid) BeginInlineRename(grid);
    }

    private void OnVmDoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is Grid grid) BeginInlineRename(grid);
    }

    private static void CenterTextBoxContent(TextBox box, bool hideDeleteButton)
    {
        if (VisualTreeHelper.GetChildrenCount(box) == 0) return;
        var templateRoot = VisualTreeHelper.GetChild(box, 0);
        var zeroMargin = new Thickness(0);
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(templateRoot); i++)
        {
            if (VisualTreeHelper.GetChild(templateRoot, i) is not FrameworkElement child) continue;
            if (child.Name is "ContentElement" or "PlaceholderTextContentPresenter")
            {
                if (child.VerticalAlignment != VerticalAlignment.Center) child.VerticalAlignment = VerticalAlignment.Center;
                if (child.Margin != zeroMargin) child.Margin = zeroMargin;
            }
            else if (hideDeleteButton && child.Name == "DeleteButton")
            {
                if (child.Width != 0) child.Width = child.MinWidth = child.MaxWidth = 0;
                if (child.Visibility != Visibility.Collapsed) child.Visibility = Visibility.Collapsed;
                if (child.IsHitTestVisible) child.IsHitTestVisible = false;
                if (child is Control clearButton && clearButton.IsTabStop) clearButton.IsTabStop = false;
            }
        }
    }

    private void BeginInlineRename(Grid rowGrid)
    {
        var label = rowGrid.Children.OfType<TextBlock>().FirstOrDefault(tb => Grid.GetColumn(tb) >= 2 && tb.FontSize >= 12);
        var box = rowGrid.Children.OfType<TextBox>().FirstOrDefault();
        if (label == null || box == null) return;

        activeRenameLabel = label;
        activeRenameBox = box;
        UpdateSidebarRebuildDeferral();
        inlineRenameOpenedAtUtc = DateTime.UtcNow;
        box.Text = label.Text;
        label.Visibility = Visibility.Collapsed;
        box.Visibility = Visibility.Visible;
        box.ApplyTemplate();
        CenterTextBoxContent(box, hideDeleteButton: true);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (box.Visibility != Visibility.Visible) return;
            CenterTextBoxContent(box, hideDeleteButton: true);
            box.Focus(FocusState.Programmatic);
            box.SelectAll();
        });
    }

    private async void OnInlineRenameKeyDown(object sender, KeyRoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (sender is not TextBox box) return;
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await CommitInlineRenameAsync(box);
        }
        else if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            CancelInlineRename(box);
        }
    }, ShowNotice);

    private async void OnInlineRenameLostFocus(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (sender is not TextBox box || box.Visibility != Visibility.Visible) return;
        if ((DateTime.UtcNow - inlineRenameOpenedAtUtc).TotalMilliseconds < 250)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (box.Visibility == Visibility.Visible)
                {
                    box.Focus(FocusState.Programmatic);
                    box.SelectAll();
                }
            });
            return;
        }
        await CommitInlineRenameAsync(box);
    }, ShowNotice);

    private void CancelInlineRename(TextBox box)
    {
        box.Visibility = Visibility.Collapsed;
        if (activeRenameLabel != null) activeRenameLabel.Visibility = Visibility.Visible;
        activeRenameBox = null;
        activeRenameLabel = null;
        UpdateSidebarRebuildDeferral();
    }

    private async Task CommitInlineRenameAsync(TextBox box)
    {
        if (committingRename) return;
        committingRename = true;
        try
        {
            string nextName = box.Text.Trim();
            object? dc = box.DataContext;
            CancelInlineRename(box);
            if (string.IsNullOrWhiteSpace(nextName)) return;

            if (dc is VmGroupSidebarEntry grp && !string.Equals(nextName, grp.Name, StringComparison.Ordinal))
            {
                await ViewModel.RenameGroupAsync(grp.Id, nextName);
                SyncListSelectionToViewModel();
            }
            else if (dc is VmItemSidebarEntry item && !string.Equals(nextName, item.Vm.Name, StringComparison.Ordinal))
            {
                await ViewModel.RenameVmAsync(item.Vm.Id, nextName);
                SyncListSelectionToViewModel();
            }
        }
        finally { committingRename = false; }
    }

    private void OnVmRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: VmItemSidebarEntry entry } el) return;
        if (AddVmView.Visibility == Visibility.Visible)
        {
            if (AddVmView.IsCreating) return;
            CloseAddVmView();
        }
        ViewModel.Selected = entry.Vm;

        var flyout = ContextMenuHelper.CreateMenu();
        if (WindowsInstallCoordinator.Current(entry.Vm.Id) is { } session)
        {
            var progress = new MenuFlyoutItem { Text = L10n.Get("Wizard_ViewInstall") };
            progress.Click += (_, _) => OpenSession(WindowsInstallCoordinator.Current(entry.Vm.Id) ?? session);
            flyout.Items.Add(progress);
        }
        VmState? vmState = entry.Vm.PowerState;
        bool isRunningLike = vmState is VmState.Running or VmState.Starting or VmState.Resuming;
        bool actionablePower = vmState is VmState.Running
            or VmState.PoweredOff
            or VmState.Saved
            or VmState.FastSaved
            or VmState.Suspended
            or VmState.Hibernated;
        var powerItem = new MenuFlyoutItem
        {
            Text = isRunningLike
                ? L10n.Get("Host_Set_DefaultPower_Shutdown")
                : vmState == VmState.Suspended
                    ? L10n.Get("Dash_Power_Resume")
                    : L10n.Get("Dash_Power_Start"),
            Icon = new FontIcon { Glyph = "\uE7E8" },
            IsEnabled = actionablePower && !dashboardPaused && !deletingVmIds.Contains(entry.Vm.Id)
        };
        if (!actionablePower)
            ToolTipService.SetToolTip(powerItem, entry.Vm.State);
        powerItem.Click += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            if (!actionablePower || dashboardPaused || deletingVmIds.Contains(entry.Vm.Id)) return;
            if (Dashboard.SelectedVm?.Id != entry.Vm.Id)
            {
                ViewModel.Selected = entry.Vm;
                if (!await Dashboard.SelectAsync(entry.Vm) || Dashboard.SelectedVm?.Id != entry.Vm.Id) return;
            }
            await Dashboard.TriggerPowerActionAsync(entry.Vm, vmState);
            await ViewModel.RefreshCommand.ExecuteAsync(null);
        }, ShowNotice);
        flyout.Items.Add(powerItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var moveSub = new MenuFlyoutSubItem
        {
            Text = L10n.Get("VmList_MoveGroup"),
            Icon = new FontIcon { Glyph = "\uE8B7" }
        };
        foreach (var grp in ViewModel.Groups.Where(g => g.Kind == VmGroupKind.VirtualMachines))
        {
            bool isHere = entry.GroupId == grp.Id;
            var grpItem = new MenuFlyoutItem
            {
                Text = grp.Name,
                Icon = isHere ? new FontIcon { Glyph = "\uE73E" } : null
            };
            grpItem.Click += async (_, _) => await UiEvent.RunAsync(
                () => ViewModel.MoveVmToGroupAsync(entry.Vm.Id, entry.GroupId, grp.Id),
                ShowNotice);
            moveSub.Items.Add(grpItem);
        }
        if (entry.GroupId.HasValue)
        {
            moveSub.Items.Add(new MenuFlyoutSeparator());
            var removeGrpItem = new MenuFlyoutItem
            {
                Text = L10n.Get("VmList_RemoveFromGroup"),
                Icon = new FontIcon { Glyph = "\uE711" }
            };
            removeGrpItem.Click += async (_, _) => await UiEvent.RunAsync(
                () => ViewModel.MoveVmToGroupAsync(entry.Vm.Id, entry.GroupId, null),
                ShowNotice);
            moveSub.Items.Add(removeGrpItem);
        }
        if (moveSub.Items.Count > 0)
            moveSub.Items.Add(new MenuFlyoutSeparator());
        var newGrpItem = new MenuFlyoutItem
        {
            Text = L10n.Get("VmList_CreateGroupMenu"),
            Icon = new FontIcon { Glyph = "\uE710" }
        };
        newGrpItem.Click += async (_, _) => await UiEvent.RunAsync(
            () => PromptCreateGroupAsync(entry.Vm.Id, entry.GroupId),
            ShowNotice);
        moveSub.Items.Add(newGrpItem);
        flyout.Items.Add(moveSub);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var folderItem = new MenuFlyoutItem { Text = L10n.Get("VmList_OpenFolder"), Icon = new FontIcon { Glyph = "\uE838" } };
        folderItem.Click += async (_, _) => await UiEvent.RunAsync(() => OpenVmFolderAsync(entry.Vm.Id, entry.Vm.Name), ShowNotice);
        flyout.Items.Add(folderItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var renameItem = new MenuFlyoutItem { Text = L10n.Get("Cp_MenuRename"), Icon = new FontIcon { Glyph = "\uE8AC" } };
        renameItem.Click += (_, _) => { if (sender is Grid g) BeginInlineRename(g); };
        flyout.Items.Add(renameItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE8, 0x11, 0x23));
        var deleteItem = new MenuFlyoutItem
        {
            Text = L10n.Get("Cp_MenuDelete"),
            Foreground = deleteBrush,
            IsEnabled = !dashboardPaused && !deletingVmIds.Contains(entry.Vm.Id),
            Icon = new FontIcon { Glyph = "\uE74D", Foreground = deleteBrush }
        };
        deleteItem.Click += async (_, _) => await UiEvent.RunAsync(() => ShowDeleteVmDialogAsync(entry.Vm), ShowNotice);
        flyout.Items.Add(deleteItem);

        ContextMenuHelper.ShowAtPointer(flyout, el, e.GetPosition(el));
    }

    private void OnGroupRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (sender is not FrameworkElement { DataContext: VmGroupSidebarEntry grp } el) return;

        var flyout = ContextMenuHelper.CreateMenu();
        var renameItem = new MenuFlyoutItem { Text = L10n.Get("VmList_RenameGroup"), Icon = new FontIcon { Glyph = "\uE8AC" } };
        renameItem.Click += (_, _) => { if (sender is Grid g) BeginInlineRename(g); };
        flyout.Items.Add(renameItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0xE8, 0x11, 0x23));
        var dissolveItem = new MenuFlyoutItem
        {
            Text = L10n.Get("VmList_DissolveGroup"),
            Foreground = deleteBrush,
            Icon = new FontIcon { Glyph = "\uE74D", Foreground = deleteBrush }
        };
        dissolveItem.Click += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            await ViewModel.DeleteGroupAsync(grp.Id);
            SyncListSelectionToViewModel();
        }, ShowNotice);
        flyout.Items.Add(dissolveItem);

        ContextMenuHelper.ShowAtPointer(flyout, el, e.GetPosition(el));
    }

    private void OnVmListBlankRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        if (e.Handled) return;
        var flyout = ContextMenuHelper.CreateMenu();
        var newGroupItem = new MenuFlyoutItem { Text = L10n.Get("VmList_CreateGroupMenu"), Icon = new FontIcon { Glyph = "\uE8F4" } };
        newGroupItem.Click += async (_, _) => await UiEvent.RunAsync(() => PromptCreateGroupAsync(null, null), ShowNotice);
        flyout.Items.Add(newGroupItem);

        if (ViewModel.HasGroups)
        {
            flyout.Items.Add(new MenuFlyoutSeparator());
            var expandItem = new MenuFlyoutItem { Text = L10n.Get("Host_Set_Power_ExpandAll"), Icon = new FontIcon { Glyph = "\uE70D" } };
            expandItem.Click += (_, _) => { ViewModel.ExpandAllGroups(); SyncListSelectionToViewModel(); };
            var collapseItem = new MenuFlyoutItem { Text = L10n.Get("Host_Set_Power_CollapseAll"), Icon = new FontIcon { Glyph = "\uE76C" } };
            collapseItem.Click += (_, _) => { ViewModel.CollapseAllGroups(); SyncListSelectionToViewModel(); };
            flyout.Items.Add(expandItem);
            flyout.Items.Add(collapseItem);
        }

        ContextMenuHelper.ShowAtPointer(flyout, VmList, e.GetPosition(VmList));
    }

    private void OnVmItemPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (stopped || activeRenameBox?.Visibility == Visibility.Visible) return;
        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed) return;
        if (sender is not FrameworkElement { DataContext: VmItemSidebarEntry entry } fe) return;

        pointerDragCandidate = entry;
        pointerDragSourceElement = fe;
        pointerDragStartPoint = e.GetCurrentPoint(VmListPanel).Position;
        pointerDragging = false;
        hasValidDropTarget = false;
        currentDropTargetGroupId = null;
    }

    private void OnVmListPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (pointerDragCandidate is not { } entry) return;
        if (!e.GetCurrentPoint(null).Properties.IsLeftButtonPressed)
        {
            ResetPointerDrag();
            return;
        }

        var panelPos = e.GetCurrentPoint(VmListPanel).Position;
        if (!pointerDragging)
        {
            double dx = panelPos.X - pointerDragStartPoint.X;
            double dy = panelPos.Y - pointerDragStartPoint.Y;
            if (dx * dx + dy * dy < 36) return;

            pointerDragging = true;
            UpdateSidebarRebuildDeferral();
            VmList.CapturePointer(e.Pointer);
            if (pointerDragSourceElement != null)
                pointerDragSourceElement.Opacity = 0.35;

            DragPreviewDot.Fill = (Brush)Application.Current.Resources[entry.Vm.IsRunning ? "SystemFillColorSuccessBrush" : "TextFillColorTertiaryBrush"];
            DragPreviewName.Text = entry.Vm.Name;
            DragPreviewPill.Width = Math.Max(140, VmList.ActualWidth - 8);
            DragPreviewPill.Visibility = Visibility.Visible;
        }

        Canvas.SetLeft(DragPreviewPill, Math.Clamp(panelPos.X - 28, 4, Math.Max(4, VmListPanel.ActualWidth - DragPreviewPill.Width - 4)));
        Canvas.SetTop(DragPreviewPill, Math.Clamp(panelPos.Y - 18, 4, Math.Max(4, VmListPanel.ActualHeight - 40)));

        UpdateDropTargetAtPoint(e.GetCurrentPoint(null).Position, entry);
    }

    private async void OnVmListPointerReleased(object sender, PointerRoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (pointerDragCandidate is not { } entry) return;
        bool shouldMove = pointerDragging && hasValidDropTarget;
        Guid? targetGroupId = currentDropTargetGroupId;
        ResetPointerDrag(e.Pointer);

        if (shouldMove)
        {
            await ViewModel.MoveVmToGroupAsync(entry.Vm.Id, entry.GroupId, targetGroupId);
            SyncListSelectionToViewModel();
        }
    }, ShowNotice);

    private void OnVmListPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        ResetPointerDrag();
    }

    private void UpdateDropTargetAtPoint(Point rootPoint, VmItemSidebarEntry entry)
    {
        ClearHighlightedGroupGrid();
        DropInsertionLine.Visibility = Visibility.Collapsed;
        hasValidDropTarget = false;
        currentDropTargetGroupId = null;

        var hits = VisualTreeHelper.FindElementsInHostCoordinates(rootPoint, VmList);
        foreach (var hit in hits)
        {
            if (hit is FrameworkElement fe)
            {
                if (fe.DataContext is VmGroupSidebarEntry grp)
                {
                    if (FindGroupRowGrid(fe) is { } g)
                    {
                        highlightedGroupGrid = g;
                        g.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
                        g.BorderBrush = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
                        g.BorderThickness = new Thickness(1);
                    }
                    if (grp.Id != entry.GroupId)
                    {
                        hasValidDropTarget = true;
                        currentDropTargetGroupId = grp.Id;
                    }
                    return;
                }

                if (fe.DataContext is VmItemSidebarEntry targetItem)
                {
                    if (targetItem.Vm.Id != entry.Vm.Id && targetItem.GroupId != entry.GroupId)
                    {
                        hasValidDropTarget = true;
                        currentDropTargetGroupId = targetItem.GroupId;
                        if (targetItem.GroupId == null && VmList.ContainerFromItem(targetItem) is FrameworkElement container)
                        {
                            double topY = container.TransformToVisual(VmListPanel).TransformPoint(new Point(0, 0)).Y;
                            ShowDropInsertionLineAt(topY);
                        }
                    }
                    return;
                }
            }
        }

        if (entry.GroupId != null && ViewModel.SidebarEntries.Count > 0 &&
            VmList.ContainerFromIndex(ViewModel.SidebarEntries.Count - 1) is FrameworkElement lastContainer)
        {
            hasValidDropTarget = true;
            currentDropTargetGroupId = null;
            double bottomY = lastContainer.TransformToVisual(VmListPanel).TransformPoint(new Point(0, lastContainer.ActualHeight)).Y;
            ShowDropInsertionLineAt(bottomY);
        }
    }

    private void ShowDropInsertionLineAt(double y)
    {
        Canvas.SetLeft(DropInsertionLine, 12);
        Canvas.SetTop(DropInsertionLine, Math.Clamp(y - 1, 44, Math.Max(44, VmListPanel.ActualHeight - 8)));
        DropInsertionLine.Width = Math.Max(120, VmList.ActualWidth - 16);
        DropInsertionLine.Visibility = Visibility.Visible;
    }

    private static Grid? FindGroupRowGrid(DependencyObject start)
    {
        for (DependencyObject? cur = start; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is Grid g && g.ColumnDefinitions.Count == 4 && g.DataContext is VmGroupSidebarEntry)
                return g;
        }
        return null;
    }

    private void ClearHighlightedGroupGrid()
    {
        if (highlightedGroupGrid != null)
        {
            highlightedGroupGrid.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            highlightedGroupGrid.BorderBrush = null;
            highlightedGroupGrid.BorderThickness = new Thickness(0);
            highlightedGroupGrid = null;
        }
    }

    private void ResetPointerDrag(Pointer? pointer = null)
    {
        ClearHighlightedGroupGrid();
        DropInsertionLine.Visibility = Visibility.Collapsed;
        DragPreviewPill.Visibility = Visibility.Collapsed;
        if (pointerDragSourceElement != null)
        {
            pointerDragSourceElement.Opacity = 1.0;
            pointerDragSourceElement = null;
        }
        if (pointer != null && pointerDragging)
            VmList.ReleasePointerCapture(pointer);
        else if (pointerDragging)
            VmList.ReleasePointerCaptures();
        pointerDragCandidate = null;
        pointerDragging = false;
        hasValidDropTarget = false;
        currentDropTargetGroupId = null;
        UpdateSidebarRebuildDeferral();
    }

    private async Task PromptCreateGroupAsync(Guid? initialVmId, Guid? sourceGroupId)
    {
        var input = new TextBox { PlaceholderText = L10n.Get("VmList_GroupName"), Text = L10n.Format("VmList_DefaultGroup", ViewModel.Groups.Count + 1) };
        input.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = L10n.Get("VmList_CreateGroup"),
            Content = input,
            PrimaryButtonText = L10n.Get("Host_Switches_CreateConfirm"),
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary && !string.IsNullOrWhiteSpace(input.Text))
        {
            await ViewModel.CreateGroupAsync(input.Text, initialVmId, sourceGroupId);
            SyncListSelectionToViewModel();
        }
    }

    private static async Task OpenVmFolderAsync(Guid vmId, string name)
    {
        await using var query = AppBackend.Current.Query.CreateScope();
        var res = await query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.ConfigurationFilePath], (Guid[])[vmId]));
        var cfgPath = res.HasData ? res.Data!.VirtualMachines.FirstOrDefault()?.Get(VmIdentityFields.ConfigurationFilePath).Value : null;
        if (string.IsNullOrWhiteSpace(cfgPath))
            throw new InvalidOperationException(L10n.Format("VmList_NoConfigPath", name));
        await FileShell.RevealInExplorerAsync(cfgPath, L10n.Format("Dev_OpenFolderFailed", cfgPath));
    }

    private void OnDashboardVmRemoved(Guid vmId)
    {
        if (stopped || Dashboard.SelectedVm?.Id != vmId) return;
        // An empty per-VM sample is only a hint. Keep the selection and drafts until the full list
        // confirms removal. Hide the dashboard's own fallback notice while checking the host.
        dashboardPaused = true;
        Dashboard.Stop();
        SyncRightPaneVisibility();
        StartSilentSidebarSync();
    }

    private void HandleVmUnregistered(Guid vmId)
    {
        if (stopped) return;
        if (deletingVmIds.Contains(vmId)) ViewModel.MarkUnregistered(vmId);
        if (AddVmView.Visibility == Visibility.Visible && AddVmView.InstallationVm == vmId)
            CloseAddVmView();
        if (Dashboard.SelectedVm?.Id == vmId)
            Dashboard.ClearRemovedVm(vmId);
        ViewModel.RemoveVm(vmId);
        SyncListSelectionToViewModel();
        SyncRightPaneVisibility();
    }

    private async Task StopForDeletionAsync(IHyperVBackend backend, VmListItem vm, CancellationToken token)
    {
        var response = await Task.Run(async () =>
        {
            await using var query = backend.Query.CreateScope();
            return await query.QueryAsync(new VmQueryRequest((VmQueryField[])[VmIdentityFields.State], (Guid[])[vm.Id]), token);
        }, token).WaitAsync(token);
        if (!response.HasData) throw new BackendOperationException(response);
        var row = response.Data.VirtualMachines.FirstOrDefault(r => Guid.TryParse(r.Key, out var id) && id == vm.Id);
        if (row == null || row.Get(VmIdentityFields.State) is not { HasValue: true } state)
            throw new InvalidOperationException(L10n.Get("VmList_StateUnavailable"));
        if (state.Value is VmState.PoweredOff or VmState.Saved) return;
        if (state.Value is not (VmState.Running or VmState.Suspended))
            throw new InvalidOperationException(L10n.Get("Err_InvalidState"));

        token.ThrowIfCancellationRequested();
        var shutdown = await backend.Lifecycle.ExecuteControlActionAsync(vm.Id, VmPowerAction.Stop);
        ViewModel.Cache.Invalidate(vm.Id);
        if (!shutdown.Success)
        {
            if (!VmPowerFallback.CanEscalate(shutdown)) throw new BackendOperationException(shutdown);
            token.ThrowIfCancellationRequested();
            if (XamlRoot == null || !await VmPowerFallback.ConfirmForceTurnOffAsync(
                    XamlRoot, ActualTheme, vm.Name, CoreMessageResolver.ResolveError(shutdown)))
                throw new OperationCanceledException();
            token.ThrowIfCancellationRequested();
            var turnOff = await backend.Lifecycle.ExecuteControlActionAsync(vm.Id, VmPowerAction.TurnOff);
            if (!turnOff.Success) throw new BackendOperationException(turnOff);
        }
    }

    private async Task ShowDeleteVmDialogAsync(VmListItem vm)
    {
        if (stopped || dashboardPaused || deletingVmIds.Contains(vm.Id)) return;
        var backend = AppBackend.Current;
        var deleteDisksCheck = new CheckBox
        {
            Content = L10n.Get("VmList_DeleteFiles")
        };
        var previewPanel = new StackPanel { Spacing = 6, Visibility = Visibility.Collapsed };
        var previewList = new StackPanel { Spacing = 4 };
        var previewScroll = new ScrollViewer { Content = previewList };
        var previewBorder = new Border
        {
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            MaxHeight = 160,
            Child = previewScroll
        };
        if (Application.Current.Resources.TryGetValue("VmStrokeBrush", out var stroke) && stroke is Brush sb)
            previewBorder.BorderBrush = sb;
        if (Application.Current.Resources.TryGetValue("SubtleFillColorSecondaryBrush", out var bg) && bg is Brush bgb)
            previewBorder.Background = bgb;
        previewPanel.Children.Add(previewBorder);

        var body = new StackPanel { Spacing = 12, MinWidth = 380 };
        body.Children.Add(deleteDisksCheck);
        body.Children.Add(previewPanel);

        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = L10n.Format("VmList_DeleteVmTitle", vm.Name),
            Content = body,
            PrimaryButtonText = L10n.Get("VmList_ConfirmDelete"),
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None
        };

        HashSet<string>? confirmedDisks = null, confirmedConfigs = null, confirmedRetained = null;
        using var dialogCts = new CancellationTokenSource();
        CancellationTokenSource? checkCts = null;
        void PreviewError(string message)
        {
            dialog.IsPrimaryButtonEnabled = false;
            previewList.Children.Clear();
            previewList.Children.Add(new TextBlock { Text = message, FontSize = 12, TextWrapping = TextWrapping.Wrap });
        }

        async Task<bool> LoadPreviewAsync(bool verify)
        {
            dialog.IsPrimaryButtonEnabled = false;
            checkCts?.Cancel();
            checkCts?.Dispose();
            checkCts = CancellationTokenSource.CreateLinkedTokenSource(dialogCts.Token);
            var token = checkCts.Token;

            if (!verify)
            {
                previewList.Children.Clear();
                previewList.Children.Add(new TextBlock { Text = L10n.Get("VmList_InspectingFiles"), FontSize = 12, Opacity = 0.7 });
            }
            BackendResult<VmDeleteService.PurgePreview> preview;
            try { preview = await backend.Lifecycle.PreviewPurgeAsync(vm.Id).WaitAsync(token); }
            catch (Exception) when (token.IsCancellationRequested) { return false; }
            if (token.IsCancellationRequested || deleteDisksCheck.IsChecked != true) return false;
            if (!preview.HasData)
            {
                PreviewError(CoreMessageResolver.ResolveError(preview));
                return false;
            }
            var data = preview.Data;
            if (verify && confirmedDisks?.SetEquals(data.DiskFiles) == true &&
                confirmedConfigs?.SetEquals(data.ConfigFiles) == true &&
                confirmedRetained?.SetEquals(data.RetainedDiskFiles) == true)
                return true;

            previewList.Children.Clear();
            if (verify)
            {
                previewList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("Err_SettingsChangedDuringEdit"), FontSize = 12, TextWrapping = TextWrapping.Wrap
                });
                previewScroll.ChangeView(null, 0, null, true);
            }
            var paths = data.DiskFiles.Concat(data.ConfigFiles).ToArray();
            var retained = data.RetainedDiskFiles;
            var depIssues = data.DiskDependencyIssues;
            if (paths.Length == 0)
            {
                previewList.Children.Add(new TextBlock { Text = L10n.Get("VmList_NoFiles"), FontSize = 12, Opacity = 0.7 });
            }
            foreach (var p in paths)
            {
                string sizeText = "";
                try { if (File.Exists(p)) sizeText = FormatBytes(new FileInfo(p).Length); }
                catch (Exception ex) { AppDiagnostics.Failure("VirtualMachines", "FileSizeReadFailed", ex, TraceEventType.Warning); }
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var pathTb = new TextBlock { Text = p, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTipService.SetToolTip(pathTb, p);
                var sizeTb = new TextBlock { Text = sizeText, FontSize = 12, Opacity = 0.7 };
                Grid.SetColumn(pathTb, 0);
                Grid.SetColumn(sizeTb, 1);
                row.Children.Add(pathTb);
                row.Children.Add(sizeTb);
                previewList.Children.Add(row);
            }
            if (retained.Count > 0)
            {
                previewList.Children.Add(new TextBlock
                {
                    Text = L10n.Get("VmList_RetainedDisksHeader"),
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Margin = new Thickness(0, paths.Length > 0 ? 8 : 4, 0, 2),
                    TextWrapping = TextWrapping.Wrap
                });
                foreach (var p in retained)
                {
                    var pathTb = new TextBlock
                    {
                        Text = p,
                        FontSize = 12,
                        Opacity = 0.75,
                        TextTrimming = TextTrimming.CharacterEllipsis
                    };
                    ToolTipService.SetToolTip(pathTb, p);
                    previewList.Children.Add(pathTb);
                }
            }
            foreach (var issue in depIssues)
            {
                previewList.Children.Add(new TextBlock
                {
                    Text = CoreMessageResolver.CleanDisplayText(issue),
                    FontSize = 12,
                    Opacity = 0.75,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            confirmedDisks = data.DiskFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            confirmedConfigs = data.ConfigFiles.ToHashSet(StringComparer.OrdinalIgnoreCase);
            confirmedRetained = retained.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (verify && dialog.IsLoaded)
            {
                // Don't let a second click from the original double-click approve a changed list.
                await Task.Delay(500, token);
            }
            dialog.IsPrimaryButtonEnabled = paths.Length > 0;
            return false;
        }

        deleteDisksCheck.Checked += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            dialog.PrimaryButtonText = L10n.Get("VmList_ConfirmPurge");
            previewPanel.Visibility = Visibility.Visible;
            await LoadPreviewAsync(verify: false);
        }, PreviewError);

        deleteDisksCheck.Unchecked += (_, _) =>
        {
            checkCts?.Cancel();
            confirmedDisks = confirmedConfigs = confirmedRetained = null;
            dialog.IsPrimaryButtonEnabled = true;
            dialog.PrimaryButtonText = L10n.Get("VmList_ConfirmDelete");
            previewPanel.Visibility = Visibility.Collapsed;
        };

        dialog.PrimaryButtonClick += async (_, args) =>
        {
            if (deleteDisksCheck.IsChecked != true) return;
            args.Cancel = true;
            if (!dialog.IsPrimaryButtonEnabled || !deleteDisksCheck.IsEnabled) return;
            var deferral = args.GetDeferral();
            deleteDisksCheck.IsEnabled = false;
            try
            {
                await UiEvent.RunAsync(async () => args.Cancel = !await LoadPreviewAsync(verify: true), PreviewError);
            }
            finally
            {
                deleteDisksCheck.IsEnabled = true;
                deferral.Complete();
            }
        };

        void CancelDialog(object sender, RoutedEventArgs args) => dialogCts.Cancel();
        Unloaded += CancelDialog;
        VmDeletionResult result;
        bool deleting = false;
        try
        {
            bool purge;
            while (true)
            {
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || dialogCts.IsCancellationRequested || stopped) return;
                if (!deleting)
                {
                    if (!deletingVmIds.Add(vm.Id)) return;
                    deleting = true;
                    UpdateSidebarRebuildDeferral();
                }
                purge = deleteDisksCheck.IsChecked == true;
                if (!ReferenceEquals(backend, AppBackend.Current) || dashboardPaused ||
                    (Dashboard.SelectedVm?.Id == vm.Id && !Dashboard.PowerWork.IsCompleted))
                    throw new InvalidOperationException(L10n.Get("Err_InvalidState"));
                await StopForDeletionAsync(backend, vm, dialogCts.Token);
                dialogCts.Token.ThrowIfCancellationRequested();
                // State queries, shutdown and force-off confirmation can all outlast the original preview.
                if (!purge || await LoadPreviewAsync(verify: true)) break;
                dialogCts.Token.ThrowIfCancellationRequested();
            }
            dialogCts.Token.ThrowIfCancellationRequested();
            if (stopped || dashboardPaused || !ReferenceEquals(backend, AppBackend.Current)) return;
            if (Dashboard.SelectedVm?.Id == vm.Id && !Dashboard.PowerWork.IsCompleted)
                throw new InvalidOperationException(L10n.Get("Err_InvalidState"));
            ListNoticeBanner.Hide();
            // Hyper-V 完成注销后立即移出左侧列表并切走详情页，不等后续大磁盘删除或配置还原收尾。
            void OnUnregistered() => DispatcherQueue.TryEnqueue(() => HandleVmUnregistered(vm.Id));
            result = purge
                ? await backend.Lifecycle.PurgeVmAsync(vm.Name, vm.Id, OnUnregistered)
                : await backend.Lifecycle.DeleteVmAsync(vm.Name, vm.Id, OnUnregistered);
            if (result.RegistrationState == VmRegistrationState.Unregistered)
                HandleVmUnregistered(vm.Id);
        }
        finally
        {
            Unloaded -= CancelDialog;
            dialogCts.Cancel();
            checkCts?.Dispose();
            if (deleting)
            {
                deletingVmIds.Remove(vm.Id);
                ViewModel.ClearUnregisteredSuppression(vm.Id);
                UpdateSidebarRebuildDeferral();
            }
        }
        if (result.Success || result.RegistrationState != VmRegistrationState.Registered)
        {
            await (ViewModel.RefreshCommand.ExecutionTask ?? Task.CompletedTask);
            await ViewModel.RefreshCommand.ExecuteAsync(null);
            SyncListSelectionToViewModel();
            SyncRightPaneVisibility();
        }
        if (!result.Success)
        {
            var mainPresented = string.IsNullOrWhiteSpace(result.Error)
                ? null
                : CoreMessageResolver.PresentRaw(result.Error);
            var cleanupPresented = string.IsNullOrWhiteSpace(result.CleanupError)
                ? null
                : CoreMessageResolver.PresentRaw(result.CleanupError);
            string main = L10n.Format("VmList_DeleteFailed", vm.Name);
            string summary = result.RegistrationState == VmRegistrationState.Unregistered
                ? L10n.Format("VmList_RemovedCleanup", vm.Name) : main;
            string detail = cleanupPresented == null
                ? (mainPresented?.Detail ?? main)
                : $"{mainPresented?.Detail ?? main}\n{cleanupPresented.Detail}";
            ListNoticeBanner.Show(summary, result.RegistrationState == VmRegistrationState.Unregistered
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Error, detail: detail);
        }
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / 1073741824.0:0.##} GB";
        if (bytes >= 1024L * 1024) return $"{bytes / 1048576.0:0.#} MB";
        if (bytes >= 1024L) return $"{bytes / 1024.0:0} KB";
        return $"{bytes} B";
    }

    private void UpdateSidebarRebuildDeferral() => ViewModel.SetSidebarRebuildDeferred(
        stopped || (activeRenameBox?.Visibility == Visibility.Visible) || pointerDragging || deletingVmIds.Count > 0);

    private bool CanSyncSidebar => loadedOnce || ViewModel.ListIssue != null;

    private void SyncSidebarTimerState()
    {
        bool shouldRun = pageActive && windowVisible && !stopped && CanSyncSidebar;
        if (!shouldRun)
        {
            sidebarSyncTimer.Stop();
            return;
        }
        if (!sidebarSyncTimer.IsRunning)
            sidebarSyncTimer.Start();
    }

    private void StartSilentSidebarSync()
    {
        if (!pageActive || !windowVisible || stopped || !CanSyncSidebar || ViewModel.RefreshCommand.IsRunning) return;
        if (silentSyncCts is { IsCancellationRequested: false }) return;
        var cts = new CancellationTokenSource();
        silentSyncCts = cts;
        silentSyncTask = RunSilentSidebarSyncAsync(silentSyncTask, cts);
    }

    private async Task RunSilentSidebarSyncAsync(Task previous, CancellationTokenSource cts)
    {
        var token = cts.Token;
        try
        {
            try { await previous; }
            catch (OperationCanceledException) { }
            token.ThrowIfCancellationRequested();
            if (!pageActive || !windowVisible || stopped) return;
            bool updated = await ViewModel.SilentRefreshAsync(token);
            token.ThrowIfCancellationRequested();
            if (updated && !stopped && IsLoaded)
            {
                SyncListSelectionToViewModel();
                SyncRightPaneVisibility();
                if (AddVmView.Visibility != Visibility.Visible)
                    await WindowsInstallCoordinator.RecoverAsync(ViewModel.Items.Select(m => m.Id));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Diagnostics.AppDiagnostics.Failure("VmSidebar", "SilentSyncFailed", ex);
        }
        finally
        {
            if (ReferenceEquals(silentSyncCts, cts)) silentSyncCts = null;
            cts.Dispose();
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (stopped) return;
        pageActive = true;
        WindowsInstallCoordinator.Changed -= OnInstallChanged;
        WindowsInstallCoordinator.Changed += OnInstallChanged;
#if DEBUG
        if (ExHyperV.App.Diagnostics.DebugUiSnapshot.ActiveFixture is { } activeFixture)
        {
            ApplyDebugSnapshotFixtureSidebar(activeFixture);
            return;
        }
#endif
        if (CanSyncSidebar && (AddVmView.Visibility == Visibility.Visible || dashboardPaused))
        {
            if (AddVmView.Visibility == Visibility.Visible && AddVmView.InstallationVm is { } installVm &&
                WindowsInstallCoordinator.Current(installVm) is { } current)
                OpenSession(current);
            SyncSidebarTimerState();
            StartSilentSidebarSync();
            return;
        }
        if (loadedOnce && ViewModel.HasLoadedOnce)
        {
            if (ViewModel.Selected is { } vm && ReferenceEquals(vm, Dashboard.SelectedVm))
            {
                SetImmersiveMode(Dashboard.IsSettingsImmersive);
                Dashboard.ResumeMonitoring(vm.Id);
                Dashboard.NotifyWindowFocused();
            }
            else
            {
                await Dashboard.SelectAsync(ViewModel.Selected);
            }
            SyncSidebarTimerState();
            StartSilentSidebarSync();
            return;
        }
        await ViewModel.RefreshCommand.ExecuteAsync(null);
        if (stopped) return;
        loadedOnce = ViewModel.HasLoadedOnce;
        if (ViewModel.ListIssue == null)
            await WindowsInstallCoordinator.RecoverAsync(ViewModel.Items.Select(m => m.Id));
        if (ViewModel.ListIssue == null && ViewModel.Selected is { } selected && WindowsInstallCoordinator.Current(selected.Id) is { } recovered &&
            WindowsInstallCoordinator.Active(recovered.Status)) OpenSession(recovered);
        SyncListSelectionToViewModel();
        SyncRightPaneVisibility();
        SyncSidebarTimerState();
    }, ShowNotice);

    private async void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        args.Handled = true;
        ListNoticeBanner.Hide();
        if (ViewModel.RefreshCommand.CanExecute(null)) await ViewModel.RefreshCommand.ExecuteAsync(null);
    }, ShowNotice);

    internal async Task PrepareCloseAsync()
    {
        await AddVmView.PrepareCloseAsync();
        await Dashboard.PrepareCloseAsync();
    }

    public async Task StopAsync()
    {
        // 建机向导或设置页可能因在途建机、待核实或待清理的操作拒绝离开，此前不能终止仍需使用的查询缓存。
        await AddVmView.StopAsync();
        await Dashboard.StopAsync();
        stopped = true;
        pageActive = false;
        sidebarSyncTimer.Stop();
        UpdateSidebarRebuildDeferral();
        silentSyncCts?.Cancel();
        ViewModel.Cancel();
        try { await UiEvent.WaitBoundedAsync(silentSyncTask, UiEvent.ShutdownDrainTimeout, "VmPage.SilentSync"); }
        catch (OperationCanceledException) { }
        await UiEvent.WaitBoundedAsync(ViewModel.RefreshCommand.ExecutionTask, UiEvent.ShutdownDrainTimeout, "VmPage.Refresh");
        await ViewModel.DisposeAsync();
        Dashboard.Stop();
    }

    internal void ExitFullscreen() => Dashboard.ExitFullscreen();

    internal void SetImmersiveMode(bool immersive)
    {
        VmListPanel.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        VmListColumn.Width = immersive ? new GridLength(0) : new GridLength(216);
        PageRoot.ColumnSpacing = immersive ? 0 : 12;
        PageRoot.Margin = immersive ? new Thickness(0) : new Thickness(12);
        ImmersiveRequested?.Invoke(immersive);
    }

#if DEBUG
    internal async Task EnsureReadyForSnapshotAsync()
    {
        if (ExHyperV.App.Diagnostics.DebugUiSnapshot.ActiveFixture != null)
        {
            ViewModel.Cancel();
            if (ViewModel.RefreshCommand.ExecutionTask is { } activeTask)
            {
                try { await activeTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                catch { }
            }
            return;
        }
        if (!loadedOnce)
        {
            await Task.Delay(150);
        }
        if (ViewModel.RefreshCommand.ExecutionTask is { } task)
        {
            try { await task.WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { }
        }
    }

    internal async Task OpenWizardForSnapshotAsync(string stage)
    {
        await EnsureReadyForSnapshotAsync();
        Dashboard.Stop();
        AddVmView.Visibility = Visibility.Visible;
        SyncRightPaneVisibility();
        await AddVmView.ApplyDebugSnapshotAsync(stage);
    }

    internal async Task ShowOverviewForSnapshotAsync()
    {
        await EnsureReadyForSnapshotAsync();
        CloseAddVmView();
        if (ExHyperV.App.Diagnostics.DebugUiSnapshot.ActiveFixture is { } activeFixture)
        {
            ApplyDebugSnapshotFixtureSidebar(activeFixture);
            Dashboard.EnsureDebugOverviewBaseline();
            return;
        }
        if (ViewModel.Selected != null)
        {
            await Dashboard.SelectAsync(ViewModel.Selected);
            await Task.Delay(350);
        }
    }

    internal async Task ShowDashboardPreviewSnapshotAsync()
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowPreviewHoverSnapshotAsync();
    }

    internal async Task ShowPreviewStandbySnapshotAsync()
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowPreviewStandbySnapshotAsync();
    }

    internal async Task ShowMemorySnapshotAsync()
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowMemorySnapshotAsync();
    }

    internal async Task ShowGpuSelectSnapshotAsync(string key)
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowGpuSelectSnapshotAsync(key);
    }

    internal async Task ShowGpuDeploymentSnapshotAsync(string stage)
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowGpuDeploymentSnapshotAsync(stage);
    }

    internal async Task ShowVmTabSnapshotAsync(string topKey, string? subKey = null)
    {
        await ShowOverviewForSnapshotAsync();
        await Dashboard.ShowTabForSnapshotAsync(topKey, subKey);
    }
#endif
}
