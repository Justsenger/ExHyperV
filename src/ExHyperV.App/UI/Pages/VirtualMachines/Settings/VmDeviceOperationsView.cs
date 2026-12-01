using System.Security.Principal;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.ConsoleIpc;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmDeviceOperationsView : VmSettingsView
{
    private readonly string section;
    private readonly StackPanel cards = new() { Spacing = 12, Margin = new Thickness(0, 4, 0, 24) };

    internal VmDeviceOperationsView(Guid vm, string section) : base(vm)
    {
        this.section = section;
        SetBody(cards);
    }

    protected override Task LoadAsync() => section == "usb"
        ? LoadUsb(false)
        : ReadDevices(IpcMessage.CameraSources, null);

    private static string Text(string key) => L10n.Get("Extreme_" + key);
    private void AddStatus(string label, string value) =>
        AddRow(Text(label), new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, MaxWidth = 330 });

    private void AddRow(string title, FrameworkElement editor) =>
        cards.Children.Add(UniformCard(title, null, editor, out _, out _, span2: true));

    private async Task ReadDevices(IpcMessage operation, string? id, FileStream? media = null)
    {
        try
        {
            using var user = WindowsIdentity.GetCurrent();
            var list = await ConsoleDeviceClient.Call(VmId, user.User!.Value, 1, operation, id, CancellationToken, media);
            if (IsStopped) return;
            cards.Children.Clear();
            if (list.CanSelectFile && !list.Items.Any(item => item.Active))
            {
                var choose = new Button { Content = Text("ChooseVideo"), IsEnabled = list.CanChange };
                AddRow(Text("MediaFile"), choose);
                choose.Click += async (_, _) => await RunAsync(async () =>
                {
                    string? path = await StoragePickers.OpenAsync(".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v");
                    if (IsStopped || path == null) return;
                    using var file = File.OpenRead(path);
                    await ReadDevices(IpcMessage.CameraStartFile, null, file);
                });
            }
            if (list.Items.Length == 0 && !list.CanSelectFile)
                AddStatus("Status", L10n.Get("DevicePage_NoCamera"));
            foreach (var item in list.Items)
            {
                var action = item.Active ? IpcMessage.CameraStop : IpcMessage.CameraStart;
                var button = new Button { Content = L10n.Get("DevicePage_" + action), IsEnabled = list.CanChange };
                var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
                if (item.Active)
                    controls.Children.Add(new TextBlock { Text = Text("Looping"),
                        VerticalAlignment = VerticalAlignment.Center });
                controls.Children.Add(button);
                AddRow(item.Label, controls);
                AutomationProperties.SetName(button, $"{button.Content} {item.Label}");
                button.Click += async (_, _) => await RunAsync(() => ReadDevices(action, item.Id));
            }
        }
        catch (Exception) when (IsStopped) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (operation != IpcMessage.CameraSources)
            {
                await ReadDevices(IpcMessage.CameraSources, null);
                if (!IsStopped) ShowError(ex is UnauthorizedAccessException ? L10n.Get("DevicePage_Denied") : Text("DeviceFailed"));
                return;
            }
            cards.Children.Clear();
            AddStatus("Status", L10n.Get(ex is UnauthorizedAccessException ? "DevicePage_Denied" : "DevicePage_Unavailable"));
        }
    }
}
