using System.Net.NetworkInformation;
using ExHyperV.App.Backend;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.Extensions;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;

namespace ExHyperV.App.UI.Pages.Settings;

public sealed partial class SettingsPage
{
    private readonly IExtensionBackend extensions = AppBackend.Current.Extensions;
    private readonly HashSet<string> expandedSlots = new(StringComparer.Ordinal);
    private readonly List<Task> iconTasks = [];
    private CancellationTokenSource? extensionSource;
    private CancellationTokenSource? catalogSource;
    private Task? catalogTask;
    private ExtensionOffers offers = new(CatalogState.Loading, []);
#if DEBUG
    private ExtensionModule[]? fixtureModules;
#endif

    private void StartExtensions()
    {
        StopExtensions();
        extensions.Changed += OnExtensionsChanged;
        extensions.Refresh();
#if DEBUG
        if (fixtureModules != null) { RenderExtensions(); return; }
#endif
        NetworkChange.NetworkAvailabilityChanged += NetworkAvailabilityChanged;
        UpdateOffers(NetworkInterface.GetIsNetworkAvailable());
    }

    private void NetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (extensionSource != null && IsLoaded) UpdateOffers(args.IsAvailable);
        });

    private void UpdateOffers(bool online)
    {
        catalogSource?.Cancel();
        catalogSource?.Dispose();
        catalogSource = null;
        offers = new(online ? CatalogState.Loading : CatalogState.Disabled, []);
        RenderExtensions();
        if (!online) return;
        catalogSource = new();
        catalogTask = LoadOffersAsync(catalogSource.Token);
    }

    private void StopExtensions()
    {
        extensions.Changed -= OnExtensionsChanged;
        NetworkChange.NetworkAvailabilityChanged -= NetworkAvailabilityChanged;
        catalogSource?.Cancel();
        catalogSource?.Dispose();
        catalogSource = null;
        catalogTask = null;
        extensionSource?.Cancel();
        extensionSource?.Dispose();
        extensionSource = null;
        iconTasks.RemoveAll(task => task.IsCompleted);
    }

    private void OnExtensionsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (extensionSource != null && IsLoaded) RenderExtensions();
    });

    private void RenderExtensions()
    {
        var items = extensions.Current?.Modules;
#if DEBUG
        items = fixtureModules ?? items;
#endif
        extensionSource?.Cancel();
        extensionSource?.Dispose();
        extensionSource = new();
        iconTasks.RemoveAll(task => task.IsCompleted);
        string? focused = XamlRoot != null && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is Control ctrl
            ? AutomationProperties.GetAutomationId(ctrl) : null;
        ExtensionsSection.Children.Clear();
        if (items == null) return;
        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.Name) || item.Service is "invalid" or "conflict") continue;
            ExtensionsSection.Children.Add(BuildModule(item, focused, extensionSource.Token));
        }
        RenderOffers(items);
    }

    private static Border ExtensionCard(UIElement child) => new()
    {
        Style = (Style)Application.Current.Resources["SectionBorderStyle"], Padding = new(17, 16, 17, 16), Child = child
    };

    private TextBlock Label(string text, bool secondary = false)
    {
        var label = new TextBlock
        {
            Text = text, FontSize = secondary ? 13 : 14, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, LineHeight = secondary ? 18 : 20,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        if (secondary) label.Foreground = ThemeHelper.ThemeBrush(this, "TextFillColorSecondaryBrush");
        return label;
    }

    private static string Service(ExtensionModule m) => L10n.Get(m.Service switch
    {
        "ready" => "Extension_Ready", "denied" => "Extension_AccessDenied",
        "incompatible" => "Extension_Incompatible", "invalid" or "conflict" => "Extension_Invalid",
        _ => "Extension_Offline"
    });

    private static string Authorization(ExtensionModule m) => L10n.Get(m.Authorization switch
    {
        "granted" => "Extension_Granted", "expired" => "Extension_Expired", "denied" => "Extension_Denied",
        "partial" => "Extension_Partial", "target" => "Extension_Target", _ => "Extension_UnknownGrant"
    });

    private static string Capability(string key) => key switch
    {
        ExtensionFeatures.Session => L10n.Get("Settings_SuperSession"),
        ExtensionFeatures.Usb => "USB",
        ExtensionFeatures.Camera => L10n.Get("DevicePage_Camera"),
        ExtensionFeatures.ComputeQuota => L10n.Get("Extension_ComputeQuota"),
        ExtensionFeatures.MemoryQuota => L10n.Get("Extension_MemoryQuota"),
        ExtensionFeatures.LegacyGpuCounters => L10n.Get("Extension_LegacyGpuCounters"),
        "storage.audit" => L10n.Get("Extension_Storage"),
        _ => key
    };

    private async Task LoadOffersAsync(CancellationToken token)
    {
        try
        {
            var result = await extensions.GetOffersAsync(token).WaitAsync(token);
            if (token.IsCancellationRequested || catalogSource?.Token != token) return;
            offers = result;
            RenderExtensions();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void RenderOffers(ExtensionModule[] installed)
    {
        foreach (var item in offers.Available(installed))
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new() { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new());
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            row.Children.Add(new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 24,
                Glyph = item.Icon switch { "display" => "\uE7F4", "network" => "\uE968", "backup" => "\uE896", _ => "\uE74C" }
            });
            var copy = ModuleCopy(item.Name, item.Version, item.Description);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            var get = ActionButton("Extension_Get", () => AppUpdates.OpenLinkAsync(item.Page.AbsoluteUri));
            get.MinWidth = 80;
            get.Height = 32;
            get.Padding = new(12, 0, 12, 0);
            get.VerticalAlignment = VerticalAlignment.Center;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(Label(L10n.Get("Extension_Get")));
            content.Children.Add(new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 12, Glyph = "\uE8A7" });
            get.Content = content;
            AutomationProperties.SetAutomationId(get, "ext-get-" + item.SlotId);
            AutomationProperties.SetName(get, L10n.Get("Extension_Get") + " " + item.Name);
            ToolTipService.SetToolTip(get, item.Page.AbsoluteUri);
            Grid.SetColumn(get, 2);
            row.Children.Add(get);
            ExtensionsSection.Children.Add(ExtensionCard(row));
        }
    }

    private StackPanel ModuleCopy(string name, string productVersion, string description)
    {
        var copy = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var title = new Grid { ColumnSpacing = 8, HorizontalAlignment = HorizontalAlignment.Left };
        title.ColumnDefinitions.Add(new());
        title.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        title.Children.Add(Label(name));
        var version = Label(productVersion, true);
        version.MaxWidth = 132;
        Grid.SetColumn(version, 1);
        title.Children.Add(version);
        copy.Children.Add(title);
        copy.Children.Add(Label(description, true));
        return copy;
    }

    private Border BuildModule(ExtensionModule m, string? focused, CancellationToken token)
    {
        var slot = m.SlotId;
        var stack = new StackPanel { Spacing = 12 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new() { Width = new GridLength(32) });
        head.ColumnDefinitions.Add(new());
        head.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        head.RowDefinitions.Add(new() { Height = GridLength.Auto });
        head.RowDefinitions.Add(new() { Height = GridLength.Auto });
        stack.Children.Add(head);
        var icon = new Border { Height = 32, Width = 32, VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 24, Glyph = "\uE74C" } };
        head.Children.Add(icon);
        if (m.IconHash is { } hash) iconTasks.Add(LoadIconAsync(icon, slot, hash, token));

        string name = m.Name;
        var copy = ModuleCopy(name, m.Version, string.IsNullOrEmpty(m.Description) ? m.DiagnosticId ?? "" : m.Description);
        Grid.SetColumn(copy, 1);
        head.Children.Add(copy);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(actions, 2);
        head.Children.Add(actions);
        head.SizeChanged += (_, args) =>
        {
            bool narrow = args.NewSize.Width <= 440;
            Grid.SetColumnSpan(copy, narrow ? 2 : 1);
            Grid.SetColumn(actions, narrow ? 0 : 2);
            Grid.SetColumnSpan(actions, narrow ? 3 : 1);
            Grid.SetRow(actions, narrow ? 1 : 0);
            head.RowSpacing = narrow ? 12 : 0;
        };
        actions.Children.Add(Label(m.Service == "ready" && (m.OnDemand || m.Authorization is not ("granted" or "target"))
            ? Authorization(m) : Service(m), true));
        var prefs = appearance.Settings;
        if (m.Service is not ("invalid" or "conflict" or "denied"))
        {
            var toggle = Switch();
            toggle.IsOn = prefs.ShowsExtension(slot);
#if DEBUG
            if (fixtureModules != null) toggle.IsOn = false;
#endif
            AutomationProperties.SetName(toggle, name + " " + L10n.Get("Extension_Show"));
            ToolTipService.SetToolTip(toggle, L10n.Get("Extension_Show"));
            TrackFocus(toggle, "ext-switch-" + slot);
            toggle.Toggled += (_, _) =>
            {
                if (token.IsCancellationRequested) return;
                Apply(appearance.Settings.WithExtension(slot, toggle.IsOn));
                if (slot == ExtensionFeatures.ConsoleSlot && !toggle.IsOn && !appearance.Settings.ShowsConsole)
                    ConsoleWindow.ResetExtensionDefaults();
                RenderExtensions();
            };
            actions.Children.Add(toggle);
        }
        bool open = expandedSlots.Contains(slot);
        var expand = new Button
        {
            Width = 32, Height = 32, MinWidth = 0, MinHeight = 0, Padding = new(0),
            Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
            Content = new FontIcon { FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 12, Glyph = open ? "\uE70E" : "\uE70D" }
        };
        TrackFocus(expand, "ext-expand-" + slot);
        AutomationProperties.SetName(expand, name);
        expand.Click += (_, _) =>
        {
            if (!expandedSlots.Add(slot)) expandedSlots.Remove(slot);
            RenderExtensions();
        };
        actions.Children.Add(expand);
        if (slot == ExtensionFeatures.ConsoleSlot && prefs.ShowsConsole &&
            (prefs.DefaultConsoleSession == ConsoleSessionMode.External ||
             prefs.VmConsolePreferences?.Values.Any(p => p.DefaultConsoleSession == ConsoleSessionMode.External) == true))
            stack.Children.Add(Label(L10n.Get("Extension_Reset"), true));
        if (open)
        {
            var details = new StackPanel { Spacing = 8 };
            stack.Children.Add(new Border { BorderThickness = new(0, 1, 0, 0),
                BorderBrush = ThemeHelper.ThemeBrush(this, "CardStrokeColorDefaultBrush"), Padding = new(0, 12, 0, 0), Child = details });
            if (m.OnDemand && m.Service == "ready") Detail("Extension_RunMode", L10n.Get("Extension_OnDemand"));
            else Detail("Extension_ServiceState", Service(m));
            Detail("Extension_Grant", Authorization(m));
            if (m.Capabilities.Length > 0)
                Detail("Extension_Capabilities", string.Join(" / ", m.Capabilities.Select(c =>
                    Capability(c) + (m.Restricted.Contains(c) ? L10n.Get("Extension_Unavailable") : ""))));
            if (m.DiagnosticId != null) Detail("Extension_Diagnostic", m.DiagnosticId);
            void Detail(string key, string value)
            {
                var grid = new Grid { MinHeight = 24, ColumnSpacing = 12 };
                grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new());
                grid.Children.Add(Label(L10n.Get(key)));
                var readout = Label(value, true);
                readout.HorizontalAlignment = HorizontalAlignment.Right;
                readout.TextAlignment = TextAlignment.Right;
                readout.IsTextSelectionEnabled = true;
                grid.Children.Add(readout);
                Grid.SetColumn(readout, 1);
                details.Children.Add(grid);
            }
        }
        return ExtensionCard(stack);

        void TrackFocus(Control control, string id)
        {
            AutomationProperties.SetAutomationId(control, id);
            if (focused == id)
                control.Loaded += (_, _) => { if (!token.IsCancellationRequested) control.Focus(FocusState.Programmatic); };
        }
    }

    private async Task LoadIconAsync(Border target, string slot, string hash, CancellationToken token)
    {
        try
        {
            var data = await extensions.IconAsync(slot, hash, token).WaitAsync(token);
            if (data == null || token.IsCancellationRequested) return;
            using var stream = new InMemoryRandomAccessStream();
            using var writer = new DataWriter(stream);
            writer.WriteBytes(data);
            await writer.StoreAsync().AsTask(token);
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream).AsTask(token);
            if (!token.IsCancellationRequested) target.Child = new Image { Source = bitmap };
        }
        catch (Exception) { /* Keep the standard glyph if an icon cannot be decoded. */ }
    }
}
