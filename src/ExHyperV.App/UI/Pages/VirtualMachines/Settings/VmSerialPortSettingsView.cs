using ExHyperV.App.Backend;

using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Models;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using static ExHyperV.App.UI.Pages.VirtualMachines.Settings.DeviceWorkbench;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Settings;

/// <summary>虚拟串口概览与单口设置。</summary>
public sealed partial class VmSerialPortSettingsView : VmSettingsView
{
    private static string BuildDefaultPipePath(string? vmName, int portNumber)
    {
        string prefix = System.Text.RegularExpressions.Regex.Replace(vmName?.Trim() ?? "", "[^A-Za-z0-9._-]+", "-").Trim('-');
        if (prefix.Length == 0) prefix = "vm";
        return $@"\\.\pipe\{prefix}-com{portNumber}";
    }

    private readonly StackPanel panel = new() { Margin = new(0, 0, 0, 16), Spacing = 8 };
    private IReadOnlyList<VmSerialPort> ports = [];
    private string? vmName;
    private VmState powerState = VmState.Unknown;
    private string? lockReason;
    private bool hasLoadedData;
    private int? editing;
    private string draftPipePath = string.Empty;
    private bool draftDebuggerMode;

    public VmSerialPortSettingsView(Guid vmId) : base(vmId)
    {
        SetBody(panel);
        ActualThemeChanged += (_, _) =>
        {
            if (hasLoadedData && !IsStopped) Render();
        };
    }

    protected override bool CanRevalidate => editing == null;
    private VmSerialPort? EditedPort => ports.FirstOrDefault(p => p.PortNumber == editing);
    private bool PipeChanged(VmSerialPort port) =>
        !string.Equals(AppBackend.Current.Settings.NormalizePipePath(draftPipePath), port.PipePath, StringComparison.OrdinalIgnoreCase);
    private bool DebugChanged(VmSerialPort port) => port.DebuggerModeAvailable && draftDebuggerMode != port.DebuggerMode;
    protected override bool HasPendingEdits => HasUnsavedDraft;
    internal override bool HasUnsavedDraft => EditedPort is { } port && (PipeChanged(port) || DebugChanged(port));
    internal override bool CanApplyUnsavedDraft => !IsBusy && !IsStopped && powerState == VmState.PoweredOff &&
        lockReason == null && HasUnsavedDraft && AppBackend.Current.Settings.GetPipePathError(draftPipePath) == null;

    internal override void DiscardUnsavedDraft()
    {
        if (EditedPort is { } port) OpenEditor(port);
        ClearOperationFeedback();
    }

    internal override Task<bool> TryApplyUnsavedDraftAsync()
    {
        if (IsBusy || IsStopped || powerState != VmState.PoweredOff || lockReason != null ||
            EditedPort is not { } port || !HasUnsavedDraft) return Task.FromResult(false);
        if (AppBackend.Current.Settings.GetPipePathError(draftPipePath) is { } error)
        {
            ShowError(CoreMessageResolver.PresentRaw(error));
            return Task.FromResult(false);
        }
        var path = draftPipePath;
        bool pipeChanged = PipeChanged(port);
        bool clearingPipe = string.IsNullOrWhiteSpace(path);
        bool mode = !clearingPipe && draftDebuggerMode;
        bool debugChanged = DebugChanged(port) || (clearingPipe && port.DebuggerModeAvailable && port.DebuggerMode);
        return ApplyAsync(() => pipeChanged && debugChanged
            ? AppBackend.Current.Settings.SetPortSettingsAsync(VmId, port.PortNumber, path, mode)
            : pipeChanged ? AppBackend.Current.Settings.SetPipePathAsync(VmId, port.PortNumber, path)
            : AppBackend.Current.Settings.SetDebuggerModeAsync(VmId, port.PortNumber, mode), closeEditor: true);
    }

    protected override Task LoadAsync() => PresentSettingsAsync(VmSettingsCache.SerialPorts, ApplySnapshot);

    private void ApplySnapshot(SerialSettings snapshot)
    {
        ports = snapshot.Ports;
        vmName = snapshot.Name;
        powerState = snapshot.Context.State;
        var condition = AppBackend.Current.Settings.GetSerialPortModificationCondition(powerState);
        lockReason = powerState == VmState.PoweredOff && condition.CanModify
            ? null
            : CoreMessageResolver.ResolveConditionReason(condition.CanModify ? VmModificationCondition.PoweredOff(powerState) : condition);
        hasLoadedData = true;
        Render();
    }

    private void Render()
    {
        panel.Children.Clear();
        if (ports.FirstOrDefault(p => p.PortNumber == editing) is { } port)
        {
            BuildEditor(port);
            return;
        }

        editing = null;
        SetHeaderTrailingAction(null);
        var cards = new StackPanel { Spacing = 8 };
        foreach (var device in ports) cards.Children.Add(BuildCard(device));
        if (ports.Count == 0)
            cards.Children.Add(new TextBlock
            {
                Text = L10n.Get("Serial_NoDevice"),
                Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush")
            });
        panel.Children.Add(cards);
    }

    private void OpenEditor(VmSerialPort port)
    {
        editing = port.PortNumber;
        draftPipePath = port.PipePath;
        draftDebuggerMode = port.DebuggerMode;
        Render();
    }

    private Border BuildCard(VmSerialPort port)
    {
        string title = $"COM {port.PortNumber}";
        var toggle = Switch();
        Updating = true;
        try { toggle.IsOn = port.IsConnected; }
        finally { Updating = false; }
        bool canModify = powerState == VmState.PoweredOff && lockReason == null;
        toggle.IsEnabled = canModify;
        ToolTipService.SetToolTip(toggle, canModify
            ? (port.IsConnected ? L10n.Get("Serial_ClearPipe") : L10n.Get("Serial_EnableDefaultPipe"))
            : (lockReason ?? L10n.Get("Common_ModifyWhenOff")));
        toggle.Toggled += async (_, _) =>
        {
            if (Updating || IsBusy || IsStopped) return;
            bool previous = port.IsConnected;
            if (!canModify)
            {
                Updating = true;
                try { toggle.IsOn = previous; }
                finally { Updating = false; }
                return;
            }
            string path = toggle.IsOn ? BuildDefaultPipePath(vmName, port.PortNumber) : "";
            bool clearDebug = !toggle.IsOn && port.DebuggerModeAvailable && port.DebuggerMode;
            await ApplyAsync(
                () => clearDebug
                    ? AppBackend.Current.Settings.SetPortSettingsAsync(VmId, port.PortNumber, "", false)
                    : AppBackend.Current.Settings.SetPipePathAsync(VmId, port.PortNumber, path),
                rollback: () =>
                {
                    if (IsStopped) return;
                    Updating = true;
                    try { toggle.IsOn = previous; }
                    finally { Updating = false; }
                });
        };

        var header = Header(
            scope: this,
            fluentGlyph: "\uF6A3",
            title: title,
            subtitle: null,
            active: port.IsConnected,
            badge: port.DebuggerMode ? L10n.Get("Serial_KernelDebug") : null,
            toggle: toggle,
            configure: () => OpenEditor(port),
            configureTooltip: L10n.Get("Serial_Configure"));

        var body = KvTile(
            this,
            L10n.Get("Serial_PipePath"),
            port.IsConnected ? port.PipePath : L10n.Get("Common_Unconfigured"));

        return CardShell(this, header, body);
    }

    private static void CenterPipeTextBox(TextBox box)
    {
        void Apply()
        {
            if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(box) == 0) return;
            var root = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(box, 0);
            var zeroMargin = new Thickness(0);
            for (int i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            {
                if (Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i) is FrameworkElement child
                    && child.Name is "ContentElement" or "PlaceholderTextContentPresenter")
                {
                    if (child.VerticalAlignment != VerticalAlignment.Center) child.VerticalAlignment = VerticalAlignment.Center;
                    if (child.Margin != zeroMargin) child.Margin = zeroMargin;
                }
            }
        }
        box.Loaded += (_, _) => Apply();
        box.SizeChanged += (_, _) => Apply();
    }

    private void BuildEditor(VmSerialPort port)
    {
        bool canModify = powerState == VmState.PoweredOff && lockReason == null;
        string offlineReason = lockReason ?? L10n.Get("Cond_PoweredOff");
        var input = new TextBox
        {
            Text = draftPipePath,
            Width = 260,
            Height = 32,
            MinHeight = 32,
            Padding = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            FontFamily = AppFonts.Monospace,
            FontSize = 13,
            PlaceholderText = L10n.Get("Serial_PipePlaceholder"),
            IsEnabled = canModify
        };
        CenterPipeTextBox(input);
        var debug = Switch();
        Updating = true;
        try { debug.IsOn = draftDebuggerMode; }
        finally { Updating = false; }

        static void StyleHeaderButton(Button btn)
        {
            btn.Height = 32;
            btn.MinHeight = 32;
            btn.Padding = new Thickness(14, 0, 14, 0);
            btn.FontSize = 13;
        }

        var apply = new Button { Content = L10n.Get("Common_Apply"), IsEnabled = false, Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
        StyleHeaderButton(apply);

        panel.Children.Add(SettingCard(
            this,
            L10n.Get("Serial_PipePath"),
            L10n.Get("Serial_PipeHelp"),
            input,
            enabled: canModify,
            disabledTooltip: offlineReason));

        var debugHost = new Border
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = debug
        };
        var debugHelp = L10n.Get("Serial_DebuggerHelp");
        panel.Children.Add(SettingCard(
            this,
            L10n.Get("Serial_DebuggerMode"),
            debugHelp,
            debugHost,
            out var debugInfo,
            enabled: canModify && port.DebuggerModeAvailable,
            disabledTooltip: !port.DebuggerModeAvailable ? L10n.Get("Serial_DebuggerUnavailable") : offlineReason,
            isHardUnsupported: !port.DebuggerModeAvailable));

        void Sync()
        {
            bool hasPipe = !string.IsNullOrWhiteSpace(input.Text);
            bool canDebug = canModify && port.DebuggerModeAvailable && (hasPipe || debug.IsOn);
            debug.IsEnabled = canDebug;
            apply.IsEnabled = canModify && HasUnsavedDraft;
            string? debugReason = !port.DebuggerModeAvailable
                ? L10n.Get("Serial_DebuggerUnavailable")
                : !canModify
                    ? offlineReason
                    : !canDebug ? L10n.Get("Serial_PipeRequired") : null;
            debugInfo.SetDescription(debugHelp, debugReason, isHardUnsupported: !port.DebuggerModeAvailable);
            string debugTip = !port.DebuggerModeAvailable
                ? L10n.Get("Serial_NoDebuggerMode")
                : !canModify
                    ? offlineReason
                    : canDebug ? L10n.Get("Serial_ToggleDebugger") : L10n.Get("Serial_PipeRequired");
            ToolTipService.SetToolTip(debug, canDebug ? debugTip : null);
            ToolTipService.SetToolTip(debugHost, canDebug ? null : debugTip);
        }

        input.TextChanged += (_, _) =>
        {
            draftPipePath = input.Text;
            Sync();
        };
        debug.Toggled += (_, _) =>
        {
            if (Updating) return;
            draftDebuggerMode = debug.IsOn;
            Sync();
        };
        Sync();

        var back = new Button { Content = L10n.Get("Pcie_Back") };
        StyleHeaderButton(back);
        back.Click += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            if (!await CanReturnToListAsync() || editing == null) return;
            editing = null;
            Render();
        }, ShowError);

        input.KeyDown += async (_, e) =>
        {
            if (e.Key != Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            await TryApplyUnsavedDraftAsync();
        };
        apply.Click += async (_, _) => await TryApplyUnsavedDraftAsync();

        SetHeaderTrailingAction(Actions(back, apply));
    }

    private Task<bool> ApplyAsync(Func<Task<BackendResult>> write, bool closeEditor = false, Action? rollback = null) => RunSubmissionAsync(async () =>
    {
        BackendResult result;
        try { result = await write(); }
        catch
        {
            rollback?.Invoke();
            throw;
        }
        SettingsCache.Invalidate(VmId, VmSettingsCache.SerialPorts);
        if (result.Success) NotifyChanged();
        else
        {
            rollback?.Invoke();
            if (closeEditor) RequireSuccess(result);
        }
        await ReloadAfterWriteAsync(result);
        if (closeEditor && !IsStopped)
        {
            editing = null;
            Render();
        }
        return result.Success;
    });
}
