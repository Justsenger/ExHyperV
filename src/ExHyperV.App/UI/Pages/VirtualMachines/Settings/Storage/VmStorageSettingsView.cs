using System.Diagnostics;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Backend;
using System.Collections.Concurrent;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Storage;
using Windows.System;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;

public sealed partial class VmStorageSettingsView : VmSettingsView
{
    private static readonly ConcurrentDictionary<Guid, string> unresolvedChanges = new();
    private readonly StackPanel page = new() { Spacing = 8 };
    private readonly ContentControl pivot = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 16, 12), Visibility = Visibility.Collapsed };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly HashSet<string> expanded = [];
    private IReadOnlyList<VmStorageAttachment> attachments = [];
    private int generation;
    private VmState powerState;
    private bool snapshotKnown;
    private AddDraft? adding;
    private DetailDraft? editing;
    private StorageTask? taskView;
    private ContentDialog? activeDialog;
    private readonly DraftProbe draftProbe = new();
    private readonly DispatcherTimer passthroughPollTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private EventHandler<object>? passthroughPollHandler;
    private bool passthroughPollBusy;
    private readonly DispatcherTimer fileSizePollTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly List<Action> updateSizeLabels = [];
    private bool fileSizePollBusy;

    private void StopPassthroughPoll()
    {
        passthroughPollTimer.Stop();
        if (passthroughPollHandler != null)
        {
            passthroughPollTimer.Tick -= passthroughPollHandler;
            passthroughPollHandler = null;
        }
    }

    public VmStorageSettingsView(Guid vmId) : base(vmId)
    {
        var layout = new Grid();
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new());
        layout.Children.Add(pivot);
        scroll.Content = page;
        scroll.Padding = new Thickness(0, 0, 16, 16);
        Grid.SetRow(scroll, 1);
        layout.Children.Add(scroll);
        SetBody(layout, handlesScrolling: true);
        ActualThemeChanged += (_, _) =>
        {
            if (!IsStopped && (snapshotKnown || taskView != null || adding != null || editing != null)) Render();
        };
        fileSizePollTimer.Tick += async (_, _) => await RefreshFileSizesAsync();
        Loaded += (_, _) =>
        {
            UpdateFileSizePolling();
            if (fileSizePollTimer.IsEnabled) _ = RefreshFileSizesAsync();
        };
        Unloaded += (_, _) => fileSizePollTimer.Stop();
    }

    private static bool IsLocalVirtualFile(VmStorageAttachment d) =>
        !Physical(d) && d.DiskType != "Empty" && !string.IsNullOrWhiteSpace(d.PathOrDiskNumber);

    private void UpdateFileSizePolling()
    {
        bool active = !IsStopped && IsLoaded && snapshotKnown
            && adding == null && editing == null && taskView == null
            && attachments.Any(IsLocalVirtualFile);
        if (active)
        {
            if (!fileSizePollTimer.IsEnabled) fileSizePollTimer.Start();
        }
        else if (fileSizePollTimer.IsEnabled)
        {
            fileSizePollTimer.Stop();
        }
    }

    private async Task RefreshFileSizesAsync()
    {
        if (fileSizePollBusy || IsStopped || adding != null || editing != null || taskView != null) return;
        var snapshot = attachments;
        var targets = snapshot
            .Where(IsLocalVirtualFile)
            .Select(item => (Item: item, Path: item.PathOrDiskNumber!))
            .ToArray();
        if (targets.Length == 0) return;

        fileSizePollBusy = true;
        try
        {
            var observed = await Task.Run(() =>
            {
                var updates = new List<(VmStorageAttachment Item, long Length)>(targets.Length);
                foreach (var (item, path) in targets)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.Exists) updates.Add((item, info.Length));
                    }
                    catch (Exception ex) { AppDiagnostics.FailureOnce("Storage", "DiskSizeReadFailed", ex, TraceEventType.Warning); }
                }
                return updates;
            });
            if (IsStopped || !ReferenceEquals(snapshot, attachments)) return;
            bool changed = false;
            foreach (var (item, length) in observed)
            {
                if (item.FileSizeBytes == length) continue;
                item.FileSizeBytes = length;
                item.DiskSizeGiB = length / 1073741824d;
                changed = true;
            }
            if (changed)
            {
                foreach (var update in updateSizeLabels) update();
            }
        }
        finally
        {
            fileSizePollBusy = false;
        }
    }

    private bool CanWrite => snapshotKnown && !IsStopped && !unresolvedChanges.ContainsKey(VmId);
    private bool IsNotPoweredOff => powerState != VmState.PoweredOff;
    private bool CanAddInPowerState => powerState is VmState.PoweredOff or VmState.Running;

    private Task UnlockAndReloadAsync()
    {
        unresolvedChanges.TryRemove(VmId, out _);
        SettingsCache.Invalidate(VmId, VmSettingsCache.StorageItems);
        return RunAsync(LoadAsync);
    }

    private Border UnresolvedChangesBanner(string warning) =>
        Banner(warning, InfoBarSeverity.Error, InlineCommand(L10n.Get("Action_RefreshStatus"), () => _ = UnlockAndReloadAsync()));

    protected override bool CanRevalidate => adding == null && editing == null && taskView == null;

    protected override async Task LoadAsync()
    {
        if (!snapshotKnown)
        {
            SetHeaderTrailingAction(null);
            page.Children.Clear();
            if (unresolvedChanges.TryGetValue(VmId, out var warning)) page.Children.Add(UnresolvedChangesBanner(warning));
        }
        try
        {
            await PresentSettingsAsync(VmSettingsCache.StorageItems, snapshot =>
            {
                ApplySnapshot(snapshot);
                if (adding == null && editing == null && taskView == null) Render();
                else ShowList();
            });
        }
        catch (Exception ex) when (!IsStopped && ex is not OperationCanceledException)
        {
            pivot.Content = null;
            pivot.Visibility = Visibility.Collapsed;
            page.Children.Clear();
            if (unresolvedChanges.TryGetValue(VmId, out var warning)) page.Children.Add(UnresolvedChangesBanner(warning));
            page.Children.Add(Banner(L10n.Get("Storage_LoadDevicesFailed") + CoreMessageResolver.ResolveException(ex), InfoBarSeverity.Error));
            SetHeaderTrailingAction(Command(L10n.Get("Storage_Rescan"), () => _ = RunAsync(LoadAsync)));
            return;
        }
    }

    // Explicit reinspections and pre-write slot/identity checks always read the host.
    private async Task ReadSnapshotAsync()
    {
        snapshotKnown = false;
        ApplySnapshot(await SettingsCache.LoadAsync(VmId, VmSettingsCache.StorageItems, CancellationToken, forceRefresh: true));
    }

    private void ApplySnapshot(DeviceSettings<List<VmStorageAttachment>> snapshot)
    {
        attachments = snapshot.Items;
        generation = snapshot.Context.Generation;
        powerState = snapshot.Context.State;
        snapshotKnown = true;
    }

    private static T Data<T>(BackendResult<T> result) => result.HasData ? result.Data!
        : throw new BackendOperationException(BackendResult.FromFailure(result));

    private static BackendResult Failure<T>(BackendResult<T> result) =>
        BackendResult.FromFailure(result);

    public override async Task StopAsync()
    {
        StopPassthroughPoll();
        fileSizePollTimer.Stop();
        activeDialog?.Hide();
        try { await base.StopAsync(); }
        finally
        {
            // The base can keep the page open to report a failure that arrived during navigation.
            if (!IsStopped) Render();
        }
    }

    private async Task<bool> ConfirmAsync(string title, string description, string path, string confirmText)
    {
        if (IsStopped || XamlRoot == null || activeDialog != null) return false;
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(new TextBlock
        {
            Text = description,
            TextWrapping = TextWrapping.Wrap
        });
        if (!string.IsNullOrWhiteSpace(path))
        {
            content.Children.Add(new TextBlock
            {
                Text = path,
                FontSize = 12,
                FontFamily = new FontFamily("Consolas, Cascadia Mono"),
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                TextWrapping = TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            });
        }
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = title,
            Content = new ScrollViewer { MaxHeight = 320, Content = content },
            PrimaryButtonText = confirmText,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = ContentDialogButton.None
        };
        activeDialog = dialog;
        try { return await dialog.ShowAsync() == ContentDialogResult.Primary && !IsStopped; }
        finally { if (ReferenceEquals(activeDialog, dialog)) activeDialog = null; }
    }

    private void ShowList()
    {
        draftProbe.Cancel();
        editing?.Cancel();
        adding = null;
        editing = null;
        taskView = null;
        Render();
        scroll.ChangeView(null, 0, null, true);
    }

    private void Render()
    {
        if (IsStopped) return;
        if (adding == null) StopPassthroughPoll();
        updateSizeLabels.Clear();
        SetHeaderTrailingAction(null);
        pivot.Content = null;
        page.Children.Clear();
        if (unresolvedChanges.TryGetValue(VmId, out var warning))
            page.Children.Add(UnresolvedChangesBanner(warning));
        if (taskView != null) RenderTask(taskView);
        else if (adding != null) RenderAdd(adding);
        else if (editing != null) RenderDetails(editing);
        else RenderList();
        pivot.Visibility = pivot.Content != null ? Visibility.Visible : Visibility.Collapsed;
        UpdateFileSizePolling();
    }

    private void RenderList()
    {
        bool empty = attachments.Count == 0;
        var addBadge = new Border
        {
            Width = 36, Height = 36, CornerRadius = new(4),
            Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            Child = new FontIcon
            {
                Glyph = "\uE710",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 16,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
            }
        };
        var addLabel = new TextBlock
        {
            Text = L10n.Get("Storage_AddDevice"),
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13.5,
            FontWeight = FontWeights.Medium,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
        };
        var addRow = new Grid { ColumnSpacing = 12 };
        addRow.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        addRow.ColumnDefinitions.Add(new());
        addRow.Children.Add(addBadge);
        Grid.SetColumn(addLabel, 1);
        addRow.Children.Add(addLabel);

        var add = new Button
        {
            Content = addRow,
            Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = ThemeHelper.ThemeBrush(this, empty ? "CardBackgroundFillColorDefaultBrush" : "SubtleFillColorTertiaryBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
            BorderThickness = new(1),
            CornerRadius = new(4),
            Padding = new(16, 12, 16, 12),
            MinHeight = 64,
            IsEnabled = CanWrite
        };
        AutomationProperties.SetName(add, L10n.Get("Storage_AddDevice"));
        add.Click += (_, _) =>
        {
            if (!CanWrite) return;
            adding = new();
            Render();
            scroll.ChangeView(null, 0, null, true);
        };
        FrameworkElement addHost = add;
        if (!add.IsEnabled && unresolvedChanges.TryGetValue(VmId, out var addWarning))
            addHost = WrapDisabledTooltip(add, addWarning);
        page.Children.Add(addHost);

        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var hoverBrush = ThemeHelper.ThemeBrush(this, "SubtleFillColorTertiaryBrush");

        foreach (var item in attachments)
        {
            bool open = expanded.Contains(item.DeviceToken);
            bool emptyOptical = IsDvd(item) && !Physical(item) && !item.HasIsoMedia;
            var icon = new Border
            {
                Width = 36, Height = 36, CornerRadius = new(4),
                Opacity = emptyOptical ? 0.62 : 1,
                Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorSecondaryBrush"),
                BorderBrush = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush"),
                BorderThickness = new(1),
                Child = new FontIcon
                {
                    Glyph = IsDvd(item) ? "\uE958" : "\uEC59",
                    FontFamily = AppFonts.SegoeFluent,
                    FontSize = 17,
                    Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush")
                }
            };
            var title = new TextBlock
            {
                Text = DisplayName(item), FontSize = 15, FontWeight = FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(title, DisplayName(item));
            string status = item.IsPassthroughStale ? L10n.Get("Storage_StalePassthrough") : item.MetadataState switch
            {
                VmDiskMetadataState.Missing => L10n.Get("Storage_FileMissing"), VmDiskMetadataState.Locked => L10n.Get("Storage_MediaBusy"), _ => ""
            };
            var sizeBlock = new TextBlock
            {
                Text = FormatHeaderSizes(item), FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
            };
            if (IsLocalVirtualFile(item))
                updateSizeLabels.Add(() => sizeBlock.Text = FormatHeaderSizes(item));
            var subtitle = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            subtitle.Children.Add(sizeBlock);
            if (status.Length > 0)
            {
                subtitle.Children.Add(new TextBlock
                {
                    Text = status, FontSize = 12,
                    Foreground = ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush")
                });
            }
            var identity = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitle } };

            var gear = IconButton(this, "\uF6AA", L10n.Get("Storage_DeviceSettingsTools"), () => _ = RunAsync(() => OpenDetailsAsync(item)), useFluentFont: true);
            var media = item.HasIsoMedia
                ? IconButton(this, "\uE0BE", L10n.Get("Storage_EjectIso"), () => _ = RunAsync(() => RunSingleAsync(L10n.Get("Storage_EjectIso"),
                    () => AppBackend.Current.Settings.ModifyDvdDrivePathAsync(VmId, item, ""), openList: true)), useFluentFont: true)
                : IconButton(this, "\uF60A", L10n.Get("Storage_RemoveDevice"), () => _ = RunAsync(() => RunSingleAsync(L10n.Get("Storage_RemoveDevice"),
                    () => AppBackend.Current.Settings.RemoveDriveAsync(VmId, item), openList: true)), useFluentFont: true);
            ((FontIcon)gear.Content).FontSize = ((FontIcon)media.Content).FontSize = 16;
            gear.Tapped += (_, e) => e.Handled = true;
            media.Tapped += (_, e) => e.Handled = true;
            var condition = item.HasIsoMedia ? AppBackend.Current.Settings.GetMediaModificationCondition(item, powerState)
                : AppBackend.Current.Settings.GetRemovalCondition(item, powerState);
            media.IsEnabled = CanWrite && condition.CanModify;
            FrameworkElement mediaHost = media;
            if (!media.IsEnabled)
            {
                string? mediaLockTip = !condition.CanModify
                    ? CoreMessageResolver.ResolveConditionReason(condition)
                    : unresolvedChanges.GetValueOrDefault(VmId);
                if (!string.IsNullOrWhiteSpace(mediaLockTip))
                {
                    ToolTipService.SetToolTip(media, null);
                    mediaHost = WrapDisabledTooltip(media, mediaLockTip);
                    mediaHost.Tapped += (_, e) => e.Handled = true;
                }
            }

            void Toggle()
            {
                if (!expanded.Remove(item.DeviceToken)) expanded.Add(item.DeviceToken);
                Render();
            }
            var chevronIcon = new FontIcon
            {
                Glyph = open ? "\uE70E" : "\uE70D",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
            };
            var toggle = new Button
            {
                Width = 26, Height = 26, MinWidth = 0, MinHeight = 0, Padding = new(0),
                Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
                Content = chevronIcon
            };
            AutomationProperties.SetName(toggle, open ? L10n.Get("Pcie_Collapse") : L10n.Get("Pcie_Expand"));
            toggle.Click += (_, _) => Toggle();

            var headerGrid = Split(WithLeading(icon, identity), Actions(6, gear, mediaHost, toggle));
            var headerHost = new Border
            {
                Padding = new(16, 12, 16, 12),
                MinHeight = 64,
                Background = transparent,
                CornerRadius = open ? new CornerRadius(4, 4, 0, 0) : new CornerRadius(4),
                Child = headerGrid
            };
            headerHost.PointerEntered += (_, _) => headerHost.Background = hoverBrush;
            headerHost.PointerExited += (_, _) => headerHost.Background = transparent;
            headerHost.PointerCanceled += (_, _) => headerHost.Background = transparent;
            headerHost.Tapped += (_, e) =>
            {
                if (e.Handled) return;
                for (var node = e.OriginalSource as DependencyObject; node != null && node != headerHost; node = VisualTreeHelper.GetParent(node))
                    if (node is Button) return;
                Toggle();
            };
            page.Children.Add(CardShell(this, headerHost, open ? DeviceFacts(item) : null));
        }
    }

    private StackPanel DeviceFacts(VmStorageAttachment d, bool showStaleWarning = true)
    {
        var cells = new List<(FrameworkElement, bool)>();
        void Add(string title, string? value, bool wide = false, bool reveal = false)
        {
            cells.Add((KvTile(this, title, string.IsNullOrEmpty(value) ? L10n.Get("Common_Unavailable") : value,
                onReveal: reveal && !string.IsNullOrEmpty(value)
                    ? () => _ = RunAsync(() => RevealAsync(value)) : null), wide));
        }
        Add(L10n.Get("Storage_Source"), Physical(d) ? L10n.Get("Storage_HostPhysicalDevice") : d.DiskType == "Empty" ? L10n.Get("Storage_EmptyDvd") : L10n.Get("Storage_VirtualMediaFile"));
        Add(L10n.Get("Dev_Type"), TypeLabel(d));
        Add(L10n.Get("Storage_Slot"), L10n.Format("Storage_SlotSummary", d.ControllerType, d.ControllerNumber, d.ControllerLocation));
        if (Physical(d)) Add(L10n.Get("Dev_Serial"), d.SerialNumber);
        else if (d.DiskType != "Empty")
        {
            Add(L10n.Get("Storage_Format"), IsDvd(d) ? "ISO" : d.VhdFormat?.TrimStart('.').ToUpperInvariant());
            string fileSizeTitle = L10n.Get("Storage_FileSize");
            var fileSizeHost = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
            void UpdateFileSizeTile() => fileSizeHost.Content = KvTile(this, fileSizeTitle, FormatFileSizeDetail(d));
            UpdateFileSizeTile();
            if (IsLocalVirtualFile(d)) updateSizeLabels.Add(UpdateFileSizeTile);
            cells.Add((fileSizeHost, false));
            if (!IsDvd(d)) Add(L10n.Get("Storage_VirtualCapacity"), Size(d.VirtualCapacityGiB));
        }
        if (d.VhdType == "Differencing") Add(L10n.Get("Storage_ParentPath"), d.ParentPath, true, true);
        if (d.DiskType != "Empty") Add(L10n.Get("Storage_MediaPath"), d.PathOrDiskNumber, true, !Physical(d));
        var result = Stack();
        if (showStaleWarning && d.IsPassthroughStale) result.Children.Add(Banner(d.PassthroughStatus, InfoBarSeverity.Warning,
            Command(L10n.Get("Storage_Rescan"), () => _ = RunAsync(LoadAsync))));
        result.Children.Add(KvGrid(cells.ToArray()));
        return result;
    }

    private static bool IsDvd(VmStorageAttachment d) => d.DriveType == "DvdDrive";
    private static bool Physical(VmStorageAttachment d) => d.DiskType == "Physical";
    private static string DisplayName(VmStorageAttachment d) => Physical(d)
        ? !string.IsNullOrWhiteSpace(d.DiskModel) ? d.DiskModel : IsDvd(d) ? L10n.Get("Dev_PhysicalOpticalDrive") : L10n.Format("Storage_HostDiskNumber", d.DiskNumber)
        : string.IsNullOrWhiteSpace(d.PathOrDiskNumber) ? L10n.Get("Storage_EmptyDvd") : Path.GetFileName(d.PathOrDiskNumber);
    private static string TypeLabel(VmStorageAttachment d) => IsDvd(d) ? Physical(d) ? L10n.Get("Dev_PhysicalOpticalDrive") : L10n.Get("Dev_VirtualOpticalDrive")
        : Physical(d) ? L10n.Get("Storage_Passthrough") : d.VhdType switch { "Dynamic" => L10n.Get("Dev_VhdDynamic"), "Fixed" => L10n.Get("Dev_VhdFixed"), "Differencing" => L10n.Get("Storage_Differencing"), _ => L10n.Get("Dev_VirtualHardDisk") };
    private static string FormatHeaderSizes(VmStorageAttachment item)
    {
        if (item.DiskType == "Empty") return L10n.Get("Storage_Unmounted");
        string current = item.FileSizeBytes is long bytes
            ? ByteSizeFormatter.FormatBytes(bytes, binary: true, maxDecimals: 1)
            : Size(item.DiskSizeGiB);
        return item.VirtualCapacityGiB is double cap ? $"{current} / {Size(cap)}" : current;
    }

    private static string FormatFileSizeDetail(VmStorageAttachment d) =>
        d.FileSizeBytes is long bytes
            ? ByteSizeFormatter.FormatBytes(bytes, binary: true, maxDecimals: 2)
            : Size(d.DiskSizeGiB);

    private static string Size(double? gib) => gib is > 0
        ? ByteSizeFormatter.FormatFromGiB(gib.Value, binary: true, decimals: 1, trimTrailingZeros: false, tbThresholdGiB: 1024d)
        : L10n.Get("Storage_UnknownCapacity");

    private static Task RevealAsync(string path)
        => FileShell.RevealInExplorerAsync(path, L10n.Get("Storage_OpenFolderFailed"));
}
