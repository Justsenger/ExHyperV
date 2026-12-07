
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.ConsoleHost;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Windows.System;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmAdvancedSettingsView : VmSettingsView
{
    public enum Section { All, Console, Power, Other }

    private static string DefaultResolution => L10n.Get("Common_Default");

    private static readonly string[] ResolutionPresets =
    [
        "3840 x 2160", "2560 x 1440", "1920 x 1200", "1920 x 1080",
        "1600 x 900", "1366 x 768", "1280 x 1024", "1280 x 720", "1024 x 768", "800 x 600"
    ];

    private sealed record CardMeta(string Title, string Description, Grid Label, SettingInfoButton Info);

    private enum ConsoleSubTab { General, Basic, Enhanced, External }

    private readonly ToggleSwitch autoConsole = new()
    {
        OnContent = string.Empty,
        OffContent = string.Empty,
        VerticalAlignment = VerticalAlignment.Center,
        MinWidth = 42,
        IsEnabled = true
    };
    private readonly SettingsSegmentedPill defaultSessionPill = new() { MinWidth = 288 };
    private readonly ToggleSwitch console = Switch();
    private readonly ToggleSwitch numLock = Switch();
    private readonly ToggleSwitch lockOnDisconnect = Switch();
    private readonly ToggleSwitch enhancedClipboard = Switch();
    private bool savedEnhancedAudioOutput = true;
    private bool savedEnhancedAudioInput = true;
    private readonly ToggleSwitch hibernation = Switch();
    private readonly ToggleSwitch turnOffOnRestart = Switch();
    private readonly ToggleSwitch bootVpci = Switch();
    private readonly ToggleSwitch fullScsi = Switch();
    private readonly ToggleSwitch battery = Switch();
    private readonly Button presetButton;
    private readonly TextBox resolution = new()
    {
        BorderThickness = new Thickness(0),
        CornerRadius = new CornerRadius(4, 0, 0, 4)
    };
    private readonly Button applyResolution = new() { Content = L10n.Get("Common_Apply"), IsEnabled = false };
    private readonly Dictionary<ToggleSwitch, bool> applied = [];
    private readonly ContentControl consoleTabsHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ContentControl consoleEnhancedNoticeHost = new()
    {
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Visibility = Visibility.Collapsed
    };
    private readonly SettingsFieldPanel generalConsolePanel = new() { Spacing = 12 };
    private readonly SettingsFieldPanel basicConsolePanel = new() { Spacing = 12, Visibility = Visibility.Collapsed };
    private readonly StackPanel enhancedConsoleHost = new() { Spacing = 10, Visibility = Visibility.Collapsed };
    private ConsoleSubTab consoleTab = ConsoleSubTab.General;
    private bool updatingConsolePrefs;
    private bool? defaultSessionIncludesExternal;
    private VmState lastVmState = VmState.Unknown;
    private readonly Dictionary<FrameworkElement, CardMeta> cardMeta = [];
    private VmDisplayResolution? appliedResolution;
    private string appliedResolutionText = string.Empty;

    private readonly Section activeSection;

    public VmAdvancedSettingsView(Guid vmId, Section section = Section.All) : base(vmId)
    {
        activeSection = section;

        var presets = new MenuFlyout();
        foreach (string preset in ResolutionPresets.Prepend(DefaultResolution))
        {
            var item = new MenuFlyoutItem { Text = preset };
            item.Click += (_, _) => resolution.Text = preset;
            presets.Items.Add(item);
        }
        presetButton = new Button
        {
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon { Glyph = "\uE70D", FontSize = 12 },
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = new CornerRadius(0, 4, 4, 0),
            Padding = new Thickness(8, 0, 8, 0),
            Width = 32,
            IsEnabled = false,
            Flyout = presets
        };
        AutomationProperties.SetName(presetButton, L10n.Get("Advanced_SelectPresetResolution"));
        var resolutionField = new Grid { MinWidth = 188, MaxWidth = 220 };
        resolutionField.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        resolutionField.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(presetButton, 1);
        resolutionField.Children.Add(resolution);
        resolutionField.Children.Add(presetButton);
        AutomationProperties.SetName(resolution, L10n.Get("Advanced_DefaultResolution"));
        var resolutionEditor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        resolutionEditor.Children.Add(new Border
        {
            Background = Brush("TextControlBackground"),
            BorderBrush = Brush("TextControlBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = resolutionField
        });
        resolutionEditor.Children.Add(applyResolution);
        applyResolution.Style = (Style)Application.Current.Resources["AccentButtonStyle"];

        Border MakeToggleCard(string title, string desc, ToggleSwitch toggle, bool span2 = false)
        {
            var card = UniformCard(title, desc, toggle, out var label, out var info, span2);
            cardMeta[toggle] = new(title, desc, label, info);
            return card;
        }

        Border MakeResolutionCard()
        {
            string title = L10n.Get("Advanced_DefaultResolution");
            string desc = L10n.Get("Advanced_DefaultResolutionHelp");
            var card = UniformCard(title, desc, resolutionEditor, out var label, out var info, span2: true);
            cardMeta[resolution] = new(title, desc, label, info);
            return card;
        }

        var panel = new SettingsFieldPanel { Spacing = 12 };
        void AddEnhancedFeatureCards(SettingsFieldPanel target)
        {
            target.Children.Add(MakeToggleCard(
                L10n.Get("Advanced_EnhancedClipboard"),
                L10n.Get("Advanced_EnhancedClipboardHelp"),
                enhancedClipboard,
                span2: true));
        }

        UIElement bodyRoot = panel;
        switch (section)
        {
            case Section.Power:
                panel.Children.Add(MakeToggleCard(
                    L10n.Get("Advanced_AllowHibernation"),
                    L10n.Get("Advanced_HibernationHelp"),
                    hibernation,
                    span2: true));
                panel.Children.Add(MakeToggleCard(
                    L10n.Get("Advanced_ShutdownOnRestart"),
                    L10n.Get("Advanced_ShutdownOnRestartHelp"),
                    turnOffOnRestart,
                    span2: true));
                panel.Children.Add(MakeToggleCard(
                    L10n.Get("Advanced_BatteryPassthrough"),
                    L10n.Get("Advanced_BatteryHelp"),
                    battery,
                    span2: true));
                break;

            case Section.Console:
                generalConsolePanel.Children.Add(UniformCard(
                    L10n.Get("Settings_ConsoleSession"),
                    L10n.Get("Settings_ConsoleHelp"),
                    defaultSessionPill,
                    out _,
                    out _,
                    span2: true));
                generalConsolePanel.Children.Add(UniformCard(
                    L10n.Get("Settings_AutoConsole"),
                    null,
                    autoConsole,
                    out _,
                    out _,
                    span2: true));
                AutomationProperties.SetName(autoConsole, L10n.Get("Settings_AutoConsole"));
                AutomationProperties.SetName(defaultSessionPill, L10n.Get("Settings_ConsoleSession"));
                RefreshGeneralConsolePreferences();

                basicConsolePanel.Children.Add(MakeToggleCard(
                    L10n.Get("Advanced_EnableConsole"),
                    L10n.Get("Advanced_ConsoleHelp"),
                    console,
                    span2: true));
                basicConsolePanel.Children.Add(MakeToggleCard(
                    L10n.Get("Advanced_LockOnDisconnect"),
                    L10n.Get("Advanced_LockOnDisconnectHelp"),
                    lockOnDisconnect,
                    span2: true));
                basicConsolePanel.Children.Add(MakeResolutionCard());

                var enhancedPanel = new SettingsFieldPanel { Spacing = 12 };
                AddEnhancedFeatureCards(enhancedPanel);
                enhancedConsoleHost.Children.Add(consoleEnhancedNoticeHost);
                enhancedConsoleHost.Children.Add(enhancedPanel);

                RenderConsoleTabs();
                if (Application.Current is App { Appearance: { } appearance })
                {
                    Loaded += (_, _) =>
                    {
                        appearance.Changed += OnConsoleAppearanceChanged;
                        ConsoleExtensionCatalog.Local.Changed += OnExternalExtensionChanged;
                        RefreshGeneralConsolePreferences();
                        RenderConsoleTabs();
                    };
                    Unloaded += (_, _) =>
                    {
                        appearance.Changed -= OnConsoleAppearanceChanged;
                        ConsoleExtensionCatalog.Local.Changed -= OnExternalExtensionChanged;
                    };
                }
                bodyRoot = new StackPanel
                {
                    Spacing = 12,
                    Children = { consoleTabsHost, generalConsolePanel, basicConsolePanel, enhancedConsoleHost, displayCards }
                };
                break;

            case Section.Other:
                break;

            default:
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_AllowHibernation"), L10n.Get("Advanced_HibernationHelp"), hibernation, span2: true));
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_ShutdownOnRestart"), L10n.Get("Advanced_ShutdownOnRestartHelp"), turnOffOnRestart, span2: true));
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_BatteryPassthrough"), L10n.Get("Advanced_BatteryHelp"), battery, span2: true));
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_EnableConsole"), L10n.Get("Advanced_ConsoleHelp"), console, span2: true));
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_LockOnDisconnect"), L10n.Get("Advanced_LockOnDisconnectHelp"), lockOnDisconnect, span2: true));
                panel.Children.Add(MakeResolutionCard());
                AddEnhancedFeatureCards(panel);
                break;
        }

        if (section is Section.All or Section.Other)
        {
            panel.Children.Add(MakeToggleCard(L10n.Get("Pcie_Boot"), L10n.Get("Pcie_BootHelp"), bootVpci, span2: true));
            panel.Children.Add(MakeToggleCard(L10n.Get("Pcie_FullScsi"), L10n.Get("Pcie_FullScsiHelp"), fullScsi, span2: true));
            panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_NumLock"), L10n.Get("Advanced_NumLockHelp"), numLock, span2: true));
        }

        var content = new StackPanel { Margin = new Thickness(0, 4, 0, 24) };
        content.Children.Add(bodyRoot);
        SetBody(content);

        autoConsole.Toggled += (_, _) => SaveConsolePreference(prefs => prefs.WithVmAutoOpenConsole(VmId, autoConsole.IsOn));
        defaultSessionPill.SelectionChanged += value =>
        {
            if (value is not ConsoleSessionMode mode) return;
            SaveConsolePreference(prefs => prefs.WithVmDefaultConsoleSession(VmId, mode), () => ConsoleWindow.SyncPreferredMode(VmId, mode));
        };
        console.Toggled += async (_, _) => await ApplyAsync(() => VmConsoleSupportService.SetConsoleSupportAsync(VmId, console.IsOn));
        numLock.Toggled += async (_, _) => await ApplyAsync(() => VmBootService.SetBootNumLockAsync(VmId, numLock.IsOn));
        lockOnDisconnect.Toggled += async (_, _) => await ApplyAsync(() => VmConsoleSupportService.SetLockOnDisconnectAsync(VmId, lockOnDisconnect.IsOn));
        enhancedClipboard.Toggled += async (_, _) => await ApplyAsync(() => VmConsoleSupportService.SetEnhancedFeaturesAsync(VmId, enhancedClipboard.IsOn, savedEnhancedAudioOutput, savedEnhancedAudioInput));
        hibernation.Toggled += async (_, _) => await ApplyAsync(() => VmPowerService.SetHibernationEnabledAsync(VmId, hibernation.IsOn));
        turnOffOnRestart.Toggled += async (_, _) => await ApplyAsync(() => VmPowerService.SetTurnOffOnGuestRestartAsync(VmId, turnOffOnRestart.IsOn));
        bootVpci.Toggled += async (_, _) => await ApplyAsync(() => VmPcieService.SetBootPciExpressAsync(VmId, bootVpci.IsOn));
        fullScsi.Toggled += async (_, _) => await ApplyAsync(() => VmStorageService.SetFullScsiCommandSetEnabledAsync(VmId, fullScsi.IsOn));
        battery.Toggled += async (_, _) => await ApplyAsync(() => VmPowerService.SetBatteryEnabledAsync(VmId, battery.IsOn));
        resolution.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await SubmitResolutionAsync();
        };
        applyResolution.Click += async (_, _) => await SubmitResolutionAsync();
    }

    private Task ApplyAsync(Func<Task<ApiResponse>> write)
    {
        if (Updating || IsBusy || IsStopped) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            ApiResponse result;
            try { result = await write(); }
            catch { RestoreApplied(); throw; }
            if (!result.Success) RestoreApplied();
            if (result.Success) NotifyChanged();
            await ReloadAfterWriteAsync(result);
        });
    }

    private void RestoreApplied()
    {
        if (IsStopped) return;
        Updating = true;
        try { foreach (var (toggle, value) in applied) toggle.IsOn = value; }
        finally { Updating = false; }
    }

    private VmQueryField[] QueryFieldsForSection() => activeSection switch
    {
        Section.Power =>
        [
            VmPowerBatteryFields.EnableHibernation,
            VmPowerBatteryFields.TurnOffOnGuestRestart,
            VmPowerBatteryFields.BatteryEnabled
        ],
        Section.Console =>
        [
            VmSecurityFields.Shielded,
            VmConsoleFields.BasicEnabled,
            VmConsoleFields.LockOnDisconnect,
            VmConsoleFields.EnhancedClipboard,
            VmConsoleFields.EnhancedAudioOutput,
            VmConsoleFields.EnhancedAudioInput,
            VmDisplayFields.ResolutionType,
            VmDisplayFields.Width,
            VmDisplayFields.Height
        ],
        Section.Other =>
        [
            VmSecurityFields.Shielded,
            VmSecurityFields.VirtualizationBasedSecurityOptOut,
            VmPcieFields.BootPciExpress,
            VmStorageGlobalFields.AllowFullScsiCommandSet,
            VmBootGlobalFields.NumLock
        ],
        _ =>
        [
            VmSecurityFields.Shielded,
            VmSecurityFields.VirtualizationBasedSecurityOptOut,
            VmConsoleFields.BasicEnabled,
            VmBootGlobalFields.NumLock,
            VmConsoleFields.LockOnDisconnect,
            VmConsoleFields.EnhancedClipboard,
            VmConsoleFields.EnhancedAudioOutput,
            VmConsoleFields.EnhancedAudioInput,
            VmPowerBatteryFields.EnableHibernation,
            VmPowerBatteryFields.TurnOffOnGuestRestart,
            VmPcieFields.BootPciExpress,
            VmStorageGlobalFields.AllowFullScsiCommandSet,
            VmPowerBatteryFields.BatteryEnabled,
            VmDisplayFields.ResolutionType,
            VmDisplayFields.Width,
            VmDisplayFields.Height
        ]
    };

    protected override async Task LoadAsync()
    {
        var contextTask = ReadContextAsync();
        var queryTask = QueryAsync(QueryFieldsForSection());
        await Task.WhenAll(contextTask, queryTask).WaitAsync(CancellationToken);
        var context = await contextTask;
        var row = await queryTask;
        if (IsStopped) return;
        lastVmState = context.State;
        Updating = true;
        try
        {
            var errors = new List<string>();
            if (activeSection is Section.All or Section.Power)
            {
                var hibernationValue = row.Get(VmPowerBatteryFields.EnableHibernation);
                SetSwitch(hibernation, hibernationValue,
                    VmPowerService.GetHibernationModificationCondition(hibernationValue.HasValue, context.State), errors);
                SetSwitch(turnOffOnRestart, row.Get(VmPowerBatteryFields.TurnOffOnGuestRestart), true, errors);
                SetSwitch(battery, row.Get(VmPowerBatteryFields.BatteryEnabled), true, errors);
            }

            if (activeSection is Section.All or Section.Console)
            {
                var consoleValue = row.Get(VmConsoleFields.BasicEnabled);
                SetSwitch(console, consoleValue,
                    VmConsoleSupportService.GetModificationCondition(context.Generation, context.State), errors);
                var shielding = row.Get(VmSecurityFields.Shielded);
                bool consoleLockedByShield = context.Generation == 2 && (!shielding.HasValue || shielding.Value);
                if (consoleLockedByShield)
                {
                    if (shielding.HasValue) console.IsOn = applied[console] = false;
                    var meta = cardMeta[console];
                    ApplyCardState(meta.Label, meta.Info, console, meta.Description,
                        available: consoleValue.HasValue, editable: false,
                        consoleValue.Error,
                        shielding.HasValue ? L10n.Get("Advanced_ConsoleShielded") : shielding.Error);
                }

                SetSwitch(lockOnDisconnect, row.Get(VmConsoleFields.LockOnDisconnect), true, errors);

                var type = row.Get(VmDisplayFields.ResolutionType);
                var width = row.Get(VmDisplayFields.Width);
                var height = row.Get(VmDisplayFields.Height);
                bool hasResolution = type.HasValue && width.HasValue && height.HasValue;
                bool consoleOff = (consoleLockedByShield && shielding.HasValue && shielding.Value)
                    || (consoleValue.HasValue && !consoleValue.Value);
                if (hasResolution)
                {
                    appliedResolution = new(type.Value, width.Value, height.Value);
                    appliedResolutionText = type.Value switch
                    {
                        2 => L10n.Format("Advanced_MaxResolution", width.Value, height.Value),
                        3 => $"{width.Value} x {height.Value}",
                        4 => DefaultResolution,
                        _ => L10n.Format("Advanced_CurrentResolutionPolicy", type.Value, width.Value, height.Value)
                    };
                    resolution.PlaceholderText = L10n.Get("Advanced_ResolutionPlaceholder");
                    resolution.Text = appliedResolutionText;
                }
                else
                {
                    appliedResolution = null;
                    appliedResolutionText = string.Empty;
                    resolution.Text = string.Empty;
                    resolution.PlaceholderText = consoleOff ? L10n.Get("Advanced_ConsoleDisabled") : L10n.Get("Advanced_ResolutionPlaceholder");
                }
                bool knownResolution = hasResolution && type.Value is 2 or 3 or 4;
                var resCondition = VmDisplaySettingsService.GetModificationCondition(context.State);
                var resMeta = cardMeta[resolution];
                bool canEditResolution = knownResolution && resCondition.CanModify;
                applyResolution.IsEnabled = canEditResolution;
                string? resUnavailableReason = !hasResolution
                    ? type.State == VmQueryValueState.Failed
                        ? type.Error
                        : consoleLockedByShield && shielding.HasValue && shielding.Value
                            ? L10n.Get("Advanced_ResolutionShielded")
                            : consoleValue.HasValue && !consoleValue.Value
                                ? L10n.Get("Advanced_ResolutionConsoleDisabled")
                                : L10n.Get("Advanced_ResolutionUnavailable")
                    : L10n.Get("Advanced_ResolutionPolicyUnsupported");
                presetButton.IsEnabled = canEditResolution;
                ApplyCardState(resMeta.Label, resMeta.Info, resolution, resMeta.Description,
                    available: knownResolution, editable: resCondition.CanModify,
                    resUnavailableReason,
                    resCondition.Reason);
                if (!hasResolution && type.State == VmQueryValueState.Failed)
                    errors.Add(L10n.Get("Advanced_ResolutionPrefix") + type.Error);

                string? enhancedLockedReason = context.Generation == 1
                    ? L10n.Get("Advanced_EnhancedGen1Unsupported")
                    : consoleLockedByShield
                        ? (shielding.HasValue ? L10n.Get("Advanced_ConsoleShielded") : shielding.Error)
                        : consoleValue.HasValue && !consoleValue.Value
                            ? L10n.Get("Advanced_EnhancedConsoleDisabled")
                            : null;
                consoleEnhancedNoticeHost.Content = string.IsNullOrEmpty(enhancedLockedReason)
                    ? null
                    : DeviceWorkbench.InlineBanner(this, enhancedLockedReason, InfoBarSeverity.Warning);
                consoleEnhancedNoticeHost.Visibility = string.IsNullOrEmpty(enhancedLockedReason)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                SetSwitch(enhancedClipboard, row.Get(VmConsoleFields.EnhancedClipboard), enhancedLockedReason == null, errors, enhancedLockedReason);
                savedEnhancedAudioOutput = row.Get(VmConsoleFields.EnhancedAudioOutput) is not { HasValue: true, Value: false };
                savedEnhancedAudioInput = row.Get(VmConsoleFields.EnhancedAudioInput) is not { HasValue: true, Value: false };
                RenderConsoleTabs();
            }

            if (activeSection is Section.All or Section.Other)
            {
                var bootValue = row.Get(VmPcieFields.BootPciExpress);
                if (context.Generation != 2)
                {
                    bootVpci.IsOn = applied[bootVpci] = false;
                    var bootMeta = cardMeta[bootVpci];
                    ApplyCardState(bootMeta.Label, bootMeta.Info, bootVpci, bootMeta.Description,
                        available: true, editable: false, null,
                        L10n.Get("Pcie_Gen2Only"));
                }
                else
                {
                    SetSwitch(bootVpci, bootValue,
                        VmPcieService.GetModificationCondition(
                            new VmPcieSettings { BootPciExpressAvailable = bootValue.HasValue },
                            nameof(VmPcieSettings.BootPciExpress),
                            context.State),
                        errors);
                }
                var fullScsiValue = row.Get(VmStorageGlobalFields.AllowFullScsiCommandSet);
                string? fullScsiLockedReason = ResolveFullScsiLockedReason(
                    context.Generation,
                    context.State,
                    fullScsiValue.HasValue && fullScsiValue.Value,
                    row.Get(VmSecurityFields.Shielded),
                    row.Get(VmSecurityFields.VirtualizationBasedSecurityOptOut));
                SetSwitch(fullScsi, fullScsiValue, fullScsiLockedReason == null, errors, fullScsiLockedReason);
                SetSwitch(numLock, row.Get(VmBootGlobalFields.NumLock),
                    VmBootService.GetNumLockModificationCondition(context.State), errors);
            }

            if (errors.Count > 0) ShowError(string.Join(Environment.NewLine, errors));
        }
        finally { Updating = false; }
    }

    private static string? ResolveFullScsiLockedReason(
        int generation,
        VmState state,
        bool currentlyEnabled,
        VmQueryValue<bool> shielded,
        VmQueryValue<bool> vbsOptOut)
    {
        if (generation != 2 || currentlyEnabled) return null;
        if (shielded.HasValue && shielded.Value)
            return L10n.Get("Pcie_FullScsiShielded");
        if (vbsOptOut.HasValue && !vbsOptOut.Value)
            return state == VmState.PoweredOff
                ? L10n.Get("Pcie_FullScsiRequiresVbsOptOut")
                : L10n.Get("Pcie_FullScsiRequiresVbsOptOutOff");
        return null;
    }

    private void SetSwitch(ToggleSwitch target, VmQueryValue<bool> value, VmModificationCondition condition, List<string> errors)
        => SetSwitch(target, value, condition.CanModify, errors, condition.CanModify ? null : condition.Reason);

    private void SetSwitch(ToggleSwitch target, VmQueryValue<bool> value, bool editable, List<string> errors, string? lockedReason = null)
    {
        if (value.HasValue) { target.IsOn = value.Value; applied[target] = value.Value; }
        var meta = cardMeta[target];
        ApplyCardState(meta.Label, meta.Info, target, meta.Description,
            available: value.HasValue, editable: editable, value.Error, lockedReason);
        if (!value.HasValue && value.State is VmQueryValueState.Failed or VmQueryValueState.Unavailable or VmQueryValueState.Ambiguous)
            errors.Add(L10n.Format("Common_LabeledValue", meta.Title, value.Error ?? L10n.Get("Common_ReadFailed")));
    }

    private Task SubmitResolutionAsync() =>
        string.Equals(resolution.Text.Trim(), appliedResolutionText, StringComparison.Ordinal)
            ? Task.CompletedTask : RunAsync(ApplyResolutionAsync);

    private async Task ApplyResolutionAsync()
    {
        var text = resolution.Text.Trim();
        if (appliedResolution is not { } previous || previous.ResolutionType is not (2 or 3 or 4)) return;
        if (string.Equals(text, appliedResolutionText, StringComparison.Ordinal)) return;
        int type = 4, width = 0, height = 0;
        if (!string.Equals(text, DefaultResolution, StringComparison.OrdinalIgnoreCase))
        {
            var parts = text.Split(['x', 'X', '×', '*', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out width) || !int.TryParse(parts[1], out height))
                throw new InvalidOperationException(L10n.Get("Advanced_InvalidResolution"));
            type = 3;
        }
        if (VmDisplaySettingsService.GetResolutionError(type, width, height) is { } error)
            throw new InvalidOperationException(error);
        if (type == previous.ResolutionType && (type != 3 || (width & ~1) == previous.Width && (height & ~1) == previous.Height))
        {
            resolution.Text = appliedResolutionText;
            return;
        }
        var result = await VmDisplaySettingsService.SetResolutionAsync(VmId, type, width, height);
        if (result.Success) NotifyChanged();
        await ReloadAfterWriteAsync(result);
    }
}
