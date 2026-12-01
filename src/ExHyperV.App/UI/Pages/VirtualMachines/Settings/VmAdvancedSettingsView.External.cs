using System.Security.Principal;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.ConsoleIpc;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmAdvancedSettingsView
{
    private readonly StackPanel displayCards = new() { Spacing = 12, Visibility = Visibility.Collapsed };
    private static bool ShowExternalTab => (Application.Current as App)?.Appearance.Settings.ShowExtensionEntries == true;

    private void OnConsoleAppearanceChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!IsStopped && IsLoaded) RenderConsoleTabs();
    });

    private void RenderConsoleTabs()
    {
        bool showExternal = ShowExternalTab;
        if (!showExternal && consoleTab == ConsoleSessionMode.External) consoleTab = ConsoleSessionMode.RdpBasic;
        List<(string, string, bool, Action)> tabs =
        [
            ("\uE7F4", L10n.Get("Console_TabBasic"), consoleTab == ConsoleSessionMode.RdpBasic, () => SelectConsoleTab(ConsoleSessionMode.RdpBasic)),
            ("\uE839", L10n.Get("Console_TabEnhanced"), consoleTab == ConsoleSessionMode.RdpEnhanced, () => SelectConsoleTab(ConsoleSessionMode.RdpEnhanced))
        ];
        if (showExternal)
            tabs.Add(("\uE9D9", L10n.Get("Settings_SuperSession"), consoleTab == ConsoleSessionMode.External, () => SelectConsoleTab(ConsoleSessionMode.External)));

        var header = DeviceWorkbench.PivotHeader(this, tabs);
        header.Padding = new Thickness(0, 0, 0, 1);
        consoleTabsHost.Content = header;
        basicConsolePanel.Visibility = consoleTab == ConsoleSessionMode.RdpBasic ? Visibility.Visible : Visibility.Collapsed;
        enhancedConsoleHost.Visibility = consoleTab == ConsoleSessionMode.RdpEnhanced ? Visibility.Visible : Visibility.Collapsed;
        displayCards.Visibility = consoleTab == ConsoleSessionMode.External ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectConsoleTab(ConsoleSessionMode selected)
    {
        if (consoleTab == selected || IsStopped || IsBusy) return;
        consoleTab = selected;
        RenderConsoleTabs();
        if (consoleTab == ConsoleSessionMode.External) _ = RunAsync(() => ReadDisplay(null));
    }

    private static string DisplayText(string key) => L10n.Get("Extreme_" + key);
    private void AddDisplayRow(string title, FrameworkElement editor) =>
        displayCards.Children.Add(UniformCard(title, null, editor, out _, out _, span2: true));

    private void AddDisplayStatus(string label, string message) =>
        AddDisplayRow(DisplayText(label), new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 330 });

    private sealed record ModeChoice(string Id, string Resolution, int Hz, bool Active);
    private async Task ReadDisplay(string? selection, string? transportSelection = null)
    {
        using var user = WindowsIdentity.GetCurrent();
        var who = user.User!.Value;
        displayCards.IsHitTestVisible = false;
        string? problem = null;
        try
        {
            ConsoleDeviceList list;
            try
            {
                list = await ConsoleDeviceClient.Call(VmId, who, 1, selection == null ? IpcMessage.DisplayModes : IpcMessage.DisplayRefresh, selection, CancellationToken);
            }
            catch (Exception) when (selection != null && !IsStopped)
            {
                problem = DisplayText("ModeRejected");
                list = await ConsoleDeviceClient.Call(VmId, who, 1, IpcMessage.DisplayModes, null, CancellationToken);
            }
            if (IsStopped) return;
            var modes = list.Items.Select(item => {
                var parts = item.Label.Split('@');
                if (parts.Length != 2 || !int.TryParse(parts[1], out int hz)) throw new InvalidDataException();
                return new ModeChoice(item.Id, parts[0].Replace("x", " × "), hz, item.Active);
            }).ToArray();
            var active = modes.Single(m => m.Active);
            var rates = new ComboBox { ItemsSource = modes.Where(m => m.Resolution == active.Resolution).Select(m => $"{m.Hz} Hz").ToArray(), SelectedItem = $"{active.Hz} Hz", IsEnabled = list.CanChange };
            displayCards.Children.Clear();
            AddDisplayRow(DisplayText("RefreshRate"), rates);
            AutomationProperties.SetName(rates, DisplayText("RefreshRate"));
            if (problem != null) displayCards.Children.Add(new TextBlock { Text = problem });
            rates.SelectionChanged += async (_, _) => {
                if (rates.SelectedItem is string rate && rate != $"{active.Hz} Hz") {
                    var next = modes.Single(m => m.Resolution == active.Resolution && $"{m.Hz} Hz" == rate);
                    await RunAsync(() => ReadDisplay(next.Id));
                }
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
        {
            displayCards.Children.Clear();
            var message = L10n.Get(ex is UnauthorizedAccessException ? "DevicePage_Denied" : "DevicePage_Unavailable");
            AddDisplayStatus("RefreshRate", message);
        }
        finally { displayCards.IsHitTestVisible = true; }
        if (!IsStopped) await ReadTransport(who, transportSelection);
    }

    private async Task ReadTransport(string who, string? selection)
    {
        try
        {
            ConsoleDeviceList list;
            string? error = null;
            try
            {
                list = await ConsoleDeviceClient.Call(VmId, who, 1,
                    selection == null ? IpcMessage.TransportModes : IpcMessage.TransportApply, selection, CancellationToken);
            }
            catch (Exception ex) when (selection != null && !IsStopped && ex is not OutOfMemoryException)
            {
                error = DisplayText("TransportRejected");
                list = await ConsoleDeviceClient.Call(VmId, who, 1, IpcMessage.TransportModes, null, CancellationToken);
            }
            if (IsStopped) return;
            int active = Array.FindIndex(list.Items, item => item.Active);
            if (active < 0) throw new InvalidDataException();
            var picker = new ComboBox {
                ItemsSource = list.Items.Select(item => item.Label switch {
                    "Auto" => DisplayText("TransportAuto"), "Cpu" => "CPU", "Gpu" => "GPU", _ => item.Label
                }).ToArray(),
                SelectedIndex = active, IsEnabled = list.CanChange
            };
            AddDisplayRow(DisplayText("TransportMode"), picker);
            AutomationProperties.SetName(picker, DisplayText("TransportMode"));
            if (error != null) displayCards.Children.Add(new TextBlock { Text = error });
            picker.SelectionChanged += async (_, _) => {
                int index = picker.SelectedIndex;
                if (index >= 0 && index != active) await RunAsync(() => ReadDisplay(null, list.Items[index].Id));
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
        {
            AddDisplayStatus("TransportMode", L10n.Get(ex is UnauthorizedAccessException ? "DevicePage_Denied" : "DevicePage_Unavailable"));
        }
    }
}
