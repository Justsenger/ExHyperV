using ExHyperV.App.Backend;

using ExHyperV.Models;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shared.Feedback;
using ExHyperV.App.UI.Shared;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml;
using Microsoft.UI;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.Host;

internal sealed partial class HostSettingsView : UserControl
{
    private const string DefaultMacMin = "00-15-5D-01-00-00";
    private const string DefaultMacMax = "00-15-5D-01-FF-FF";

    private sealed record SubSectionItem(string Key, string Title, string Glyph, double Rotation = 0);

    private readonly SubSectionItem[] sections =
    [
        new("general", L10n.Get("Host_Set_Sub_General"), "\uE713"),
        new("scheduler", L10n.Get("Host_Set_Sub_Scheduler"), "\uF58E", Rotation: 90),
        new("compat", L10n.Get("Host_Set_Sub_Advanced"), "\uEC7A")
    ];

    private readonly Grid rootGrid = new() { Margin = new Thickness(16, 0, 16, 16), ColumnSpacing = 12 };
    private readonly ListView subNav = new() { SelectionMode = ListViewSelectionMode.Single };
    private readonly ScrollViewer rightScroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private readonly ContentControl sectionHost = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly ProgressBar busyBar = new()
    {
        Height = 2,
        VerticalAlignment = VerticalAlignment.Top,
        IsIndeterminate = false,
        Visibility = Visibility.Collapsed,
        IsHitTestVisible = false
    };

    private string activeSub = "general";
    private HostInventorySnapshot? currentInventory;
    private HostPage? feedbackHost;
    private bool updating;
    private bool busy;
    private bool? schedulerStacked;

    public event Func<Task>? InventoryRefreshRequested;

    public HostSettingsView()
    {
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(144) });
        rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        subNav.Resources["ListViewItemCornerRadius"] = new CornerRadius(4);
        subNav.ItemContainerTransitions.Clear();
        foreach (var item in sections)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (item.Rotation != 0)
            {
                var iconHost = new Grid { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
                iconHost.Children.Add(new FontIcon
                {
                    Glyph = item.Glyph,
                    FontSize = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5),
                    RenderTransform = new RotateTransform { Angle = item.Rotation }
                });
                row.Children.Add(iconHost);
            }
            else
            {
                row.Children.Add(new FontIcon
                {
                    Glyph = item.Glyph,
                    FontSize = 16,
                    Width = 18,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }
            row.Children.Add(new TextBlock { Text = item.Title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            subNav.Items.Add(new ListViewItem
            {
                Content = row,
                Tag = item.Key,
                MinHeight = 44,
                Margin = new Thickness(0, 1, 0, 1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(14, 6, 8, 6)
            });
        }

        subNav.SelectedIndex = 0;
        subNav.SelectionChanged += (_, _) =>
        {
            if (updating || subNav.SelectedItem is not ListViewItem { Tag: string key }) return;
            activeSub = key;
            RenderSection();
        };

        // Keep the default path and the other editors aligned when a scrollbar appears.
        sectionHost.Margin = new Thickness(0, 0, 16, 0);
        rightScroll.Content = sectionHost;

        var rightPane = new Grid();
        rightPane.Children.Add(rightScroll);
        rightPane.Children.Add(busyBar);

        Grid.SetColumn(subNav, 0);
        Grid.SetColumn(rightPane, 1);
        rootGrid.Children.Add(subNav);
        rootGrid.Children.Add(rightPane);

        Content = rootGrid;
        Loaded += (_, _) =>
        {
            if (!busy && currentInventory != null)
                RenderSection();
        };
        ActualThemeChanged += (_, _) =>
        {
            ApplyThemeBrushes();
            RenderSection();
        };
        sectionHost.SizeChanged += (_, _) =>
        {
            if (activeSub != "scheduler" || busy) return;
            bool stacked = sectionHost.ActualWidth > 0 && sectionHost.ActualWidth < 740;
            if (schedulerStacked == stacked) return;
            RenderSection();
        };
        ApplyThemeBrushes();
    }

    internal void BindFeedbackHost(HostPage host) => feedbackHost = host;

    public void SelectSection(string subKey)
    {
        if (!sections.Any(s => s.Key == subKey)) return;
        activeSub = subKey;
        updating = true;
        try
        {
            for (int i = 0; i < subNav.Items.Count; i++)
            {
                if (subNav.Items[i] is ListViewItem item && Equals(item.Tag, subKey))
                {
                    subNav.SelectedIndex = i;
                    break;
                }
            }
        }
        finally { updating = false; }
        RenderSection();
    }

    public void ApplyInventory(HostInventorySnapshot inventory)
    {
        macDirty = false;
        currentInventory = inventory;
        RenderSection();
    }

    internal bool IsBusy => busy;

    internal bool CanAcceptBackgroundRefresh => !busy && !macDirty && !HasFocusedTextInput();

    internal void ApplyBackgroundInventory(HostInventorySnapshot inventory)
    {
        var previous = currentInventory;
        currentInventory = inventory;
        if (!CanAcceptBackgroundRefresh) return;
        if (previous != null && !SettingsSnapshotChanged(previous, inventory)) return;
        double savedOffset = rightScroll.VerticalOffset;
        RenderSection();
        if (savedOffset > 0)
            DispatcherQueue.TryEnqueue(() => rightScroll.ChangeView(null, savedOffset, null, disableAnimation: true));
    }

    private bool macDirty;

    private bool HasFocusedTextInput()
    {
        if (XamlRoot == null) return false;
        if (Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(XamlRoot) is not DependencyObject focused)
            return false;
        bool insideSection = false;
        bool isTextInput = false;
        for (DependencyObject? cur = focused; cur != null; cur = VisualTreeHelper.GetParent(cur))
        {
            if (cur is TextBox or NumberBox or PasswordBox or RichEditBox or AutoSuggestBox or ComboBox)
                isTextInput = true;
            if (ReferenceEquals(cur, sectionHost))
            {
                insideSection = true;
                break;
            }
        }
        return insideSection && isTextInput;
    }

    private static bool SettingsSnapshotChanged(HostInventorySnapshot a, HostInventorySnapshot b)
        => a.ConfiguredScheduler != b.ConfiguredScheduler ||
           a.RunningScheduler != b.RunningScheduler ||
           a.NumaSpanningEnabled != b.NumaSpanningEnabled ||
           a.VolumeAutoMountEnabled != b.VolumeAutoMountEnabled ||
           a.GpuRestrictionsRelaxed != b.GpuRestrictionsRelaxed ||
           a.NativeNvmeSupported != b.NativeNvmeSupported ||
           a.NativeNvmeEnabled != b.NativeNvmeEnabled ||
           a.OpenHclFromFileEnabled != b.OpenHclFromFileEnabled ||
           a.IsServerSystem != b.IsServerSystem ||
           a.IsGenuineServerSystem != b.IsGenuineServerSystem ||
           a.ServerSwitchApplicable != b.ServerSwitchApplicable ||
           !string.Equals(a.EditionId, b.EditionId, StringComparison.Ordinal) ||
           !string.Equals(a.ProductSwitchReadError, b.ProductSwitchReadError, StringComparison.Ordinal) ||
           !Equals(a.PendingProductSwitch, b.PendingProductSwitch) ||
           !Equals(a.HostSettings, b.HostSettings);

    public void RefreshTheme()
    {
        ApplyThemeBrushes();
        RenderSection();
    }

    private void ApplyThemeBrushes()
    {
        busyBar.Foreground = ThemeHelper.TryResourceBrush(ActualTheme, "VmAccentBrush", Color.FromArgb(255, 0x4C, 0xC2, 0xFF));
    }

    private void RenderSection()
    {
        if (currentInventory == null) return;
        macDirty = false;
        updating = true;
        try
        {
            sectionHost.Content = activeSub switch
            {
                "scheduler" => BuildSchedulerSection(currentInventory),
                "compat" => BuildCompatSection(currentInventory),
                _ => BuildGeneralSection(currentInventory)
            };
        }
        finally
        {
            updating = false;
        }
    }

    private UIElement BuildSchedulerSection(HostInventorySnapshot inv)
    {
        var panel = new SettingsFieldPanel { Spacing = 16 };

        string schedDesc = inv.ConfiguredScheduler != HyperVSchedulerType.Unknown
            && inv.RunningScheduler != HyperVSchedulerType.Unknown
            && inv.ConfiguredScheduler != inv.RunningScheduler
            ? L10n.Format("Host_Set_Sched_PendingMismatch",
                HostUiHelpers.FormatSchedulerLabel(inv.RunningScheduler, true),
                HostUiHelpers.FormatSchedulerLabel(inv.ConfiguredScheduler, true))
            : L10n.Get("Host_Set_Sched_Desc");

        async Task SelectSchedulerAsync(HyperVSchedulerType next)
        {
            if (updating || busy || next == inv.ConfiguredScheduler) return;
            await RunBusyAsync(async () =>
            {
                var res = await AppBackend.Current.Host.SetSchedulerTypeAsync(next);
                if (!res.Success)
                {
                    feedbackHost?.ShowSettingsNotice(CoreMessageResolver.ResolveError(res), InfoBarSeverity.Error);
                }
                else if (next != inv.RunningScheduler)
                {
                    feedbackHost?.ShowSuccessToast(L10n.Get(inv.RunningScheduler == HyperVSchedulerType.Unknown
                        ? "Host_Set_Sched_SavedNotice"
                        : "Host_Set_Sched_ChangedNotice"));
                }
                await RefreshInventoryAsync();
            });
        }

        string title = L10n.Get("Host_Set_Sched_Title");
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, MinHeight = 32 };
        header.Children.Add(new TextBlock { Text = title, FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
        header.Children.Add(new SettingInfoButton(title, schedDesc));
        var scheduler = new StackPanel { Padding = new Thickness(17, 16, 17, 16), Spacing = 12 };
        scheduler.Children.Add(header);
        scheduler.Children.Add(BuildSchedulerGuide(inv.ConfiguredScheduler, SelectSchedulerAsync));
        var schedCard = SettingCard(scheduler);
        SettingsFieldPanel.SetSpan2(schedCard, true);
        panel.Children.Add(schedCard);

        // NUMA Spanning toggle
        var numaSwitch = CreateToggle(inv.NumaSpanningEnabled == true, inv.NumaSpanningEnabled.HasValue && !busy);
        numaSwitch.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = numaSwitch.IsOn;
            await RunBusyAsync(async () =>
            {
                var res = await AppBackend.Current.Host.SetNumaSpanningEnabledAsync(next);
                HandleApiResponse(res);
                await RefreshInventoryAsync();
            });
        };
        var numaCard = SettingCard(Row(L10n.Get("Host_Set_Numa_Title"), L10n.Get("Host_Set_Numa_Desc"), numaSwitch));
        SettingsFieldPanel.SetSpan2(numaCard, true);
        panel.Children.Add(numaCard);

        return panel;
    }

    private static Color SecondCoreColor(Color header)
    {
        int hi = Math.Max(header.R, Math.Max(header.G, header.B));
        int lo = Math.Min(header.R, Math.Min(header.G, header.B));
        if (hi - lo < 32)
        {
            byte gray = (byte)(hi + lo < 255 ? 190 : 90);
            return Color.FromArgb(255, gray, gray, gray);
        }

        // Match #4CC2FF to #5DD9A0 in OKLCH: rotate -74.34°, lift toward white and scale chroma.
        static double Linear(byte v) => v <= 10 ? v / 3294.6 : Math.Pow((v / 255d + 0.055) / 1.055, 2.4);
        static double Cube(double v) => v * v * v;
        static byte Encode(double v) => (byte)Math.Round(255 * (v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055));
        double red = Linear(header.R), green = Linear(header.G), blue = Linear(header.B);
        double l = Math.Cbrt(0.41222147 * red + 0.53633254 * green + 0.05144599 * blue);
        double m = Math.Cbrt(0.21190350 * red + 0.68069955 * green + 0.10739696 * blue);
        double s = Math.Cbrt(0.08830246 * red + 0.28171884 * green + 0.62997870 * blue);
        double lightness = 0.21045426 * l + 0.79361779 * m - 0.00407205 * s;
        double light = lightness + (1 - lightness) * 0.11879613;
        double a = 1.97799850 * l - 2.42859221 * m + 0.45059371 * s;
        double bAxis = 0.02590404 * l + 0.78277177 * m - 0.80867577 * s;
        double x = 0.26986496 * a + 0.96289818 * bAxis;
        double y = 0.26986496 * bAxis - 0.96289818 * a;
        // Reduce chroma if the rotated color is outside sRGB.
        for (double scale = 1.02287986; scale > 0.001; scale *= 0.9)
        {
            double ll = Cube(light + scale * (0.39633778 * x + 0.21580376 * y));
            double mm = Cube(light - scale * (0.10556135 * x + 0.06385417 * y));
            double ss = Cube(light - scale * (0.08948418 * x + 1.29148555 * y));
            double r = 4.07674166 * ll - 3.30771159 * mm + 0.23096993 * ss;
            double g = -1.26843800 * ll + 2.60975740 * mm - 0.34131940 * ss;
            double b = -0.00419609 * ll - 0.70341861 * mm + 1.70761470 * ss;
            if (r is >= 0 and <= 1 && g is >= 0 and <= 1 && b is >= 0 and <= 1)
                return Color.FromArgb(255, Encode(r), Encode(g), Encode(b));
        }
        return header;
    }

    private static void AddSchedulerFlow(Grid row, Color start, Color end, Color foreground)
    {
        if (ThemeHelper.Contrast(end, foreground) < 4.5)
            end = ThemeHelper.Mix(start, foreground.R == 0 ? Colors.White : Colors.Black, 0.3);

        var stops = new GradientStop[4, 3];
        for (int i = 0; i < 4; i++)
        {
            var brush = new LinearGradientBrush { EndPoint = new Windows.Foundation.Point(1, 0) };
            for (int j = 0; j < 3; j++)
            {
                stops[i, j] = new GradientStop { Offset = j / 2d };
                brush.GradientStops.Add(stops[i, j]);
            }
            ((Border)row.Children[i]).Background = brush;
        }

        void Paint(double seconds)
        {
            for (int i = 0; i < 4; i++)
            for (int j = 0; j < 3; j++)
            {
                double phase = (i + j / 2d - seconds) / 6d;
                double triangle = 1 - Math.Abs(2 * (phase - Math.Floor(phase)) - 1);
                stops[i, j].Color = ThemeHelper.Mix(start, end, triangle);
            }
        }

        Paint(0);
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled ||
            new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) return;

        var clip = new RectangleGeometry();
        var canvas = new Canvas { IsHitTestVisible = false, Clip = clip };
        Grid.SetColumnSpan(canvas, 4);
        row.Children.Add(canvas);
        var bubbles = new EnergyBubbleField();
        bubbles.Attach(canvas, columns: 4);
        bubbles.SetVisible(true);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        var clock = new System.Diagnostics.Stopwatch();
        double elapsed = 0;
        timer.Tick += (_, _) =>
        {
            double dt = Math.Min(clock.Elapsed.TotalSeconds, 0.1);
            clock.Restart();
            elapsed = (elapsed + dt) % 6;
            Paint(elapsed);
            bubbles.Advance(dt, canvas.ActualWidth, canvas.ActualHeight);
        };
        canvas.SizeChanged += (_, e) =>
            clip.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        row.EffectiveViewportChanged += (_, e) =>
        {
            if (e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0 && !timer.IsEnabled)
            {
                clock.Restart();
                timer.Start();
            }
            else if (e.EffectiveViewport.Width <= 0 || e.EffectiveViewport.Height <= 0)
                timer.Stop();
        };
        row.Unloaded += (_, _) => timer.Stop();
    }

    private UIElement BuildSchedulerGuide(HyperVSchedulerType active, Func<HyperVSchedulerType, Task> selectAsync)
    {
        bool light = ActualTheme == ElementTheme.Light;
        Color accent = ThemeHelper.ThemeColor(ActualTheme, "VmAccentBrush", Color.FromArgb(255, 0x4C, 0xC2, 0xFF));
        Color cardBg = ThemeHelper.ThemeColor(ActualTheme, "LayerFillColorDefaultBrush",
            light ? Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x28, 0x00, 0x00, 0x00));
        Color borderDefault = ThemeHelper.ThemeColor(ActualTheme, "CardStrokeColorDefaultBrush",
            Color.FromArgb(0x22, 0x80, 0x80, 0x80));
        Color primary = ThemeHelper.ThemeColor(ActualTheme, "TextFillColorPrimaryBrush",
            light ? Color.FromArgb(0xE4, 0, 0, 0) : Colors.White);
        Color secondary = ThemeHelper.ThemeColor(ActualTheme, "TextFillColorSecondaryBrush",
            light ? Color.FromArgb(0x9E, 0, 0, 0) : Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));
        Color headerBg = ThemeHelper.ThemeColor(ActualTheme, "VmHeaderCheckedBrush", accent);
        Color headerFg = ThemeHelper.ThemeColor(ActualTheme, "VmHeaderForegroundBrush", Colors.White);

        Color secondBg = SecondCoreColor(headerBg);
        Color secondFg = ThemeHelper.ContrastingForeground(secondBg);

        var guides = new (HyperVSchedulerType Mode, string Title, bool Auto, string Body)[]
        {
            (HyperVSchedulerType.Classic, L10n.Get("Host_Sched_ClassicFull"), false, L10n.Get("Host_Set_Sched_ClassicBody")),
            (HyperVSchedulerType.Core, L10n.Get("Host_Sched_CoreFull"), false, L10n.Get("Host_Set_Sched_CoreBody")),
            (HyperVSchedulerType.Root, L10n.Get("Host_Sched_RootFull"), true, L10n.Get("Host_Set_Sched_RootBody"))
        };

        bool stacked = sectionHost.ActualWidth > 0 && sectionHost.ActualWidth < 740;
        schedulerStacked = stacked;
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        if (stacked)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < 3; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }
        else
        {
            for (int c = 0; c < 3; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        }

        for (int idx = 0; idx < guides.Length; idx++)
        {
            var g = guides[idx];
            bool isActive = g.Mode == active;

            var tileRow = new Grid { ColumnSpacing = 6 };
            for (int t = 0; t < 4; t++)
                tileRow.ColumnDefinitions.Add(new ColumnDefinition());

            for (int core = 0; core < 4; core++)
            {
                bool secondCore = g.Mode == HyperVSchedulerType.Core && core >= 2;
                Color tileBg = secondCore ? secondBg : headerBg;
                var tile = new Border
                {
                    Height = 46,
                    CornerRadius = new CornerRadius(4),
                    Background = new SolidColorBrush(tileBg)
                };
                Grid.SetColumn(tile, core);
                tileRow.Children.Add(tile);
            }

            if (g.Auto) AddSchedulerFlow(tileRow, headerBg, secondBg, headerFg);
            for (int core = 0; core < 4; core++)
            {
                var number = new TextBlock
                {
                    Text = core.ToString(),
                    FontSize = 14,
                    FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = new SolidColorBrush(g.Mode == HyperVSchedulerType.Core && core >= 2 ? secondFg : headerFg)
                };
                Grid.SetColumn(number, core);
                tileRow.Children.Add(number);
            }

            var itemStack = new StackPanel { Spacing = 8 };
            itemStack.Children.Add(new TextBlock
            {
                Text = g.Title,
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(primary)
            });
            itemStack.Children.Add(tileRow);
            itemStack.Children.Add(new TextBlock
            {
                Text = g.Body,
                FontSize = 12.5,
                LineHeight = 20,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(secondary)
            });

            var itemCard = new Button
            {
                Style = (Style)Application.Current.Resources["VmSelectorButtonStyle"],
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Top,
                UseSystemFocusVisuals = true,
                MinHeight = 186,
                CornerRadius = new CornerRadius(6),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 12, 14, 12),
                Background = new SolidColorBrush(isActive ? Color.FromArgb(20, accent.R, accent.G, accent.B) : cardBg),
                BorderBrush = new SolidColorBrush(isActive ? accent : borderDefault),
                Content = itemStack
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(itemCard, g.Title);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(itemCard, g.Body);
            if (isActive)
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(itemCard, L10n.Get("Settings_Selected"));
            itemCard.Click += async (_, _) => await selectAsync(g.Mode);
            itemCard.KeyDown += (_, e) =>
            {
                int step = e.Key switch
                {
                    Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Up => -1,
                    Windows.System.VirtualKey.Right or Windows.System.VirtualKey.Down => 1,
                    _ => 0
                };
                if (step == 0) return;
                int count = grid.Children.Count;
                int target = (grid.Children.IndexOf(itemCard) + step + count) % count;
                ((Button)grid.Children[target]).Focus(FocusState.Keyboard);
                e.Handled = true;
            };
            Grid.SetRow(itemCard, stacked ? idx : 0);
            Grid.SetColumn(itemCard, stacked ? 0 : idx);
            grid.Children.Add(itemCard);
        }

        return grid;
    }

    private UIElement BuildGeneralSection(HostInventorySnapshot inv)
    {
        var panel = new SettingsFieldPanel { Spacing = 16 };

        // 1. Default VM path (unified default location)
        panel.Children.Add(CreatePathCard(
            L10n.Get("Host_Set_PathVm_Title"),
            L10n.Get("Host_Set_PathVm_Desc"),
            VmStorageDefaults.Resolve(inv.HostSettings?.DefaultVirtualMachinePath, inv.HostSettings?.DefaultVirtualHardDiskPath),
            async path =>
            {
                var vmRes = await AppBackend.Current.Host.SetDefaultVirtualMachinePathAsync(path);
                if (!vmRes.Success) return vmRes;
                var vhdRes = await AppBackend.Current.Host.SetDefaultVirtualHardDiskPathAsync(path);
                if (vhdRes.Success) return vhdRes;
                var vhdPresented = CoreMessageResolver.PresentError(vhdRes);
                string partialSummary = L10n.Format("Host_Set_PathPartialFailed", vhdPresented.Summary);
                string partialMessage = string.Equals(vhdPresented.Detail, vhdPresented.Summary, StringComparison.Ordinal)
                    ? partialSummary
                    : $"{partialSummary}\n{vhdPresented.Detail}";
                return BackendResult.Fail(partialMessage, kind: BackendErrorKind.OperationFailed);
            }));

        // 2. Enhanced Session Mode (Host-side Hyper-V WMI setting)
        var enhSwitch = CreateToggle(inv.HostSettings?.EnhancedSessionModeEnabled == true, inv.HostSettings != null && !busy);
        enhSwitch.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = enhSwitch.IsOn;
            await RunBusyAsync(async () =>
            {
                try
                {
                    var res = await AppBackend.Current.Console.SetEnhancedSessionModeEnabledAsync(next);
                    HandleApiResponse(res);
                }
                finally
                {
                    await RefreshInventoryAsync();
                }
            });
        };
        var enhCard = SettingCard(Row(L10n.Get("Host_Set_EnhancedSession_Title"), string.Empty, enhSwitch));
        SettingsFieldPanel.SetSpan2(enhCard, true);
        panel.Children.Add(enhCard);

        // 3. Auto-Mount new disks
        var autoMount = CreateToggle(inv.VolumeAutoMountEnabled == true, inv.VolumeAutoMountEnabled.HasValue && !busy);
        autoMount.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = autoMount.IsOn;
            await RunBusyAsync(async () =>
            {
                try
                {
                    var res = await AppBackend.Current.Host.SetVolumeAutoMountEnabledAsync(next);
                    HandleApiResponse(res);
                }
                finally
                {
                    await RefreshInventoryAsync();
                }
            });
        };
        var autoMountCard = SettingCard(Row(L10n.Get("Host_Set_AutoMount_Title"), L10n.Get("Host_Set_AutoMount_Desc"), autoMount));
        SettingsFieldPanel.SetSpan2(autoMountCard, true);
        panel.Children.Add(autoMountCard);

        // 4. Global Dynamic MAC Address Pool
        panel.Children.Add(BuildMacCard(inv));
        return panel;
    }

    private Border CreatePathCard(string title, string desc, string currentPath, Func<string, Task<BackendResult>> setter)
    {
        var box = new TextBox
        {
            Text = currentPath,
            IsReadOnly = true,
            Width = 298,
            MinHeight = 36,
            FontSize = 14,
            VerticalContentAlignment = VerticalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var btn = SettingsActionButton.CreateRect(L10n.Get("Host_Set_Browse"));
        btn.IsEnabled = !busy;
        btn.Click += async (_, _) =>
        {
            if (busy) return;
            await RunBusyAsync(async () =>
            {
                string? folder = await StoragePickers.FolderAsync();
                if (string.IsNullOrWhiteSpace(folder) || !IsLoaded) return;
                try
                {
                    var res = await setter(folder);
                    HandleApiResponse(res);
                }
                finally
                {
                    await RefreshInventoryAsync();
                }
            });
        };

        var editor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        editor.Children.Add(box);
        editor.Children.Add(btn);
        var card = SettingCard(Row(title, desc, editor));
        SettingsFieldPanel.SetSpan2(card, true);
        return card;
    }

    private Border BuildMacCard(HostInventorySnapshot inv)
    {
        string savedMin = HostUiHelpers.FormatMacWithDashes(inv.HostSettings?.MinimumMacAddress);
        string savedMax = HostUiHelpers.FormatMacWithDashes(inv.HostSettings?.MaximumMacAddress);

        var minBox = new TextBox { Text = savedMin, Width = 176, MinHeight = 36, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 17, PlaceholderText = DefaultMacMin };
        var arrow = new TextBlock { Text = "→", FontSize = 14, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.6 };
        var maxBox = new TextBox { Text = savedMax, Width = 176, MinHeight = 36, FontSize = 14, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 17, PlaceholderText = DefaultMacMax };
        var resetBtn = SettingsActionButton.CreateRect(L10n.Get("Host_Set_Mac_Reset"));
        var saveBtn = SettingsActionButton.CreateRect(L10n.Get("Host_Set_Mac_Save"), primary: true);

        void SyncButtons()
        {
            string curMin = HostUiHelpers.FormatMacWithDashes(minBox.Text);
            string curMax = HostUiHelpers.FormatMacWithDashes(maxBox.Text);
            bool dirty = !string.Equals(curMin, savedMin, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(curMax, savedMax, StringComparison.OrdinalIgnoreCase);
            macDirty = dirty;
            bool isDefault = string.Equals(curMin, DefaultMacMin, StringComparison.OrdinalIgnoreCase)
                && string.Equals(curMax, DefaultMacMax, StringComparison.OrdinalIgnoreCase)
                && string.Equals(savedMin, DefaultMacMin, StringComparison.OrdinalIgnoreCase)
                && string.Equals(savedMax, DefaultMacMax, StringComparison.OrdinalIgnoreCase);

            saveBtn.IsEnabled = dirty && !busy;
            resetBtn.IsEnabled = !isDefault && !busy;
        }

        minBox.TextChanged += (_, _) => SyncButtons();
        maxBox.TextChanged += (_, _) => SyncButtons();
        resetBtn.Click += async (_, _) =>
        {
            if (busy) return;
            await RunBusyAsync(async () =>
            {
                var res = await AppBackend.Current.Host.SetDynamicMacAddressRangeAsync(DefaultMacMin, DefaultMacMax);
                HandleApiResponse(res);
                await RefreshInventoryAsync();
            });
        };
        saveBtn.Click += async (_, _) =>
        {
            if (busy) return;
            bool succeeded = false;
            saveBtn.IsEnabled = false;
            resetBtn.IsEnabled = false;
            await RunBusyAsync(async () =>
            {
                var res = await AppBackend.Current.Host.SetDynamicMacAddressRangeAsync(minBox.Text, maxBox.Text);
                HandleApiResponse(res);
                succeeded = res.Success;
                if (res.Success) await RefreshInventoryAsync();
            }, rerenderOnFinish: false);
            if (succeeded)
            {
                if (IsLoaded) RenderSection();
            }
            else
            {
                SyncButtons();
            }
        };

        SyncButtons();

        var editor = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        editor.Children.Add(minBox);
        editor.Children.Add(arrow);
        editor.Children.Add(maxBox);
        editor.Children.Add(resetBtn);
        editor.Children.Add(saveBtn);

        var card = SettingCard(Row(L10n.Get("Host_Set_Mac_Title"), L10n.Get("Host_Set_Mac_Desc"), editor));
        SettingsFieldPanel.SetSpan2(card, true);
        return card;
    }

    private UIElement BuildCompatSection(HostInventorySnapshot inv)
    {
        var panel = new SettingsFieldPanel { Spacing = 16 };

        var gpuSwitch = CreateToggle(inv.GpuRestrictionsRelaxed == true, inv.GpuRestrictionsRelaxed.HasValue && !busy);
        gpuSwitch.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = gpuSwitch.IsOn;
            await RunBusyAsync(async () =>
            {
                var res = await Task.Run(() => AppBackend.Current.Host.SetAssignmentRestrictionsRelaxed(next));
                HandleApiResponse(res);
                await RefreshInventoryAsync();
            });
        };
        var gpuCard = SettingCard(Row(L10n.Get("Host_Set_GpuUnlock_Title"), L10n.Get("Host_Set_GpuUnlock_Desc"), gpuSwitch));
        SettingsFieldPanel.SetSpan2(gpuCard, true);
        panel.Children.Add(gpuCard);

        bool nvmeSupported = inv.NativeNvmeSupported;
        var nvmeSwitch = CreateToggle(inv.NativeNvmeEnabled == true, nvmeSupported && inv.NativeNvmeEnabled.HasValue && !busy);
        string? nvmeDisabledReason = nvmeSupported ? null : L10n.Get("Host_Set_NativeNvme_Unsupported");
        nvmeSwitch.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = nvmeSwitch.IsOn;
            await RunBusyAsync(async () =>
            {
                var res = await Task.Run(() => AppBackend.Current.Host.SetNativeNvmeEnabled(next));
                HandleApiResponse(res, restartNoticeKey: "Host_Set_NativeNvme_Restart");
                await RefreshInventoryAsync();
            });
        };
        var nvmeCard = SettingCard(Row(L10n.Get("Host_Set_NativeNvme_Title"), L10n.Get("Host_Set_NativeNvme_Desc"), nvmeSwitch, disabledReason: nvmeDisabledReason));
        SettingsFieldPanel.SetSpan2(nvmeCard, true);
        panel.Children.Add(nvmeCard);

        var openHclSwitch = CreateToggle(inv.OpenHclFromFileEnabled == true, inv.OpenHclFromFileEnabled.HasValue && !busy);
        openHclSwitch.Toggled += async (_, _) =>
        {
            if (updating || busy) return;
            bool next = openHclSwitch.IsOn;
            await RunBusyAsync(async () =>
            {
                var (ok, err) = await Task.Run(() => AppBackend.Current.Host.SetFirmwareLoadFromFileEnabled(next));
                if (ok) feedbackHost?.ShowSuccessToast();
                else feedbackHost?.ShowSettingsNotice(CoreMessageResolver.ResolveError(BackendResult.Fail(err)), InfoBarSeverity.Error);
                await RefreshInventoryAsync();
            });
        };
        var openHclCard = SettingCard(Row(L10n.Get("Host_Set_OpenHcl_Title"), L10n.Get("Host_Set_OpenHcl_Desc"), openHclSwitch));
        SettingsFieldPanel.SetSpan2(openHclCard, true);
        panel.Children.Add(openHclCard);

        // ProductType Server/WinNT toggle
        var pending = inv.PendingProductSwitch;
        bool switchApplicable = inv.ServerSwitchApplicable;
        bool canSwitch = switchApplicable && inv.ProductSwitchReadError == null && AppBackend.Current.Host.CanApplySwitch(pending);
        bool effectiveState = inv.IsGenuineServerSystem
            ? true
            : pending is { IsConfirmed: true }
                ? string.Equals(pending.TargetType, "ServerNT", StringComparison.OrdinalIgnoreCase)
                : inv.IsServerSystem;
        string? serverSubNote = null;
        if (inv.IsGenuineServerSystem)
            serverSubNote = L10n.Get("Host_Set_ServerSpoof_GenuineServer");
        else if (!switchApplicable)
            serverSubNote = string.IsNullOrWhiteSpace(inv.EditionId)
                ? L10n.Get("Host_Set_ServerSpoof_UnsupportedUnknown")
                : L10n.Format("Host_Set_ServerSpoof_UnsupportedEdition", inv.EditionId);
        else if (inv.ProductSwitchReadError != null)
            serverSubNote = L10n.Format("Host_Set_ServerSpoof_ReadFailed", inv.ProductSwitchReadError);
        else if (pending != null)
            serverSubNote = L10n.Get("Host_Set_ServerSpoof_PendingNote");
        var serverSwitch = CreateToggle(effectiveState, canSwitch && !busy);

        serverSwitch.Toggled += async (_, _) => await UiEvent.RunAsync(async () =>
        {
            if (updating || busy || XamlRoot == null) return;
            bool toServer = serverSwitch.IsOn;
            var confirm = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = L10n.Get(toServer ? "Host_Set_ServerSpoof_ToServerTitle" : "Host_Set_ServerSpoof_ConfirmTitle"),
                Content = new TextBlock
                {
                    Text = L10n.Get(toServer ? "Host_Set_ServerSpoof_ConfirmToServer" : "Host_Set_ServerSpoof_ConfirmToClient"),
                    TextWrapping = TextWrapping.Wrap
                },
                PrimaryButtonText = L10n.Get(toServer ? "Host_Set_ServerSpoof_ToServerBtn" : "Common_Confirm"),
                PrimaryButtonStyle = (Style)Application.Current.Resources["DangerDialogButtonStyle"],
                CloseButtonText = L10n.Get("Common_Cancel"),
                DefaultButton = ContentDialogButton.None
            };
            if (await confirm.ShowAsync() != ContentDialogResult.Primary)
            {
                updating = true;
                try { serverSwitch.IsOn = !toServer; }
                finally { updating = false; }
                return;
            }

            await RunBusyAsync(async () =>
            {
                var result = await Task.Run(() => AppBackend.Current.Host.ApplySwitch(toServer));
                if (!result.Success)
                {
                    var details = new List<string> { CoreMessageResolver.ResolveError(result.Response) };
                    if (result.ReplacementSubmitted) details.Add(L10n.Get("Host_ProductSubmitted"));
                    if (result.MountedHiveKey != null) details.Add(result.MountedHiveKey);
                    if (result.RecoveryPaths.Count > 0)
                    {
                        details.Add(L10n.Get("Host_ProductRecovery"));
                        details.AddRange(result.RecoveryPaths);
                    }
                    feedbackHost?.ShowSettingsNotice(string.Join(Environment.NewLine, details), InfoBarSeverity.Error);
                }
                else
                {
                    feedbackHost?.ShowSettingsNotice(
                        L10n.Get("Host_Set_ServerSpoof_Restart"),
                        InfoBarSeverity.Informational);
                }
                await RefreshInventoryAsync();
            });
        }, message => feedbackHost?.ShowSettingsNotice(message));

        var serverCard = SettingCard(Row(
            L10n.Get("Host_Set_ServerSpoof_Title"),
            L10n.Get("Host_Set_ServerSpoof_Desc"),
            serverSwitch,
            serverSubNote ?? string.Empty));
        SettingsFieldPanel.SetSpan2(serverCard, true);
        panel.Children.Add(serverCard);

        return panel;
    }

    private static ToggleSwitch CreateToggle(bool isOn, bool isEnabled) => new()
    {
        OnContent = string.Empty,
        OffContent = string.Empty,
        MinWidth = 0,
        VerticalAlignment = VerticalAlignment.Center,
        IsOn = isOn,
        IsEnabled = isEnabled
    };

    private Border SettingCard(UIElement child)
    {
        bool light = ActualTheme == ElementTheme.Light;
        return new Border
        {
            Background = ThemeHelper.TryResourceBrush(ActualTheme, "CardBackgroundFillColorDefaultBrush",
                light ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF)),
            BorderBrush = ThemeHelper.TryResourceBrush(ActualTheme, "CardStrokeColorDefaultBrush",
                Color.FromArgb(0x18, 0x80, 0x80, 0x80)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Child = child
        };
    }

    private Grid Row(string title, string desc, FrameworkElement editor, string subNote = "", string? disabledReason = null, bool isHardUnsupported = true)
    {
        var row = new Grid { Margin = new Thickness(17, 14, 17, 14), MinHeight = 36, ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelGrid = new Grid { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 4 };
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        labelGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        labelGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        labelGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var titleTb = new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        labelGrid.Children.Add(titleTb);
        if (!string.IsNullOrWhiteSpace(desc) || !string.IsNullOrWhiteSpace(disabledReason))
        {
            var infoBtn = new SettingInfoButton(title, desc);
            infoBtn.SetDescription(desc, disabledReason, isHardUnsupported);
            Grid.SetColumn(infoBtn, 1);
            labelGrid.Children.Add(infoBtn);
        }

        if (!string.IsNullOrWhiteSpace(subNote))
        {
            var noteTb = new TextBlock
            {
                Text = subNote,
                FontSize = 12,
                Foreground = ThemeHelper.TryResourceBrush(ActualTheme, "SystemFillColorCautionBrush", Color.FromArgb(255, 0xFC, 0xE1, 0x00)),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 0)
            };
            Grid.SetRow(noteTb, 1);
            Grid.SetColumnSpan(noteTb, 2);
            labelGrid.Children.Add(noteTb);
        }

        if (editor is Control ctrl && !ctrl.IsEnabled) labelGrid.Opacity = 0.55;

        Grid.SetColumn(editor, 1);
        editor.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(labelGrid);
        row.Children.Add(editor);
        return row;
    }

    private void HandleApiResponse(BackendResult res, string? restartNoticeKey = null)
    {
        if (!res.Success)
        {
            var presented = CoreMessageResolver.PresentError(res);
            feedbackHost?.ShowSettingsNotice(presented.Summary, InfoBarSeverity.Error, presented.Detail);
        }
        else if (!string.IsNullOrWhiteSpace(restartNoticeKey))
        {
            feedbackHost?.ShowSettingsNotice(L10n.Get(restartNoticeKey), InfoBarSeverity.Informational);
        }
        else if (res.RequiresRestart)
        {
            feedbackHost?.ShowSuccessToast();
        }
        else
        {
            feedbackHost?.ShowSuccessToast();
        }
    }

    private async Task RefreshInventoryAsync()
    {
        if (InventoryRefreshRequested != null)
            await InventoryRefreshRequested();
    }

    private async Task RunBusyAsync(Func<Task> action, bool rerenderOnFinish = true)
    {
        if (busy || feedbackHost == null) return;
        await feedbackHost.RunHostOperationAsync(async () =>
        {
            feedbackHost.ClearSettingsNotice();
            SetBusy(true);
            try { await action(); }
            finally
            {
                SetBusy(false);
                if (rerenderOnFinish && IsLoaded) RenderSection();
            }
        });
    }

    private void SetBusy(bool value)
    {
        busy = value;
        sectionHost.IsEnabled = !value;
        busyBar.IsIndeterminate = value;
        busyBar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
    }
}
