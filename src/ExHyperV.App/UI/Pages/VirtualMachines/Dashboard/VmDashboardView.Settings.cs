using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Gpu;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Processor;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings.Storage;
using ExHyperV.App.UI.Pages.VirtualMachines.Settings;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{

    private sealed record SubNavItem(string? Key, string Title, string? Glyph = null, string? FontFamily = null, bool IsSeparator = false, bool IsNpuIcon = false);

    private string[] topTabKeys = [];
    private bool ShowDevicePage => AppBackend.Current.Extensions.Current?.Console == null || (Application.Current as App)?.Appearance.Settings.ShowsConsole == true;

    private SubNavItem[] GetDeviceSubItems() =>
    [
        new("gpu", L10n.Get("Dash_Sub_Gpu"), AppFonts.GpuGlyph),
        new("npu", L10n.Get("Dash_Sub_Npu"), IsNpuIcon: true),
        new("storage", L10n.Get("Dash_Sub_Storage"), "\uEDA2"),
        new("network", L10n.Get("Dash_Sub_Network"), "\uE839"),
        new("pcie", L10n.Get("Dash_Sub_Pcie"), "\uF0F5", AppFonts.FluentSystemName),
        new("vtpm", L10n.Get("Dash_Sub_Vtpm"), "\uEAD1", AppFonts.FluentSystemName),
        new("serial", L10n.Get("Dash_Sub_Serial"), "\uF6A3", AppFonts.FluentSystemName),
        .. (ShowDevicePage ? new SubNavItem[] {
            new(null, string.Empty, IsSeparator: true),
            new("usb", L10n.Get("DevicePage_Usb"), "\uECF0"),
            new("camera", L10n.Get("DevicePage_Camera"), "\uE714")
        } : [])
    ];

    private static SubNavItem[] GetAdvancedSubItems() =>
    [
        new("power", L10n.Get("Dash_Sub_Power")),
        new("security", L10n.Get("Dash_Sub_Security")),
        new("boot", L10n.Get("Dash_Sub_Boot")),
        new("console", L10n.Get("Dash_Sub_Console")),
        new("compat", L10n.Get("Dash_Sub_Other"))
    ];

    private sealed class SubViewFeedbackProxy(IDashboardFeedbackHost owner) : IDashboardFeedbackHost
    {
        public bool IsActive { get; set; }
        public UIElement? TrailingAction { get; private set; }
        public string? NoticeText { get; private set; }
        public string? NoticeDetail { get; private set; }
        public InfoBarSeverity NoticeSeverity { get; private set; } = InfoBarSeverity.Error;

        public bool HasSettingsError => IsActive ? owner.HasSettingsError : !string.IsNullOrWhiteSpace(NoticeText) && NoticeSeverity == InfoBarSeverity.Error;

        public void ShowSuccessToast(string? text = null)
        {
            if (!IsActive || HasSettingsError) return;
            owner.ShowSuccessToast(text);
        }

        public void HideSuccessToast()
        {
            if (IsActive) owner.HideSuccessToast();
        }

        public void ShowSettingsNotice(string? text, InfoBarSeverity severity = InfoBarSeverity.Error, string? detail = null)
        {
            NoticeText = text;
            NoticeDetail = detail;
            NoticeSeverity = severity;
            if (IsActive) owner.ShowSettingsNotice(text, severity, detail);
        }

        public void ClearSettingsNotice()
        {
            NoticeText = null;
            NoticeDetail = null;
            if (IsActive) owner.ClearSettingsNotice();
        }

        public void SetPageTabsTrailingAction(UIElement? content)
        {
            TrailingAction = content;
            if (IsActive) owner.SetPageTabsTrailingAction(content);
        }
    }

    private sealed class CachedSubView
    {
        public required string Key { get; init; }
        public required VmSettingsView View { get; init; }
        public required UIElement Content { get; init; }
        public required SubViewFeedbackProxy Feedback { get; init; }
        public required Action Detach { get; init; }
        public bool Busy { get; set; }
    }

    private readonly Dictionary<string, CachedSubView> subViewCache = new(StringComparer.Ordinal);
    private CachedSubView? activeSubView;
    private Guid subViewCacheVmId;
    private string subViewCacheTopKey = "";

    private Func<Task>? stopSettings;
    private Action? detachSettingsProgress;
    private readonly List<Task> settingsWork = [];
    internal bool IsSettingsImmersive => settingsImmersive;
    private int processorSection;
    private int memorySection;
    private VmSettingsView? sectionedSettings;
    private Task? closingSettings;
    private bool navigatingSettings;
    private bool selectingSettings;
    private bool selectingTopTab;
    private string activeTopKey = "overview";
    private string activeDeviceSubKey = "gpu";
    private string activeAdvancedSubKey = "power";

    private void InitializeNavigation()
    {
        RefreshTabs();
        PageTabs.AttachHorizontalScroll(PageTabsScroll);
        PageTabs.SelectionChanged += OnPageTabSelectionChanged;
    }

    private void RefreshTabs()
    {
        topTabKeys = ["overview", "processor", "memory", "devices", "checkpoints", "advanced"];
        string[] titles = [
            L10n.Get("Dash_Tab_Overview"),
            L10n.Get("Dash_Tab_Processor"),
            L10n.Get("Dash_Tab_Memory"),
            L10n.Get("Dash_Tab_Devices"),
            L10n.Get("Dash_Tab_Checkpoints"),
            L10n.Get("Dash_Tab_Advanced")];
        PageTabs.SetItems(titles);
        PageTabs.SetIcons(
            new("\uE9D9"),
            new("\uF58E", Rotation: 90),
            new(AppFonts.MemoryGlyph),
            new("\uF0E2"),
            new("\uE1DF", AppFonts.FluentSystemName),
            new("\uEC7A"));
        SelectTab(Math.Max(0, Array.IndexOf(topTabKeys, activeTopKey)));
    }

    private async void OnPageTabSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (selectingTopTab) return;
        await NavigatePageAsync(sender.SelectedIndex());
    }, message => ShowError(message));

    private void SelectTab(int index)
    {
        if (index < 0 || index >= PageTabs.Items.Count) return;
        bool previous = selectingTopTab;
        selectingTopTab = true;
        try { PageTabs.Select(index); }
        finally { selectingTopTab = previous; }
    }

    private Task JumpToSettingsAsync(string topKey, string? subKey = null)
    {
        int index = Array.IndexOf(topTabKeys, topKey);
        return index >= 0 ? NavigatePageAsync(index, subKey) : Task.CompletedTask;
    }

    private async Task NavigatePageAsync(int index, string? subKey = null)
    {
        int activeIndex = Math.Max(0, Array.IndexOf(topTabKeys, activeTopKey));
        if (navigatingSettings || current == null || index < 0 || index >= topTabKeys.Length)
        {
            SelectTab(activeIndex);
            return;
        }
        string targetTopKey = topTabKeys[index];
        if (activeIndex == index && subKey == null) return;
        if (activeIndex == index && subKey != null)
        {
            if (targetTopKey is "processor" or "memory")
            {
                if (TryParseSectionIndex(subKey, out int sectionIndex))
                    ApplySectionSelection(targetTopKey, sectionIndex);
                return;
            }
            string currentSub = targetTopKey == "devices" ? activeDeviceSubKey : activeAdvancedSubKey;
            if (currentSub == subKey)
            {
                if (targetTopKey is "devices" or "advanced")
                    SelectDeviceRow(subKey);
                return;
            }
            await SwitchSubPageAsync(subKey);
            return;
        }

        navigatingSettings = true;
        PageTabs.IsEnabled = false;
        var vm = current;
        int version = selectionVersion;
        bool accepted = false;
        try
        {
            if (!await ConfirmLeaveUnsavedDraftAsync()
                || version != selectionVersion || !ReferenceEquals(vm, current))
                return;
            if (!await TryCloseSettingsAsync(keepSettingsAreaVisible: index > 0 && activeTopKey != "overview")
                || version != selectionVersion || !ReferenceEquals(vm, current))
                return;
            StopDeviceAccess();
            activeTopKey = targetTopKey;
            if (index > 0) OpenTopTab(targetTopKey, subKey);
            else SelectTab(0);
            accepted = true;
        }
        finally
        {
            navigatingSettings = false;
            PageTabs.IsEnabled = true;
            if (!accepted) SelectTab(Math.Max(0, Array.IndexOf(topTabKeys, activeTopKey)));
        }
    }

    private static bool TryParseSectionIndex(string? subKey, out int sectionIndex) =>
        int.TryParse(subKey, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out sectionIndex)
        && sectionIndex >= 0;

    private void ApplySectionSelection(string topKey, int sectionIndex)
    {
        int count = sectionedSettings?.SectionTitles.Count() ?? 0;
        int targetIndex = count > 0 ? Math.Clamp(sectionIndex, 0, count - 1) : Math.Max(0, sectionIndex);
        if (topKey == "processor") processorSection = targetIndex;
        else if (topKey == "memory") memorySection = targetIndex;

        if (sectionedSettings == null || SettingsNavigation.Items.Count == 0) return;
        int clamped = Math.Clamp(targetIndex, 0, SettingsNavigation.Items.Count - 1);
        selectingSettings = true;
        try { SettingsNavigation.SelectedIndex = clamped; }
        finally { selectingSettings = false; }
        sectionedSettings.ShowSection(clamped);
    }

    private async void OnSettingsSelectionChanged(object sender, SelectionChangedEventArgs args) => await UiEvent.RunAsync(async () =>
    {
        if (selectingSettings || SettingsNavigation.SelectedItem is not ListViewItem item) return;
        if (navigatingSettings)
        {
            if (item.Tag is string) RevertActiveSubSelection();
            return;
        }
        if (item.Tag is int sectionIndex && sectionedSettings != null)
        {
            if (sectionedSettings is VmProcessorSettingsView) processorSection = sectionIndex;
            else memorySection = sectionIndex;
            sectionedSettings.ShowSection(sectionIndex);
            return;
        }
        if (item.Tag is string subKey)
            await SwitchSubPageAsync(subKey);
    }, message => ShowError(message));

    private void RevertActiveSubSelection()
    {
        if (activeTopKey == "devices") SelectDeviceRow(activeDeviceSubKey);
        else if (activeTopKey == "advanced") SelectDeviceRow(activeAdvancedSubKey);
    }

    private async Task SwitchSubPageAsync(string subKey)
    {
        if (navigatingSettings || current == null || !CanOpenDevice(subKey))
        {
            RevertActiveSubSelection();
            return;
        }
        if (activeTopKey == "devices" && activeDeviceSubKey == subKey)
        {
            SelectDeviceRow(subKey);
            return;
        }
        if (activeTopKey == "advanced" && activeAdvancedSubKey == subKey)
        {
            SelectDeviceRow(subKey);
            return;
        }

        navigatingSettings = true;
        PageTabs.IsEnabled = false;
        var vm = current;
        int version = selectionVersion;
        try
        {
            if (!await ConfirmLeaveUnsavedDraftAsync()
                || version != selectionVersion || !ReferenceEquals(vm, current))
            {
                RevertActiveSubSelection();
                return;
            }
            if (activeTopKey is "devices" or "advanced" && !IsExtensionDevice(subKey) && !IsExtensionDevice(activeDeviceSubKey))
            {
                if (version != selectionVersion || !ReferenceEquals(vm, current)) return;
                if (activeTopKey == "devices")
                {
                    activeDeviceSubKey = subKey;
                    SelectDeviceRow(subKey);
                }
                else if (activeTopKey == "advanced")
                {
                    activeAdvancedSubKey = subKey;
                    SelectDeviceRow(subKey);
                }
                ActivateCachedSubView(vm, activeTopKey, subKey);
                return;
            }

            await CloseSettingsCoreAsync(keepSettingsAreaVisible: true);
            if (version != selectionVersion || !ReferenceEquals(vm, current)) return;
            if (!CanOpenDevice(subKey)) subKey = "pcie";
            if (activeTopKey == "devices")
            {
                activeDeviceSubKey = subKey;
                SelectDeviceRow(subKey);
            }
            else if (activeTopKey == "advanced")
            {
                activeAdvancedSubKey = subKey;
                SelectDeviceRow(subKey);
            }
            if (activeTopKey is "devices" or "advanced" && !IsExtensionDevice(subKey))
                ActivateCachedSubView(vm, activeTopKey, subKey);
            else
                OpenViewForKey(vm, subKey);
        }
        catch (Exception exception)
        {
            RevertActiveSubSelection();
            ShowError(CoreMessageResolver.ResolveException(exception));
        }
        finally
        {
            navigatingSettings = false;
            PageTabs.IsEnabled = true;
        }
    }

    private void OpenTopTab(string topKey, string? explicitSubKey = null)
    {
        if (current is not { } vm || stopSettings != null) return;
        if (activeTopKey == "overview" && topKey != "overview")
            MarkOverviewHidden();
        cache?.Settings.Touch(vm.Id);
        activeTopKey = topKey;

        if (topKey == "devices")
        {
            PreloadHostInventory();
            var items = GetDeviceSubItems();
            string subKey = explicitSubKey ?? activeDeviceSubKey;
            if (!items.Any(i => i.Key == subKey)) subKey = "gpu";
            if (IsExtensionDevice(subKey)) subKey = "pcie";
            activeDeviceSubKey = subKey;
            ConfigureSubNavigation(items, subKey);
            BeginDeviceAccess(vm);
            ActivateCachedSubView(vm, "devices", subKey);
        }
        else if (topKey == "advanced")
        {
            var items = GetAdvancedSubItems();
            string subKey = explicitSubKey ?? activeAdvancedSubKey;
            if (!items.Any(i => i.Key == subKey)) subKey = "power";
            activeAdvancedSubKey = subKey;
            ConfigureSubNavigation(items, subKey);
            ActivateCachedSubView(vm, "advanced", subKey);
        }
        else
        {
            if (topKey is "processor" or "memory" && TryParseSectionIndex(explicitSubKey, out int explicitSection))
            {
                if (topKey == "processor") processorSection = explicitSection;
                else memorySection = explicitSection;
            }
            OpenViewForKey(vm, topKey);
        }

        SelectTab(Array.IndexOf(topTabKeys, topKey));
        OverviewArea.Visibility = Visibility.Collapsed;
        SettingsArea.Visibility = Visibility.Visible;
        if (topKey is "devices" or "advanced")
        {
            SelectDeviceRow(topKey == "devices" ? activeDeviceSubKey : activeAdvancedSubKey);
            SettingsNavigation.UpdateLayout();
        }
    }

    private CachedSubView GetOrCreateCachedSubView(VmListItem vm, string topKey, string viewKey)
    {
        if (subViewCacheVmId != vm.Id || !string.Equals(subViewCacheTopKey, topKey, StringComparison.Ordinal))
        {
            subViewCacheVmId = vm.Id;
            subViewCacheTopKey = topKey;
        }

        if (subViewCache.TryGetValue(viewKey, out var existing))
            return existing;

        VmSettingsView view = viewKey switch
        {
            "gpu" => new VmGpuSettingsView(vm.Id),
            "storage" => new VmStorageSettingsView(vm.Id),
            "network" => new VmNetworkSettingsView(vm.Id),
            "serial" => new VmSerialPortSettingsView(vm.Id),
            "vtpm" => new VmVtpmSettingsView(vm.Id),
            "pcie" => new VmPcieSettingsView(vm.Id),
            "npu" => new VmGpuSettingsView(vm.Id, GpuDeviceKind.Npu),
            "boot" => new VmBootSettingsView(vm.Id),
            "security" => new VmSecuritySettingsView(vm.Id),
            "console" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Console),
            "power" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Power),
            "compat" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Other),
            _ => throw new ArgumentOutOfRangeException(nameof(viewKey))
        };

        var proxy = new SubViewFeedbackProxy(this);
        if (cache != null) view.SettingsCache = cache.Settings;
        view.VmDisplayName = vm.Name;
        view.ConfirmLeaveDraftAsync = ConfirmLeaveUnsavedDraftAsync;
        view.BindFeedbackHost(proxy);

        void Changed(object? sender, EventArgs args)
        {
            if (viewKey == "console") return;
            if (viewKey is "gpu" or "npu" or "pcie" or "compat" or "security")
                cache?.Settings.InvalidateCompute(vm.Id);
            cache?.Invalidate(vm.Id);
            if (!IsLoaded || current?.Id != vm.Id) return;
            EnqueueRefreshConfiguration(vm.Id);
        }

        UIElement content = view;
        if (!view.HandlesScrolling)
        {
            var fallbackScroll = new ScrollViewer
            {
                Content = view,
                Padding = new Thickness(0, 0, 16, 0),
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            content = fallbackScroll;
        }

        CachedSubView slot = null!;
        void OnBusyChanged(bool busy)
        {
            slot.Busy = busy;
            if (slot.Feedback.IsActive) SetSettingsBusy(busy);
        }

        slot = new CachedSubView
        {
            Key = viewKey,
            View = view,
            Content = content,
            Feedback = proxy,
            Detach = () =>
            {
                view.Changed -= Changed;
                view.BusyChanged -= OnBusyChanged;
            }
        };

        view.Changed += Changed;
        view.BusyChanged += OnBusyChanged;
        subViewCache[viewKey] = slot;
        return slot;
    }

    private void ActivateCachedSubView(VmListItem vm, string topKey, string viewKey)
    {
        if (activeSubView != null)
        {
            activeSubView.Feedback.IsActive = false;
            ClearSettingsNotice();
        }

        var slot = GetOrCreateCachedSubView(vm, topKey, viewKey);
        slot.View.VmDisplayName = vm.Name;
        activeSubView = slot;
        slot.Feedback.IsActive = true;
        sectionedSettings = null;
        stopSettings = StopCachedSubViewsAsync;
        detachSettingsProgress = null;

        HideSuccessToast();
        if (!string.IsNullOrWhiteSpace(slot.Feedback.NoticeText))
            ((IDashboardFeedbackHost)this).ShowSettingsNotice(slot.Feedback.NoticeText, slot.Feedback.NoticeSeverity, slot.Feedback.NoticeDetail);
        else
            ClearSettingsNotice();
        cache?.Settings.Touch(vm.Id);
        slot.View.Preload(revisit: true);
        SetSettingsBusy(slot.Busy);
        SetPageTabsTrailingAction(slot.Feedback.TrailingAction);
        SettingsHost.Content = slot.Content;
        UpdateSettingsAreaLayout();
    }

    private void PreloadHostInventory()
    {
        var inventory = ((App)Application.Current).HostInventory;
        var token = cancellation?.Token ?? CancellationToken.None;
        async Task WarmAsync()
        {
            try { await Task.WhenAll(inventory.PreloadPcie(token), inventory.PreloadGpus(token), inventory.PreloadSwitches(token)); }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Diagnostics.AppDiagnostics.Failure("HostInventory", "PreloadFailed", ex); }
        }
        settingsWork.RemoveAll(task => task.IsCompleted);
        settingsWork.Add(WarmAsync());
    }

    private async Task StopCachedSubViewsAsync()
    {
        if (subViewCache.Count == 0) return;
        var active = activeSubView;
        var all = subViewCache.Values.ToArray();

        // 先停止当前激活子页，确保离开时的未完成写操作错误能正常提示并阻止离开。
        if (active != null)
            await active.View.StopAsync();

        var others = all.Where(s => !ReferenceEquals(s, active)).ToArray();
        if (others.Length > 0)
        {
            var stopTasks = others.Select(async s =>
            {
                try { await s.View.StopAsync(); }
                catch { }
            });
            await Task.WhenAll(stopTasks);
        }

        foreach (var slot in all)
        {
            slot.Feedback.IsActive = false;
            slot.Detach();
        }
        subViewCache.Clear();
        activeSubView = null;
        subViewCacheVmId = Guid.Empty;
        subViewCacheTopKey = "";
    }

    private Guid lastNotifiedPowerVmId;
    private VmState? lastNotifiedPowerState;

    private void NotifySettingsPowerState(VmState resolvedPower)
    {
        if (current != null)
        {
            if (lastNotifiedPowerVmId == current.Id && lastNotifiedPowerState.HasValue && lastNotifiedPowerState.Value != resolvedPower)
                cache?.Settings.InvalidateVm(current.Id);
            lastNotifiedPowerVmId = current.Id;
            lastNotifiedPowerState = resolvedPower;
        }

        if (SettingsHost.Content is VmPcieSettingsView pcie)
            pcie.UpdatePowerState(resolvedPower);
        if (SettingsHost.Content is VmNetworkSettingsView network)
            network.UpdatePowerState(resolvedPower);
        if (SettingsHost.Content is VmCheckpointSettingsView checkpoint)
            checkpoint.UpdatePowerState(resolvedPower);
        if (SettingsHost.Content is VmSettingsView activeSettings)
            activeSettings.HandlePowerStateNotification(resolvedPower, isActiveView: true);

        foreach (var slot in subViewCache.Values)
        {
            if (ReferenceEquals(slot.Content, SettingsHost.Content)) continue;
            if (slot.View is VmPcieSettingsView cachedPcie) cachedPcie.UpdatePowerState(resolvedPower);
            else if (slot.View is VmNetworkSettingsView cachedNetwork) cachedNetwork.UpdatePowerState(resolvedPower);
            slot.View.HandlePowerStateNotification(resolvedPower, isActiveView: false);
        }
    }

    private void OpenViewForKey(VmListItem vm, string viewKey)
    {
        UserControl view = viewKey switch
        {
            "camera" or "usb" => new VmDeviceOperationsView(vm.Id, viewKey),
            "processor" => new VmProcessorSettingsView(vm.Id),
            "memory" => new VmMemorySettingsView(vm.Id),
            "gpu" => new VmGpuSettingsView(vm.Id),
            "storage" => new VmStorageSettingsView(vm.Id),
            "network" => new VmNetworkSettingsView(vm.Id),
            "serial" => new VmSerialPortSettingsView(vm.Id),
            "vtpm" => new VmVtpmSettingsView(vm.Id),
            "pcie" => new VmPcieSettingsView(vm.Id),
            "npu" => new VmGpuSettingsView(vm.Id, GpuDeviceKind.Npu),
            "checkpoints" => new VmCheckpointSettingsView(vm.Id),
            "boot" => new VmBootSettingsView(vm.Id),
            "security" => new VmSecuritySettingsView(vm.Id),
            "console" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Console),
            "power" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Power),
            "compat" => new VmAdvancedSettingsView(vm.Id, VmAdvancedSettingsView.Section.Other),
            _ => throw new ArgumentOutOfRangeException(nameof(viewKey))
        };

        if (view is VmSettingsView settingsView)
        {
            if (cache != null) settingsView.SettingsCache = cache.Settings;
            settingsView.VmDisplayName = vm.Name;
            settingsView.ConfirmLeaveDraftAsync = ConfirmLeaveUnsavedDraftAsync;
            settingsView.BindFeedbackHost(this);
        }
        sectionedSettings = view is VmSettingsView grouped && grouped.SectionTitles.Any() ? grouped : null;
        if (viewKey is "processor" or "memory")
            ConfigureSectionNavigation();
        else if (viewKey == "checkpoints")
            ClearSettingsNavigation();

        void Changed(object? sender, EventArgs args)
        {
            if (viewKey == "checkpoints") cache?.Settings.InvalidateVm(vm.Id);
            // The console page reads back its own settings. None are part of ConfigurationFields.
            if (viewKey == "console") return;
            cache?.Invalidate(vm.Id);
            if (!IsLoaded || current?.Id != vm.Id) return;
            EnqueueRefreshConfiguration(vm.Id);
        }

        UIElement content = view;
        switch (view)
        {
            case VmSettingsView settings:
                settings.Changed += Changed;
                stopSettings = settings.StopAsync;
                settings.BusyChanged += SetSettingsBusy;
                detachSettingsProgress = () =>
                {
                    settings.Changed -= Changed;
                    settings.BusyChanged -= SetSettingsBusy;
                };
                if (settings.HandlesScrolling)
                {
                    content = view;
                }
                else
                {
                    var fallbackScroll = new ScrollViewer
                    {
                        Content = view,
                        Padding = new Thickness(0, 0, 16, 0),
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
                    };
                    content = fallbackScroll;
                }
                break;
            case VmCheckpointSettingsView checkpoint:
                checkpoint.BindFeedbackHost(this);
                checkpoint.Changed += Changed;
                stopSettings = checkpoint.StopAsync;
                checkpoint.BusyChanged += SetSettingsBusy;
                checkpoint.FullscreenChanged += SetSettingsImmersive;
                detachSettingsProgress = () =>
                {
                    checkpoint.Changed -= Changed;
                    checkpoint.BusyChanged -= SetSettingsBusy;
                    checkpoint.FullscreenChanged -= SetSettingsImmersive;
                    SetSettingsImmersive(false);
                };
                break;
        }
        SettingsHost.Content = content;
        UpdateSettingsAreaLayout();
    }

    private void UpdateSettingsAreaLayout()
    {
        bool edgeToEdge = settingsImmersive || string.Equals(activeTopKey, "checkpoints", StringComparison.Ordinal);
        SettingsArea.Margin = edgeToEdge ? new Thickness(0) : new Thickness(16, 0, 0, 16);
    }

    internal void ExitFullscreen()
    {
        if (SettingsHost.Content is VmCheckpointSettingsView checkpoint)
            checkpoint.SetFullscreen(false);
        else
            SetSettingsImmersive(false);
    }

    private void SetSettingsImmersive(bool immersive)
    {
        if (settingsImmersive == immersive) return;
        settingsImmersive = immersive;
        SummaryCard.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        PageTabsRow.Visibility = immersive ? Visibility.Collapsed : Visibility.Visible;
        OuterFrame.BorderThickness = new Thickness(immersive ? 0 : 1);
        OuterFrame.CornerRadius = new CornerRadius(immersive ? 0 : 8);
        UpdateSettingsAreaLayout();
        ImmersiveRequested?.Invoke(immersive);
    }

    private void ConfigureSectionNavigation()
    {
        selectingSettings = true;
        try
        {
            var titles = sectionedSettings?.SectionTitles.ToArray() ?? [];
            bool sameItems = titles.Length > 0 && SettingsNavigation.Items.Count == titles.Length
                && SettingsNavigation.Items.Select((obj, idx) => obj is ListViewItem item
                    && item.Tag is int tag && tag == idx
                    && item.Content is TextBlock tb && tb.Text == titles[idx]).All(x => x);

            SettingsNavigation.Resources["ListViewItemCornerRadius"] = new CornerRadius(4);
            if (!sameItems)
            {
                SettingsNavigation.Items.Clear();
                for (int i = 0; i < titles.Length; i++)
                {
                    SettingsNavigation.Items.Add(new ListViewItem
                    {
                        Content = new TextBlock { Text = titles[i], FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center },
                        Tag = i,
                        MinHeight = 44,
                        Margin = new Thickness(0, 1, 0, 1),
                        CornerRadius = new CornerRadius(4),
                        Padding = new Thickness(14, 6, 8, 6)
                    });
                }
            }
            if (titles.Length > 0)
            {
                int index = Math.Clamp(sectionedSettings is VmProcessorSettingsView ? processorSection : memorySection, 0, titles.Length - 1);
                SettingsNavigation.SelectedIndex = index;
                sectionedSettings!.ShowSection(index);
            }
            SetSettingsNavigationVisible(titles.Length > 0, width: 144);
        }
        finally { selectingSettings = false; }
    }

    private void ConfigureSubNavigation(SubNavItem[] items, string selectedKey)
    {
        selectingSettings = true;
        try
        {
            SettingsNavigation.Resources["ListViewItemCornerRadius"] = new CornerRadius(4);
            SettingsNavigation.Items.Clear();
            ListViewItem? selectedItem = null;
            foreach (var entry in items)
            {
                if (entry.IsSeparator)
                {
                    SettingsNavigation.Items.Add(new ListViewItem
                    {
                        IsEnabled = false,
                        IsHitTestVisible = false,
                        MinHeight = 19,
                        Height = 19,
                        Padding = new Thickness(10, 9, 10, 9),
                        Content = new Border
                        {
                            Height = 1,
                            Background = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"]
                        }
                    });
                    continue;
                }

                bool hasGlyph = !string.IsNullOrEmpty(entry.Glyph);
                UIElement contentElement;
                if (hasGlyph || entry.IsNpuIcon)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
                    if (entry.IsNpuIcon)
                    {
                        var iconHost = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                        iconHost.Children.Add(AppVectorIcons.CreateNpuNavigationIcon());
                        row.Children.Add(iconHost);
                    }
                    else
                    {
                        var icon = new FontIcon { Glyph = entry.Glyph!, FontSize = 16, Width = 18, VerticalAlignment = VerticalAlignment.Center };
                        if (!string.IsNullOrEmpty(entry.FontFamily)) icon.FontFamily = AppFonts.Resolve(entry.FontFamily);
                        row.Children.Add(icon);
                    }
                    row.Children.Add(new TextBlock { Text = entry.Title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
                    contentElement = row;
                }
                else
                {
                    contentElement = new TextBlock { Text = entry.Title, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                }

                var item = new ListViewItem
                {
                    Content = contentElement,
                    Tag = entry.Key,
                    IsEnabled = !IsExtensionDevice(entry.Key),
                    Opacity = IsExtensionDevice(entry.Key) ? .45 : 1,
                    MinHeight = 44,
                    Margin = new Thickness(0, 1, 0, 1),
                    CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(14, 6, 8, 6)
                };
                SettingsNavigation.Items.Add(item);
                if (entry.Key == selectedKey) selectedItem = item;
            }
            if (selectedItem != null)
            {
                SettingsNavigation.SelectedItem = selectedItem;
                selectedItem.IsSelected = true;
            }
            SetSettingsNavigationVisible(true, width: 144);
        }
        finally { selectingSettings = false; }
    }

    private void ClearSettingsNavigation()
    {
        selectingSettings = true;
        try
        {
            SettingsNavigation.Items.Clear();
            SetSettingsNavigationVisible(false, width: 0);
        }
        finally { selectingSettings = false; }
    }

    private void SetSettingsNavigationVisible(bool visible, double width)
    {
        SettingsNavigation.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        SettingsNavigationColumn.Width = new GridLength(visible ? width : 0);
        SettingsArea.ColumnSpacing = visible ? 12 : 0;
    }

    private void SetSettingsBusy(bool busy)
    {
        SettingsLoadingBar.IsIndeterminate = busy;
        SettingsLoadingBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PageTabsTrailingHost.IsEnabled = !busy;
    }

    internal void EnqueueRefreshConfiguration(Guid id)
    {
        if (stopped) return;
        var refresh = RefreshConfigurationAsync(id);
        work.RemoveAll(task => task.IsCompleted);
        work.Add(refresh);
    }

    private Task CloseSettings(bool keepSettingsAreaVisible = false)
    {
        if (closingSettings is { IsCompleted: false } existing)
            return keepSettingsAreaVisible ? existing : TrackCollapseAfterClose(existing);
        var task = CloseSettingsCoreAsync(keepSettingsAreaVisible);
        closingSettings = task;
        settingsWork.RemoveAll(work => work.IsCompleted);
        settingsWork.Add(task);
        return task;
    }

    private Task TrackCollapseAfterClose(Task existingClose)
    {
        var task = CollapseSettingsAreaAfterCloseAsync(existingClose);
        settingsWork.RemoveAll(work => work.IsCompleted);
        settingsWork.Add(task);
        return task;
    }

    private async Task CollapseSettingsAreaAfterCloseAsync(Task existingClose)
    {
        await existingClose;
        if (stopSettings == null && activeSubView == null && SettingsHost.Content == null)
            CollapseSettingsAreaToOverview();
    }

    private void CollapseSettingsAreaToOverview()
    {
        SettingsArea.Visibility = Visibility.Collapsed;
        OverviewArea.Visibility = Visibility.Visible;
        StopDeviceAccess();
        activeTopKey = "overview";
        MarkOverviewVisible();
        UpdateSettingsAreaLayout();
    }

    private async Task CloseSettingsCoreAsync(bool keepSettingsAreaVisible)
    {
        SettingsHost.IsEnabled = false;
        try
        {
            if (stopSettings != null) await stopSettings();
            SetPageTabsTrailingAction(null);
            HideSuccessToast();
            ClearSettingsNotice();
            detachSettingsProgress?.Invoke();
            detachSettingsProgress = null;
            SetSettingsBusy(false);
            stopSettings = null;
            sectionedSettings = null;
            SettingsHost.Content = null;
            if (!keepSettingsAreaVisible)
                CollapseSettingsAreaToOverview();
        }
        finally { SettingsHost.IsEnabled = true; }
    }

    private void DiscardSettingsForRemovedVm()
    {
        SetPageTabsTrailingAction(null);
        HideSuccessToast();
        ClearSettingsNotice();
        DashboardNoticeBanner.Hide();
        detachSettingsProgress?.Invoke();
        detachSettingsProgress = null;
        SetSettingsImmersive(false);
        SetSettingsBusy(false);

        if (subViewCache.Count > 0)
        {
            var cachedSlots = subViewCache.Values.ToArray();
            subViewCache.Clear();
            activeSubView = null;
            subViewCacheVmId = Guid.Empty;
            subViewCacheTopKey = "";
            foreach (var slot in cachedSlots)
            {
                slot.Feedback.IsActive = false;
                slot.Detach();
                _ = UiEvent.RunAsync(async () => { try { await slot.View.StopAsync(); } catch { } }, _ => { });
            }
        }
        else
        {
            activeSubView = null;
        }

        if (stopSettings != null)
        {
            var pendingStop = stopSettings;
            stopSettings = null;
            _ = UiEvent.RunAsync(async () => { try { await pendingStop(); } catch { } }, _ => { });
        }

        sectionedSettings = null;
        SettingsHost.Content = null;
        ClearSettingsNavigation();
        SettingsArea.Visibility = Visibility.Collapsed;
        OverviewArea.Visibility = Visibility.Visible;
        StopDeviceAccess();
        activeTopKey = "overview";
        UpdateSettingsAreaLayout();
    }

    private VmSettingsView? GetActiveUnsavedSettingsView()
    {
        if (sectionedSettings is { HasUnsavedDraft: true })
            return sectionedSettings;
        if (activeSubView?.View is { HasUnsavedDraft: true } subView)
            return subView;
        var content = SettingsHost.Content is ScrollViewer scroll ? scroll.Content : SettingsHost.Content;
        if (content is VmSettingsView hosted && hosted.HasUnsavedDraft)
            return hosted;
        return null;
    }

    private Task<bool>? activeUnsavedPrompt;

    internal async Task<bool> ConfirmLeaveUnsavedDraftAsync()
    {
        if (activeUnsavedPrompt != null) return await activeUnsavedPrompt;
        var dirty = GetActiveUnsavedSettingsView();
        if (dirty == null) return true;
        if (!dirty.CanLeaveDraft || _activeConfirmationDialog != null || (XamlRoot ?? windowRoot) is not { } xamlRoot)
            return false;
        activeUnsavedPrompt = PromptUnsavedDraftAsync(dirty, xamlRoot);
        try { return await activeUnsavedPrompt; }
        finally { activeUnsavedPrompt = null; }
    }

    private async Task<bool> PromptUnsavedDraftAsync(VmSettingsView dirty, XamlRoot xamlRoot)
    {
        bool canApply = dirty.CanApplyUnsavedDraft;
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.ActualTheme ?? ActualTheme,
            Title = L10n.Get("Settings_UnsavedTitle"),
            Content = L10n.Get("Settings_UnsavedBody"),
            SecondaryButtonText = L10n.Get("Settings_UnsavedDiscard"),
            CloseButtonText = L10n.Get("Common_Cancel"),
            DefaultButton = canApply ? ContentDialogButton.Primary : ContentDialogButton.Close
        };
        if (canApply)
            dialog.PrimaryButtonText = L10n.Get("Settings_UnsavedApply");

        ContentDialogResult choice;
        _activeConfirmationDialog = dialog;
        try { choice = await dialog.ShowAsync(); }
        finally { if (ReferenceEquals(_activeConfirmationDialog, dialog)) _activeConfirmationDialog = null; }

        if (!dirty.CanLeaveDraft || !ReferenceEquals(dirty, GetActiveUnsavedSettingsView())) return false;
        if (choice == ContentDialogResult.Primary)
            return await dirty.TryApplyUnsavedDraftAsync() && !dirty.HasUnsavedDraft;
        if (choice != ContentDialogResult.Secondary) return false;
        dirty.DiscardUnsavedDraft();
        return !dirty.HasUnsavedDraft;
    }

    public async Task<bool> TryCloseSettingsAsync(bool keepSettingsAreaVisible = false)
    {
        try { await CloseSettings(keepSettingsAreaVisible); return true; }
        catch (Exception exception)
        {
            if (!DashboardNoticeBanner.IsOpen && !SettingsNoticeSource.IsOpen)
                ShowError(CoreMessageResolver.ResolveException(exception));
            return false;
        }
    }

    private async Task RefreshConfigurationAsync(Guid id)
    {
        if (stopped) return;
        var selected = current;
        var source = cancellation;
        using var refreshCts = source != null
            ? CancellationTokenSource.CreateLinkedTokenSource(source.Token)
            : new CancellationTokenSource();
        if (stopped) refreshCts.Cancel();
        activeSources.Add(refreshCts);
        var token = refreshCts.Token;
        try
        {
            VmQueryRow row;
            if (cache != null) row = await cache.LoadDetailsAsync(id, token);
            else
            {
                var query = AppBackend.Current.Query.CreateScope();
                var queryTask = Task.Run(() => query.QueryAsync(new VmQueryRequest(ConfigurationFields, (Guid[])[id]), token), token);
                BackendResult<VmQueryResult> result;
                try
                {
                    result = await queryTask.WaitAsync(token);
                }
                finally
                {
                    UiEvent.DisposeAfter(queryTask, query);
                }
                if (!result.HasData) throw new InvalidOperationException(
                    result.Success ? L10n.Get("Dash_RefreshConfigError") : CoreMessageResolver.ResolveError(result));
                row = result.Data!.VirtualMachines.FirstOrDefault()
                    ?? throw new VmRemovedFromHostException(id, L10n.Get("Dash_VmNotInHost"));
            }
            token.ThrowIfCancellationRequested();
            if (!stopped && IsLoaded && ReferenceEquals(current, selected) && ReferenceEquals(cancellation, source))
                ShowConfiguration(row, preserveLiveIdentity: true);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // The previous selection no longer needs a configuration refresh.
        }
        catch (VmRemovedFromHostException)
        {
            if (!stopped && IsLoaded && ReferenceEquals(current, selected) && ReferenceEquals(cancellation, source))
                RequestVmRecheck(id);
        }
        catch (Exception exception)
        {
            if (!stopped && IsLoaded && ReferenceEquals(current, selected) && ReferenceEquals(cancellation, source))
                ShowError(CoreMessageResolver.ResolveException(exception));
        }
        finally
        {
            activeSources.Remove(refreshCts);
        }
    }

    internal void RevalidateActiveSettingsView(bool fromFocus)
    {
        if (stopped || current == null || !IsLoaded || activeTopKey == "overview") return;
        object? target = SettingsHost.Content is ScrollViewer scroll ? scroll.Content : SettingsHost.Content;
        if (target is VmSettingsView settingsView)
            settingsView.TrySilentRevalidate(fromFocus);
        else if (target is VmCheckpointSettingsView checkpointView)
            checkpointView.TrySilentRevalidate();
    }

#if DEBUG
    internal void SyncDebugSubNavigationSelection()
    {
        if (activeTopKey is not ("devices" or "advanced")) return;
        string targetKey = activeTopKey == "devices" ? activeDeviceSubKey : activeAdvancedSubKey;
        var targetRow = FindDeviceRow(targetKey);
        if (targetRow == null) return;

        selectingSettings = true;
        try
        {
            SettingsNavigation.SelectedItem = targetRow;
            foreach (var row in SettingsNavigation.Items.OfType<ListViewItem>())
                row.IsSelected = ReferenceEquals(row, targetRow);
        }
        finally
        {
            selectingSettings = false;
        }
        SettingsNavigation.UpdateLayout();
    }

    internal async Task ApplyDebugSnapshotFixtureAsync(
        ExHyperV.App.Diagnostics.DebugSnapshotFixtureContext fixture,
        bool preserveFeedback = false)
    {
        var pickerActions = UnwrapSettingsView<VmGpuSettingsView>() != null ? PageTabsTrailingHost.Content as UIElement : null;
        // Stop live host WMI monitoring and active settings view first so zero host writes can trigger.
        Stop();
        var activeSettings = UnwrapSettingsView<VmSettingsView>();
        if (activeSettings != null)
        {
            try
            {
                if (activeSettings is VmGpuSettingsView) await activeSettings.FreezeForSnapshotAsync();
                else await activeSettings.StopAsync();
            }
            catch { }
        }

        Body.Visibility = Visibility.Visible;
        LoadingBar.Visibility = Visibility.Collapsed;
        SetSettingsBusy(false);
        if (pickerActions != null) SetPageTabsTrailingAction(pickerActions);
        if (!preserveFeedback)
        {
            HideSuccessToast();
            ClearSettingsNotice();
            DashboardNoticeBanner.Hide();
        }

        VmName.Text = fixture.Name;
        string upperGuid = fixture.PrimaryVmId.ToString("D", System.Globalization.CultureInfo.InvariantCulture).ToUpperInvariant();
        GuidText.Text = upperGuid;
        ToolTipService.SetToolTip(VmName, upperGuid);

        state = fixture.State;
        stateVerified = true;
        StateText.Text = VirtualMachinesPageViewModel.StateText(fixture.State);
        UptimeText.Text = fixture.Uptime;
        GenerationText.Text = L10n.Format("Dash_GenFormat", fixture.Generation);
        GenerationPanel.Visibility = Visibility.Visible;
        VersionText.Text = L10n.Format("Dash_VersionFormat", fixture.ConfigurationVersion);
        VersionPanel.Visibility = Visibility.Visible;
        ApplyOperatingSystem(fixture.OsDisplayName);
        ShowVmArtwork(fixture.State == VmState.Running);
        PowerButton.Visibility = Visibility.Visible;
        UpdatePowerAppearance();

        cpuCoreCount = fixture.ProcessorCount;
        memStartupMiB = fixture.MemoryStartupMiB;
        memDynamicEnabled = fixture.MemoryDynamicEnabled;
        memAssignedMiB = fixture.MemoryAssignedMiB;
        memUsedPercent = fixture.MemoryUsedPercent;
        if (activeTopKey == "overview")
        {
            memReadingText = FormatMemoryHeaderReading();
            RebuildOverviewRail();
        }

        if (activeSettings != null)
            ProjectFixtureConditionsToSettingsView(activeSettings, fixture);

        SyncDebugSubNavigationSelection();
    }

    private static void ProjectFixtureConditionsToSettingsView(
        VmSettingsView view,
        ExHyperV.App.Diagnostics.DebugSnapshotFixtureContext fixture)
    {
        var fields = fixture.Conditions.Fields;
        var toggleMap = new Dictionary<string, (string Key, bool Value)>(StringComparer.Ordinal)
        {
            [L10n.Get("Advanced_AllowHibernation")] = (VmWorkspaceFieldKeys.PowerEnableHibernation, fixture.HibernationEnabled),
            [L10n.Get("Advanced_ShutdownOnRestart")] = (VmWorkspaceFieldKeys.PowerTurnOffOnGuestRestart, fixture.TurnOffOnGuestRestart),
            [L10n.Get("Advanced_BatteryPassthrough")] = (VmWorkspaceFieldKeys.PowerBatteryEnabled, fixture.BatteryEnabled),
            [L10n.Get("Advanced_EnableConsole")] = (VmWorkspaceFieldKeys.ConsoleBasicEnabled, fixture.ConsoleBasicEnabled),
            [L10n.Get("Advanced_LockOnDisconnect")] = (VmWorkspaceFieldKeys.ConsoleLockOnDisconnect, fixture.ConsoleLockOnDisconnect),
            [L10n.Get("Advanced_EnhancedClipboard")] = (VmWorkspaceFieldKeys.ConsoleEnhancedClipboard, fixture.EnhancedClipboard),
            [L10n.Get("Pcie_Boot")] = (VmWorkspaceFieldKeys.CompatBootPciExpress, fixture.BootPciExpress),
            [L10n.Get("Pcie_FullScsi")] = (VmWorkspaceFieldKeys.CompatAllowFullScsiCommandSet, fixture.FullScsiEnabled),
            [L10n.Get("Advanced_NumLock")] = (VmWorkspaceFieldKeys.CompatNumLock, fixture.NumLockEnabled),
            [L10n.Get("Security_StateEncryption")] = (VmWorkspaceFieldKeys.SecurityEncryption, fixture.SecurityEncryptEnabled),
            [L10n.Get("Security_Shielding")] = (VmWorkspaceFieldKeys.SecurityShielding, fixture.SecurityShielded),
        };
        string resolutionTitle = L10n.Get("Advanced_DefaultResolution");
        string secureBootTitle = L10n.Get("Security_SecureBoot");

        static string ExtractBaseDescription(SettingInfoButton info)
        {
            string help = Microsoft.UI.Xaml.Automation.AutomationProperties.GetHelpText(info) ?? string.Empty;
            int split = help.IndexOf("\n\n", StringComparison.Ordinal);
            return split >= 0 ? help[..split] : help;
        }

        void Visit(DependencyObject node)
        {
            if (node is Grid row && row.Children.Count >= 2 && row.Children[0] is Grid labelGrid)
            {
                var titleBlock = labelGrid.Children.OfType<TextBlock>().FirstOrDefault();
                var infoBtn = labelGrid.Children.OfType<SettingInfoButton>().FirstOrDefault();
                string? title = titleBlock?.Text;
                if (!string.IsNullOrEmpty(title) && infoBtn != null)
                {
                    if (toggleMap.TryGetValue(title, out var toggleSpec)
                        && row.Children[1] is ToggleSwitch toggle
                        && fields.TryGetValue(toggleSpec.Key, out var toggleCond))
                    {
                        bool enabled = toggleCond.Available && toggleCond.CanModify;
                        toggle.IsOn = toggleSpec.Value;
                        toggle.IsEnabled = enabled;
                        labelGrid.Opacity = enabled ? 1.0 : 0.55;
                        infoBtn.SetDescription(
                            ExtractBaseDescription(infoBtn),
                            enabled ? null : toggleCond.Reason,
                            isHardUnsupported: toggleCond.IsHardUnsupported);
                        return;
                    }

                    if (string.Equals(title, resolutionTitle, StringComparison.Ordinal)
                        && row.Children[1] is StackPanel resPanel
                        && fields.TryGetValue(VmWorkspaceFieldKeys.ConsoleResolution, out var resCond))
                    {
                        bool enabled = resCond.Available && resCond.CanModify;
                        if (FindDebugDescendant<TextBox>(resPanel) is { } resBox)
                        {
                            resBox.Text = fixture.ConsoleResolutionAvailable
                                ? fixture.ConsoleResolutionType switch
                                {
                                    2 => L10n.Format("Advanced_MaxResolution", fixture.ConsoleResolutionWidth, fixture.ConsoleResolutionHeight),
                                    3 => $"{fixture.ConsoleResolutionWidth} x {fixture.ConsoleResolutionHeight}",
                                    4 => L10n.Get("Common_Default"),
                                    _ => $"{fixture.ConsoleResolutionWidth} x {fixture.ConsoleResolutionHeight}",
                                }
                                : string.Empty;
                            resBox.PlaceholderText = !fixture.ConsoleBasicEnabled
                                ? L10n.Get("Advanced_ConsoleDisabled")
                                : L10n.Get("Advanced_ResolutionPlaceholder");
                            resBox.IsEnabled = enabled;
                        }
                        foreach (var btn in CollectButtons(resPanel))
                            btn.IsEnabled = enabled;
                        labelGrid.Opacity = enabled ? 1.0 : 0.55;
                        infoBtn.SetDescription(
                            ExtractBaseDescription(infoBtn),
                            enabled ? null : resCond.Reason,
                            isHardUnsupported: resCond.IsHardUnsupported);
                        return;
                    }
                }
            }

            if (view is VmSecuritySettingsView && node is StackPanel secPanel)
            {
                var sbLabel = secPanel.Children.OfType<Grid>().FirstOrDefault(g =>
                    g.Children.OfType<TextBlock>().Any(tb => string.Equals(tb.Text, secureBootTitle, StringComparison.Ordinal)));
                var pill = secPanel.Children.OfType<SettingsSegmentedPill>().FirstOrDefault();
                if (sbLabel != null && pill != null && fields.TryGetValue(VmWorkspaceFieldKeys.SecuritySecureBoot, out var sbCond))
                {
                    bool enabled = sbCond.Available && sbCond.CanModify;
                    pill.SelectedValue = fixture.SecurityAvailable && fixture.SecuritySecureBootEnabled
                        ? fixture.SecuritySecureBootTemplateId.ToLowerInvariant()
                        : "off";
                    pill.SetControlEnabled(enabled);
                    sbLabel.Opacity = enabled ? 1.0 : 0.55;
                    if (sbLabel.Children.OfType<SettingInfoButton>().FirstOrDefault() is { } sbInfo)
                    {
                        sbInfo.SetDescription(
                            ExtractBaseDescription(sbInfo),
                            enabled ? null : sbCond.Reason,
                            isHardUnsupported: sbCond.IsHardUnsupported);
                    }
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }

        Visit(view);
    }

    private static List<Button> CollectButtons(DependencyObject root)
    {
        var result = new List<Button>();
        void Visit(DependencyObject node)
        {
            if (node is Button btn) result.Add(btn);
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }
        Visit(root);
        return result;
    }
#endif
}
