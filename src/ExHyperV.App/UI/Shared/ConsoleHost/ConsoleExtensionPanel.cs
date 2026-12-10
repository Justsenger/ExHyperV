using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace ExHyperV.App.UI.Shared.ConsoleHost;

internal sealed partial class ConsoleExtensionPanel : StackPanel
{
    private readonly Guid vmId;
    private readonly string? vmName;
    private readonly DispatcherTimer pollTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Backend.IConsoleBackend console = AppBackend.Current.Console;

    internal ConsoleExtensionPanel(Guid vmId, string? vmName)
    {
        this.vmId = vmId;
        this.vmName = vmName;
        Spacing = 12;
        pollTimer.Tick += (_, _) => { if (IsLoaded) Refresh(); };
        Loaded += (_, _) =>
        {
            console.ExtensionChanged += Changed;
            pollTimer.Start();
            Refresh();
        };
        Unloaded += (_, _) =>
        {
            pollTimer.Stop();
            console.ExtensionChanged -= Changed;
        };
        ActualThemeChanged += (_, _) => Refresh();
        Refresh();
    }

    private void Changed(Guid id)
    {
        if (id == Guid.Empty || id == vmId) DispatcherQueue.TryEnqueue(() => { if (IsLoaded) Refresh(); });
    }

    internal static string Stage(ConsoleExtensionStage stage) => stage.Code == ConsoleExtensionStateCode.Unknown
        ? L10n.Format("Extension_Unknown", stage.RawCode) : L10n.Get("Extension_" + stage.Code);

    private void Refresh()
    {
        var s = console.InspectExtension(vmId);
        Children.Clear();
        string status = !console.ExtensionRegistered
            ? L10n.Get("Extension_Offline")
            : s.Host.Code switch
            {
                ConsoleExtensionStateCode.Ready => L10n.Get("Extension_Ready"),
                ConsoleExtensionStateCode.Incompatible => L10n.Get("Extension_Incompatible"),
                ConsoleExtensionStateCode.AccessDenied => L10n.Get("Extension_AccessDenied"),
                _ => L10n.Get("Extension_Offline")
            };
        Row("Extension_Service", status);
    }

    private void Row(string key, string value)
    {
        var grid = new Grid { ColumnSpacing = 12, MinHeight = 32 };
        grid.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = L10n.Get(key), FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        var readout = new TextBlock
        {
            Text = value,
            FontSize = 13.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush"),
            IsTextSelectionEnabled = true
        };
        Grid.SetColumn(readout, 1);
        grid.Children.Add(readout);
        Children.Add(grid);
    }
}
