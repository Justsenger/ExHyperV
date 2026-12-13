using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.ConsoleIpc;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

public sealed partial class VmAdvancedSettingsView
{
    private readonly StackPanel displayCards = new() { Spacing = 12, Visibility = Visibility.Collapsed };
    private bool? lastRenderedShowExternal;
    private static bool ShowExternalTab => AppBackend.Current.Extensions.Current?.Console == null || (Application.Current as App)?.Appearance.Settings.ShowsConsole == true;

    private void RefreshGeneralConsolePreferences()
    {
        if (Application.Current is not App { Appearance: { } appearance }) return;
        updatingConsolePrefs = true;
        try
        {
            var prefs = appearance.Settings;
            var mode = prefs.GetDefaultConsoleSession(VmId);
            bool includeExternal = ShowExternalTab;
            if (includeExternal != defaultSessionIncludesExternal)
            {
                defaultSessionIncludesExternal = includeExternal;
                SettingOption[] modes = includeExternal
                    ? [
                        new(ConsoleSessionMode.RdpBasic, L10n.Get("Settings_Basic")),
                        new(ConsoleSessionMode.RdpEnhanced, L10n.Get("Settings_Enhanced")),
                        new(ConsoleSessionMode.External, L10n.Get("Settings_SuperSession"), AppBackend.Current.Extensions.Current?.Console?.Allows(Extensions.ExtensionFeatures.Session) == true)
                    ]
                    : [
                        new(ConsoleSessionMode.RdpBasic, L10n.Get("Settings_Basic")),
                        new(ConsoleSessionMode.RdpEnhanced, L10n.Get("Settings_Enhanced"))
                    ];
                defaultSessionPill.SetOptions(modes);
                defaultSessionPill.MinWidth = includeExternal ? 288 : 220;
            }
            bool nextAuto = prefs.GetAutoOpenConsole(VmId);
            if (autoConsole.IsOn != nextAuto) autoConsole.IsOn = nextAuto;
            defaultSessionPill.SelectedValue = mode;
            enhancedQualityPill.SelectedValue = prefs.GetEnhancedQuality(VmId);
        }
        finally
        {
            updatingConsolePrefs = false;
        }
    }

    private void SaveConsolePreference(Func<AppearanceSettings, AppearanceSettings> update, Action? onSaved = null)
    {
        if (updatingConsolePrefs || IsStopped) return;
        if (Application.Current is not App { Appearance: { } appearance }) return;
        var next = update(appearance.Settings);
        if (ReferenceEquals(next, appearance.Settings) || next == appearance.Settings) return;
        if (appearance.Set(next) is { } error)
            ShowError(error);
        else
            onSaved?.Invoke();
        RefreshGeneralConsolePreferences();
    }

    private void OnConsoleAppearanceChanged(object? sender, EventArgs args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsStopped || !IsLoaded) return;
        RefreshGeneralConsolePreferences();
        if (lastRenderedShowExternal != ShowExternalTab)
            RenderConsoleTabs();
    });

    private void OnExtensionDirectoryChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (IsStopped || !IsLoaded) return;
        defaultSessionIncludesExternal = null;
        RefreshGeneralConsolePreferences();
        RenderConsoleTabs();
    });

    private void OnExternalExtensionChanged(Guid changedVmId)
    {
        if (changedVmId != Guid.Empty && changedVmId != VmId) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsStopped || !IsLoaded) return;
            RenderConsoleTabs();
            if (consoleTab == ConsoleSubTab.External && !IsBusy)
                _ = RunAsync(() => ReadDisplay(null));
        });
    }

    private (bool Enabled, string? DisabledReason, ConsoleExtensionSnapshot Snapshot) EvaluateExternalTabAccess()
    {
        var snap = AppBackend.Current.Console.InspectExtension(VmId);
        var directory = AppBackend.Current.Extensions;
        if (directory.Current == null)
            return (false, L10n.Get(directory.Failed ? "Extension_Error" : "Extension_Loading"), snap);
        if (directory.Current.Console == null)
            return (false, L10n.Get("Console_ExternalExtensionRequired"), snap);
        if (directory.Current.Console.Allows(Extensions.ExtensionFeatures.Session) != true || !AppBackend.Current.Console.ExtensionRegistered)
            return (false, DisplayText("ExtensionNotAvailable"), snap);

        if (snap.Host.Code != ConsoleExtensionStateCode.Ready)
        {
            string reason = snap.Host.Code switch
            {
                ConsoleExtensionStateCode.AccessDenied => DisplayText("SessionDenied"),
                ConsoleExtensionStateCode.Incompatible => DisplayText("ExtensionIncompatible"),
                _ => !string.IsNullOrWhiteSpace(snap.Reason) ? snap.Reason : DisplayText("ExtensionNotAvailable")
            };
            return (false, reason, snap);
        }

        if (snap.Authorization.Code != ConsoleExtensionStateCode.Ready)
        {
            string reason = !string.IsNullOrWhiteSpace(snap.Reason)
                ? snap.Reason
                : DisplayText("SessionDenied");
            return (false, reason, snap);
        }

        return (true, null, snap);
    }

    private void RenderConsoleTabs(bool forceShowExternal = false)
    {
        bool showExternal = forceShowExternal || ShowExternalTab;
        lastRenderedShowExternal = showExternal;
        var (extEnabled, extDisabledReason, _) = forceShowExternal
            ? (true, (string?)null, AppBackend.Current.Console.InspectExtension(VmId))
            : EvaluateExternalTabAccess();

        if ((!showExternal || !extEnabled) && consoleTab == ConsoleSubTab.External)
            consoleTab = ConsoleSubTab.General;

        List<DeviceWorkbench.PivotTabSpec> tabs =
        [
            new("\uE713", L10n.Get("Console_TabGeneral"), consoleTab == ConsoleSubTab.General, () => SelectConsoleTab(ConsoleSubTab.General)),
            new("\uE7F4", L10n.Get("Console_TabBasic"), consoleTab == ConsoleSubTab.Basic, () => SelectConsoleTab(ConsoleSubTab.Basic)),
            new("\uE839", L10n.Get("Console_TabEnhanced"), consoleTab == ConsoleSubTab.Enhanced, () => SelectConsoleTab(ConsoleSubTab.Enhanced))
        ];
        if (showExternal)
            tabs.Add(new("\uEC4A", L10n.Get("Settings_SuperSession"), consoleTab == ConsoleSubTab.External, () => SelectConsoleTab(ConsoleSubTab.External), extEnabled, extDisabledReason));

        var header = DeviceWorkbench.PivotHeader(this, tabs);
        header.Padding = new Thickness(0, 0, 0, 1);
        consoleTabsHost.Content = header;
        generalConsolePanel.Visibility = consoleTab == ConsoleSubTab.General ? Visibility.Visible : Visibility.Collapsed;
        basicConsolePanel.Visibility = consoleTab == ConsoleSubTab.Basic ? Visibility.Visible : Visibility.Collapsed;
        enhancedConsoleHost.Visibility = consoleTab == ConsoleSubTab.Enhanced ? Visibility.Visible : Visibility.Collapsed;
        displayCards.Visibility = consoleTab == ConsoleSubTab.External ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SelectConsoleTab(ConsoleSubTab selected)
    {
        if (consoleTab == selected || IsStopped || IsBusy) return;
        if (selected == ConsoleSubTab.External && !EvaluateExternalTabAccess().Enabled) return;
        consoleTab = selected;
        RenderConsoleTabs();
        if (consoleTab == ConsoleSubTab.External) _ = RunAsync(() => ReadDisplay(null));
    }

    private static string DisplayText(string key) => L10n.Get("Extreme_" + key);

    private void AddDisplayRow(string title, Control editor, bool available = true, string? unavailableReason = null)
    {
        var card = UniformCard(title, null, editor, out var label, out var info, span2: true);
        if (!available)
        {
            ApplyCardState(label, info, editor, null, available: false, editable: false, unavailableReason, null);
        }
        displayCards.Children.Add(card);
    }

    private static ComboBox BuildDisabledDisplayCombo() => new()
    {
        MinWidth = 140,
        PlaceholderText = "--",
        IsEnabled = false
    };

    private (string Message, InfoBarSeverity Severity) ResolveExtremeStateReason(Exception ex, ConsoleExtensionSnapshot snap, bool isDisplayModes)
    {
        if (ex is UnauthorizedAccessException || snap.Authorization.Code == ConsoleExtensionStateCode.AccessDenied)
            return (DisplayText("SessionDenied"), InfoBarSeverity.Warning);

        if (lastVmState != VmState.Unknown && lastVmState != VmState.Running)
            return (DisplayText(isDisplayModes ? "RefreshRequiresRunning" : "SettingsRequireRunning"), InfoBarSeverity.Informational);

        if (snap.Guest.Code != ConsoleExtensionStateCode.Ready && snap.Guest.Code != ConsoleExtensionStateCode.Unknown)
        {
            string guestMsg = !string.IsNullOrWhiteSpace(snap.Reason) ? snap.Reason : DisplayText("GuestNotReady");
            return (guestMsg, InfoBarSeverity.Informational);
        }

        if (!string.IsNullOrWhiteSpace(snap.Reason))
            return (snap.Reason, InfoBarSeverity.Informational);

        return (DisplayText(isDisplayModes ? "RefreshUnavailable" : "SessionUnavailable"), InfoBarSeverity.Informational);
    }

    private sealed record ModeChoice(string Id, string Resolution, int Hz, bool Active);
    private async Task ReadDisplay(string? selection, string? transportSelection = null)
    {

        displayCards.IsHitTestVisible = false;
        try
        {
            var snap = AppBackend.Current.Console.InspectExtension(VmId);
            ConsoleDeviceList? displayList = null;
            ModeChoice[]? modes = null;
            ModeChoice? activeMode = null;
            string? displayProblem = null;
            (string Message, InfoBarSeverity Severity)? displayError = null;

            try
            {
                try
                {
                    displayList = await AppBackend.Current.Extensions.DeviceAsync(VmId,
                        selection == null ? IpcMessage.DisplayModes : IpcMessage.DisplayRefresh, selection, CancellationToken);
                }
                catch (Exception) when (selection != null && !IsStopped)
                {
                    displayProblem = DisplayText("ModeRejected");
                    displayList = await AppBackend.Current.Extensions.DeviceAsync(VmId, IpcMessage.DisplayModes, null, CancellationToken);
                }
                if (IsStopped) return;
                modes = displayList.Items.Select(item =>
                {
                    var parts = item.Label.Split('@');
                    if (parts.Length != 2 || !int.TryParse(parts[1], out int hz)) throw new InvalidDataException();
                    return new ModeChoice(item.Id, parts[0].Replace("x", " × "), hz, item.Active);
                }).ToArray();
                activeMode = modes.Single(m => m.Active);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
            {
                displayError = ResolveExtremeStateReason(ex, snap, isDisplayModes: true);
            }

            if (IsStopped) return;

            ConsoleDeviceList? transportList = null;
            int activeTransport = -1;
            string? transportProblem = null;
            (string Message, InfoBarSeverity Severity)? transportError = null;

            try
            {
                try
                {
                    transportList = await AppBackend.Current.Extensions.DeviceAsync(VmId,
                        transportSelection == null ? IpcMessage.TransportModes : IpcMessage.TransportApply, transportSelection, CancellationToken);
                }
                catch (Exception ex) when (transportSelection != null && !IsStopped && ex is not OutOfMemoryException)
                {
                    transportProblem = DisplayText("TransportRejected");
                    transportList = await AppBackend.Current.Extensions.DeviceAsync(VmId, IpcMessage.TransportModes, null, CancellationToken);
                }
                if (IsStopped) return;
                activeTransport = Array.FindIndex(transportList.Items, item => item.Active);
                if (activeTransport < 0) throw new InvalidDataException();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !IsStopped)
            {
                transportError = ResolveExtremeStateReason(ex, snap, isDisplayModes: false);
            }

            if (IsStopped) return;
            displayCards.Children.Clear();

            bool hasDisplay = displayList != null && modes != null && activeMode != null;
            bool hasTransport = transportList != null && activeTransport >= 0;

            // Direction 2: when neither setting is readable (e.g. VM powered off or guest component not ready),
            // render one concise status card instead of stacking empty disabled dropdowns.
            if (!hasDisplay && !hasTransport)
            {
                var summary = transportError ?? displayError ?? (DisplayText("SessionUnavailable"), InfoBarSeverity.Informational);
                displayCards.Children.Add(DeviceWorkbench.InlineBanner(this, summary.Message, summary.Severity));
                return;
            }

            if (!string.IsNullOrEmpty(displayProblem))
                displayCards.Children.Add(DeviceWorkbench.InlineBanner(this, displayProblem, InfoBarSeverity.Warning));
            if (!string.IsNullOrEmpty(transportProblem))
                displayCards.Children.Add(DeviceWorkbench.InlineBanner(this, transportProblem, InfoBarSeverity.Warning));

            if (hasDisplay)
            {
                var capturedModes = modes!;
                var capturedActive = activeMode!;
                var rates = new ComboBox
                {
                    MinWidth = 140,
                    ItemsSource = capturedModes.Where(m => m.Resolution == capturedActive.Resolution).Select(m => $"{m.Hz} Hz").ToArray(),
                    SelectedItem = $"{capturedActive.Hz} Hz",
                    IsEnabled = displayList!.CanChange
                };
                AddDisplayRow(DisplayText("RefreshRate"), rates);
                AutomationProperties.SetName(rates, DisplayText("RefreshRate"));
                rates.SelectionChanged += async (_, _) =>
                {
                    if (rates.SelectedItem is string rate && rate != $"{capturedActive.Hz} Hz")
                    {
                        var next = capturedModes.Single(m => m.Resolution == capturedActive.Resolution && $"{m.Hz} Hz" == rate);
                        await RunAsync(() => ReadDisplay(next.Id));
                    }
                };
            }
            else
            {
                var disabledRates = BuildDisabledDisplayCombo();
                AddDisplayRow(DisplayText("RefreshRate"), disabledRates, available: false, unavailableReason: displayError?.Message);
                AutomationProperties.SetName(disabledRates, DisplayText("RefreshRate"));
            }

            if (hasTransport)
            {
                var picker = new ComboBox
                {
                    MinWidth = 140,
                    ItemsSource = transportList!.Items.Select(item => item.Label switch
                    {
                        "Auto" => DisplayText("TransportAuto"),
                        "Cpu" => "CPU",
                        "Gpu" => "GPU",
                        _ => item.Label
                    }).ToArray(),
                    SelectedIndex = activeTransport,
                    IsEnabled = transportList.CanChange
                };
                AddDisplayRow(DisplayText("TransportMode"), picker);
                AutomationProperties.SetName(picker, DisplayText("TransportMode"));
                picker.SelectionChanged += async (_, _) =>
                {
                    int index = picker.SelectedIndex;
                    if (index >= 0 && index != activeTransport)
                        await RunAsync(() => ReadDisplay(null, transportList.Items[index].Id));
                };
            }
            else
            {
                var disabledPicker = BuildDisabledDisplayCombo();
                AddDisplayRow(DisplayText("TransportMode"), disabledPicker, available: false, unavailableReason: transportError?.Message);
                AutomationProperties.SetName(disabledPicker, DisplayText("TransportMode"));
            }
        }
        finally
        {
            displayCards.IsHitTestVisible = true;
        }
    }
}
