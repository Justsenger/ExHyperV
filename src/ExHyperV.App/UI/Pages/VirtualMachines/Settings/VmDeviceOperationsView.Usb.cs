using System.Security.Principal;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.ConsoleIpc;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmDeviceOperationsView
{
    private async Task LoadUsb(bool picker)
    {
        SetHeaderTrailingAction(null);
        using var user = WindowsIdentity.GetCurrent();
        try
        {
            var list = await ConsoleDeviceClient.Call(VmId, user.User!.Value, 1, IpcMessage.UsbDevices, null, CancellationToken);
            if (IsStopped) return;
            cards.Children.Clear();
            cards.Spacing = 10;
            if (picker) ShowUsbPicker(list);
            else ShowAttachedUsb(list);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
        {
            cards.Children.Clear();
            AddStatus("Status", L10n.Get(ex is UnauthorizedAccessException ? "DevicePage_Denied" : "DevicePage_Unavailable"));
        }
    }

    private void ShowAttachedUsb(ConsoleDeviceList list)
    {
        var active = list.Items.Where(item => item.Active).ToList();
        var add = AddDeviceCard(this, Text("AddUsb"), active.Count == 0);
        add.IsEnabled = list.CanChange;
        add.Click += async (_, _) => await RunAsync(() => LoadUsb(true));
        cards.Children.Add(add);

        foreach (var device in active)
        {
            var release = L10n.Get("DevicePage_UsbReturn");
            var button = IconButton(this, "\uF60A", $"{release} {device.Label}",
                () => _ = RunAsync(() => ChangeUsb(IpcMessage.UsbReturn, [device])), useFluentFont: true);
            button.IsEnabled = list.CanChange;
            var header = Split(UsbIdentity(device), button);
            header.Padding = new Thickness(16, 12, 12, 12);
            cards.Children.Add(CardShell(this, header));
        }
    }

    private void ShowUsbPicker(ConsoleDeviceList list)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        var back = new Button { Content = L10n.Get("Pcie_Back") };
        back.Click += async (_, _) => await RunAsync(() => LoadUsb(false));
        var add = new Button { Content = L10n.Get("Pcie_Add"), IsEnabled = false,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        add.Click += async (_, _) => await RunAsync(() => ChangeUsb(IpcMessage.UsbAssign,
            list.Items.Where(item => selected.Contains(item.Id)).ToArray()));
        SetHeaderTrailingAction(Actions(back, add));

        foreach (var device in list.Items.OrderByDescending(item => item.Availability == UsbAvailability.Available)
                     .ThenBy(UsbName, StringComparer.CurrentCultureIgnoreCase))
        {
            var index = cards.Children.Count;
            bool selectable = list.CanChange && device.Availability == UsbAvailability.Available;
            bool recoverable = list.CanChange && device.Availability == UsbAvailability.RecoverHere;
            Border Row(bool open)
            {
                var check = new CheckBox
                {
                    Content = UsbIdentity(device), IsEnabled = selectable, IsChecked = selected.Contains(device.Id),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                AutomationProperties.SetName(check, UsbName(device));
                string state = device.Availability == UsbAvailability.Available
                    ? Text("AvailableUsb") : Text("UsbReason" + device.Availability);
                var actions = Actions(4, Badge(this, state));
                if (recoverable)
                {
                    var recover = new Button { Content = Text("UsbRecover") };
                    AutomationProperties.SetName(recover, $"{recover.Content} {UsbName(device)}");
                    ToolTipService.SetToolTip(recover, Text("UsbRecoverHint"));
                    recover.Click += async (_, _) => await RunAsync(() => ChangeUsb(IpcMessage.UsbRecover, [device]));
                    actions.Children.Add(recover);
                }
                var details = UsbDetails(device);
                if (details != null)
                    actions.Children.Add(ExpandButton(this, open, () => cards.Children[index] = Row(!open)));
                var header = Split(check, actions);
                header.Padding = new(16, 10, 12, 10);
                var card = CardShell(this, header, open ? details : null);
                card.Opacity = selectable || recoverable ? 1 : 0.48;
                var border = card.BorderBrush;
                void Highlight() => card.BorderBrush = check.IsChecked == true ? ThemeHelper.ThemeBrush(this, "VmAccentBrush") : border;
                Highlight();
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) selected.Add(device.Id);
                    else selected.Remove(device.Id);
                    add.IsEnabled = selected.Count > 0;
                    Highlight();
                };
                return card;
            }
            cards.Children.Add(Row(false));
        }
        if (list.Items.Length == 0)
            cards.Children.Add(new TextBlock { Text = Text("NoUsbToAdd"), TextWrapping = TextWrapping.Wrap });
    }

    private static string UsbName(ConsoleDeviceItem device) =>
        device.Usb is { Model.Length: > 0 } info ? info.Model : device.Label;

    private Grid UsbIdentity(ConsoleDeviceItem device) => DeviceIdentity(this, UsbName(device), new FontIcon
    {
        FontFamily = AppFonts.SegoeFluent, FontSize = 17, Glyph = "\uECF0"
    }, 15);

    private Grid? UsbDetails(ConsoleDeviceItem device)
    {
        if (device.Usb is not { } info) return null;
        var fields = new List<(FrameworkElement, bool)>();
        void Field(string label, string value) => fields.Add((KvTile(this, label, value), false));
        if (info.Letters.Length > 0) Field(Text("UsbVolumes"), string.Join(" / ", info.Letters.Select(letter => $"{letter}:")));
        if (info.Capacity > 0) Field(L10n.Get("Host_Disk_Capacity"), info.Capacity >= (1L << 30)
            ? $"{info.Capacity / (double)(1L << 30):0.##} GiB" : $"{info.Capacity / (double)(1L << 20):0.##} MiB");
        if (info.Hub > 0 && info.Port > 0)
            Field(Text("UsbPort"), L10n.Format("Extreme_UsbLocation", info.Hub, info.Port));
        if (info.Hardware.Length > 0) Field("VID / PID", info.Hardware.Replace(":", " / "));
        return fields.Count == 0 ? null : KvGrid(fields.ToArray());
    }

    private async Task ChangeUsb(IpcMessage operation, ConsoleDeviceItem[] devices)
    {
        using var user = WindowsIdentity.GetCurrent();
        SetHeaderTrailingAction(null);
        string? problem = null;
        foreach (var device in devices)
        {
            if (IsStopped) return;
            try
            {
                await ConsoleDeviceClient.Call(VmId, user.User!.Value, 1, operation, device.Id, CancellationToken);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
            {
                problem = L10n.Format("Extreme_UsbChangeFailed", device.Label,
                    ex is UnauthorizedAccessException ? L10n.Get("DevicePage_Denied") :
                    operation == IpcMessage.UsbRecover ? Text("UsbRecoverUnconfirmed") : Text("DeviceFailed"));
                break;
            }
        }
        if (IsStopped) return;
        await LoadUsb(operation == IpcMessage.UsbRecover);
        if (problem != null && !IsStopped) ShowError(problem);
    }
}
