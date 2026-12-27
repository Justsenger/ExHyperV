using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Schema;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private readonly SettingsSegmentedPill enhancedQualityPill = new() { MinWidth = 220 };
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
    private readonly Border resolutionFrame;
    private readonly TextBox resolution = new()
    {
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
    private readonly SettingsFieldPanel generalConsolePanel = new() { Spacing = 8 };
    private readonly SettingsFieldPanel basicConsolePanel = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel enhancedConsoleHost = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private ConsoleSubTab consoleTab = ConsoleSubTab.General;
    private bool updatingConsolePrefs;
    private bool? defaultSessionIncludesExternal;
    private VmState lastVmState = VmState.Unknown;
    private readonly Dictionary<FrameworkElement, CardMeta> cardMeta = [];
    private VmDisplayResolution? appliedResolution;
    private string appliedResolutionText = string.Empty;

    protected override bool HasPendingEdits =>
        !string.Equals(resolution.Text.Trim(), appliedResolutionText, StringComparison.Ordinal);

    internal override bool HasUnsavedDraft => HasPendingEdits;
    internal override bool CanApplyUnsavedDraft => !IsBusy && !IsStopped && applyResolution.IsEnabled;
    internal override Task<bool> TryApplyUnsavedDraftAsync() => SubmitResolutionAsync();

    internal override void DiscardUnsavedDraft()
    {
        resolution.Text = appliedResolutionText;
        UpdateResolutionApplyEnabled();
        ClearOperationFeedback();
    }

    protected override bool CanRevalidateOnFocus => !HasPendingEdits;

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
        SettingFieldEditor.MakeBorderlessTransparent(resolution, clearInteractive: true);
        AutomationProperties.SetName(resolution, L10n.Get("Advanced_DefaultResolution"));
        var resolutionEditor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        resolutionFrame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = resolutionField
        };
        resolutionFrame.Loaded += (_, _) => UpdateResolutionFrameVisuals();
        resolutionFrame.ActualThemeChanged += (_, _) => UpdateResolutionFrameVisuals();
        UpdateResolutionFrameVisuals();
        resolutionEditor.Children.Add(resolutionFrame);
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

        var panel = new SettingsFieldPanel();
        void AddEnhancedFeatureCards(SettingsFieldPanel target)
        {
            SettingOption[] qualityOptions =
            [
                new(ConsoleEnhancedQuality.FrameRate, L10n.Get("Advanced_EnhancedQualityFps")),
                new(ConsoleEnhancedQuality.Quality, L10n.Get("Advanced_EnhancedQualitySharp"))
            ];
            enhancedQualityPill.SetOptions(qualityOptions);
            string qualityTitle = L10n.Get("Advanced_EnhancedQuality");
            string qualityDesc = L10n.Get("Advanced_EnhancedQualityHelp");
            var qualityCard = UniformCard(qualityTitle, qualityDesc, enhancedQualityPill, out var qualityLabel, out var qualityInfo, span2: true);
            cardMeta[enhancedQualityPill] = new(qualityTitle, qualityDesc, qualityLabel, qualityInfo);
            AutomationProperties.SetName(enhancedQualityPill, qualityTitle);
            target.Children.Add(qualityCard);
            target.Children.Add(MakeToggleCard(
                L10n.Get("Advanced_EnhancedClipboard"),
                L10n.Get("Advanced_EnhancedClipboardHelp"),
                enhancedClipboard,
                span2: true));
        }

        void AddSchemaToggleCards(UiSchemaSectionDescriptor schemaSection)
        {
            foreach (var item in schemaSection.Items)
            {
                string title = L10n.Get(item.TitleResxKey);
                string desc = item.HelpResxKey != null ? L10n.Get(item.HelpResxKey) : string.Empty;
                panel.Children.Add(MakeToggleCard(title, desc, ResolveSchemaToggle(item.Id), span2: item.Span >= 2));
            }
        }

        UIElement bodyRoot = panel;
        switch (section)
        {
            case Section.Power:
                AddSchemaToggleCards(UiSchemaCatalog.PowerSection);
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

                var enhancedPanel = new SettingsFieldPanel();
                AddEnhancedFeatureCards(enhancedPanel);
                RefreshGeneralConsolePreferences();
                enhancedConsoleHost.Children.Add(consoleEnhancedNoticeHost);
                enhancedConsoleHost.Children.Add(enhancedPanel);

                RenderConsoleTabs();
                if (Application.Current is App { Appearance: { } appearance })
                {
                    Loaded += (_, _) =>
                    {
                        appearance.Changed += OnConsoleAppearanceChanged;
                        AppBackend.Current.Extensions.Changed += OnExtensionDirectoryChanged;
                        AppBackend.Current.Console.ExtensionChanged += OnExternalExtensionChanged;
                        RefreshGeneralConsolePreferences();
                        RenderConsoleTabs();
                    };
                    Unloaded += (_, _) =>
                    {
                        appearance.Changed -= OnConsoleAppearanceChanged;
                        AppBackend.Current.Extensions.Changed -= OnExtensionDirectoryChanged;
                        AppBackend.Current.Console.ExtensionChanged -= OnExternalExtensionChanged;
                    };
                }
                bodyRoot = new StackPanel
                {
                    Spacing = 16,
                    Children = { consoleTabsHost, generalConsolePanel, basicConsolePanel, enhancedConsoleHost, displayCards }
                };
                break;

            case Section.Other:
                break;

            default:
                AddSchemaToggleCards(UiSchemaCatalog.PowerSection);
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_EnableConsole"), L10n.Get("Advanced_ConsoleHelp"), console, span2: true));
                panel.Children.Add(MakeToggleCard(L10n.Get("Advanced_LockOnDisconnect"), L10n.Get("Advanced_LockOnDisconnectHelp"), lockOnDisconnect, span2: true));
                panel.Children.Add(MakeResolutionCard());
                AddEnhancedFeatureCards(panel);
                break;
        }

        if (section is Section.All or Section.Other)
            AddSchemaToggleCards(UiSchemaCatalog.OtherSection);

        var content = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
        content.Children.Add(bodyRoot);
        SetBody(content);

        autoConsole.Toggled += (_, _) => SaveConsolePreference(prefs => prefs.WithVmAutoOpenConsole(VmId, autoConsole.IsOn));
        defaultSessionPill.SelectionChanged += value =>
        {
            if (value is not ConsoleSessionMode mode) return;
            SaveConsolePreference(prefs => prefs.WithVmDefaultConsoleSession(VmId, mode), () => ConsoleWindow.SyncPreferredMode(VmId, mode));
        };
        enhancedQualityPill.SelectionChanged += value =>
        {
            if (value is not ConsoleEnhancedQuality quality) return;
            SaveConsolePreference(
                prefs => prefs.WithVmEnhancedQuality(VmId, quality),
                () =>
                {
                    if (ConsoleWindow.IsEnhancedSessionActive(VmId))
                        ShowInformation(L10n.Get("Advanced_EnhancedQualityPendingReconnect"));
                    else
                        ShowAppliedToast();
                });
        };
        console.Toggled += async (_, _) => await ApplyAsync(() => AppBackend.Current.Settings.SetConsoleSupportAsync(VmId, console.IsOn));
        lockOnDisconnect.Toggled += async (_, _) => await ApplyAsync(() => AppBackend.Current.Settings.SetLockOnDisconnectAsync(VmId, lockOnDisconnect.IsOn));
        enhancedClipboard.Toggled += async (_, _) => await ApplyAsync(() => AppBackend.Current.Settings.SetEnhancedFeaturesAsync(VmId, enhancedClipboard.IsOn, savedEnhancedAudioOutput, savedEnhancedAudioInput));
        foreach (var item in UiSchemaCatalog.PowerSection.Items.Concat(UiSchemaCatalog.OtherSection.Items))
        {
            string itemId = item.Id;
            var toggle = ResolveSchemaToggle(itemId);
            toggle.Toggled += async (_, _) => await ApplyAsync(() => WriteSchemaToggleAsync(itemId, toggle.IsOn));
        }
        resolution.TextChanged += (_, _) => UpdateResolutionApplyEnabled();
        resolution.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key != VirtualKey.Enter) return;
            e.Handled = true;
            await SubmitResolutionAsync();
        };
        applyResolution.Click += async (_, _) => await SubmitResolutionAsync();
    }

    private ToggleSwitch ResolveSchemaToggle(string itemId) => itemId switch
    {
        "hibernation" => hibernation,
        "turnOffOnRestart" => turnOffOnRestart,
        "batteryPassthrough" => battery,
        "bootPciExpress" => bootVpci,
        "fullScsi" => fullScsi,
        "numLock" => numLock,
        _ => throw new ArgumentOutOfRangeException(nameof(itemId), itemId, null)
    };

    private Task<BackendResult> WriteSchemaToggleAsync(string itemId, bool isOn) => itemId switch
    {
        "hibernation" => AppBackend.Current.Lifecycle.SetHibernationEnabledAsync(VmId, isOn),
        "turnOffOnRestart" => AppBackend.Current.Lifecycle.SetTurnOffOnGuestRestartAsync(VmId, isOn),
        "batteryPassthrough" => AppBackend.Current.Lifecycle.SetBatteryEnabledAsync(VmId, isOn),
        "bootPciExpress" => AppBackend.Current.Settings.SetBootPciExpressAsync(VmId, isOn),
        "fullScsi" => AppBackend.Current.Settings.SetFullScsiCommandSetEnabledAsync(VmId, isOn),
        "numLock" => AppBackend.Current.Settings.SetBootNumLockAsync(VmId, isOn),
        _ => throw new ArgumentOutOfRangeException(nameof(itemId), itemId, null)
    };

    private Task ApplyAsync(Func<Task<BackendResult>> write)
    {
        if (Updating || IsBusy || IsStopped) return Task.CompletedTask;
        return RunAsync(async () =>
        {
            BackendResult result;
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
            VmGpuFields.DeviceKind,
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
            VmGpuFields.DeviceKind,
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
        int version = FormVersion;
        var contextTask = ReadContextAsync();
        var queryTask = QueryAsync(QueryFieldsForSection());
        await Task.WhenAll(contextTask, queryTask).WaitAsync(CancellationToken);
        var context = await contextTask;
        var row = await queryTask;
        if (!CanApplyForm(version)) return;
        lastVmState = context.State;
        Updating = true;
        try
        {
            var errors = new List<string>();
            if (activeSection is Section.All or Section.Power)
            {
                var hibernationValue = row.Get(VmPowerBatteryFields.EnableHibernation);
                var turnOffValue = row.Get(VmPowerBatteryFields.TurnOffOnGuestRestart);
                var batteryValue = row.Get(VmPowerBatteryFields.BatteryEnabled);
                var powerWorkspace = AppBackend.Current.Lifecycle.EvaluateConditions(new VmWorkspaceConditionInput
                {
                    VmId = VmId,
                    State = context.State,
                    Generation = context.Generation,
                    HibernationAvailable = hibernationValue.HasValue,
                    TurnOffOnGuestRestartAvailable = turnOffValue.HasValue,
                    BatteryAvailable = batteryValue.HasValue,
                });
                foreach (var item in UiSchemaCatalog.PowerSection.Items)
                {
                    var value = item.Id switch
                    {
                        "hibernation" => hibernationValue,
                        "turnOffOnRestart" => turnOffValue,
                        "batteryPassthrough" => batteryValue,
                        _ => throw new ArgumentOutOfRangeException(nameof(item.Id), item.Id, null)
                    };
                    SetSwitch(ResolveSchemaToggle(item.Id), value, powerWorkspace.Fields[item.ConditionKey], errors);
                }
            }

            if (activeSection is Section.All or Section.Console)
            {
                var consoleValue = row.Get(VmConsoleFields.BasicEnabled);
                var shielding = row.Get(VmSecurityFields.Shielded);
                var lockOnDisconnectValue = row.Get(VmConsoleFields.LockOnDisconnect);
                var type = row.Get(VmDisplayFields.ResolutionType);
                var width = row.Get(VmDisplayFields.Width);
                var height = row.Get(VmDisplayFields.Height);
                bool hasResolution = type.HasValue && width.HasValue && height.HasValue;
                bool knownResolution = hasResolution && type.Value is 2 or 3 or 4;
                var enhancedClipValue = row.Get(VmConsoleFields.EnhancedClipboard);
                var consoleWorkspace = AppBackend.Current.Lifecycle.EvaluateConditions(new VmWorkspaceConditionInput
                {
                    VmId = VmId,
                    State = context.State,
                    Generation = context.Generation,
                    ConsoleAvailable = consoleValue.HasValue,
                    ConsoleEnabled = consoleValue.HasValue ? consoleValue.Value : null,
                    Shielded = shielding.HasValue ? shielding.Value : null,
                    LockOnDisconnectAvailable = lockOnDisconnectValue.HasValue,
                    ResolutionAvailable = hasResolution,
                    ResolutionKnown = knownResolution,
                    EnhancedClipboardAvailable = enhancedClipValue.HasValue,
                });

                SetSwitch(console, consoleValue, consoleWorkspace.Fields[VmWorkspaceFieldKeys.ConsoleBasicEnabled], errors);
                bool consoleLockedByShield = context.Generation == 2 && (!shielding.HasValue || shielding.Value);
                if (consoleLockedByShield)
                {
                    if (shielding.HasValue) console.IsOn = applied[console] = false;
                    var meta = cardMeta[console];
                    string? shieldError = string.IsNullOrWhiteSpace(shielding.Error)
                        ? null
                        : CoreMessageResolver.PresentRaw(shielding.Error).Summary;
                    string? consoleError = string.IsNullOrWhiteSpace(consoleValue.Error)
                        ? null
                        : CoreMessageResolver.PresentRaw(consoleValue.Error).Summary;
                    ApplyCardState(meta.Label, meta.Info, console, meta.Description,
                        available: consoleValue.HasValue, editable: false,
                        consoleError,
                        shielding.HasValue ? L10n.Get("Advanced_ConsoleShielded") : shieldError);
                }

                SetSwitch(lockOnDisconnect, lockOnDisconnectValue, consoleWorkspace.Fields[VmWorkspaceFieldKeys.ConsoleLockOnDisconnect], errors);

                bool consoleOff = (consoleLockedByShield && shielding.HasValue && shielding.Value)
                    || (consoleValue.HasValue && !consoleValue.Value);
                bool preserveDraft = HasUnsavedDraft;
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
                }
                else
                {
                    appliedResolution = null;
                    appliedResolutionText = string.Empty;
                    resolution.PlaceholderText = consoleOff ? L10n.Get("Advanced_ConsoleDisabled") : L10n.Get("Advanced_ResolutionPlaceholder");
                }
                if (!preserveDraft) resolution.Text = appliedResolutionText;
                var resCondition = consoleWorkspace.Fields[VmWorkspaceFieldKeys.ConsoleResolution];
                var resMeta = cardMeta[resolution];
                bool canEditResolution = knownResolution && resCondition.CanModify;
                resolutionCanEdit = canEditResolution;
                UpdateResolutionFrameVisuals();
                UpdateResolutionApplyEnabled();
                string? typeError = string.IsNullOrWhiteSpace(type.Error)
                    ? null
                    : CoreMessageResolver.PresentRaw(type.Error).Summary;
                string? resUnavailableReason = !hasResolution
                    ? type.State == VmQueryValueState.Failed
                        ? typeError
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
                    errors.Add(L10n.Get("Advanced_ResolutionPrefix") + (typeError ?? L10n.Get("Common_ReadFailed")));

                string? enhancedShieldError = string.IsNullOrWhiteSpace(shielding.Error)
                    ? null
                    : CoreMessageResolver.PresentRaw(shielding.Error).Summary;
                var clipCondition = consoleWorkspace.Fields[VmWorkspaceFieldKeys.ConsoleEnhancedClipboard];
                string? enhancedLockedReason = context.Generation == 1
                    ? L10n.Get("Advanced_EnhancedGen1Unsupported")
                    : consoleLockedByShield
                        ? (shielding.HasValue ? L10n.Get("Advanced_ConsoleShielded") : enhancedShieldError)
                        : consoleValue.HasValue && !consoleValue.Value
                            ? L10n.Get("Advanced_EnhancedConsoleDisabled")
                            : clipCondition.CanModify ? null : clipCondition.Reason;
                consoleEnhancedNoticeHost.Content = string.IsNullOrEmpty(enhancedLockedReason)
                    ? null
                    : DeviceWorkbench.InlineBanner(this, enhancedLockedReason, InfoBarSeverity.Warning);
                consoleEnhancedNoticeHost.Visibility = string.IsNullOrEmpty(enhancedLockedReason)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
                SetSwitch(enhancedClipboard, enhancedClipValue, clipCondition.CanModify && enhancedLockedReason == null, errors, enhancedLockedReason);
                bool hasDisplayGpu = ConsoleDisplayPolicy.HasDisplayGpuPartition(row);
                if (cardMeta.TryGetValue(enhancedQualityPill, out var qualityMeta))
                {
                    string? qualityLockedReason = enhancedLockedReason
                        ?? (hasDisplayGpu ? null : L10n.Get("Advanced_EnhancedQualityGpuRequired"));
                    bool qualityEditable = qualityLockedReason == null;
                    string? qualityReason = string.IsNullOrWhiteSpace(qualityLockedReason)
                        ? null
                        : CoreMessageResolver.CleanDisplayText(qualityLockedReason);
                    ApplyCardState(qualityMeta.Label, qualityMeta.Info, enhancedQualityPill, qualityMeta.Description,
                        available: context.Generation != 1, editable: qualityEditable,
                        context.Generation == 1 ? qualityReason : null,
                        qualityEditable ? null : qualityReason);
                }
                savedEnhancedAudioOutput = row.Get(VmConsoleFields.EnhancedAudioOutput) is not { HasValue: true, Value: false };
                savedEnhancedAudioInput = row.Get(VmConsoleFields.EnhancedAudioInput) is not { HasValue: true, Value: false };
                RenderConsoleTabs();
            }

            if (activeSection is Section.All or Section.Other)
            {
                var bootValue = row.Get(VmPcieFields.BootPciExpress);
                var fullScsiValue = row.Get(VmStorageGlobalFields.AllowFullScsiCommandSet);
                var shieldedValue = row.Get(VmSecurityFields.Shielded);
                var vbsOptOutValue = row.Get(VmSecurityFields.VirtualizationBasedSecurityOptOut);
                var numLockValue = row.Get(VmBootGlobalFields.NumLock);
                var compatWorkspace = AppBackend.Current.Lifecycle.EvaluateConditions(new VmWorkspaceConditionInput
                {
                    VmId = VmId,
                    State = context.State,
                    Generation = context.Generation,
                    BootPciExpressAvailable = bootValue.HasValue,
                    FullScsiAvailable = fullScsiValue.HasValue,
                    FullScsiEnabled = fullScsiValue.HasValue && fullScsiValue.Value,
                    Shielded = shieldedValue.HasValue ? shieldedValue.Value : null,
                    VbsOptOut = vbsOptOutValue.HasValue ? vbsOptOutValue.Value : null,
                    NumLockAvailable = numLockValue.HasValue,
                });
                foreach (var item in UiSchemaCatalog.OtherSection.Items)
                {
                    var toggle = ResolveSchemaToggle(item.Id);
                    var condition = compatWorkspace.Fields[item.ConditionKey];
                    if (item.Id == "bootPciExpress" && context.Generation != 2)
                    {
                        toggle.IsOn = applied[toggle] = false;
                        var bootMeta = cardMeta[toggle];
                        ApplyCardState(bootMeta.Label, bootMeta.Info, toggle, bootMeta.Description,
                            available: true, editable: false, null,
                            condition.Reason ?? L10n.Get("Pcie_Gen2Only"));
                        continue;
                    }
                    var value = item.Id switch
                    {
                        "bootPciExpress" => bootValue,
                        "fullScsi" => fullScsiValue,
                        "numLock" => numLockValue,
                        _ => throw new ArgumentOutOfRangeException(nameof(item.Id), item.Id, null)
                    };
                    SetSwitch(toggle, value, condition, errors);
                }
            }

            if (errors.Count > 0) ShowError(string.Join(Environment.NewLine, errors));
        }
        finally { Updating = false; }
    }

    private void SetSwitch(ToggleSwitch target, VmQueryValue<bool> value, VmFieldConditionSnapshot condition, List<string> errors)
        => SetSwitch(target, value, condition.CanModify, errors, condition.CanModify ? null : condition.Reason);

    private void SetSwitch(ToggleSwitch target, VmQueryValue<bool> value, VmModificationCondition condition, List<string> errors)
        => SetSwitch(target, value, condition.CanModify, errors, condition.CanModify ? null : CoreMessageResolver.ResolveConditionReason(condition));

    private void SetSwitch(ToggleSwitch target, VmQueryValue<bool> value, bool editable, List<string> errors, string? lockedReason = null)
    {
        if (value.HasValue) { target.IsOn = value.Value; applied[target] = value.Value; }
        var meta = cardMeta[target];
        string? cleanedError = string.IsNullOrWhiteSpace(value.Error)
            ? null
            : CoreMessageResolver.PresentRaw(value.Error).Summary;
        string? cleanedReason = string.IsNullOrWhiteSpace(lockedReason)
            ? null
            : CoreMessageResolver.CleanDisplayText(lockedReason);
        ApplyCardState(meta.Label, meta.Info, target, meta.Description,
            available: value.HasValue, editable: editable, cleanedError, cleanedReason);
        if (!value.HasValue && value.State is VmQueryValueState.Failed or VmQueryValueState.Unavailable or VmQueryValueState.Ambiguous)
            errors.Add(L10n.Format("Common_LabeledValue", meta.Title, cleanedError ?? L10n.Get("Common_ReadFailed")));
    }

    private bool resolutionCanEdit;

    private void UpdateResolutionFrameVisuals()
    {
        var theme = resolutionFrame.ActualTheme;
        string bgKey = resolutionCanEdit ? "TextControlBackground" : "ControlFillColorDisabledBrush";
        var bg = ThemeHelper.ThemeBrush(theme, bgKey);
        var border = ThemeHelper.ThemeBrush(theme, "TextControlBorderBrush");
        resolutionFrame.Background = bg is SolidColorBrush bgSolid
            ? new SolidColorBrush(bgSolid.Color) { Opacity = bgSolid.Opacity }
            : bg;
        resolutionFrame.BorderBrush = border is SolidColorBrush borderSolid
            ? new SolidColorBrush(borderSolid.Color) { Opacity = borderSolid.Opacity }
            : border;
    }

    private void UpdateResolutionApplyEnabled() =>
        applyResolution.IsEnabled = resolutionCanEdit &&
            !string.Equals(resolution.Text.Trim(), appliedResolutionText, StringComparison.Ordinal);

    private Task<bool> SubmitResolutionAsync() => CanApplyUnsavedDraft && HasUnsavedDraft
        ? RunSubmissionAsync(ApplyResolutionAsync) : Task.FromResult(false);

    private async Task<bool> ApplyResolutionAsync()
    {
        var text = resolution.Text.Trim();
        if (appliedResolution is not { } previous || previous.ResolutionType is not (2 or 3 or 4)) return false;
        int type = 4, width = 0, height = 0;
        if (!string.Equals(text, DefaultResolution, StringComparison.OrdinalIgnoreCase))
        {
            var parts = text.Split(['x', 'X', '×', '*', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !int.TryParse(parts[0], out width) || !int.TryParse(parts[1], out height))
                throw new BackendOperationException(BackendResult.Fail(L10n.Get("Advanced_InvalidResolution"), kind: BackendErrorKind.InvalidArgument));
            type = 3;
        }
        if (AppBackend.Current.Lifecycle.GetResolutionError(type, width, height) is { } error)
            throw new BackendOperationException(BackendResult.Fail(CoreMessageResolver.CleanDisplayText(error), kind: BackendErrorKind.InvalidArgument));
        bool Matches(VmDisplayResolution value) => type == value.ResolutionType &&
            (type != 3 || (width & ~1) == value.Width && (height & ~1) == value.Height);
        if (Matches(previous))
        {
            resolution.Text = appliedResolutionText;
            UpdateResolutionApplyEnabled();
            return true;
        }
        var result = await AppBackend.Current.Lifecycle.SetResolutionAsync(VmId, type, width, height);
        RequireSuccess(result);
        NotifyChanged();
        await LoadAsync();
        if (IsStopped) return false;
        if (appliedResolution is not { } saved || !Matches(saved))
        {
            ShowError(L10n.Get("Err_SettingsChangedDuringEdit"));
            return false;
        }
        resolution.Text = appliedResolutionText;
        UpdateResolutionApplyEnabled();
        ShowAppliedToast();
        return true;
    }
}
