using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.ApplicationModel.DataTransfer;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private readonly Dictionary<string, SolidColorBrush> themedBrushes = new();
    private readonly SolidColorBrush powerRunningBackground = new(Windows.UI.Color.FromArgb(255, 244, 67, 54));
    private readonly SolidColorBrush powerRunningForeground = new(Colors.White);
    private (VmState? State, bool DefaultSave, bool Pending, VmPowerAction? PendingAction, ElementTheme Theme)? lastPowerAppearance;

    private Windows.UI.Color ThemeColor(string key) => ThemeHelper.ThemeColor(ActualTheme, key);

    private Brush Brush(string key)
    {
        if (!themedBrushes.TryGetValue(key, out var brush)) themedBrushes[key] = brush = new SolidColorBrush(ThemeColor(key));
        return brush;
    }

    private void UpdateDeviceTheme()
    {
        foreach (var pair in themedBrushes) pair.Value.Color = ThemeColor(pair.Key);
        lastPowerAppearance = null;
        RefreshMonitorFrameBrush();
        if (current != null) UpdatePowerAppearance();
    }

    private void LayoutCoreCharts()
    {
        const double gap = 6;
        const double minimumChartWidth = 96;
        const int maximumColumns = 8;
        int count = charts.Count;
        if (count == 0)
        {
            CoreCharts.ColumnDefinitions.Clear();
            CoreCharts.RowDefinitions.Clear();
            memoryChart.Height = 136;
            return;
        }

        double availableWidth = CoreCharts.ActualWidth > 0 ? CoreCharts.ActualWidth
            : CpuDetailPanel.ActualWidth > 0 ? CpuDetailPanel.ActualWidth
            : OverviewDetailScroll.ActualWidth;
        if (availableWidth <= 0) availableWidth = 520;

        int limit = Math.Max(1, Math.Min(Math.Min(maximumColumns, count),
            (int)Math.Floor((availableWidth + gap) / (minimumChartWidth + gap))));
        int rows = (int)Math.Ceiling(count / (double)limit);
        int columns = (int)Math.Ceiling(count / (double)rows);

        memoryChart.Height = 136;
        CoreCharts.ColumnSpacing = CoreCharts.RowSpacing = gap;
        if (CoreCharts.ColumnDefinitions.Count != columns)
        {
            CoreCharts.ColumnDefinitions.Clear();
            for (int i = 0; i < columns; i++) CoreCharts.ColumnDefinitions.Add(new ColumnDefinition());
        }
        if (CoreCharts.RowDefinitions.Count != rows)
        {
            CoreCharts.RowDefinitions.Clear();
            for (int i = 0; i < rows; i++) CoreCharts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        int index = 0;
        foreach (var chart in charts.Values)
        {
            Grid.SetRow(chart, index / columns);
            Grid.SetColumn(chart, index++ % columns);
            chart.Margin = new Thickness(0);
        }
    }

    private void InitializeGpuCharts()
    {
        GpuCharts.ColumnDefinitions.Add(new()); GpuCharts.ColumnDefinitions.Add(new());
        GpuCharts.RowDefinitions.Add(new()); GpuCharts.RowDefinitions.Add(new());
    }

    private void MountSelectedGpuCharts(GpuEntry? entry)
    {
        if (entry != null && GpuCharts.Children.SequenceEqual<UIElement>(entry.Charts)) return;
        GpuCharts.Children.Clear();
        if (entry == null) return;
        if (entry.Charts.Length == 1)
        {
            var chart = entry.Charts[0];
            Grid.SetRow(chart, 0);
            Grid.SetColumn(chart, 0);
            Grid.SetColumnSpan(chart, 2);
            GpuCharts.Children.Add(chart);
            return;
        }
        for (int i = 0; i < entry.Charts.Length; i++)
        {
            var chart = entry.Charts[i];
            Grid.SetColumn(chart, i % 2);
            Grid.SetRow(chart, i / 2);
            Grid.SetColumnSpan(chart, 1);
            GpuCharts.Children.Add(chart);
        }
    }

    private void ClearAllGpuCharts()
    {
        foreach (var gpu in gpuEntries)
        {
            gpu.ReadingText = "";
            Array.Clear(gpu.Values);
            foreach (var chart in gpu.Charts) chart.Clear();
        }
    }

    private void SetAllGpuChartsInactive()
    {
        foreach (var gpu in gpuEntries)
        {
            Array.Clear(gpu.Values);
            foreach (var chart in gpu.Charts) chart.SetInactive();
        }
    }

    private void UpdateGpuVisibility()
    {
        GpuCharts.Visibility = gpuEntries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateGpuCharts(VmQueryRow row)
    {
        if (row.Get(VmGpuPerformanceFields.HasGpuEngineInstance) is { HasValue: true } bound)
            gpuDriverBound = bound.Value;
        if (gpuEntries.Count == 0)
        {
            UpdateGpuVisibility();
            return;
        }

        var adapterRows = row.GetCollection(VmQueryCollection.GpuAssignments).Rows
            .ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);

        VmQueryField<double>[] adapterGpuFields =
        [
            VmGpuPerformanceFields.AdapterGpu3d,
            VmGpuPerformanceFields.AdapterGpuCopy,
            VmGpuPerformanceFields.AdapterGpuEncode,
            VmGpuPerformanceFields.AdapterGpuDecode
        ];
        VmQueryField<double>[] vmGpuFields =
        [
            VmGpuPerformanceFields.Gpu3d,
            VmGpuPerformanceFields.GpuCopy,
            VmGpuPerformanceFields.GpuEncode,
            VmGpuPerformanceFields.GpuDecode
        ];

        bool anyMemoryChanged = false;
        bool singleAdapterFallback = gpuEntries.Count == 1;

        foreach (var gpu in gpuEntries)
        {
            adapterRows.TryGetValue(gpu.Key, out var adRow);

            if (adRow?.Get(VmGpuPerformanceFields.AdapterHasEngineInstance) is { HasValue: true } adBound)
                gpu.EngineBound = adBound.Value;
            else if (gpuDriverBound.HasValue)
                gpu.EngineBound = gpuDriverBound.Value;

            ulong? nextDedicated = adRow?.Get(VmGpuPerformanceFields.AdapterDedicatedMemoryUsedBytes) is { HasValue: true } adDed
                ? adDed.Value
                : (singleAdapterFallback && row.Get(VmGpuPerformanceFields.DedicatedMemoryUsedBytes) is { HasValue: true } vmDed ? vmDed.Value : gpu.DedicatedUsedBytes);
            ulong? nextShared = adRow?.Get(VmGpuPerformanceFields.AdapterSharedMemoryUsedBytes) is { HasValue: true } adShared
                ? adShared.Value
                : (singleAdapterFallback && row.Get(VmGpuPerformanceFields.SharedMemoryUsedBytes) is { HasValue: true } vmShared ? vmShared.Value : gpu.SharedUsedBytes);
            ulong? nextLocal = adRow?.Get(VmGpuPerformanceFields.AdapterLocalMemoryUsedBytes) is { HasValue: true } adLocal
                ? adLocal.Value
                : (singleAdapterFallback && row.Get(VmGpuPerformanceFields.LocalMemoryUsedBytes) is { HasValue: true } vmLocal ? vmLocal.Value : gpu.LocalUsedBytes);

            if (nextDedicated != gpu.DedicatedUsedBytes || nextShared != gpu.SharedUsedBytes || nextLocal != gpu.LocalUsedBytes)
            {
                gpu.DedicatedUsedBytes = nextDedicated;
                gpu.SharedUsedBytes = nextShared;
                gpu.LocalUsedBytes = nextLocal;
                anyMemoryChanged = true;
            }

            if (gpu.EngineBound == false)
            {
                foreach (var chart in gpu.Charts) chart.SetInactive();
                continue;
            }

            if (gpu.DeviceKind == GpuDeviceKind.Npu)
            {
                double? computeVal = adRow?.Get(VmGpuPerformanceFields.AdapterGpuCompute) is { HasValue: true } adComp && double.IsFinite(adComp.Value)
                    ? adComp.Value
                    : (singleAdapterFallback && row.Get(VmGpuPerformanceFields.GpuCompute) is { HasValue: true } vmComp && double.IsFinite(vmComp.Value) ? vmComp.Value : null);
                if (computeVal.HasValue && gpu.Charts.Length > 0)
                {
                    double clamped = Math.Clamp(computeVal.Value, 0, 100);
                    gpu.Charts[0].Add(clamped, $"{clamped:N1}%");
                    gpu.Values[0] = clamped;
                    gpu.ReadingText = $"{clamped:N1}%";
                    if (overviewRailByKey.TryGetValue("gpu:" + gpu.Key, out var rail))
                    {
                        rail.Sparkline.Add(clamped);
                        rail.StatText.Text = gpu.ReadingText;
                    }
                }
            }
            else
            {
                for (int i = 0; i < 4 && i < gpu.Charts.Length; i++)
                {
                    double? sampleVal = adRow?.Get(adapterGpuFields[i]) is { HasValue: true } adSample && double.IsFinite(adSample.Value)
                        ? adSample.Value
                        : (singleAdapterFallback && row.Get(vmGpuFields[i]) is { HasValue: true } vmSample && double.IsFinite(vmSample.Value) ? vmSample.Value : null);
                    if (sampleVal.HasValue)
                    {
                        double clamped = Math.Clamp(sampleVal.Value, 0, 100);
                        gpu.Charts[i].Add(clamped, $"{clamped:N1}%");
                        gpu.Values[i] = clamped;
                    }
                }
                if (gpu.Values.Any(v => v.HasValue))
                {
                    double peak = gpu.Values.Where(v => v.HasValue).Max(v => v!.Value);
                    gpu.ReadingText = $"{peak:N1}%";
                    if (overviewRailByKey.TryGetValue("gpu:" + gpu.Key, out var rail))
                    {
                        rail.Sparkline.Add(peak);
                        rail.StatText.Text = gpu.ReadingText;
                    }
                }
            }
        }

        UpdateGpuVisibility();
        if (anyMemoryChanged) RefreshSelectedGpuKvCard();
        if (selectedOverviewKey.StartsWith("gpu:", StringComparison.Ordinal))
            UpdateOverviewDetailHeader();
    }

    private void OnConnectClick(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        try
        {
            ConsoleWindow.Open(current);
        }
        catch (Exception error)
        {
            Diagnostics.AppDiagnostics.Failure("Console", "OpenFailed", error);
            ShowError(L10n.Format("Dash_ConnectFailed", current?.Name ?? string.Empty), detail: CoreMessageResolver.ResolveException(error));
        }
    }

    private void OnConnectShortcutDesktopClick(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        var target = current;
        try
        {
            _ = ConsoleAppShortcutService.CreateConsoleDesktopShortcut(target.Id, target.Name, target.OsIconName);
            ShowSuccessToast(L10n.Format("Console_AppShortcutCreated", target.Name));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Diagnostics.AppDiagnostics.Failure("Console", "ShortcutCreateFailed", error);
            ShowError(L10n.Get("Console_AppShortcutFailed"));
        }
    }

    private async void OnConnectShortcutSaveAsClick(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (current == null) return;
        var target = current;
        nint owner = Win32Interop.GetWindowFromWindowId(((App)Application.Current).MainWindowId);
        string defaultName = ConsoleAppShortcutService.BuildDefaultConsoleShortcutName(target.Name);
        string? path = await ConsoleAppShortcutService.PickShortcutSavePathAsync(owner, defaultName, L10n.Get("Console_AppShortcutFilter"));
        if (stopped || string.IsNullOrWhiteSpace(path)) return;
        try
        {
            _ = ConsoleAppShortcutService.CreateConsoleShortcut(path, target.Id, target.Name, target.OsIconName);
            ShowSuccessToast(L10n.Format("Console_AppShortcutCreated", target.Name));
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Diagnostics.AppDiagnostics.Failure("Console", "ShortcutCreateFailed", error);
            ShowError(L10n.Get("Console_AppShortcutFailed"));
        }
    }, _ => ShowError(L10n.Get("Console_AppShortcutFailed")));

    private void UpdatePowerAppearance()
    {
        bool defaultSave = string.Equals(
            ((App)Application.Current).Appearance?.Settings.DefaultPowerAction,
            "Save",
            StringComparison.OrdinalIgnoreCase);
        bool pending = IsPowerPending;
        var nextState = (state, defaultSave, pending, pending ? activePowerAction : null, ActualTheme);
        if (lastPowerAppearance == nextState) return;
        lastPowerAppearance = nextState;

        bool running = state is VmState.Running or VmState.Starting or VmState.Resuming;
        PowerText.Text = running
            ? L10n.Get(defaultSave ? "Dash_Power_SaveState" : "Dash_Power_ShutDown")
            : state == VmState.Suspended ? L10n.Get("Dash_Power_Resume")
            : L10n.Get("Dash_Power_Start");
        PowerButton.Padding = running ? new Thickness(20, 0, 20, 0) : new Thickness(24, 6, 24, 6);
        PowerButton.Background = running
            ? powerRunningBackground
            : (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        PowerButton.Foreground = running
            ? powerRunningForeground
            : (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        ((SolidColorBrush)PowerActions.Resources["ButtonBackgroundPointerOver"]).Color = ((SolidColorBrush)PowerButton.Background).Color;
        ((SolidColorBrush)PowerActions.Resources["ButtonForegroundPointerOver"]).Color = ((SolidColorBrush)PowerButton.Foreground).Color;
        PowerButton.BorderThickness = new Thickness(0);
        PowerButton.CornerRadius = state == VmState.Running ? new CornerRadius(8, 0, 0, 8) : new CornerRadius(8);
        bool actionable = state is VmState.Running or VmState.PoweredOff or VmState.Saved or VmState.FastSaved or VmState.Suspended or VmState.Hibernated;
        bool turnOffPending = pending && activePowerAction == VmPowerAction.TurnOff;
        PowerButton.IsEnabled = actionable && !pending;
        PowerMenu.Background = PowerButton.Background;
        PowerMenu.Foreground = PowerButton.Foreground;
        PowerMenu.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0, 0, 0));
        PowerMenu.BorderThickness = state == VmState.Running ? new Thickness(1, 0, 0, 0) : new Thickness(0);
        PowerMenu.Visibility = state == VmState.Running ? Visibility.Visible : Visibility.Collapsed;
        PowerMenu.IsEnabled = state == VmState.Running && !turnOffPending;
        PowerMenuRestart.IsEnabled = CanRunPower(VmPowerAction.Restart);
        PowerMenuSuspend.IsEnabled = CanRunPower(VmPowerAction.Suspend);
        PowerMenuSave.IsEnabled = CanRunPower(VmPowerAction.Save);
        PowerMenuTurnOff.IsEnabled = CanRunPower(VmPowerAction.TurnOff);
    }

    private async void OnPowerMenuClick(object sender, RoutedEventArgs e) => await UiEvent.RunAsync(async () =>
    {
        if (current == null || state != VmState.Running || sender is not MenuFlyoutItem { Tag: string name } || !Enum.TryParse<VmPowerAction>(name, out var action) || !CanRunPower(action))
            return;
        PowerWork = ChangePowerAsync(current, state, action);
        await PowerWork;
    }, message => ShowError(message));

    private OsPickerFlyout? osPickerFlyout;
    private int osPickVersion;

    private void OnOpenOsPicker(object sender, RoutedEventArgs e) => OpenOsPicker();

    private void OnOpenOsPicker(object sender, TappedRoutedEventArgs e) => OpenOsPicker();

    private void OpenOsPicker()
    {
        if (current == null || stopped) return;
        osPickerFlyout ??= new OsPickerFlyout(Brush, () => OsText.Text, name => _ = TrackDashboardWork(PersistPickedOperatingSystemAsync(name)));
        osPickerFlyout.ShowAt(OsBadgeButton);
    }

    private async Task PersistPickedOperatingSystemAsync(string osName)
    {
        if (current == null || stopped) return;
        var targetVm = current;
        var vmId = targetVm.Id;
        string previousText = OsText.Text;
        string? previousIconName = targetVm.OsIconName;
        int version = ++osPickVersion;
        try
        {
            ApplyOperatingSystem(osName);
            var result = await AppBackend.Current.Lifecycle.SetMetadataAsync(vmId, VmMetadataKeys.OsType, osName);
            if (!result.Success)
            {
                RollbackOperatingSystem(targetVm, previousIconName, previousText, version);
                if (!stopped && current?.Id == vmId)
                    ShowError(CoreMessageResolver.PresentError(result));
            }
        }
        catch (Exception ex)
        {
            RollbackOperatingSystem(targetVm, previousIconName, previousText, version);
            if (!stopped && current?.Id == vmId)
                ShowError(CoreMessageResolver.PresentException(ex));
        }
    }

    private void RollbackOperatingSystem(VmListItem targetVm, string? previousIconName, string previousText, int version)
    {
        if (osPickVersion != version) return;
        targetVm.OsIconName = previousIconName;
        if (!stopped && current?.Id == targetVm.Id)
        {
            string fallback = string.IsNullOrWhiteSpace(previousIconName) ? previousText : previousIconName;
            ApplyOperatingSystem(fallback);
            targetVm.OsIconName = previousIconName;
        }
    }

    private void OnCopyGuidClick(object sender, RoutedEventArgs e)
    {
        if (current == null) return;
        try
        {
            var package = new DataPackage();
            package.SetText(current.Id.ToString("D").ToUpperInvariant());
            Clipboard.SetContent(package);
        }
        catch (Exception exception)
        {
            ShowError(L10n.Format("Dash_CopyGuidFailed", current?.Name ?? string.Empty), detail: CoreMessageResolver.ResolveException(exception));
        }
    }
}
