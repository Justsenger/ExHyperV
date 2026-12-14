using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Schema;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml;
using Windows.Storage;
using Windows.System;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

/// <summary>虚拟 TPM 概览、解锁密钥管理与即时策略设置。</summary>
public sealed partial class VmVtpmSettingsView : VmSettingsView
{
    private readonly StackPanel panel = new() { Margin = new(0, 0, 0, 20), Spacing = 12 };
    private VmVtpmInfo? info;
    private int generation;
    private VmState power;
    private bool hasLoadedData;
    private bool settings, policyTab, confirmDisable;

    private bool Offline => power == VmState.PoweredOff;
    private VmWorkspaceConditionsSnapshot EvaluateWorkspace(bool? bindAvail = null, bool? vbsAvail = null, bool? migAvail = null) =>
        AppBackend.Current.Lifecycle.EvaluateConditions(new VmWorkspaceConditionInput
        {
            VmId = VmId,
            State = power,
            Generation = generation,
            SecurityAvailable = info != null,
            Shielded = info?.Shielded,
            TpmEnabled = info?.TpmEnabled,
            BindToHostTpmAvailable = bindAvail ?? info?.BindToHostTpm.HasValue,
            VbsOptOutAvailable = vbsAvail ?? info?.VirtualizationBasedSecurityOptOut.HasValue,
            MigratableAvailable = migAvail ?? info?.MigrationDisabled.HasValue,
        });
    private VmFieldConditionSnapshot KeyChangeCondition => EvaluateWorkspace().Fields[VmWorkspaceFieldKeys.VtpmManageKeys];
    private bool CanManageKeys => KeyChangeCondition.CanModify;
    private bool CanEdit => CanManageKeys && info?.Shielded == false;
    private bool MissingKey => info is { TpmEnabled: true, HasLocalKey: false } &&
        (info.KeyProtectorConfigured == false || info.KeyReadError == null);

    public VmVtpmSettingsView(Guid vmId) : base(vmId)
    {
        SetBody(panel);
        ActualThemeChanged += (_, _) =>
        {
            if (hasLoadedData && !IsStopped) Render();
        };
    }

    protected override bool CanRevalidate => activeDialog == null && !confirmDisable;

    protected override Task LoadAsync() => PresentSettingsAsync(VmSettingsCache.VtpmState, ApplySnapshot);

    private void ApplySnapshot(DeviceSettings<VmVtpmInfo?> snapshot)
    {
        generation = snapshot.Context.Generation;
        power = snapshot.Context.State;
        info = snapshot.Items;
        if (!CanEdit || info?.TpmEnabled != true) confirmDisable = false;
        hasLoadedData = true;
        Render();
    }

    private void Render()
    {
        panel.Children.Clear();
        if (settings)
        {
            BuildTabs();
            if (policyTab) BuildPolicy();
            else BuildKeys();
        }
        else
        {
            BuildOverview();
        }
    }

    private Button Command(string label, Func<Task> action, bool enabled = true)
    {
        var button = new Button { Content = label, IsEnabled = enabled };
        button.Click += async (_, _) => await RunAsync(action);
        return button;
    }

    private async Task ApplyAsync(Task<BackendResult> write) => await FinishWriteAsync(await write);

    private async Task FinishWriteAsync(BackendResult result)
    {
        SettingsCache.Invalidate(VmId, VmSettingsCache.VtpmState);
        if (result.Success || result.Steps.Any(s => s.State == BackendStepState.Succeeded)) NotifyChanged();
        await ReloadAfterWriteAsync(result);
    }

    private ContentDialog? activeDialog;

    private async Task<ContentDialogResult> ShowDialogAsync(ContentDialog dialog)
    {
        activeDialog = dialog;
        try { return await dialog.ShowAsync(); }
        finally { activeDialog = null; }
    }

    public override Task StopAsync()
    {
        activeDialog?.Hide();
        return base.StopAsync();
    }

    private Task ReissueAsync() => ApplyAsync(AppBackend.Current.Settings.ReissueLocalKeyProtectorAsync(VmId));

    private void BuildOverview()
    {
        bool enabled = info?.TpmEnabled == true;
        var hosts = info?.AuthorizedHosts;
        string? subtitle = generation != 2
            ? L10n.Get("Vtpm_GenerationUnsupported")
            : MissingKey
                ? L10n.Get("Vtpm_MissingHostKey")
                : !enabled
                    ? L10n.Get("Common_NotEnabled")
                    : hosts?.Count > 1
                        ? L10n.Format("Vtpm_AuthorizedHosts", hosts.Count)
                        : null;

        var toggle = Switch();
        Updating = true;
        try { toggle.IsOn = enabled; }
        finally { Updating = false; }
        toggle.IsEnabled = CanEdit;
        ToolTipService.SetToolTip(toggle, generation != 2
            ? L10n.Get("Vtpm_RequiresGen2")
            : !Offline
                ? L10n.Get("Common_ModifyWhenOff")
                : info?.Shielded == true
                    ? L10n.Get("Security_ShieldedOn")
                    : enabled ? L10n.Get("Vtpm_TurnOff") : L10n.Get("Vtpm_TurnOn"));
        toggle.Toggled += async (_, _) =>
        {
            if (Updating || IsBusy || IsStopped) return;
            if (enabled)
            {
                confirmDisable = !confirmDisable;
                Render();
                return;
            }
            confirmDisable = false;
            await RunAsync(async () =>
            {
                try { await ApplyAsync(AppBackend.Current.Settings.SetTpmAsync(VmId, true)); }
                catch
                {
                    if (!IsStopped)
                    {
                        Updating = true;
                        try { toggle.IsOn = enabled; }
                        finally { Updating = false; }
                    }
                    throw;
                }
            });
        };

        var header = Header(
            scope: this,
            fluentGlyph: "\uEAD1",
            title: "vTPM",
            subtitle: subtitle,
            active: enabled,
            badge: null,
            toggle: toggle,
            configure: () => { settings = true; policyTab = false; confirmDisable = false; Render(); },
            configureTooltip: L10n.Get("Vtpm_Configure"),
            subtitleCaution: MissingKey);

        UIElement? dangerStrip = null;
        if (confirmDisable && CanEdit && enabled)
        {
            var cancel = new Button { Content = L10n.Get("Common_Cancel") };
            cancel.Click += (_, _) => { confirmDisable = false; Render(); };

            var confirm = DangerButton(L10n.Get("Vtpm_ConfirmOff"), () => { });
            confirm.Click += async (_, _) =>
            {
                confirmDisable = false;
                await RunAsync(() => ApplyAsync(AppBackend.Current.Settings.SetTpmAsync(VmId, false)));
            };

            string warningText = info?.EncryptEnabled == true
                ? L10n.Get("Vtpm_DisableEncryptionWarning")
                : L10n.Get("Vtpm_BitLockerWarning");
            dangerStrip = DangerStrip(this, L10n.Get("Vtpm_DisablePrompt"), warningText, cancel, confirm);
        }

        var bound = hosts?.FirstOrDefault(h => h.IsLocal) ?? hosts?.FirstOrDefault(h => h.IsOwner);
        string? cleanKeyReadError = string.IsNullOrWhiteSpace(info?.KeyReadError)
            ? null
            : CoreMessageResolver.PresentRaw(info.KeyReadError).Summary;
        string binding = generation != 2
            ? L10n.Get("Host_Gpu_Unsupported")
            : cleanKeyReadError ?? (bound == null ? L10n.Get("Vtpm_Unbound") : bound.IsLocal ? L10n.Format("Vtpm_CurrentHostLabel", Environment.MachineName) : bound.Name);

        string? file = generation == 2 ? info?.GuestStateFile : null;
        string stateFileText = generation != 2
            ? L10n.Get("VmState_NotApplicable")
            : file ?? info?.GuestStateDescription ?? L10n.Get("Vtpm_NotGenerated");

        var body = KvGrid(
            (KvTile(
                this,
                L10n.Get("Vtpm_BoundHosts"),
                binding), true),
            (KvTile(
                this,
                L10n.Get("Vtpm_StateFile"),
                stateFileText,
                onReveal: file != null ? () => _ = RunAsync(() => RevealStateFileAsync(file)) : null,
                revealLabel: L10n.Get("Vtpm_OpenStateFolder")), true));

        panel.Children.Add(CardShell(this, header, body, dangerStrip));

        if (generation != 2) return;
        if (MissingKey)
        {
            var bar = InlineBanner(this, L10n.Get("Vtpm_RebindHint"), InfoBarSeverity.Warning);
            if (bar.Child is Grid g)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var btn = Command(L10n.Get("Vtpm_RebindHost"), ReissueAsync, CanManageKeys);
                FrameworkElement hostElement = btn;
                if (!CanManageKeys)
                {
                    var wrapper = new Border
                    {
                        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                        Child = btn
                    };
                    ToolTipService.SetToolTip(wrapper, KeyChangeCondition.Reason ?? L10n.Get("Common_ModifyWhenOff"));
                    hostElement = wrapper;
                }
                Grid.SetColumn(hostElement, 2);
                g.Children.Add(hostElement);
            }
            panel.Children.Add(bar);
        }
        else if (info?.Shielded == true)
        {
            panel.Children.Add(InlineBanner(this, L10n.Get("Vtpm_DisableShieldingHint"), InfoBarSeverity.Warning));
        }
    }

    private void BuildTabs()
    {
        panel.Children.Add(PivotHeader(
            this,
            ((string, string, bool, Action)[])[
                ("\uE72E", L10n.Get("Vtpm_Keys"), !policyTab, () => { if (policyTab) { policyTab = false; Render(); } }),
                ("\uE713", L10n.Get("Vtpm_Policy"), policyTab, () => { if (!policyTab) { policyTab = true; Render(); } })
            ],
            () => { settings = false; Render(); }));
    }

    private void BuildKeys()
    {
        string keyLockTip = KeyChangeCondition.Reason
            ?? (generation != 2 ? L10n.Get("Vtpm_OnlyGen2") : L10n.Get("Common_ModifyWhenOff"));

        panel.Children.Add(SettingCard(
            this,
            L10n.Get("Vtpm_Reissue"),
            L10n.Get("Vtpm_ReissueHelp"),
            Command(L10n.Get("Vtpm_Issue"), ReissueAsync, CanManageKeys),
            enabled: CanManageKeys,
            disabledTooltip: keyLockTip));

        bool canRestore = CanManageKeys && info?.HasPreviousKey == true;
        panel.Children.Add(SettingCard(
            this,
            L10n.Get("Vtpm_UndoChange"),
            L10n.Get("Vtpm_RestoreHelp"),
            Command(L10n.Get("Vtpm_Restore"), () => ApplyAsync(AppBackend.Current.Settings.RestorePreviousKeyProtectorAsync(VmId)), canRestore),
            enabled: canRestore,
            disabledTooltip: CanManageKeys ? L10n.Get("Vtpm_NoPreviousKey") : keyLockTip));

        bool canGrant = CanManageKeys && info?.HasLocalKey == true;
        var exportBtn = Command(L10n.Get("Vtpm_ExportCertificate"), ExportAsync, CanManageKeys);
        var addAuthBtn = Command(L10n.Get("Vtpm_AddAuthorization"), ImportAsync, canGrant);
        FrameworkElement WrapWithTip(Button button, string? tip)
        {
            if (button.IsEnabled || string.IsNullOrWhiteSpace(tip)) return button;
            var wrapper = new Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = button
            };
            ToolTipService.SetToolTip(wrapper, tip);
            return wrapper;
        }
        var grantActions = Actions(
            WrapWithTip(exportBtn, keyLockTip),
            WrapWithTip(addAuthBtn, CanManageKeys ? L10n.Get("Vtpm_MissingHostKey") : keyLockTip));

        var hostList = new StackPanel { Spacing = 6 };
        if (info is { HasLocalKey: false, KeyReadError: null, LocalSigningThumbprint: { } localThumb })
        {
            hostList.Children.Add(BuildAuthorizedHostStrip(
                Environment.MachineName,
                L10n.Get("Vtpm_CurrentHost"),
                L10n.Format("Vtpm_UnboundHost", ShortThumbprint(localThumb)),
                actionButton: null));
        }

        foreach (var host in info?.AuthorizedHosts ?? [])
        {
            Button? revoke = null;
            if (!host.IsLocal)
            {
                revoke = Command(
                    L10n.Get("Common_Remove"),
                    () => ApplyAsync(AppBackend.Current.Settings.RevokeHostAccessAsync(VmId, host.SigningThumbprint, host.EncryptionThumbprint)),
                    canGrant && !host.IsOwner);
                revoke.Padding = new Thickness(10, 3, 10, 4);
                revoke.MinHeight = 26;
                revoke.FontSize = 12;
            }
            hostList.Children.Add(BuildAuthorizedHostStrip(
                host.IsLocal ? Environment.MachineName : host.Name,
                host.IsLocal ? L10n.Get("Vtpm_CurrentHost") : L10n.Get("Vtpm_Authorized"),
                ShortThumbprint(host.SigningThumbprint),
                revoke));
        }

        if (!string.IsNullOrWhiteSpace(info?.KeyReadError))
        {
            hostList.Children.Add(new TextBlock
            {
                Text = CoreMessageResolver.PresentRaw(info.KeyReadError).Summary,
                FontSize = 12,
                Foreground = ThemeHelper.ThemeBrush(this, "SystemFillColorCautionBrush"),
                TextWrapping = TextWrapping.Wrap
            });
        }

        panel.Children.Add(SettingCard(
            this,
            L10n.Get("Vtpm_AuthorizeOtherHost"),
            L10n.Get("Vtpm_AuthorizationHelp"),
            grantActions,
            below: hostList.Children.Count > 0 ? hostList : null,
            enabled: CanManageKeys,
            disabledTooltip: keyLockTip,
            isHardUnsupported: generation != 2));
    }

    private Border BuildAuthorizedHostStrip(string hostName, string badgeText, string rightDetail, Button? actionButton)
    {
        var left = Actions(
            spacing: 8,
            new TextBlock
            {
                Text = hostName,
                FontSize = 12.5,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorPrimaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            },
            Badge(this, badgeText));

        var rightItems = new List<UIElement>
        {
            new TextBlock
            {
                Text = rightDetail,
                FontFamily = AppFonts.Monospace,
                FontSize = 11.5,
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        if (actionButton != null) rightItems.Add(actionButton);

        return new Border
        {
            Background = ThemeHelper.ThemeBrush(this, "SubtleFillColorTertiaryBrush"),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7, 10, 7),
            Child = Split(left, Actions(spacing: 8, rightItems.ToArray()))
        };
    }

    private static Task RevealStateFileAsync(string path)
        => FileShell.RevealInExplorerAsync(path, L10n.Get("Vtpm_OpenFolderFailed"));

    private async Task ExportAsync()
    {
        string? path = await StoragePickers.SaveAsync($"{Environment.MachineName}-Guardian.xml", L10n.Get("Vtpm_HostCertificate"), ".xml", ".cer", ".crt");
        if (path != null && !IsStopped) await ApplyAsync(AppBackend.Current.Settings.ExportLocalGuardianAsync(VmId, path));
    }

    private async Task ImportAsync()
    {
        string? path = await StoragePickers.OpenAsync(".xml", ".cer", ".crt", ".pfx");
        if (path == null || IsStopped) return;
        string? password = null;
        if (string.Equals(System.IO.Path.GetExtension(path), ".pfx", StringComparison.OrdinalIgnoreCase))
        {
            var input = new PasswordBox { Header = L10n.Get("Vtpm_CertificatePassword") };
            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("Vtpm_ReadCertificate"),
                Content = input,
                PrimaryButtonText = L10n.Get("Common_Continue"),
                CloseButtonText = L10n.Get("Common_Cancel")
            };
            if (await ShowDialogAsync(dialog) != ContentDialogResult.Primary || IsStopped) return;
            password = input.Password;
        }
        var grant = await AppBackend.Current.Settings.GrantHostAccessAsync(VmId, path, password);
        if (grant.DiagnosticCode == BackendDiagnosticCodes.GuardianMetadataRequired && !IsStopped)
        {
            var explain = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("Vtpm_VerifyCertificate"),
                Content = CoreMessageResolver.ResolveError(grant),
                PrimaryButtonText = L10n.Get("Vtpm_SelectHostXml"),
                CloseButtonText = L10n.Get("Common_Cancel")
            };
            if (await ShowDialogAsync(explain) != ContentDialogResult.Primary || IsStopped) return;
            var metadata = await StoragePickers.OpenAsync(".xml");
            if (metadata == null || IsStopped) return;
            grant = await AppBackend.Current.Settings.GrantHostAccessAsync(VmId, path, password, metadata);
        }
        await FinishWriteAsync(grant);
    }

    private void BuildPolicy()
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        int row = 0;
        int col = 0;
        foreach (var item in UiSchemaCatalog.VtpmPoliciesSection.Items)
        {
            var card = PolicyCard(item);
            bool span2 = item.Span >= 2;
            if (span2 && col > 0)
            {
                row++;
                col = 0;
            }
            while (grid.RowDefinitions.Count <= row)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid.SetRow(card, row);
            Grid.SetColumn(card, col);
            if (span2) Grid.SetColumnSpan(card, 2);
            grid.Children.Add(card);

            if (span2)
            {
                row++;
                col = 0;
            }
            else if (col == 0)
            {
                col = 1;
            }
            else
            {
                row++;
                col = 0;
            }
        }
        panel.Children.Add(grid);

        if (generation != 2)
        {
            panel.Children.Add(InlineBanner(this, L10n.Get("Vtpm_PolicyRequiresGen2"), InfoBarSeverity.Informational));
        }
        else if (info?.Shielded == true)
        {
            panel.Children.Add(InlineBanner(this, L10n.Get("Vtpm_PolicyUnlockHelp"), InfoBarSeverity.Warning));
        }
    }

    private (VtpmPolicy Policy, bool? Value) ResolveVtpmPolicyBinding(string itemId) => itemId switch
    {
        "bindToHostTpm" => (VtpmPolicy.BindToHostTpm, info?.BindToHostTpm),
        "vbsOptOut" => (VtpmPolicy.VirtualizationBasedSecurityOptOut, info?.VirtualizationBasedSecurityOptOut),
        "migrationDisabled" => (VtpmPolicy.DisableMigration, info?.MigrationDisabled),
        _ => throw new ArgumentOutOfRangeException(nameof(itemId), itemId, null)
    };

    private Border PolicyCard(UiSchemaFieldDescriptor item)
    {
        string title = L10n.Get(item.TitleResxKey);
        string help = item.HelpResxKey != null ? L10n.Get(item.HelpResxKey) : string.Empty;
        var (policy, value) = ResolveVtpmPolicyBinding(item.Id);

        var toggle = Switch();
        var workspace = EvaluateWorkspace(
            bindAvail: policy == VtpmPolicy.BindToHostTpm ? value.HasValue : null,
            vbsAvail: policy == VtpmPolicy.VirtualizationBasedSecurityOptOut ? value.HasValue : null,
            migAvail: policy == VtpmPolicy.DisableMigration ? value.HasValue : null);
        var condition = workspace.Fields[item.ConditionKey];
        bool isEnabled = condition.CanModify;
        bool initialValue = value == true && (policy != VtpmPolicy.BindToHostTpm || info?.TpmEnabled == true);

        Updating = true;
        try { toggle.IsOn = initialValue; }
        finally { Updating = false; }
        toggle.IsEnabled = isEnabled;

        string? disabledTip = isEnabled ? null : condition.Reason;
        FrameworkElement toggleHost = toggle;
        if (!isEnabled && !string.IsNullOrWhiteSpace(disabledTip))
        {
            var wrapper = new Border
            {
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Child = toggle
            };
            ToolTipService.SetToolTip(wrapper, disabledTip);
            toggleHost = wrapper;
        }
        else
        {
            ToolTipService.SetToolTip(toggle, L10n.Format("Common_ToggleLabel", title));
        }

        toggle.Toggled += async (_, _) =>
        {
            if (Updating || IsBusy || IsStopped) return;
            bool nextValue = toggle.IsOn;
            await RunAsync(async () =>
            {
                try { await ApplyAsync(AppBackend.Current.Settings.SetVtpmPolicyAsync(VmId, policy, nextValue)); }
                catch
                {
                    if (!IsStopped)
                    {
                        Updating = true;
                        try { toggle.IsOn = initialValue; }
                        finally { Updating = false; }
                    }
                    throw;
                }
            });
        };

        return SettingCard(
            this,
            title,
            help,
            toggleHost,
            enabled: isEnabled,
            disabledTooltip: disabledTip);
    }

    private static string ShortThumbprint(string value)
        => string.IsNullOrEmpty(value) ? string.Empty : value[..Math.Min(12, value.Length)];
}
