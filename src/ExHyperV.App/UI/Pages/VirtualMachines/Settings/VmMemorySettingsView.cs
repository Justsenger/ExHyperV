using ExHyperV.App.Backend;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using ExHyperV.App.Diagnostics;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmMemorySettingsView : VmSettingsView
{
    private readonly List<SettingFieldEditor> fields = [];
    private readonly List<SettingFieldEditor> mmioFields = [];
    private readonly Dictionary<string, SettingFieldEditor> byName = new(StringComparer.Ordinal);
    private readonly List<(string Title, Border Content)> sections = [];
    private readonly List<UIElement> sectionTrailingActions = [];
    private readonly List<(SettingFieldEditor[] Fields, Button Apply, Button Revert, bool IsMmio)> groupActions = [];
    private VmMemorySettings? snapshot;
    private readonly CheckBox confirmAlignment = new() { Visibility = Visibility.Collapsed };
    private string alignmentPreview = "";
    private VmMmioSettings? mmioSnapshot;
    private VmProcessorService.HostCapabilities? host;
    private Dictionary<string, VmQueryValueState> fieldStates = new(StringComparer.Ordinal);
    private VmState powerState;
    private string vmVersion = "";
    private static readonly ConcurrentDictionary<Guid, byte> unknownOperations = new();
    private bool uncertain
    {
        get => unknownOperations.ContainsKey(VmId);
        set
        {
            if (value) unknownOperations.TryAdd(VmId, 0);
            else unknownOperations.TryRemove(VmId, out _);
        }
    }

    private Task UnlockAndReloadAsync()
    {
        InvalidateCompute();
        uncertain = false;
        return RunAsync(LoadAsync);
    }

    protected override bool HasPendingEdits =>
        uncertain || fields.Any(f => f.HasPendingEdit) || mmioFields.Any(f => f.HasPendingEdit);

    internal override bool HasUnsavedDraft =>
        fields.Any(f => f.HasPendingEdit) || mmioFields.Any(f => f.HasPendingEdit);

    internal override bool CanApplyUnsavedDraft =>
        !IsBusy && !IsStopped && !uncertain
        && (!fields.Any(f => f.HasPendingEdit) || (snapshot != null
            && !fields.Any(f => f.HasPendingEdit && (f.InvalidNumber || IsLiveMaximumDecrease(f)))
            && !NeedsAlignmentConfirmation(fields.Where(f => f.HasPendingEdit).ToArray())))
        && (!mmioFields.Any(f => f.HasPendingEdit) || (mmioSnapshot != null
            && !mmioFields.Any(f => f.HasPendingEdit && f.InvalidNumber)));

    internal override async Task<bool> TryApplyUnsavedDraftAsync()
    {
        if (!CanApplyUnsavedDraft || !HasUnsavedDraft) return false;
        var dirtyMem = fields.Where(f => f.HasPendingEdit).ToArray();
        if (dirtyMem.Length > 0)
        {
            if (!await RunSubmissionAsync(() => ApplyMemoryAsync(dirtyMem))) return false;
        }
        var dirtyMmio = mmioFields.Where(f => f.HasPendingEdit).ToArray();
        if (dirtyMmio.Length > 0)
        {
            if (!CanApplyUnsavedDraft || !await RunSubmissionAsync(() => ApplyMmioAsync(dirtyMmio))) return false;
        }
        ShowAppliedToast();
        return true;
    }

    internal override void DiscardUnsavedDraft()
    {
        Updating = true;
        try
        {
            foreach (var field in fields.Concat(mmioFields))
                if (field.HasPendingEdit) field.Revert();
            confirmAlignment.IsChecked = false;
        }
        finally { Updating = false; }
        UpdateGroupActions();
        if (!uncertain) ClearOperationFeedback();
    }

    protected override bool CanRevalidate => !HasPendingEdits;
    protected override bool FormNeedsRefresh => !SettingsCache.IsFresh(VmId, VmSettingsCache.Memory)
        || !SettingsCache.IsFresh(VmId, VmSettingsCache.Mmio)
        || !SettingsCache.IsFresh(VmId, VmSettingsCache.Context);
    protected override bool CanRevalidateOnFocus => !HasPendingEdits;

    private Exception CreateApplyFailure(string? message, Exception? reloadFailure)
    {
        string detail = string.IsNullOrWhiteSpace(message) ? L10n.Get("Err_GenericDefault") : message;
        if (uncertain) detail = L10n.Format("Err_UncertainAfterFail", detail);
        if (reloadFailure != null) detail += "\n" + L10n.Format("Err_ReloadFailed", CoreMessageResolver.ResolveException(reloadFailure));
        return uncertain
            ? new ActionableException(detail, L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync)
            : new InvalidOperationException(detail);
    }
    private bool syncingLinks;

    public VmMemorySettingsView(Guid vmId) : base(vmId)
    {
        BuildComputeGroup();
        BuildMmioGroup();
        BuildPagesGroup();
        BuildMappingGroup();
        BuildSecurityGroup();
        BuildExtensionsGroup();
        SetSectionedBody(sections);
        BusyChanged += _ => { if (!IsStopped) UpdateGroupActions(); };
    }

    protected override void OnSectionShown(int index)
    {
        SetHeaderTrailingAction(index >= 0 && index < sectionTrailingActions.Count ? sectionTrailingActions[index] : null);
    }

    private static int GetHostMemorySliderMaxMiB()
    {
        var hostMem = AppBackend.Current.Host.TryReadHostMemoryMiB();
        if (hostMem is { TotalMiB: > 0 } hm)
        {
            long aligned = (hm.TotalMiB / 2L) * 2L;
            return (int)Math.Clamp(aligned, 512L, 1048576L);
        }
        return 65536;
    }

    private static int SnapMemoryValue(int value, int max, int step, int lowThreshold)
    {
        if (value <= lowThreshold) return 32;
        int floorStep = max / step * step;
        if (floorStep < max && value >= (floorStep + max + 1) / 2) return max;
        return Math.Min(max, (int)Math.Round((double)value / step) * step);
    }

    private void BuildComputeGroup()
    {
        int hostMemMax = GetHostMemorySliderMaxMiB();

        var startup = MemSlider(L10n.Get("Mem_Startup_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.Startup))!,
            32, hostMemMax, "MiB", maxTyped: 0,
            v => FormatMiBWithGb(v, 1),
            v => SnapMemoryValue(v, hostMemMax, 128, 80),
            L10n.Get("Mem_Startup_Desc"));

        var weight = MemSlider(L10n.Get("Mem_Weight_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.Weight))!,
            0, 10000, "", maxTyped: 10000,
            FormatMemoryWeightTooltip,
            v => (int)Math.Round(v / 100.0) * 100,
            L10n.Get("Mem_Weight_Desc"));

        var dynSwitch = MemToggle(L10n.Get("Mem_Dynamic_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.DynamicMemoryEnabled))!,
            L10n.Get("Mem_Dynamic_Desc"));
        SettingsFieldPanel.SetSpan2(dynSwitch, true);

        var minimum = MemSlider(L10n.Get("Mem_Min_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.Minimum))!,
            32, hostMemMax, "MiB", maxTyped: 0,
            v => FormatMiBWithGb(v, 1),
            v => SnapMemoryValue(v, hostMemMax, 128, 80),
            L10n.Get("Mem_Min_Desc"));

        var maximum = MemSlider(L10n.Get("Mem_Max_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.Maximum))!,
            32, hostMemMax, "MiB", maxTyped: 0,
            v => FormatMiBWithGb(v, 1),
            v => SnapMemoryValue(v, hostMemMax, 256, 144),
            L10n.Get("Mem_Max_Desc"));

        var buffer = MemSlider(L10n.Get("Mem_Buffer_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.Buffer))!,
            5, 2000, "%", maxTyped: 2000,
            v => $"{v}%",
            v => Math.Clamp((int)Math.Round(v / 5.0) * 5, 5, 2000),
            L10n.Get("Mem_Buffer_Desc"));
        SettingsFieldPanel.SetSpan2(buffer, true);

        AddPanelGroup(L10n.Get("Mem_Group_Compute"), isMmio: false, startup, weight, dynSwitch, minimum, maximum, buffer);
    }

    private void BuildMmioGroup()
    {
        var lowSize = MmioSlider(L10n.Get("Mem_LowMmio_Title"), typeof(VmMmioSettings).GetProperty(nameof(VmMmioSettings.LowSizeMiB))!,
            128, 3584, "MiB", maxTyped: 3584,
            v => FormatMiBWithGb(v, 2),
            v => (int)Math.Round(v / 128.0) * 128,
            L10n.Get("Mem_LowMmio_Desc"));

        var highSize = MmioSlider(L10n.Get("Mem_HighMmio_Title"), typeof(VmMmioSettings).GetProperty(nameof(VmMmioSettings.HighSizeMiB))!,
            512, 262656, "MiB", maxTyped: 262656,
            v => FormatMiBWithGb(v, 1),
            v => (int)Math.Round(v / 512.0) * 512,
            L10n.Get("Mem_HighMmio_Desc"));

        var highBase = MmioSlider(L10n.Get("Mem_HighBase_Title"), typeof(VmMmioSettings).GetProperty(nameof(VmMmioSettings.HighBaseMiB))!,
            4096, 262144, "MiB", maxTyped: 1073741824,
            v => FormatMiBWithGb(v, 1),
            v => (int)Math.Round(v / 1024.0) * 1024,
            L10n.Get("Mem_HighBase_Desc"));

        AddPanelGroup(L10n.Get("Mem_Group_Mmio"), isMmio: true, lowSize, highSize, highBase);
    }

    private void BuildPagesGroup()
    {
        var dynAlignment = MemChoice(L10n.Get("Mem_DynAlign_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.DynMemOperationAlignment))!,
            [
                new(0u, L10n.Get("Mem_Align_Disabled")),
                new(1u, L10n.Get("Mem_Align_Standard")),
                new(2u, L10n.Get("Mem_Align_Large")),
                new(3u, L10n.Get("Mem_Align_Huge"))
            ],
            width: 400, span2: true,
            description: L10n.Get("Mem_DynAlign_Desc"));

        int hostMemMax = GetHostMemorySliderMaxMiB();
        var maxNumaBlocks = MemSlider(L10n.Get("Mem_NumaBlocks_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.MaxMemoryBlocksPerNumaNode))!,
            32, hostMemMax, "MiB", maxTyped: 0,
            v => FormatMiBWithGb(v, 1),
            v => SnapMemoryValue(v, hostMemMax, 1024, 512),
            L10n.Get("Mem_NumaBlocks_Desc"));
        SettingsFieldPanel.SetSpan2(maxNumaBlocks, true);

        AddPanelGroup(L10n.Get("Mem_Group_Pages"), isMmio: false, dynAlignment, maxNumaBlocks);
    }

    private void BuildMappingGroup()
    {
        var backingType = MemChoice(L10n.Get("Mem_BackingType_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.BackingType))!,
            [
                new((byte)0, L10n.Get("Mem_Backing_Physical")),
                new((byte)1, L10n.Get("Mem_Backing_Virtual")),
                new((byte)2, L10n.Get("Mem_Backing_Hybrid"), Enabled: false)
            ],
            width: 430, span2: true,
            description: L10n.Get("Mem_BackingType_Desc"));

        var backingPageSize = MemChoice(L10n.Get("Mem_BackingPageSize_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.BackingPageSize))!,
            [
                new((byte)0, L10n.Get("Mem_PageSize_Default")),
                new((byte)1, L10n.Get("Mem_PageSize_Large")),
                new((byte)2, L10n.Get("Mem_PageSize_Huge"))
            ],
            width: 390, span2: true,
            description: L10n.Get("Mem_BackingPageSize_Desc"));

        var coldHint = MemToggle(L10n.Get("Mem_ColdHint_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.EnableColdHint))!,
            L10n.Get("Mem_ColdHint_Desc"));
        var hotHint = MemToggle(L10n.Get("Mem_HotHint_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.EnableHotHint))!,
            L10n.Get("Mem_HotHint_Desc"));

        var epf = MemToggle(L10n.Get("Mem_Epf_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.EnableEpf))!,
            L10n.Get("Mem_Epf_Desc"));
        var compression = MemToggle(L10n.Get("Mem_Compression_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.EnablePrivateCompressionStore))!,
            L10n.Get("Mem_Compression_Desc"));
        var gpaPinning = MemToggle(L10n.Get("Mem_GpaPinning_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.EnableGpaPinning))!,
            L10n.Get("Mem_GpaPinning_Desc"));
        SettingsFieldPanel.SetSpan2(gpaPinning, true);

        AddPanelGroup(L10n.Get("Mem_Group_Mapping"), isMmio: false, backingType, backingPageSize, coldHint, hotHint, epf, compression, gpaPinning);
    }

    private void BuildSecurityGroup()
    {
        var encPolicy = MemChoice(L10n.Get("Mem_EncPolicy_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.MemoryEncryptionPolicy))!,
            [
                new((byte)0, L10n.Get("Mem_Enc_Disabled")),
                new((byte)1, L10n.Get("Mem_Enc_IfSupported")),
                new((byte)2, L10n.Get("Mem_Enc_Always"))
            ],
            width: 400, span2: true,
            description: L10n.Get("Mem_EncPolicy_Desc"));

        var sgxEnabled = MemToggle(L10n.Get("Mem_Sgx_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.SgxEnabled))!,
            L10n.Get("Mem_Sgx_Desc"));
        SettingsFieldPanel.SetSpan2(sgxEnabled, true);

        var sgxControlMode = MemChoice(L10n.Get("Mem_SgxMode_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.SgxLaunchControlMode))!,
            [
                new(0u, L10n.Get("Mem_SgxMode_Deny")),
                new(1u, L10n.Get("Mem_SgxMode_ReadOnly")),
                new(2u, L10n.Get("Mem_SgxMode_ReadWrite"))
            ],
            width: 360, span2: true,
            description: L10n.Get("Mem_SgxMode_Desc"));

        var sgxSize = MemSlider(L10n.Get("Mem_SgxSize_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.SgxSize))!,
            2, 4096, "MiB", maxTyped: 1048576,
            v => v >= 1024 ? $"{v} MiB ({FormatGb(v, 1)})" : $"{v} MiB",
            v => Math.Max(2, (int)Math.Round(v / 2.0) * 2),
            L10n.Get("Mem_SgxSize_Desc"));
        SettingsFieldPanel.SetSpan2(sgxSize, true);

        var sgxDefault = MemString(L10n.Get("Mem_SgxDefault_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.SgxLaunchControlDefault))!,
            width: 310, placeholder: L10n.Get("Mem_SgxDefault_Placeholder"),
            description: L10n.Get("Mem_SgxDefault_Desc"));
        SettingsFieldPanel.SetSpan2(sgxDefault, true);

        AddPanelGroup(L10n.Get("Mem_Group_Security"), isMmio: false, encPolicy, sgxEnabled, sgxControlMode, sgxSize, sgxDefault);
    }

    private void BuildExtensionsGroup()
    {
        var trackingState = MemChoice(L10n.Get("Mem_TrackingState_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.MemoryAccessTrackingState))!,
            [
                new((byte)0, L10n.Get("Mem_Tracking_Disabled")),
                new((byte)1, L10n.Get("Mem_Tracking_Enabled")),
                new((byte)2, L10n.Get("Mem_Tracking_PerNuma"), Enabled: false)
            ],
            width: 430, span2: true,
            description: L10n.Get("Mem_TrackingState_Desc"));

        var trackingPolicy = MemChoice(L10n.Get("Mem_TrackingPolicy_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.MemoryAccessTrackingPolicy))!,
            [
                new((byte)0, L10n.Get("Common_Auto")),
                new((byte)1, L10n.Get("Mem_Align_Standard")),
                new((byte)2, L10n.Get("Mem_Tracking_Large")),
                new((byte)3, L10n.Get("Mem_Tracking_Huge"))
            ],
            width: 400, span2: true,
            description: L10n.Get("Mem_TrackingPolicy_Desc"));

        var cxl = MemToggle(L10n.Get("Mem_Cxl_Title"), typeof(VmMemorySettings).GetProperty(nameof(VmMemorySettings.CxlEnabled))!,
            L10n.Get("Mem_Cxl_Desc"));
        SettingsFieldPanel.SetSpan2(cxl, true);

        AddPanelGroup(L10n.Get("Mem_Group_Extensions"), isMmio: false, trackingState, trackingPolicy, cxl);
    }

    private void AddPanelGroup(string title, bool isMmio, params Grid[] rows)
    {
        var panel = new SettingsFieldPanel();
        foreach (var row in rows) panel.Children.Add(row);
        AddCustomGroup(title, panel, rows.Select(r => (SettingFieldEditor)r.Tag).ToArray(), isMmio);
    }

    private void AddCustomGroup(string title, UIElement bodyContent, SettingFieldEditor[] grouped, bool isMmio)
    {
        var apply = SettingsActionButton.CreateRect(L10n.Get("Common_Apply"), primary: true);
        var revert = SettingsActionButton.CreateRect(L10n.Get("Common_Revert"));
        apply.IsEnabled = revert.IsEnabled = false;
        apply.Click += async (_, _) =>
        {
            if (Updating || IsBusy || IsStopped || uncertain) return;
            if (!isMmio && snapshot == null) return;
            if (isMmio && mmioSnapshot == null) return;
            if (grouped.Any(f => f.InvalidNumber || IsLiveMaximumDecrease(f))) return;
            if (NeedsAlignmentConfirmation(grouped)) return;
            var submitted = grouped.Where(f => f.HasPendingEdit).ToArray();
            await RunAsync(async () =>
            {
                bool ok = isMmio ? await ApplyMmioAsync(submitted) : await ApplyMemoryAsync(submitted);
                if (ok) ShowAppliedToast();
            });
        };
        revert.Click += (_, _) =>
        {
            foreach (var field in grouped) field.Revert();
            UpdateGroupActions();
        };
        groupActions.Add((grouped, apply, revert, isMmio));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            VerticalAlignment = VerticalAlignment.Center
        };
        actions.Children.Add(revert);
        actions.Children.Add(apply);
        sectionTrailingActions.Add(actions);

        var content = new StackPanel { Padding = new Thickness(0, 0, 0, 12) };
        content.Children.Add(bodyContent);
        if (grouped.Any(f => f.Property.Name == nameof(VmMemorySettings.BackingPageSize)))
        {
            confirmAlignment.Margin = new Thickness(8, 8, 8, 0);
            confirmAlignment.Click += (_, _) => UpdateGroupActions();
            content.Children.Add(confirmAlignment);
        }
        sections.Add((title, new Border { Child = content }));
    }

    private Grid MemSlider(
        string title, PropertyInfo prop,
        int sliderMin, int sliderMax, string unitText, int maxTyped,
        Func<int, string> formatTooltip, Func<int, int> snapValue,
        string description)
    {
        string property = prop.Name;
        var adapter = new CustomSliderAdapter(
            sliderMin, sliderMax,
            val => val == null
                ? sliderMin
                : (int)Math.Clamp(Math.Round(Convert.ToDouble(val, CultureInfo.InvariantCulture)), sliderMin, int.MaxValue),
            pos => ConvertToPropertyTypedValue(pos, prop.PropertyType),
            formatTooltip,
            UnitText: unitText,
            Placeholder: "",
            MaxTypedValue: maxTyped,
            AllowAutoZero: false,
            SnapValue: snapValue);

        var field = new SettingFieldEditor(prop, SettingEditorKind.HeaderSlider, deferred: true, customSlider: adapter);
        field.HideApplyButton();
        field.ValueEdited += () => OnFieldEdited(property);
        fields.Add(field);
        byName[property] = field;

        var row = EnergyFieldRow(title, description, field);
        StyleCardBorder(row, minHeight: 112, rowSpacing: 12, padding: new Thickness(16, 16, 16, 16));
        row.Tag = field;
        return row;
    }

    private Grid MmioSlider(
        string title, PropertyInfo prop,
        int sliderMin, int sliderMax, string unitText, int maxTyped,
        Func<int, string> formatTooltip, Func<int, int> snapValue,
        string description)
    {
        var adapter = new CustomSliderAdapter(
            sliderMin, sliderMax,
            val => val == null ? sliderMin : Math.Max(sliderMin, Convert.ToInt32(Math.Min(int.MaxValue, Convert.ToUInt64(val, CultureInfo.InvariantCulture)))),
            pos => ConvertToPropertyTypedValue(pos, prop.PropertyType),
            formatTooltip,
            UnitText: unitText,
            Placeholder: "",
            MaxTypedValue: maxTyped,
            AllowAutoZero: false,
            SnapValue: snapValue);

        var field = new SettingFieldEditor(prop, SettingEditorKind.HeaderSlider, deferred: true, customSlider: adapter);
        field.HideApplyButton();
        field.ValueEdited += () => UpdateGroupActions();
        mmioFields.Add(field);

        var row = EnergyFieldRow(title, description, field);
        StyleCardBorder(row, minHeight: 112, rowSpacing: 12, padding: new Thickness(16, 16, 16, 16));
        row.Tag = field;
        return row;
    }

    private Grid MemToggle(string title, PropertyInfo prop, string description)
    {
        string property = prop.Name;
        var field = new SettingFieldEditor(prop, SettingEditorKind.Toggle, deferred: true);
        field.HideApplyButton();
        field.ValueEdited += () => OnFieldEdited(property);
        fields.Add(field);
        byName[property] = field;

        var row = FieldRow(title, description, field, SettingEditorKind.Toggle);
        StyleCardBorder(row, minHeight: 64, padding: new Thickness(16, 12, 16, 12));
        row.Tag = field;
        return row;
    }

    private Grid MemChoice(string title, PropertyInfo prop, SettingOption[] options, double width, bool span2, string description)
    {
        string property = prop.Name;
        var field = new SettingFieldEditor(prop, SettingEditorKind.Choice, options, deferred: true);
        field.HideApplyButton();
        field.ValueEdited += () => OnFieldEdited(property);
        fields.Add(field);
        byName[property] = field;

        var row = FieldRow(title, description, field, SettingEditorKind.Toggle);
        field.HorizontalAlignment = HorizontalAlignment.Right;
        field.Width = width;
        if (span2) SettingsFieldPanel.SetSpan2(row, true);
        StyleCardBorder(row, minHeight: 64, padding: new Thickness(16, 12, 16, 12));
        row.Tag = field;
        return row;
    }

    private Grid MemString(string title, PropertyInfo prop, double width, string placeholder, string description)
    {
        string property = prop.Name;
        var field = new SettingFieldEditor(prop, SettingEditorKind.Text, deferred: true);
        field.HideApplyButton();
        field.ValueEdited += () => OnFieldEdited(property);
        fields.Add(field);
        byName[property] = field;

        var row = FieldRow(title, description, field, SettingEditorKind.Toggle);
        field.HorizontalAlignment = HorizontalAlignment.Right;
        field.Width = width;
        field.TextPlaceholder = placeholder;
        StyleCardBorder(row, minHeight: 64, padding: new Thickness(16, 12, 16, 12));
        row.Tag = field;
        return row;
    }

    private void OnFieldEdited(string property)
    {
        if (Updating || syncingLinks) return;
        syncingLinks = true;
        try
        {
            if (property == nameof(VmMemorySettings.BackingType))
            {
                var bt = byName[nameof(VmMemorySettings.BackingType)].Read() as byte?;
                if (bt == 0)
                {
                    foreach (string depName in BackingFeatureProps)
                    {
                        if (byName.TryGetValue(depName, out var depField) && depField.Read() is true)
                            depField.RestoreDraft(false);
                    }
                }
                else if (bt == 1 && byName.TryGetValue(nameof(VmMemorySettings.BackingPageSize), out var pageField) && pageField.Read() is byte p && p == 2)
                {
                    pageField.RestoreDraft((byte)1);
                    ShowInformation(L10n.Get("Mem_Link_VirtualNo1Gb"));
                }
            }
            else if (property == nameof(VmMemorySettings.BackingPageSize))
            {
                if (byName[nameof(VmMemorySettings.BackingPageSize)].Read() is byte page && page == 2)
                {
                    if (byName.TryGetValue(nameof(VmMemorySettings.BackingType), out var btField) && btField.Read() is not (byte)0)
                    {
                        btField.RestoreDraft((byte)0);
                        foreach (string depName in BackingFeatureProps)
                        {
                            if (byName.TryGetValue(depName, out var depField) && depField.Read() is true)
                                depField.RestoreDraft(false);
                        }
                        ShowInformation(L10n.Get("Mem_Link_1GbNeedsPhysical"));
                    }
                }
            }
            else if (property == nameof(VmMemorySettings.SgxEnabled))
            {
                if (byName[nameof(VmMemorySettings.SgxEnabled)].Read() is true &&
                    byName.TryGetValue(nameof(VmMemorySettings.SgxSize), out var sizeField))
                {
                    var curSize = sizeField.Read() as double?;
                    if (curSize == null || curSize < 2)
                        sizeField.RestoreDraft(2d);
                }
            }
        }
        finally
        {
            syncingLinks = false;
        }
        UpdateGroupActions();
    }

    private static readonly string[] BackingFeatureProps =
    [
        nameof(VmMemorySettings.EnableColdHint),
        nameof(VmMemorySettings.EnableHotHint),
        nameof(VmMemorySettings.EnableEpf),
        nameof(VmMemorySettings.EnablePrivateCompressionStore)
    ];

    private bool maximumWarning;

    private bool NeedsAlignmentConfirmation(SettingFieldEditor[] fieldsInGroup)
    {
        var page = fieldsInGroup.FirstOrDefault(f => f.Property.Name == nameof(VmMemorySettings.BackingPageSize));
        if (page == null) return false;
        var changes = new List<string>();
        if (snapshot is { } saved && page.HasPendingEdit && page.Read() is byte size && size == 2)
        {
            // Only this group's edits are submitted. Other tabs may have unsaved values.
            void Add(string key, long before, long target)
            {
                if (before != target) changes.Add($"{L10n.Get(key)}  {before} → {target} MiB");
            }
            static long Up(long value) => value > long.MaxValue - 1024 ? value : Math.Max(1, (value + 1023) / 1024) * 1024;
            Add("Mem_Startup_Title", saved.Startup, Up(saved.Startup));
            Add("Mem_Min_Title", saved.Minimum, Up(saved.DynamicMemoryEnabled ? saved.Minimum : saved.Startup));
            Add("Mem_Max_Title", saved.Maximum, Up(saved.DynamicMemoryEnabled ? saved.Maximum : saved.Startup));
            if (saved.MaxMemoryBlocksPerNumaNode is ulong blocks && blocks <= long.MaxValue)
                Add("Mem_NumaBlocks_Title", (long)blocks, Math.Max(1024, (long)blocks / 1024 * 1024));
        }
        string preview = string.Join("\n", changes);
        if (preview != alignmentPreview)
        {
            alignmentPreview = preview;
            confirmAlignment.IsChecked = false;
            confirmAlignment.Content = new TextBlock { Text = L10n.Get("Mem_ConfirmAlignment") + "\n" + preview, TextWrapping = TextWrapping.Wrap };
            confirmAlignment.Visibility = changes.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }
        return changes.Count > 0 && confirmAlignment.IsChecked != true;
    }

    private bool IsLiveMaximumDecrease(SettingFieldEditor field) =>
        powerState == VmState.Running && snapshot is { DynamicMemoryEnabled: true } &&
        field.Property.Name == nameof(VmMemorySettings.Maximum) && field.HasPendingEdit && !field.InvalidNumber &&
        Convert.ToInt64(field.Read(), CultureInfo.InvariantCulture) < snapshot.Maximum;

    private void UpdateGroupActions()
    {
        UpdateDependentAvailability();
        bool showWarning = false;
        foreach (var group in groupActions)
        {
            bool dirty = group.Fields.Any(f => f.HasPendingEdit);
            group.Revert.IsEnabled = !Updating && !IsBusy && dirty;
            bool snapshotReady = group.IsMmio ? mmioSnapshot != null : snapshot != null;
            bool decreasing = !group.IsMmio && group.Fields.Any(IsLiveMaximumDecrease);
            showWarning |= decreasing;
            bool awaitingConfirmation = NeedsAlignmentConfirmation(group.Fields);
            group.Apply.IsEnabled = !Updating && !IsBusy && snapshotReady && !uncertain && dirty && !decreasing && !awaitingConfirmation && !group.Fields.Any(f => f.InvalidNumber);
        }
        if (Updating || uncertain || maximumWarning == showWarning) return;
        maximumWarning = showWarning;
        if (showWarning) ShowInformation(L10n.Get("Memory_LiveMaximumDecrease"), InfoBarSeverity.Warning);
        else ClearOperationFeedback();
    }

    private void UpdateDependentAvailability()
    {
        if (Updating || snapshot == null) return;
        var draft = snapshot.Clone();
        foreach (var field in fields)
            if (field.HasPendingEdit && field.TryRead(out var value)) field.Property.SetValue(draft, value);

        bool dynOn = draft.DynamicMemoryEnabled;
        foreach (string propName in new[] { nameof(VmMemorySettings.Maximum), nameof(VmMemorySettings.Buffer) })
            ApplyDependencyAvailability(propName, !dynOn, L10n.Get("Mem_Cond_NeedDynRam"), s => s.DynamicMemoryEnabled = true);
        if (dynOn && snapshot.HasAssignedDeviceOrGpu)
            ApplyDependencyAvailability(nameof(VmMemorySettings.Minimum), true, L10n.Get("Mem_Cond_MinLockedByAssignedDevice"), s => s.DynamicMemoryEnabled = true);
        else
            ApplyDependencyAvailability(nameof(VmMemorySettings.Minimum), !dynOn, L10n.Get("Mem_Cond_NeedDynRam"), s => s.DynamicMemoryEnabled = true);

        bool physicalBacking = draft.BackingType == 0;
        foreach (string propName in BackingFeatureProps)
            ApplyDependencyAvailability(propName, physicalBacking, L10n.Get("Mem_Cond_NeedVirtualBacking"), s => s.BackingType = 1);

        bool trackingDisabled = draft.MemoryAccessTrackingState != 1;
        ApplyDependencyAvailability(nameof(VmMemorySettings.MemoryAccessTrackingPolicy), trackingDisabled, L10n.Get("Mem_Cond_NeedTracking"), s => s.MemoryAccessTrackingState = 1);

        bool sgxOff = draft.SgxEnabled != true;
        foreach (string propName in new[] { nameof(VmMemorySettings.SgxLaunchControlMode), nameof(VmMemorySettings.SgxSize), nameof(VmMemorySettings.SgxLaunchControlDefault) })
            ApplyDependencyAvailability(propName, sgxOff, L10n.Get("Mem_Cond_NeedSgx"), s => s.SgxEnabled = true);
    }

    private void ApplyDependencyAvailability(string propName, bool blockedByPrereq, string prereqReason, Action<VmMemorySettings> enablePrereq)
    {
        if (!byName.TryGetValue(propName, out var editor) || snapshot == null) return;
        var withPrereq = snapshot.Clone();
        enablePrereq(withPrereq);
        var (canModify, reason, isHardUnsupported) = GetEffectiveCondition(withPrereq, propName, powerState);
        if (!canModify && isHardUnsupported)
            editor.SetAvailability(false, reason, isHardUnsupported: true);
        else if (fieldStates.GetValueOrDefault(propName) != VmQueryValueState.Available)
            editor.SetAvailability(false, L10n.Get("Err_NoValidData"), isHardUnsupported: false);
        else if (blockedByPrereq && !canModify && !string.IsNullOrWhiteSpace(reason))
            editor.SetAvailability(false, CoreMessageResolver.CombineActionReasons(reason, prereqReason), SettingDisabledTone.ActionRequired);
        else if (blockedByPrereq)
            editor.SetAvailability(false, prereqReason, isHardUnsupported: false);
        else if (!canModify)
            editor.SetAvailability(false, reason, isHardUnsupported: false);
        else
            editor.SetAvailability(!uncertain, null, isHardUnsupported: false);
    }

    private (bool CanModify, string? Reason, bool IsHardUnsupported) GetEffectiveCondition(VmMemorySettings mem, string propName, VmState state)
    {
        var cond = AppBackend.Current.Settings.GetMemoryModificationCondition(mem, propName, state, vmVersion);
        if (!cond.CanModify) return (false, CoreMessageResolver.ResolveConditionReason(cond), cond.IsHardUnsupported);
        if (host is { IsIntel: false } && propName is nameof(VmMemorySettings.SgxEnabled)
            or nameof(VmMemorySettings.SgxSize) or nameof(VmMemorySettings.SgxLaunchControlMode) or nameof(VmMemorySettings.SgxLaunchControlDefault))
        {
            return propName == nameof(VmMemorySettings.SgxEnabled) && mem.SgxEnabled == true
                ? (true, null, false)
                : (false, L10n.Get("Cond_RequiresIntel"), true);
        }
        return (true, null, false);
    }

    protected override async Task LoadAsync()
    {
        int version = FormVersion;
        if (!IsSilentLoading && !HasUnsavedDraft)
        {
            snapshot = null;
            mmioSnapshot = null;
            foreach (var field in fields.Concat(mmioFields)) field.SetAvailability(false, null);
        }

        var memoryTask = ReadFormAsync(VmSettingsCache.Memory);
        var mmioTask = ReadFormAsync(VmSettingsCache.Mmio);
        var hostTask = ReadHostCapabilitiesAsync();
        var contextTask = ReadFormAsync(VmSettingsCache.Context);
        await Task.WhenAll(memoryTask, mmioTask, hostTask, contextTask).WaitAsync(CancellationToken);

        if (!CanApplyForm(version)) return;
        var observation = await memoryTask;
        var memory = observation.Values;
        var mmio = (await mmioTask).Clone();
        host = await hostTask;
        var ctx = await contextTask;
        powerState = ctx.State;
        vmVersion = ctx.Version;
        if (IsStopped) return;

        snapshot = memory;
        mmioSnapshot = mmio;
        fieldStates = observation.States.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

        int hostMemMax = GetHostMemorySliderMaxMiB();
        Updating = true;
        List<string>? unavailableFields = null;
        try
        {
            foreach (var field in fields)
            {
                var name = field.Property.Name;
                if (name is nameof(VmMemorySettings.Startup) or nameof(VmMemorySettings.Minimum)
                    or nameof(VmMemorySettings.Maximum) or nameof(VmMemorySettings.MaxMemoryBlocksPerNumaNode))
                    field.UpdateSliderBounds(32, hostMemMax);
                object? value = field.Property.GetValue(memory);
                if (name == nameof(VmMemorySettings.BackingPageSize))
                    field.SetOptions(memory.SupportsBackingPageSize
                        ? (SettingOption[])[new((byte)0, L10n.Get("Mem_PageSize_Default")), new((byte)1, L10n.Get("Mem_PageSize_Large")), new((byte)2, L10n.Get("Mem_PageSize_Huge"))]
                        : (SettingOption[])[new((byte)1, L10n.Get("Mem_PageSize_Large")), new((byte)2, L10n.Get("Mem_PageSize_Huge"))]);
                var (canModify, condReason, isHardUnsupported) = GetEffectiveCondition(memory, name, powerState);
                bool fieldUnavailable = canModify && observation.States.GetValueOrDefault(name) != VmQueryValueState.Available;
                if (fieldUnavailable) (unavailableFields ??= []).Add(name);
                string? error = !canModify
                    ? condReason
                    : fieldUnavailable
                        ? L10n.Get("Err_NoValidData")
                        : null;
                field.Load(value, error == null && !uncertain, error, !canModify && isHardUnsupported);
            }
            foreach (var field in mmioFields)
            {
                var value = field.Property.GetValue(mmio);
                var condition = AppBackend.Current.Settings.GetMmioModificationCondition(powerState);
                var error = value == null
                    ? L10n.Get("Cond_HostSettingMissing")
                    : condition.CanModify ? null : CoreMessageResolver.ResolveConditionReason(condition);
                field.Load(value, error == null && !uncertain, error, value == null || condition.IsHardUnsupported);
            }
            if (unavailableFields is { Count: > 0 })
            {
                AppDiagnostics.Write("UI", "MemorySettingsUnavailable",
                    $"fields={string.Join(',', unavailableFields)}", TraceEventType.Warning);
                ShowRecoveryWarning(L10n.Get("Err_PartialReadUnavailable"), UnlockAndReloadAsync);
            }
        }
        finally
        {
            Updating = false;
        }
        UpdateGroupActions();
        if (uncertain) ShowRecoveryWarning(L10n.Get("Err_UncertainLock"), UnlockAndReloadAsync);
        else if (host is { IsIntel: false } && memory.SgxEnabled == true && unavailableFields == null)
            ShowInformation(L10n.Get("Mem_Info_SgxUnsupportedEnabled"), InfoBarSeverity.Warning);
    }

    private async Task<bool> ApplyMemoryAsync(SettingFieldEditor[] submitted)
    {
        if (snapshot == null) return false;
        var proposed = snapshot.Clone();
        var changed = new List<string>();
        foreach (var field in submitted)
        {
            object? value = field.Read();
            if (Equals(field.Property.GetValue(snapshot), value)) continue;
            field.Property.SetValue(proposed, value);
            changed.Add(field.Property.Name);
        }
        if (changed.Count == 0) return false;
        ValidateMemoryConstraints(proposed, changed);
        var current = (await AppBackend.Current.Settings.GetVmMemorySettingsAsync(VmId).WaitAsync(CancellationToken)).RequireData();
        var values = current.Values;
        CheckEditBaseline(submitted.All(f => fieldStates.GetValueOrDefault(f.Property.Name) == current.States.GetValueOrDefault(f.Property.Name)
            && SnapshotsEqual(f.Property.GetValue(snapshot), f.Property.GetValue(values))));

        BackendResult? result = null;
        Exception? failure = null;
        bool anySucceeded = false;
        try
        {
            InvalidateCompute();
            result = await AppBackend.Current.Settings.SetVmMemorySettingsAsync(VmId, proposed, changed);
            if (result.ErrorKind == BackendErrorKind.OutcomeUnknown) uncertain = true;
            anySucceeded = result.Success || result.Steps.Any(s => s.State == BackendStepState.Succeeded && s.Name != "RecoverVmms");
        }
        catch (Exception ex) { failure = ex; if (ex is BackendOperationException core && core.Result.ErrorKind == BackendErrorKind.OutcomeUnknown) uncertain = true; }
        finally { InvalidateCompute(); }
        return await FinishSubmissionAsync(submitted, result, failure, anySucceeded);
    }

    private async Task<bool> ApplyMmioAsync(SettingFieldEditor[] submitted)
    {
        if (mmioSnapshot == null) return false;
        var proposed = mmioSnapshot.Clone();
        var changed = new List<SettingFieldEditor>();
        foreach (var field in submitted)
        {
            object? value = field.Read();
            if (value == null) throw new ArgumentException(L10n.Get("Mem_Err_MmioEmpty"));
            if (Equals(field.Property.GetValue(mmioSnapshot), value)) continue;
            field.Property.SetValue(proposed, value);
            changed.Add(field);
        }
        if (changed.Count == 0) return false;

        var current = (await AppBackend.Current.Settings.GetMmioSettingsAsync(VmId).WaitAsync(CancellationToken)).RequireData();
        CheckEditBaseline(changed.All(f => SnapshotsEqual(f.Property.GetValue(mmioSnapshot), f.Property.GetValue(current))));
        BackendResult? result = null;
        Exception? failure = null;
        bool anySucceeded = false;
        try
        {
            InvalidateCompute();
            foreach (var field in changed)
            {
                result = await AppBackend.Current.Settings.SetMmioSettingAsync(VmId, proposed, field.Property.Name);
                if (result.ErrorKind == BackendErrorKind.OutcomeUnknown)
                {
                    uncertain = true;
                    break;
                }
                if (!result.Success) break;
                anySucceeded = true;
            }
        }
        catch (Exception ex) { failure = ex; if (ex is BackendOperationException core && core.Result.ErrorKind == BackendErrorKind.OutcomeUnknown) uncertain = true; }
        finally { InvalidateCompute(); }
        return await FinishSubmissionAsync(submitted, result, failure, anySucceeded);
    }

    private async Task<bool> FinishSubmissionAsync(SettingFieldEditor[] submitted, BackendResult? result, Exception? failure, bool anySucceeded)
    {
        bool saved = result is { Success: true } && failure == null && !uncertain;
        if (anySucceeded)
        {
            NotifyChanged();
            // Rebase partial writes on the read-back without losing the remaining edits.
            var drafts = fields.Concat(mmioFields).Where(f => f.HasPendingEdit && (!saved || !submitted.Contains(f)))
                .Select(f => (Field: f, Draft: f.CaptureDraft())).ToArray();
            try
            {
                await LoadAsync();
                RestoreOtherDrafts(drafts);
                UpdateGroupActions();
            }
            catch (Exception ex) { failure ??= ex; }
        }

        if (result != null && (!result.Success || uncertain)) throw CreateApplyFailure(CoreMessageResolver.ResolveError(result), failure);
        if (failure != null) throw uncertain ? new ActionableException(CoreMessageResolver.ResolveException(failure), L10n.Get("Action_RefreshStatus"), UnlockAndReloadAsync) : failure;
        return saved;
    }

    private void RestoreOtherDrafts((SettingFieldEditor Field, object? Draft)[] otherDrafts)
    {
        if (otherDrafts.Length == 0) return;
        static bool IsPrerequisite(SettingFieldEditor field) => field.Property.Name is
            nameof(VmMemorySettings.DynamicMemoryEnabled) or
            nameof(VmMemorySettings.BackingType) or
            nameof(VmMemorySettings.MemoryAccessTrackingState) or
            nameof(VmMemorySettings.SgxEnabled);

        Updating = true;
        try
        {
            foreach (var (field, draft) in otherDrafts)
                if (IsPrerequisite(field) && !Equals(field.CaptureDraft(), draft))
                    field.RestoreDraft(draft);
        }
        finally { Updating = false; }

        UpdateDependentAvailability();

        Updating = true;
        try
        {
            foreach (var (field, draft) in otherDrafts)
                if (!IsPrerequisite(field) && !Equals(field.CaptureDraft(), draft))
                    field.RestoreDraft(draft);
        }
        finally { Updating = false; }
    }

    private static void ValidateMemoryConstraints(VmMemorySettings proposed, IReadOnlyCollection<string> changed)
    {
        if (changed.Contains(nameof(VmMemorySettings.Startup)) && proposed.Startup <= 0)
            throw new ArgumentException(L10n.Get("Mem_Val_StartupPositive"));
        if (changed.Contains(nameof(VmMemorySettings.Minimum)) && proposed.Minimum <= 0)
            throw new ArgumentException(L10n.Get("Mem_Val_MinPositive"));
        if (changed.Contains(nameof(VmMemorySettings.Maximum)) && proposed.Maximum <= 0)
            throw new ArgumentException(L10n.Get("Mem_Val_MaxPositive"));
        if (changed.Contains(nameof(VmMemorySettings.Weight)) && proposed.Weight > 10000)
            throw new ArgumentException(L10n.Get("Mem_Val_WeightRange"));
        if (changed.Contains(nameof(VmMemorySettings.Buffer)) && proposed.Buffer is < 5 or > 2000)
            throw new ArgumentException(L10n.Get("Mem_Val_BufferRange"));

        if (proposed.DynamicMemoryEnabled && changed.Any(p => p is nameof(VmMemorySettings.Minimum)
            or nameof(VmMemorySettings.Maximum) or nameof(VmMemorySettings.Startup) or nameof(VmMemorySettings.DynamicMemoryEnabled) or nameof(VmMemorySettings.Buffer)))
        {
            if (proposed.HasAssignedDeviceOrGpu)
                proposed.Minimum = proposed.Startup;
            if (proposed.Minimum > proposed.Maximum)
                throw new ArgumentException(L10n.Format("Mem_Val_MinGtMax", proposed.Minimum, proposed.Maximum));
            if (proposed.Minimum > proposed.Startup)
                throw new ArgumentException(L10n.Format("Mem_Val_MinGtStartup", proposed.Minimum, proposed.Startup));
            if (proposed.Startup > proposed.Maximum)
                throw new ArgumentException(L10n.Format("Mem_Val_StartupGtMax", proposed.Startup, proposed.Maximum));
        }
    }

    private static string FormatMiBWithGb(int mib, int maxDecimals)
    {
        double gb = mib / 1024.0;
        if (Math.Round(gb, maxDecimals) <= 0) return $"{mib} MiB";
        return $"{mib} MiB ({FormatGb(mib, maxDecimals)})";
    }

    private static string FormatGb(int mib, int maxDecimals)
    {
        double gb = mib / 1024.0;
        if (mib % 1024 == 0) return $"{(int)gb} GB";
        return gb.ToString("0." + new string('#', maxDecimals), CultureInfo.InvariantCulture) + " GB";
    }

    private static string FormatMemoryWeightTooltip(int val)
    {
        if (val == 5000) return L10n.Get("Mem_Weight_Equal");
        double mult = val / 5000.0;
        string multStr = mult < 1
            ? mult.ToString("0.##", CultureInfo.InvariantCulture)
            : mult.ToString("0.#", CultureInfo.InvariantCulture);
        return val < 5000 ? L10n.Format("Mem_Weight_Low", multStr) : L10n.Format("Mem_Weight_High", multStr);
    }

    private static object ConvertToPropertyTypedValue(int value, Type propertyType)
    {
        var underlying = Nullable.GetUnderlyingType(propertyType) ?? propertyType;
        if (underlying == typeof(long)) return (long)value;
        if (underlying == typeof(int)) return value;
        if (underlying == typeof(uint)) return (uint)Math.Max(0, value);
        if (underlying == typeof(ulong)) return (ulong)Math.Max(0, value);
        if (underlying == typeof(double)) return (double)value;
        return Convert.ChangeType(value, underlying, CultureInfo.InvariantCulture);
    }
}
