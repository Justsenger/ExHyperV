using ExHyperV.App.Backend;
using System.Runtime.InteropServices;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostEnvironmentView : UserControl
{
    private enum RowState { Ok, Warning, Fail }
    private enum PendingToggleKind { None, Enable, Disable }
    private enum HyperVButtonKind { Enable, Disable }
    private enum HyperVActionKind { None, Enable, Disable, StartVmms }

    private sealed record HyperVRow(
        RowState State,
        string InfoText,
        HyperVButtonKind Button,
        HyperVActionKind Action = HyperVActionKind.None);

    private readonly ScrollViewer scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly StackPanel stack = new() { Spacing = 18 };
    private readonly StackPanel groupsPanel = new() { Spacing = 18 };
    private readonly ProgressRing busyRing = new() { Width = 16, Height = 16, IsActive = false, Visibility = Visibility.Collapsed };

    private HostInventorySnapshot? currentInventory;
    private HostPage? feedbackHost;
    private PendingToggleKind pendingToggle;
    private string? unsupportedReason;
    private bool busy;

    public event Func<Task>? InventoryRefreshRequested;

    public HostEnvironmentView()
    {
        stack.Margin = new Thickness(0, 0, 16, 0);
        AutomationProperties.SetAutomationId(groupsPanel, "HostEnvGroupsPanel");

        busyRing.HorizontalAlignment = HorizontalAlignment.Right;
        stack.Children.Add(busyRing);
        stack.Children.Add(groupsPanel);
        scroll.Content = stack;
        Content = scroll;

        ActualThemeChanged += (_, _) =>
        {
            if (currentInventory != null) RenderInventory(currentInventory);
        };
    }

    internal void BindFeedbackHost(HostPage host) => feedbackHost = host;

    public void ApplyInventory(HostInventorySnapshot inventory)
    {
        var previous = currentInventory;
        var prevPending = pendingToggle;
        currentInventory = inventory;
        var diag = inventory.Diagnostics;
        if (pendingToggle == PendingToggleKind.Enable && diag?.IsReady == true ||
            pendingToggle == PendingToggleKind.Disable &&
            diag?.Hypervisor is { State: HyperVCheckState.NotReady, DiagnosticKind: HyperVDiagnosticKind.NotRunning })
            pendingToggle = PendingToggleKind.None;
        if (diag?.Hypervisor.State == HyperVCheckState.Passed && diag.Vmms.DiagnosticKind != HyperVDiagnosticKind.NotFound)
            unsupportedReason = null;

        if (previous != null && prevPending == pendingToggle && !EnvironmentSnapshotChanged(previous, inventory))
            return;

        RenderInventory(inventory);
    }

    private static bool EnvironmentSnapshotChanged(HostInventorySnapshot a, HostInventorySnapshot b)
        => a.CpuVirtOk != b.CpuVirtOk ||
           a.GpuPvSupported != b.GpuPvSupported ||
           a.IommuOk != b.IommuOk ||
           a.IommuReason != b.IommuReason ||
           a.IovState != b.IovState || a.IovPending != b.IovPending ||
           a.Arch != b.Arch ||
           !string.Equals(a.OsCaption, b.OsCaption, StringComparison.Ordinal) ||
           a.IovReadError != b.IovReadError ||
           !Equals(a.Diagnostics, b.Diagnostics);

    private void RenderInventory(HostInventorySnapshot inventory)
    {
        groupsPanel.Children.Clear();
        var hv = ResolveHyperVRow(inventory.Diagnostics);

        AddGroup(L10n.Get("Host_Env_Group_Basic"),
            BuildStatusRow("HostEnvRowCpuVirt", inventory.CpuVirtOk ? RowState.Ok : RowState.Fail, L10n.Get("Host_Env_CpuVirt"),
                L10n.Get(inventory.CpuVirtOk ? "Host_Env_CpuInfo_Ready" : "Host_Env_CpuInfo_Unavailable")),
            BuildStatusRow("HostEnvRowHyperV", hv.State, L10n.Get("Host_Env_HyperVService"), hv.InfoText, BuildHyperVButton(hv)));

        string osCaption = string.IsNullOrWhiteSpace(inventory.OsCaption) ? Environment.OSVersion.VersionString : inventory.OsCaption;
        AddGroup(L10n.Get("Host_Env_Group_GpuPv"),
            BuildStatusRow("HostEnvRowGpuPv", inventory.GpuPvSupported ? RowState.Ok : RowState.Fail, L10n.Format("Host_Env_OsVersion", osCaption),
                L10n.Get(inventory.GpuPvSupported ? "Host_Env_GpuPvInfo_Ready" : "Host_Env_GpuPvInfo_Unavailable")));

        string iommuLabel = inventory.Arch == Architecture.Arm64
            ? L10n.Get("Host_Env_SmmuStatus")
            : L10n.Get("Host_Env_IommuStatus");
        var (iovStatus, iovInfo) = inventory.IovState switch
        {
            HostIovState.NativeServer => (RowState.Ok, L10n.Get("Host_Iov_Server")),
            HostIovState.EnabledViaRegistry or HostIovState.EnabledViaBcd when inventory.IovPending == HostIovPendingKind.Enable
                => (RowState.Warning, L10n.Get("Host_Iov_Pending")),
            HostIovState.EnabledViaRegistry => (RowState.Ok, L10n.Get("Host_Iov_Registry")),
            HostIovState.EnabledViaBcd => (RowState.Ok, L10n.Get("Host_Iov_Bcd")),
            HostIovState.Disabled when inventory.IovPending == HostIovPendingKind.Disable
                => (RowState.Warning, L10n.Get("Host_Iov_PendingDisable")),
            HostIovState.Disabled => (RowState.Fail, L10n.Get("Host_Iov_Disabled")),
            HostIovState.Unsupported => (RowState.Fail, L10n.Get("Host_Iov_Unavailable")),
            _ => (RowState.Fail, inventory.IovReadError ?? L10n.Get("Host_Iov_ReadFailed"))
        };
        AddGroup(L10n.Get("Host_Env_Group_Pcie"),
            BuildStatusRow("HostEnvRowIommu", inventory.IommuOk ? RowState.Ok : RowState.Fail, iommuLabel,
                ResolveIommuInfoText(inventory.Arch, inventory.IommuOk, inventory.IommuReason)),
            BuildStatusRow("HostEnvRowIov", iovStatus, L10n.Get("Host_Iov_Label"), iovInfo));
    }

    private static string ResolveIommuInfoText(Architecture arch, bool available, HostIommuReason reason)
    {
        bool isArm64 = arch == Architecture.Arm64;
        if (available || reason == HostIommuReason.Ready)
            return L10n.Get(isArm64 ? "Host_Env_SmmuInfo_Ready" : "Host_Env_IommuInfo_Ready");

        return reason switch
        {
            HostIommuReason.DisabledByPolicy => L10n.Get("Host_Env_IommuInfo_DisabledByPolicy"),
            HostIommuReason.InterruptRemappingUnsupported => L10n.Get("Host_Env_IommuInfo_NoInterruptRemapping"),
            HostIommuReason.DmaRemappingUnsupported => L10n.Get("Host_Env_IommuInfo_NoDmaRemapping"),
            HostIommuReason.FirmwareTableError => L10n.Get("Host_Env_IommuInfo_FirmwareTableError"),
            HostIommuReason.DisabledByErrata => L10n.Get("Host_Env_IommuInfo_DisabledByErrata"),
            _ => L10n.Get(isArm64 ? "Host_Env_SmmuInfo_Unavailable" : "Host_Env_IommuInfo_Unavailable")
        };
    }

    private HyperVRow ResolveHyperVRow(HyperVEnvironmentStatus? diag)
    {
        if (pendingToggle == PendingToggleKind.Enable && diag?.IsReady != true)
            return new(RowState.Warning, L10n.Get("Host_Env_HvInfo_PendingEnable"), HyperVButtonKind.Enable);
        if (pendingToggle == PendingToggleKind.Disable && diag?.Hypervisor.State == HyperVCheckState.Passed)
            return new(RowState.Warning, L10n.Get("Host_Env_HvInfo_PendingDisable"), HyperVButtonKind.Disable);
        if (diag == null)
            return new(RowState.Fail, L10n.Get("Host_Env_HvInfo_Unknown"), HyperVButtonKind.Enable);
        if (diag.IsReady)
            return new(RowState.Ok, L10n.Get("Host_Env_HvInfo_Ready"), HyperVButtonKind.Disable, HyperVActionKind.Disable);
        if (BackendFailure.IsUnsupported(diag.FirstIssue))
            return new(RowState.Fail, SanitizeDiagnosticText(diag.FirstIssue!.Message), HyperVButtonKind.Enable);
        if (!string.IsNullOrWhiteSpace(unsupportedReason) &&
            (diag.Hypervisor.State == HyperVCheckState.NotReady || diag.Vmms.DiagnosticKind == HyperVDiagnosticKind.NotFound))
            return new(RowState.Fail, unsupportedReason, HyperVButtonKind.Enable);
        if (diag.Hypervisor.State == HyperVCheckState.NotReady)
            return new(RowState.Fail, L10n.Get("Host_Env_HvInfo_Inactive"), HyperVButtonKind.Enable, HyperVActionKind.Enable);
        if (diag.Hypervisor.State != HyperVCheckState.Passed)
            return new(RowState.Fail, SanitizeDiagnosticText(diag.Hypervisor.Message), HyperVButtonKind.Enable);

        if (diag.Vmms.State == HyperVCheckState.NotReady)
        {
            return diag.Vmms.DiagnosticKind switch
            {
                HyperVDiagnosticKind.NotRunning => new(RowState.Fail, L10n.Get("Host_Env_HvInfo_VmmsStopped"), HyperVButtonKind.Enable, HyperVActionKind.StartVmms),
                HyperVDiagnosticKind.ServiceDisabled => new(RowState.Fail, L10n.Get("Host_Env_HvInfo_VmmsDisabled"), HyperVButtonKind.Enable),
                HyperVDiagnosticKind.ExecutableMissing => new(RowState.Fail, diag.VmmsService?.Image.ResolvedPath is { Length: > 0 } path
                    ? L10n.Format("Host_Env_HvInfo_VmmsExeMissingPath", path) : L10n.Get("Host_Env_HvInfo_VmmsExeMissing"), HyperVButtonKind.Enable),
                HyperVDiagnosticKind.NotFound => new(RowState.Fail, L10n.Get("Host_Env_HvInfo_VmmsMissing"), HyperVButtonKind.Enable, HyperVActionKind.Enable),
                _ => new(RowState.Fail, SanitizeDiagnosticText(diag.Vmms.Message), HyperVButtonKind.Enable)
            };
        }
        if (diag.Vmms.State != HyperVCheckState.Passed)
            return new(RowState.Fail, SanitizeDiagnosticText(diag.Vmms.Message), HyperVButtonKind.Enable);

        return diag.Wmi.DiagnosticKind is HyperVDiagnosticKind.Timeout or HyperVDiagnosticKind.AccessDenied
            ? new(RowState.Fail, SanitizeDiagnosticText(diag.Wmi.Message), HyperVButtonKind.Enable)
            : new(RowState.Fail, L10n.Get("Host_Env_HvInfo_WmiError"), HyperVButtonKind.Enable);
    }

    private static string SanitizeDiagnosticText(string? text) => string.IsNullOrWhiteSpace(text)
        ? L10n.Get("Host_Env_HvInfo_Unknown")
        : text.Trim().Replace(char.ToString('\uFF1B'), L10n.Get("Common_CommaSeparator")).Replace(';', ',').Replace('\u00B7', ',');

    private Button BuildHyperVButton(HyperVRow hv)
    {
        string labelKey = hv.Button == HyperVButtonKind.Disable ? "Host_Env_Disable" : "Host_Env_Enable";
        var button = new Button
        {
            Content = L10n.Get(labelKey),
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            CornerRadius = new CornerRadius(4),
            VerticalAlignment = VerticalAlignment.Center,
            IsEnabled = !busy && hv.Action != HyperVActionKind.None
        };
        AutomationProperties.SetAutomationId(button, "HostEnvHyperVActionButton");
        if (hv.Action is HyperVActionKind.Enable or HyperVActionKind.StartVmms)
            button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (hv.Action != HyperVActionKind.None)
            button.Click += async (_, _) => await UiEvent.RunAsync(
                () => feedbackHost?.RunHostOperationAsync(() => RunHyperVActionAsync(hv.Action)) ?? Task.CompletedTask,
                message => feedbackHost?.ShowSettingsNotice(SanitizeDiagnosticText(message)));
        return button;
    }

    private void AddGroup(string title, params Border[] cards)
    {
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush"),
            Margin = new Thickness(2, 0, 0, 2)
        });
        foreach (var card in cards)
            group.Children.Add(card);
        groupsPanel.Children.Add(group);
    }

    private Border BuildStatusRow(string automationId, RowState state, string label, string infoText, Button? action = null)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color okColor = light ? Color.FromArgb(255, 0x00, 0x8A, 0x17) : Color.FromArgb(255, 0x6C, 0xCB, 0x5F);
        Color failColor = light ? Color.FromArgb(255, 0xC4, 0x2B, 0x1C) : Color.FromArgb(255, 0xFF, 0x6B, 0x6B);

        FrameworkElement icon = state == RowState.Warning
            ? FloatingNoticeBanner.CreateCautionCircleIcon(ActualTheme, 20)
            : new FontIcon
            {
                Glyph = state == RowState.Ok ? "\uEC61" : "\uEB90",
                FontFamily = AppFonts.SegoeFluent,
                FontSize = 20,
                Foreground = new SolidColorBrush(state == RowState.Ok ? okColor : failColor),
                VerticalAlignment = VerticalAlignment.Center
            };

        var labelGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 4 };
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labelGrid.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 13.5,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewPrimaryBrush")
        });
        var infoButton = new SettingInfoButton(label, infoText);
        Grid.SetColumn(infoButton, 1);
        labelGrid.Children.Add(infoButton);

        var row = new Grid { ColumnSpacing = 12, MinHeight = 32 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(labelGrid, 1);
        row.Children.Add(icon);
        row.Children.Add(labelGrid);
        if (action != null)
        {
            Grid.SetColumn(action, 2);
            row.Children.Add(action);
        }

        var card = new Border
        {
            Background = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewCardBrush"),
            BorderBrush = ThemeHelper.ThemeBrush(ActualTheme, "HostOverviewStrokeBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(18, 13, 18, 13),
            Child = row
        };
        AutomationProperties.SetAutomationId(card, automationId);
        return card;
    }

    private async Task RunHyperVActionAsync(HyperVActionKind action)
    {
        if (busy || action == HyperVActionKind.None) return;
        if (action == HyperVActionKind.Disable)
        {
            if (XamlRoot == null) return;
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get("Host_Env_DisableConfirmTitle"),
                Content = new TextBlock
                {
                    Text = L10n.Get("Host_Env_DisableConfirmBody"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = L10n.Get("Host_Env_Disable"),
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;
        }
        SetBusy(true);
        try
        {
            feedbackHost?.ClearSettingsNotice();
            bool enable = action != HyperVActionKind.Disable;
            var result = await AppBackend.Current.Host.SetHyperVEnabledAsync(enable);
            if (!result.Success)
            {
                string error = SanitizeDiagnosticText(CoreMessageResolver.ResolveError(result));
                if (action == HyperVActionKind.Enable && result.ErrorKind == BackendErrorKind.Unsupported)
                    unsupportedReason = error;
                feedbackHost?.ShowSettingsNotice(error, InfoBarSeverity.Error);
            }
            else if (result.RequiresRestart)
            {
                pendingToggle = enable ? PendingToggleKind.Enable : PendingToggleKind.Disable;
                feedbackHost?.ShowSettingsNotice(L10n.Get(enable ? "Host_Env_Notice_PendingEnable" : "Host_Env_Notice_PendingDisable"), InfoBarSeverity.Informational);
            }
            else
            {
                pendingToggle = PendingToggleKind.None;
                feedbackHost?.ShowSuccessToast(L10n.Get(action == HyperVActionKind.StartVmms ? "Host_Env_Notice_VmmsStarted" : "Host_Env_ToggleSuccess"));
            }
        }
        catch (Exception ex)
        {
            feedbackHost?.ShowSettingsNotice(SanitizeDiagnosticText(CoreMessageResolver.ResolveException(ex)), InfoBarSeverity.Error);
        }
        finally
        {
            try
            {
                if (InventoryRefreshRequested != null)
                    await InventoryRefreshRequested();
            }
            finally { SetBusy(false); }
        }
    }

    private void SetBusy(bool value)
    {
        busy = value;
        busyRing.IsActive = value;
        busyRing.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        if (IsLoaded && currentInventory != null)
            RenderInventory(currentInventory);
    }
}
