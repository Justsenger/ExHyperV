using ExHyperV.App.Backend;
using System.Security.Principal;
using ExHyperV.ConsoleIpc;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private CancellationTokenSource? deviceAccess;

    private static bool IsExtensionDevice(string? key) => key is "camera" or "usb";

    private ListViewItem? FindDeviceRow(string key) => SettingsNavigation.Items
        .OfType<ListViewItem>().FirstOrDefault(item => Equals(item.Tag, key));

    private bool CanOpenDevice(string key) => !IsExtensionDevice(key) ||
        (activeTopKey == "devices" && ShowDevicePage && deviceAccess != null && FindDeviceRow(key)?.IsEnabled == true);

    private void SelectDeviceRow(string key)
    {
        selectingSettings = true;
        try { SettingsNavigation.SelectedItem = FindDeviceRow(key); }
        finally { selectingSettings = false; }
    }

    private void StopDeviceAccess()
    {
        deviceAccess?.Cancel();
        deviceAccess = null;
    }

    private void BeginDeviceAccess(VmListItem vm)
    {
        StopDeviceAccess();
        if (!ShowDevicePage || FindDeviceRow("camera") is not { } camera || FindDeviceRow("usb") is not { } usb) return;
        SetDeviceAccess(camera, false);
        SetDeviceAccess(usb, false);
        var source = new CancellationTokenSource();
        deviceAccess = source;
        work.RemoveAll(task => task.IsCompleted);
        work.Add(WatchDeviceAccessAsync(vm, source, camera, usb));
    }

    private static void SetDeviceAccess(ListViewItem row, bool allowed)
    {
        row.IsEnabled = allowed;
        row.Opacity = allowed ? 1 : .45;
    }

    private async Task WatchDeviceAccessAsync(VmListItem vm, CancellationTokenSource source, ListViewItem camera, ListViewItem usb)
    {
        using (source)
        using (var changed = new SemaphoreSlim(0, 1))
        {
            void OnChanged(Guid id)
            {
                if (id != Guid.Empty && id != vm.Id) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (deviceAccess == source && changed.CurrentCount == 0) changed.Release();
                });
            }

            async Task Check(ListViewItem row, IpcMessage query)
            {
                bool allowed;
                try
                {
                    using var identity = WindowsIdentity.GetCurrent();
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(source.Token);
                    deadline.CancelAfter(TimeSpan.FromSeconds(3));
                    var list = await ConsoleDeviceClient.Call(vm.Id, identity.User!.Value, 1, query, null,
                        deadline.Token);
                    allowed = list.CanChange;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException) { allowed = false; }
                if (deviceAccess == source && current == vm) SetDeviceAccess(row, allowed);
            }

            AppBackend.Current.Console.ExtensionChanged += OnChanged;
            try
            {
                _ = AppBackend.Current.Console.InspectExtension(vm.Id);
                while (!source.IsCancellationRequested)
                {
                    await Task.WhenAll(Check(camera, IpcMessage.CameraSources), Check(usb, IpcMessage.UsbDevices));
                    if (source.IsCancellationRequested || current != vm) return;
                    if (!CanOpenDevice(activeDeviceSubKey))
                        await SwitchSubPageAsync("pcie");
                    await changed.WaitAsync(TimeSpan.FromMinutes(1), source.Token);
                }
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested) { }
            finally
            {
                AppBackend.Current.Console.ExtensionChanged -= OnChanged;
                if (deviceAccess == source) deviceAccess = null;
            }
        }
    }
}
