using System.Security.Principal;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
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

    private void ShowAttachedUsb(ConsoleDeviceList list, string? expandedId = null)
    {
        var active = list.Items.Where(item => item.Active).ToList();
        var pendingReturn = list.Items.Where(item => !item.Active && item.Availability == UsbAvailability.RecoverHere).ToList();
        var add = AddDeviceCard(this, Text("AddUsb"), active.Count == 0 && pendingReturn.Count == 0);
        add.IsEnabled = list.CanChange;
        add.Click += async (_, _) => await RunAsync(() => LoadUsb(true));
        cards.Children.Add(add);

        foreach (var device in active)
        {
            var index = cards.Children.Count;
            Border Row(bool open)
            {
                var release = L10n.Get("DevicePage_UsbReturn");
                var disconnect = IconButton(this, "\uF60A", $"{release} {UsbName(device)}",
                    () => _ = RunAsync(() => ChangeUsb(IpcMessage.UsbReturn, [device], stayInPicker: false)), useFluentFont: true);
                disconnect.IsEnabled = list.CanChange;
                var details = UsbDetails(device);
                var actions = Actions(4, disconnect);
                if (details != null)
                    actions.Children.Add(ExpandButton(this, open, () => cards.Children[index] = Row(!open)));
                FrameworkElement left = UsbIdentity(device);
                if (details != null)
                {
                    var headerButton = new Button
                    {
                        Content = left, Padding = new(0), HorizontalAlignment = HorizontalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Stretch,
                        Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"]
                    };
                    headerButton.Click += (_, _) => cards.Children[index] = Row(!open);
                    left = headerButton;
                }
                var header = Split(left, actions);
                header.Padding = new Thickness(16, 12, 16, 12);
                header.MinHeight = 62;
                return CardShell(this, header, open ? details : null);
            }
            cards.Children.Add(Row(string.Equals(device.Id, expandedId, StringComparison.Ordinal)));
        }

        foreach (var device in pendingReturn)
        {
            var index = cards.Children.Count;
            Border Row(bool open)
            {
                var recover = new Button { Content = Text("UsbRecover"), IsEnabled = list.CanChange };
                AutomationProperties.SetName(recover, $"{recover.Content} {UsbName(device)}");
                ToolTipService.SetToolTip(recover, Text("UsbRecoverHint"));
                recover.Click += async (_, _) => await RunAsync(() => ChangeUsb(IpcMessage.UsbRecover, [device], stayInPicker: false));
                var details = UsbDetails(device);
                var actions = Actions(6, Badge(this, Text("UsbReasonRecoverHere")), recover);
                if (details != null)
                    actions.Children.Add(ExpandButton(this, open, () => cards.Children[index] = Row(!open)));
                var header = Split(UsbIdentity(device), actions);
                header.Padding = new Thickness(16, 12, 16, 12);
                header.MinHeight = 62;
                return CardShell(this, header, open ? details : null);
            }
            cards.Children.Add(Row(string.Equals(device.Id, expandedId, StringComparison.Ordinal)));
        }
    }

    private void ShowUsbPicker(ConsoleDeviceList list, string? preselectedId = null, string? expandedId = null)
    {
        var selected = new HashSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(preselectedId) &&
            list.Items.Any(item => item.Id == preselectedId && list.CanChange &&
                item.Availability is UsbAvailability.Available or UsbAvailability.OtherVm))
            selected.Add(preselectedId);
        var back = new Button { Content = L10n.Get("Pcie_Back") };
        back.Click += async (_, _) => await RunAsync(() => LoadUsb(false));
        var add = new Button { Content = L10n.Get("Pcie_Add"), IsEnabled = selected.Count > 0,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        add.Click += async (_, _) => await RunAsync(() => ChangeUsb(IpcMessage.UsbAssign,
            list.Items.Where(item => selected.Contains(item.Id)).ToArray(), stayInPicker: false));
        SetHeaderTrailingAction(Actions(back, add));

        static int PickerOrder(UsbAvailability availability) => availability switch
        {
            UsbAvailability.Available => 0,
            UsbAvailability.OtherVm => 1,
            UsbAvailability.RecoverHere => 2,
            UsbAvailability.AttachedHere => 3,
            _ => 4
        };

        foreach (var device in list.Items.OrderBy(item => PickerOrder(item.Availability))
                     .ThenBy(UsbName, StringComparer.CurrentCultureIgnoreCase))
        {
            var index = cards.Children.Count;
            bool selectable = list.CanChange && device.Availability is UsbAvailability.Available or UsbAvailability.OtherVm;
            bool recoverable = list.CanChange && device.Availability == UsbAvailability.RecoverHere;
            Border Row(bool open)
            {
                var check = new CheckBox
                {
                    Content = UsbIdentity(device), IsEnabled = selectable, IsChecked = selected.Contains(device.Id),
                    HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch
                };
                AutomationProperties.SetName(check, UsbName(device));
                var (badgeText, reason) = UsbPickerStatus(device.Availability);
                var actions = Actions(4, Badge(this, badgeText));
                if (reason != null)
                    actions.Children.Add(new SettingInfoButton(badgeText, reason) { Width = 22, Height = 22, MinWidth = 22, MinHeight = 22 });
                if (recoverable)
                {
                    var recover = new Button { Content = Text("UsbRecover") };
                    AutomationProperties.SetName(recover, $"{recover.Content} {UsbName(device)}");
                    ToolTipService.SetToolTip(recover, Text("UsbRecoverHint"));
                    recover.Click += async (_, _) => await RunAsync(() => ChangeUsb(IpcMessage.UsbRecover, [device], stayInPicker: true));
                    actions.Children.Add(recover);
                }
                var details = UsbDetails(device);
                if (details != null)
                    actions.Children.Add(ExpandButton(this, open, () => cards.Children[index] = Row(!open)));
                var header = Split(check, actions);
                header.Padding = new(16, 12, 16, 12);
                header.MinHeight = 62;
                var card = CardShell(this, header, open ? details : null);
                card.Opacity = selectable || recoverable ? 1 : 0.48;
                check.Click += (_, _) =>
                {
                    if (check.IsChecked == true) selected.Add(device.Id);
                    else selected.Remove(device.Id);
                    add.IsEnabled = selected.Count > 0;
                };
                return card;
            }
            cards.Children.Add(Row(string.Equals(device.Id, expandedId, StringComparison.Ordinal)));
        }
        if (list.Items.Length == 0)
            cards.Children.Add(new TextBlock { Text = Text("NoUsbToAdd"), TextWrapping = TextWrapping.Wrap });
    }

    private static (string Badge, string? Reason) UsbPickerStatus(UsbAvailability availability) => availability switch
    {
        UsbAvailability.Available => (L10n.Get("Pcie_Available"), null),
        UsbAvailability.OtherVm => (L10n.Get("Pcie_OtherVm"), null),
        UsbAvailability.AttachedHere => (L10n.Get("Pcie_InUse"), null),
        UsbAvailability.RecoverHere => (Text("UsbReasonRecoverHere"), null),
        _ => (L10n.Get("Pcie_Unavailable"), Text("UsbReason" + availability))
    };

    private static string UsbName(ConsoleDeviceItem device) =>
        device.Usb is { Model.Length: > 0 } info ? info.Model : device.Label;

    private static string UsbGlyph(ConsoleDeviceItem device)
    {
        if (device.Usb is not { } info) return "\uECF0";
        if (info.Capacity > 0 || info.DeviceClass == 8) return "\uEDA2";
        return info.DeviceClass switch
        {
            1 => "\uE995",
            2 or 10 or 0xE0 => "\uE839",
            3 => "\uE962",
            6 or 14 => "\uE722",
            7 => "\uE749",
            11 => "\uE8D7",
            _ => "\uECF0"
        };
    }

    private Grid UsbIdentity(ConsoleDeviceItem device) => DeviceIdentity(this, UsbName(device), new FontIcon
    {
        FontFamily = AppFonts.SegoeFluent, FontSize = 17, Glyph = UsbGlyph(device)
    }, 15);

    private static string? UsbClassLabel(ConsoleUsbInfo info)
    {
        if (info.Capacity > 0 || info.DeviceClass == 8) return Text("UsbClassStorage");
        return info.DeviceClass switch
        {
            1 => Text("UsbClassAudio"),
            2 or 10 or 0xE0 => Text("UsbClassCommunications"),
            3 => Text("UsbClassHid"),
            6 => Text("UsbClassImaging"),
            7 => Text("UsbClassPrinter"),
            11 => Text("UsbClassCardReader"),
            14 => Text("UsbClassVideo"),
            0 or 0xEF => Text("UsbClassComposite"),
            _ => null
        };
    }

    private Grid? UsbDetails(ConsoleDeviceItem device)
    {
        if (device.Usb is not { } info) return null;
        string? typeLabel = UsbClassLabel(info);
        string? capacityLabel = null;
        if (info.Capacity > 0)
        {
            string size = info.Capacity >= (1L << 30)
                ? $"{info.Capacity / (double)(1L << 30):0.##} GiB" : $"{info.Capacity / (double)(1L << 20):0.##} MiB";
            capacityLabel = info.Letters.Length > 0
                ? $"{size}（{string.Join(" / ", info.Letters.Select(letter => $"{letter}:"))}）"
                : size;
        }
        else if (info.Letters.Length > 0)
        {
            capacityLabel = string.Join(" / ", info.Letters.Select(letter => $"{letter}:"));
        }

        var fields = new List<(FrameworkElement, bool)>();
        bool hasStorage = capacityLabel != null;
        if (typeLabel != null) fields.Add((KvTile(this, L10n.Get("Pcie_Class"), typeLabel), !hasStorage));
        if (capacityLabel != null) fields.Add((KvTile(this, info.Capacity > 0 ? L10n.Get("Host_Disk_Capacity") : Text("UsbVolumes"), capacityLabel), typeLabel == null));
        if (info.Hub > 0 && info.Port > 0)
            fields.Add((KvTile(this, Text("UsbPort"), L10n.Format("Extreme_UsbLocation", info.Hub, info.Port)), info.Hardware.Length == 0));
        if (info.Hardware.Length > 0)
            fields.Add((KvTile(this, "VID / PID", info.Hardware.Replace(":", " / ")), !(info.Hub > 0 && info.Port > 0)));
        return fields.Count == 0 ? null : KvGrid(fields.ToArray());
    }

    private async Task ChangeUsb(IpcMessage operation, ConsoleDeviceItem[] devices, bool stayInPicker)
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
                problem = L10n.Format("Extreme_UsbChangeFailed", UsbName(device),
                    ex is UnauthorizedAccessException ? L10n.Get("DevicePage_Denied") :
                    operation == IpcMessage.UsbRecover ? Text("UsbRecoverUnconfirmed") : Text("DeviceFailed"));
                break;
            }
        }
        if (IsStopped) return;
        await LoadUsb(stayInPicker);
        if (problem != null && !IsStopped) ShowError(problem);
    }
}
