using System.Globalization;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings.Pcie;

public sealed partial class VmPcieSettingsView
{
    private sealed record Candidate(PcieDeviceInfo Device, string Label, bool Selectable, string? Reason = null, string? Hint = null);
    private IReadOnlyList<Candidate> pool = [];
    private readonly HashSet<PcieDeviceInfo> selected = [];
    private readonly HashSet<string> poolExpanded = new(StringComparer.OrdinalIgnoreCase);
    private string targetName = "";

    private Task OpenPickerAsync()
    {
        selected.Clear();
        poolExpanded.Clear();
        return PresentAsync(HostInventory.TryGetPcie, () => HostInventory.GetPcieAsync(false, CancellationToken),
            ApplyInventory, () => page == Page.Picker);
    }

    private void ApplyInventory(PcieInventory snapshot)
    {
        var inventory = snapshot.Host;
        targetName = inventory.VirtualMachines.FirstOrDefault(vm => vm.VirtualMachineId == VmId)?.VirtualMachineName ?? VmId.ToString("D");
        Candidate Describe(PcieDeviceInfo device)
        {
            var owner = device.Assignment;
            if (owner.VirtualMachineId == VmId || settings!.Devices.Any(d => d.Path.Length > 0 && SameId(d.Path, device.Path)))
                return new(device, T("InUse"), false);
            if (device.HardwareRestrictions.Count > 0)
                return new(device, T("Unavailable"), false, ResolveHardwareRestrictionReason(device.HardwareRestrictions));
            if (snapshot.BlockedControllers.TryGetValue(device.InstanceId, out var error))
                return new(device, T("Unavailable"), false,
                    error == null ? T("SystemDisk")
                    : error == PcieInventory.SpecialDiskMarker ? T("SpecialDisk")
                    : F("DiskQueryFailed", error));
            if (owner.VirtualMachineId is Guid id)
            {
                var state = snapshot.Owners.GetValueOrDefault(id, VmState.Unknown);
                if (state == VmState.Unknown) return new(device, T("Unavailable"), false, T("OwnerUnknown"));
                bool off = state == VmState.PoweredOff;
                bool running = state == VmState.Running;
                string name = owner.VirtualMachineName ?? id.ToString("D");
                if (!off && !running) return new(device, T("Unavailable"), false, F("OwnerMustStop", name));
                return new(device, T("OtherVm"), true, Reason: F("TransferFrom", name));
            }
            string? quirkReason = device.ResetQuirk switch
            {
                PcieResetQuirk.AmdResetBug => T("ResetQuirk_AmdResetBug"),
                PcieResetQuirk.BrokenReset => T("ResetQuirk_BrokenReset"),
                _ => null
            };
            return new(device, T("Available"), true, Reason: quirkReason);
        }

        var sort = StringComparer.Create(CultureInfo.GetCultureInfo("en-US"), CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
        pool = inventory.Devices.Select(Describe).OrderByDescending(c => c.Selectable)
            .ThenBy(c => c.Device.FriendlyName, sort).ThenBy(c => c.Device.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var previous = selected.Select(d => (d.InstanceId, d.Path, d.Assignment)).ToHashSet();
        selected.Clear();
        foreach (var item in pool.Where(c => c.Selectable && previous.Contains((c.Device.InstanceId, c.Device.Path, c.Device.Assignment))))
            selected.Add(item.Device);
        RenderPicker();
    }

    private Button? pickerAddButton;
    private StackPanel? pickerHeaderActions;

    private void RenderPicker()
    {
        bool enteringPicker = page != Page.Picker;
        BeginPage(Page.Picker);
        if (pickerAddButton == null || pickerHeaderActions == null)
        {
            pickerAddButton = Command(T("Add"), () => _ = RunFlowSegmentAsync(StartFlowAsync), accent: true);
            pickerHeaderActions = Actions(Command(T("Back"), RenderList), pickerAddButton);
        }
        pickerAddButton.IsEnabled = CanAddSelectedDevices;
        if (enteringPicker)
            SetHeaderTrailingAction(pickerHeaderActions);
        if (pool.Count == 0) body.Children.Add(new TextBlock { Text = T("EmptyPool") });
        foreach (var item in pool)
        {
            int index = body.Children.Count;
            body.Children.Add(BuildPickerCard(item, index));
        }
    }

    private Border BuildPickerCard(Candidate item, int index)
    {
        var d = item.Device;
        var check = new CheckBox
        {
            IsEnabled = item.Selectable,
            IsChecked = selected.Contains(d)
        };
        AutomationProperties.SetName(check, d.FriendlyName);
        var tag = Badge(this, item.Label);
        if (item.Hint != null) ToolTipService.SetToolTip(tag, item.Hint);
        var actions = Actions(4, tag);
        if (item.Reason != null)
            actions.Children.Add(new SettingInfoButton(item.Label, item.Reason) { Width = 22, Height = 22, MinWidth = 22, MinHeight = 22 });
        bool open = poolExpanded.Contains(d.InstanceId);
        void Toggle()
        {
            if (!poolExpanded.Remove(d.InstanceId)) poolExpanded.Add(d.InstanceId);
            body.Children[index] = BuildPickerCard(item, index);
        }
        actions.Children.Add(ExpandButton(this, open, Toggle));
        var header = PickerHeader(check, Identity(d.FriendlyName, d.ClassType), actions, Toggle);
        var card = CardShell(this, header, open ? Details(string.IsNullOrWhiteSpace(d.ClassType) ? d.DisplayClassType : d.ClassType,
            d.Vendor, d.InstanceId, d.Path, d.IncludedDevices) : null);
        card.Opacity = item.Selectable ? 1 : 0.48;
        check.Click += (_, _) =>
        {
            if (check.IsChecked == true) selected.Add(d);
            else selected.Remove(d);
            pickerAddButton!.IsEnabled = CanAddSelectedDevices;
        };
        return card;
    }

    private string ResolveHardwareRestrictionReason(IReadOnlyList<PcieHardwareRestriction> restrictions) =>
        string.Join("\n", restrictions.Distinct().Select(r => r switch
        {
            PcieHardwareRestriction.HostIovUnsupported => T("HardwareRestriction_HostIovUnsupported"),
            PcieHardwareRestriction.PcipDriverMissing => T("HardwareRestriction_PcipDriverMissing"),
            PcieHardwareRestriction.NoNativePciExpressControl => T("HardwareRestriction_NoNativePciExpressControl"),
            PcieHardwareRestriction.RequiresReservedMemoryRegion => T("HardwareRestriction_RequiresReservedMemoryRegion"),
            PcieHardwareRestriction.NotPciExpress => T("HardwareRestriction_NotPciExpress"),
            PcieHardwareRestriction.NoMessageSignaledInterrupt => T("HardwareRestriction_NoMessageSignaledInterrupt"),
            PcieHardwareRestriction.NotDisableable => T("HardwareRestriction_NotDisableable"),
            _ => T("Unavailable")
        }));
}
