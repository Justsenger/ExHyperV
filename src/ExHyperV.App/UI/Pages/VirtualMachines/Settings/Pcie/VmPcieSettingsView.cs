using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;

public sealed partial class VmPcieSettingsView : VmSettingsView
{
    private enum Page { List, Picker, Workflow }
    private readonly StackPanel body = new() { Spacing = 10, Margin = new(0, 0, 0, 20) };
    private readonly ScrollViewer scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    private VmPcieSettings? settings;
    private VmState power = VmState.Unknown;
    private Page page;

    public VmPcieSettingsView(Guid vmId) : base(vmId)
    {
        scroll.Content = body;
        scroll.Padding = new Thickness(0, 0, 16, 0);
        SetBody(scroll, handlesScrolling: true);
    }

    protected override bool CanRevalidate => page == Page.List;
    protected override TimeSpan? PeriodicRevalidateInterval => CanRevalidate ? TimeSpan.FromSeconds(30) : null;
    private VmState? observedPower;

    protected override Task LoadAsync() => PresentSettingsAsync(VmSettingsCache.PcieSettings, snapshot =>
    {
        settings = snapshot.Items;
        power = observedPower ?? snapshot.Context.State;
        RenderList();
    });

    private void InvalidateAssignment(Guid? previousOwner = null)
    {
        HostInventory.InvalidatePcie();
        SettingsCache.Invalidate(VmId, VmSettingsCache.PcieSettings);
        if (previousOwner is Guid id && id != VmId)
            SettingsCache.Invalidate(id, VmSettingsCache.PcieSettings);
    }

    protected override void OnPowerStateChanged(VmState resolvedPower, bool isActiveView) =>
        UpdatePowerState(resolvedPower);

    internal void UpdatePowerState(VmState value)
    {
        observedPower = value;
        if (power == value || IsStopped || settings == null) return;
        power = value;
        if (page == Page.List) RenderList();
        else if (page == Page.Picker && pickerAddButton != null)
            pickerAddButton.IsEnabled = power == VmState.PoweredOff && selected.Count != 0;
    }

    private void BeginPage(Page next)
    {
        bool changed = page != next;
        if (changed) scroll.ChangeView(null, 0, null, true);
        page = next;
        body.Children.Clear();
        if (changed || next != Page.Picker)
            SetHeaderTrailingAction(null);
    }

    private void RenderList()
    {
        BeginPage(Page.List);
        if (settings == null) return;
        var powerCondition = VmModificationCondition.PoweredOff(power);
        string? powerLockReason = powerCondition.CanModify ? null : CoreMessageResolver.ResolveConditionReason(powerCondition);
        bool empty = settings.Devices.Count == 0;
        var add = AddDeviceCard(this, T("AddDevice"), empty);
        add.Click += async (_, _) =>
        {
            if (power != VmState.PoweredOff) return;
            await RunAsync(OpenPickerAsync);
        };
        body.Children.Add(WithLock(add, powerLockReason));

        foreach (var device in settings.Devices)
        {
            string key = device.DeviceInstanceId + "|" + device.Path;
            bool open = expanded.Contains(key);
            void Toggle() { if (!expanded.Remove(key)) expanded.Add(key); RenderList(); }
            string? disconnectLock = string.IsNullOrEmpty(device.Path) || string.IsNullOrEmpty(device.DeviceInstanceId)
                ? T("IdentityChanged")
                : powerLockReason;
            var disconnect = IconButton(this, "\uF60A", T("Disconnect"), () =>
            {
                if (power != VmState.PoweredOff) return;
                _ = RunAsync(() => DisconnectAsync(device));
            }, useFluentFont: true);
            if (disconnectLock != null) ToolTipService.SetToolTip(disconnect, null);
            var actions = Actions(4,
                WithLock(disconnect, disconnectLock),
                ExpandButton(this, open, Toggle));
            var title = Identity(device.Name, device.ClassType);
            var headerButton = new Button
            {
                Content = title, Padding = new(0), HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"]
            };
            headerButton.Click += (_, _) => Toggle();
            var header = Split(headerButton, actions);
            header.Padding = new(16, 12, 16, 12);
            header.MinHeight = 62;
            body.Children.Add(CardShell(this, header, open ? Details(device.ClassType, device.Vendor, device.DeviceInstanceId, device.Path, device.IncludedDevices) : null));
        }
    }

    private async Task DisconnectAsync(VmPcieDeviceSetting device)
    {
        var inventory = Data(await AppBackend.Current.Host.GetPCIeInfoAsync().WaitAsync(CancellationToken));
        var physical = inventory.Devices.SingleOrDefault(d => d.Assignment.VirtualMachineId == VmId
            && SameId(d.InstanceId, device.DeviceInstanceId) && SameId(d.Path, device.Path));
        if (physical == null) throw new InvalidOperationException(T("IdentityChanged"));
        CancellationToken.ThrowIfCancellationRequested();
        // Return just this function. The session also restores eligible disks on a returned controller.
        var session = AppBackend.Current.Settings.CreatePcieAssignmentSession(physical, (PcieDeviceInfo[])[physical], PcieAssignmentTarget.Host);
        var result = await Task.Run(() => session.AdvanceAsync());
        InvalidateAssignment();
        NotifyChanged();
        try { await LoadAsync(); }
        catch (Exception ex) when (result.Step != PcieAssignmentStep.Completed)
        {
            var presented = CoreMessageResolver.PresentRaw(result.Message);
            ShowError(L10n.Format("SettingsView_ReadbackSuffix", presented.Summary, CoreMessageResolver.ResolveException(ex)), null, null, presented.Detail);
            return;
        }
        if (result.Step == PcieAssignmentStep.Completed) ShowAppliedToast(F("Returned", device.Name));
        else ShowError(CoreMessageResolver.PresentRaw(result.Message));
    }

    private Grid Details(string type, string vendor, string id, string path, IReadOnlyList<PcieIncludedDevice>? includedDevices = null)
    {
        (FrameworkElement, bool) Tile(string key, string value, bool wide = false) =>
            (KvTile(this, T(key), string.IsNullOrWhiteSpace(value) ? "--" : value), wide);

        var items = new List<(FrameworkElement, bool)>
        {
            Tile("Class", ResolveClassLabel(type)),
            Tile("Vendor", vendor),
        };
        var included = includedDevices?.Where(item => !string.IsNullOrWhiteSpace(item.Name)).ToArray();
        if (included is { Length: > 0 })
            items.Add((IncludedDevicesTile(included), true));
        items.Add(Tile("InstanceId", id, true));
        items.Add(Tile("Path", path, true));
        return KvGrid([.. items]);
    }

    private Border IncludedDevicesTile(IReadOnlyList<PcieIncludedDevice> items)
    {
        var title = new TextBlock
        {
            Text = T("IncludedDevices"),
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };

        var grouped = new List<(string Name, string ClassType, int Count)>();
        var groupIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in items)
        {
            string trimmedName = raw.Name.Trim();
            string trimmedClass = raw.ClassType?.Trim() ?? string.Empty;
            if (trimmedName.Length == 0) continue;
            string key = $"{trimmedClass}\0{trimmedName}";
            if (groupIndex.TryGetValue(key, out int idx))
            {
                var cur = grouped[idx];
                grouped[idx] = (cur.Name, cur.ClassType, cur.Count + 1);
            }
            else
            {
                groupIndex[key] = grouped.Count;
                grouped.Add((trimmedName, trimmedClass, 1));
            }
        }

        var list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < grouped.Count; i++)
        {
            if (i > 0)
            {
                list.Children.Add(new Border
                {
                    Height = 1,
                    Background = ThemeHelper.ThemeBrush(this, "DividerStrokeColorDefaultBrush")
                });
            }

            var item = grouped[i];
            var (glyph, fluent) = DeviceGlyph(item.ClassType, item.Name);
            var icon = new FontIcon
            {
                Glyph = glyph,
                FontFamily = fluent ? AppFonts.FluentSystem : AppFonts.SegoeFluent,
                FontSize = 13,
                Width = 16,
                Height = 16,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };

            string name = item.Count > 1 ? $"{item.Name} × {item.Count}" : item.Name;
            var nameText = new TextBlock
            {
                Text = name,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true
            };
            ToolTipService.SetToolTip(nameText, name);

            var row = new Grid
            {
                ColumnSpacing = 8,
                Padding = new Thickness(0, i == 0 ? 0 : 5, 0, i == grouped.Count - 1 ? 0 : 5)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(icon);
            Grid.SetColumn(nameText, 1);
            row.Children.Add(nameText);

            string shortLabel = ResolveShortClassLabel(item.ClassType);
            if (!string.IsNullOrWhiteSpace(shortLabel))
            {
                var badge = Badge(this, shortLabel);
                Grid.SetColumn(badge, 2);
                row.Children.Add(badge);
            }

            list.Children.Add(row);
        }

        return new Border
        {
            Background = ThemeHelper.ThemeBrush(this, "VmKvWellBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(this, "VmKvWellBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14, 10, 14, 10),
            Child = new StackPanel
            {
                Spacing = 2,
                Children = { title, list }
            }
        };
    }

    private static string ResolveClassLabel(string? type)
    {
        string raw = type?.Trim() ?? string.Empty;
        if (raw.Length == 0) return string.Empty;
        string? suffix = ClassResourceSuffix(raw);
        return suffix != null ? T("Class_" + suffix) : raw;
    }

    private static string ResolveShortClassLabel(string? type)
    {
        string raw = type?.Trim() ?? string.Empty;
        if (raw.Length == 0) return string.Empty;
        string? suffix = ClassResourceSuffix(raw);
        return suffix != null ? T("ShortClass_" + suffix) : raw;
    }

    private static string? ClassResourceSuffix(string raw) => raw.ToUpperInvariant() switch
    {
        "DISPLAY" => "Display",
        "COMPUTEACCELERATOR" => "ComputeAccelerator",
        "NET" or "NETCLIENT" => "Net",
        "MODEM" => "Modem",
        "BLUETOOTH" => "Bluetooth",
        "USB" or "USBDEVICE" => "Usb",
        "DISKDRIVE" => "DiskDrive",
        "SCSIADAPTER" or "HDC" => "Storage",
        "MEDIA" or "SOUND" or "AUDIOENDPOINT" => "Media",
        "CAMERA" or "IMAGE" => "Camera",
        "HIDCLASS" or "KEYBOARD" or "MOUSE" => "Input",
        "PORTS" => "Ports",
        "MULTIPORTSERIAL" => "MultiportSerial",
        "MULTIFUNCTION" => "Multifunction",
        "SENSOR" => "Sensor",
        "SECURITYDEVICES" => "SecurityDevices",
        "SMARTCARDREADER" => "SmartCardReader",
        "SYSTEM" => "System",
        _ => null
    };

    private Grid Identity(string name, string type, string? glyph = null)
        => DeviceIdentity(this, name, BuildDeviceIcon(type, name, glyph), 15);

    private static FontIcon BuildDeviceIcon(string type, string name, string? glyph)
    {
        if (glyph != null)
            return new FontIcon { FontFamily = AppFonts.SegoeFluent, FontSize = 16, Glyph = glyph };
        var (resolved, fluent) = DeviceGlyph(type, name);
        return new FontIcon { FontFamily = fluent ? AppFonts.FluentSystem : AppFonts.SegoeFluent, FontSize = 17, Glyph = resolved };
    }

    private static (string Glyph, bool Fluent) DeviceGlyph(string type, string name) => type.Trim().ToUpperInvariant() switch
    {
        "DISPLAY" => ("\uF211", false),
        "COMPUTEACCELERATOR" => ("\uEEA1", false),
        "NET" or "NETCLIENT" => ("\uE839", false),
        "MODEM" => ("\uE701", false),
        "BLUETOOTH" => ("\uE702", false),
        "USB" or "USBDEVICE" => (name.Contains("USB4", StringComparison.OrdinalIgnoreCase) ? "\uE945" : "\uECF0", false),
        "DISKDRIVE" => ("\uEDA2", false),
        "SCSIADAPTER" or "HDC" => ("\uEC59", false),
        "MEDIA" or "SOUND" or "AUDIOENDPOINT" => ("\uE995", false),
        "CAMERA" or "IMAGE" => ("\uE714", false),
        "HIDCLASS" or "KEYBOARD" or "MOUSE" => ("\uE928", false),
        "PORTS" or "MULTIPORTSERIAL" => ("\uF6A3", true),
        "SENSOR" => ("\uE957", false),
        "SECURITYDEVICES" => ("\uE83D", false),
        "SMARTCARDREADER" => ("\uE8C7", false),
        _ => ("\uF0F5", true)
    };

    private static Border WithLock(Button button, string? reason)
    {
        var host = new Border
        {
            Child = button,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            HorizontalAlignment = button.HorizontalAlignment,
            VerticalAlignment = button.VerticalAlignment
        };
        if (reason != null)
        {
            string cleanReason = CoreMessageResolver.CleanDisplayText(reason);
            button.IsEnabled = false;
            AutomationProperties.SetHelpText(button, cleanReason);
            ToolTipService.SetToolTip(host, cleanReason);
            host.Tapped += (_, e) => e.Handled = true;
        }
        return host;
    }

    private static Button Command(string label, Action action, bool accent = false)
    {
        var button = new Button { Content = label };
        if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        button.Click += (_, _) => action();
        return button;
    }

    private static bool SameId(string a, string b) => StringComparer.OrdinalIgnoreCase.Equals(a, b);
    private static TData Data<TData>(BackendResult<TData> response) => response.HasData
        ? response.Data! : throw new BackendOperationException(BackendResult.FromFailure(response));
    private static string T(string key) => L10n.Get("Pcie_" + key);
    private static string F(string key, params object?[] args) => L10n.Format("Pcie_" + key, args);
}
