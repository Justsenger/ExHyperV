using ExHyperV.App.Backend;
using ExHyperV.App.UI.Shared;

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

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Network;

public sealed partial class VmNetworkSettingsView
{
    private const string MacExample = "00:15:5D:01:2A:0E";
    private string? addMacExample;
    private bool adding, addLegacy;
    private Guid? addSwitchId;
    private VmNetworkAdapter? addDraft;
    private string? LegacyLock
    {
        get
        {
            var condition = AppBackend.Current.Settings.GetAddAdapterModificationCondition(generation, isLegacy: true, hasStaticMac: false, power);
            return condition.CanModify ? null : CoreMessageResolver.ResolveConditionReason(condition);
        }
    }

    private void OpenAdd()
    {
        if (!CanWrite) return;
        adding = true;
        addMacExample = VmNetworkPolicyDraft.SuggestStaticMac(adapters);
        addSwitchId = switches.Keys.Cast<Guid?>().FirstOrDefault();
        addDraft = new VmNetworkAdapter();
        addLegacy = false;
        RenderAdd();
        ScrollToTop();
    }

    private void RenderAdd()
    {
        if (!adding) return;
        var form = addDraft ??= new VmNetworkAdapter();
        BeginPage(12);
        string? legacyLock = LegacyLock;
        var legacy = PortSwitch();
        legacy.IsEnabled = legacyLock == null;
        legacy.IsOn = addLegacy && legacy.IsEnabled;
        legacy.Toggled += (_, _) => addLegacy = legacy.IsOn;
        var group = Card(
            SwitchRow(addSwitchId, null, value => addSwitchId = value),
            MacRow(form),
            PortSetting(L10n.Get("Net_LegacyAdapter"), L10n.Get("Net_LegacyAdapterHelp"),
                legacy, legacyLock));
        group.Margin = new Thickness(0);
        // The grouped Web card's separators reach both edges.
        foreach (var divider in ((StackPanel)group.Child).Children.OfType<Border>()) divider.Margin = new Thickness(0);
        page.Children.Add(group);
        var busy = new ProgressRing { Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed, VerticalAlignment = VerticalAlignment.Center };
        var addCond = AppBackend.Current.Settings.GetAddAdapterModificationCondition(generation, addLegacy, form.IsStaticMac, power);
        var submit = Command(L10n.Get("Pcie_Add"), async () => await RunAsync(async () =>
        {
            if (!CanWrite) return;
            var currentCond = AppBackend.Current.Settings.GetAddAdapterModificationCondition(generation, addLegacy, form.IsStaticMac, power);
            if (!currentCond.CanModify)
            {
                ShowError(CoreMessageResolver.ResolveConditionReason(currentCond));
                return;
            }
            Guid? targetSwitch = addSwitchId;
            string? mac = form.IsStaticMac ? VmNetworkPolicyDraft.NormalizeUnicastMac(form.MacAddress) : null;
            if (form.IsStaticMac && await StaticMacErrorAsync(mac, targetSwitch) is { } macError)
            {
                ShowError(macError);
                return;
            }
            if (!CanWrite || !adding || !ReferenceEquals(form, addDraft) || targetSwitch != addSwitchId) return;
            if (mac != null && (!form.IsStaticMac || MacLock != null || mac != VmNetworkPolicyDraft.NormalizeUnicastMac(form.MacAddress))) return;
            string success = targetSwitch is Guid id ? L10n.Format("Net_AddedConnected", NoticeVmName, switches[id]) : L10n.Format("Net_AddedDisconnected", NoticeVmName);
            NetworkAdapterCreationOutcome result;
            busy.Visibility = Visibility.Visible;
            busy.IsActive = true;
            try { result = await AppBackend.Current.Settings.AddNetworkAdapterAsync(VmId, targetSwitch, targetSwitch.HasValue, mac, addLegacy); }
            finally { busy.IsActive = false; busy.Visibility = Visibility.Collapsed; }
            if (result.Success && result.DeviceId is Guid createdId) CardExpansion.ExpandNew(VmId, createdId);
            string? cleanMainError = string.IsNullOrWhiteSpace(result.Error)
                ? null
                : CoreMessageResolver.PresentRaw(result.Error, result.ErrorKind).Summary;
            string? cleanCleanupError = string.IsNullOrWhiteSpace(result.CleanupError)
                ? null
                : CoreMessageResolver.PresentRaw(result.CleanupError).Summary;
            string? error = result.Success ? null : string.Join(Environment.NewLine,
                new[] { cleanMainError, cleanCleanupError, result.RetainedDeviceIds.Count == 0 ? null :
                    L10n.Format("Net_RetainedAdapter", string.Join(", ", result.RetainedDeviceIds)) }.Where(s => !string.IsNullOrWhiteSpace(s)));
            bool uncertain = result.AdapterState == VmNetworkAdapterCreationState.Unknown ||
                result.InitializationState == VmNetworkAdapterInitializationState.Unknown;
            await FinishWriteAsync(success, error, uncertain ? BackendErrorKind.OutcomeUnknown : result.ErrorKind);
            ScrollToTop();
        }), accent: true, enabled: CanWrite && addCond.CanModify);
        var actions = Actions(busy, Command(L10n.Get("Pcie_Back"), BackToList), submit);
        SetHeaderTrailingAction(actions);
    }

    private static ToggleSwitch PortSwitch()
    {
        var toggle = Switch();
        toggle.Resources["ToggleSwitchPreContentMargin"] = 6d;
        toggle.Resources["ToggleSwitchPostContentMargin"] = 6d;
        return toggle;
    }

    private FrameworkElement PortSetting(
        string title,
        string help,
        FrameworkElement control,
        string? lockReason = null,
        string? infoNote = null,
        SettingDisabledTone infoTone = SettingDisabledTone.ActionRequired)
    {
        var label = SettingLabel(title, help, out var info);
        info.SetDescription(help, lockReason ?? infoNote, lockReason != null ? SettingDisabledTone.ActionRequired : infoTone);
        control.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(control, title);
        var row = Split(label, control);
        row.VerticalAlignment = VerticalAlignment.Center;
        row.MinHeight = 32;
        if (lockReason != null) ToolTipService.SetToolTip(row, lockReason);
        if (adding)
        {
            row.Margin = new Thickness(24, 16, 24, 16);
            row.ColumnSpacing = 24;
            if (lockReason != null) label.Opacity = 0.48;
            return row;
        }
        var card = PortCard(row);
        if (lockReason != null) card.Opacity = 0.55;
        return card;
    }

    private Border PortCard(Grid content, bool energy = false) => new()
    {
        Background = ThemeHelper.ThemeBrush(this, "CardBackgroundFillColorDefaultBrush"),
        BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(4),
        Padding = energy ? new Thickness(16, 16, 16, 16) : new Thickness(16, 12, 16, 12),
        MinHeight = energy ? 112 : 64,
        Child = content
    };

    private FrameworkElement SwitchRow(Guid? current, string? currentName, Action<Guid?> select, string? lockReason = null)
    {
        var combo = new ComboBox { Width = 240, Height = 32, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var disconnected = new ComboBoxItem { Content = L10n.Get("Overview_Disconnected") };
        if (!adding) combo.Items.Add(disconnected);
        foreach (var (id, name) in switches)
        {
            var option = new ComboBoxItem { Content = name, Tag = id };
            combo.Items.Add(option);
            if (id == current) combo.SelectedItem = option;
        }
        if (adding) combo.Items.Add(disconnected);
        if (!current.HasValue) combo.SelectedItem = disconnected;
        else if (current is Guid existing && !switches.ContainsKey(existing))
        {
            var missing = new ComboBoxItem { Content = L10n.Format("Net_CurrentlyUnavailable", currentName), Tag = existing };
            combo.Items.Add(missing);
            combo.SelectedItem = missing;
        }
        combo.SelectionChanged += (_, _) => select((combo.SelectedItem as ComboBoxItem)?.Tag as Guid?);
        combo.IsEnabled = lockReason == null && combo.Items.Count > 1;
        string noSwitch = adding ? L10n.Get("Net_NoSwitchCanCreate") : L10n.Get("Net_NoSwitch");
        string help = adding ? L10n.Get("Net_ChooseSwitchHelp") : L10n.Get("Net_ChangeSwitchHelp");
        string? effectiveLock = lockReason ?? (combo.Items.Count > 1 ? null : noSwitch);
        return PortSetting(L10n.Get("Net_VirtualSwitch"), help, combo, effectiveLock);
    }

    private async Task<string?> StaticMacErrorAsync(string? mac, Guid? targetSwitch, Guid? editedDevice = null)
    {
        if (mac == null)
            return VmNetworkPolicyDraft.SuggestStaticMac(adapters) is { } example
                ? L10n.Format("Net_EnterStaticMacExample", example) : L10n.Get("Net_InvalidStaticMac");
        if (targetSwitch is not Guid switchId) return null;

        var addressLabel = L10n.Format("Common_LabeledValue", L10n.Get("Net_StaticMac"), FormatMac(mac));
        string InUse(string vmName, string adapterName) => string.Join(Environment.NewLine,
            addressLabel,
            L10n.Format("Common_LabeledValue", L10n.Get("Pcie_InUse"),
                string.Join(L10n.Get("Common_ListSeparator"), vmName, adapterName, switches.GetValueOrDefault(switchId) ?? switchId.ToString())));

        if (VmNetworkPolicyDraft.FindStaticMacOwner(adapters, switchId, mac, editedDevice) is { } owner)
            return InUse(NoticeVmName, owner.Name);

        // The local card list covers this VM only. Check other ports on the same switch before the first write.
        var token = CancellationToken;
        var inventory = await Task.Run(async () =>
        {
            await using var query = AppBackend.Current.Query.CreateScope();
            var request = new VmQueryRequest((VmQueryField[])[VmIdentityFields.Name, VmNetworkFields.DeviceId, VmNetworkFields.Name,
                VmNetworkFields.IsConnected, VmNetworkFields.SwitchId, VmNetworkFields.IsStaticMac, VmNetworkFields.MacAddress]);
            return (await query.QueryAsync(request, token)).RequireData();
        }, token).WaitAsync(token);
        foreach (var vm in inventory.VirtualMachines)
        {
            bool thisVm = Guid.TryParse(vm.Key, out var id) && id == VmId;
            var ports = vm.GetCollection(VmQueryCollection.NetworkAdapters);
            if (ports.State != VmQueryValueState.Available) return L10n.Get("Err_NoValidData");
            foreach (var port in ports.Rows)
            {
                if (thisVm && editedDevice.HasValue && port.Get(VmNetworkFields.DeviceId).Value == editedDevice.Value) continue;
                if (port.Get(VmNetworkFields.IsConnected) is { HasValue: true, Value: true } &&
                    port.Get(VmNetworkFields.SwitchId) is { HasValue: true } target && target.Value == switchId &&
                    port.Get(VmNetworkFields.IsStaticMac) is { HasValue: true, Value: true } &&
                    port.Get(VmNetworkFields.MacAddress) is { HasValue: true, Value: { } address } &&
                    VmNetworkPolicyDraft.NormalizeUnicastMac(address) == mac)
                    return InUse(vm.Get(VmIdentityFields.Name).Value ?? vm.Key, port.Get(VmNetworkFields.Name).Value ?? port.Key);
            }
        }
        return null;
    }

    private static void AttachCompactTextBehavior(TextBox box)
    {
        void Apply()
        {
            if (VisualTreeHelper.GetChildrenCount(box) == 0) return;
            var root = VisualTreeHelper.GetChild(box, 0);
            var zeroMargin = new Thickness(0);
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (VisualTreeHelper.GetChild(root, i) is not FrameworkElement child) continue;
                if (child.Name is "ContentElement" or "PlaceholderTextContentPresenter")
                {
                    if (child.VerticalAlignment != VerticalAlignment.Center) child.VerticalAlignment = VerticalAlignment.Center;
                    if (child.Margin != zeroMargin) child.Margin = zeroMargin;
                }
                else if (child.Name == "DeleteButton")
                {
                    if (child.Width != 0) child.Width = child.MinWidth = child.MaxWidth = 0;
                    if (child.Visibility != Visibility.Collapsed) child.Visibility = Visibility.Collapsed;
                    if (child.IsHitTestVisible) child.IsHitTestVisible = false;
                    if (child is Control clearButton && clearButton.IsTabStop) clearButton.IsTabStop = false;
                }
            }
        }
        // Initially collapsed inputs (such as static MAC on Add/Connection) materialize their
        // template only once made visible, after Loaded has already run.
        box.Loaded += (_, _) => Apply();
        box.SizeChanged += (_, _) => Apply();
    }

    private static TextBox CompactTextBox(string text, string placeholder, double width, double height, bool monospace = false)
    {
        var input = new TextBox
        {
            Text = text,
            PlaceholderText = placeholder,
            Width = width,
            Height = height,
            MinHeight = height,
            FontSize = monospace ? 12.5 : 14,
            Padding = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        if (monospace) input.FontFamily = AppFonts.Monospace;
        AttachCompactTextBehavior(input);
        return input;
    }

    private static string FormatMac(string address)
    {
        string? normalized = NetworkAddressUtility.NormalizeStaticMac(address);
        return normalized == null ? address : string.Join(":", normalized.Chunk(2).Select(pair => new string(pair)));
    }

    private FrameworkElement MacRow(VmNetworkAdapter form, Action? changed = null)
    {
        var toggle = PortSwitch();
        AutomationProperties.SetName(toggle, L10n.Get("Net_StaticMac"));
        toggle.IsEnabled = MacLock == null;
        toggle.IsOn = form.IsStaticMac;
        string placeholder = adding ? addMacExample ?? L10n.Get("Net_EnterStaticMac") : MacExample;
        var input = CompactTextBox(form.MacAddress, placeholder, adding ? 158 : 156, height: 30, monospace: true);
        input.IsEnabled = toggle.IsEnabled;
        AutomationProperties.SetName(input, L10n.Get("Net_StaticMacInput"));
        string? dynamicMac = policy?.ReportedDynamicMac;
        var preview = new TextBlock
        {
            Text = dynamicMac ?? (policy?.Saved.IsStaticMac == true ? L10n.Get("Net_AutoAssign") : L10n.Get("Net_Unassigned")),
            FontFamily = AppFonts.Monospace, FontSize = 12.5,
            CharacterSpacing = 24, VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
            IsTextSelectionEnabled = true
        };
        void Sync()
        {
            input.Visibility = form.IsStaticMac ? Visibility.Visible : Visibility.Collapsed;
            preview.Visibility = !adding && !form.IsStaticMac ? Visibility.Visible : Visibility.Collapsed;
        }
        input.TextChanged += (_, _) =>
        {
            // A field losing focus during a power change can still raise TextChanged after the rollback.
            if (MacLock != null) return;
            form.MacAddress = input.Text;
            Sync();
            changed?.Invoke();
        };
        input.LostFocus += (_, _) =>
        {
            if (MacLock == null && VmNetworkPolicyDraft.NormalizeUnicastMac(input.Text) is string valid) input.Text = FormatMac(valid);
        };
        toggle.Toggled += (_, _) =>
        {
            form.IsStaticMac = toggle.IsOn;
            Sync();
            changed?.Invoke();
        };
        Sync();
        string help = adding
            ? L10n.Get("Net_AddStaticMacHelp")
            : L10n.Get("Net_ChangeStaticMacHelp");
        return PortSetting(L10n.Get("Net_StaticMac"), help, Actions(10, input, preview, toggle), MacLock);
    }
}
