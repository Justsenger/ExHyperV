#if DEBUG
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Pages.VirtualMachines;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;
using ExHyperV.App.UI.Shell;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics.Imaging;
#endif

namespace ExHyperV.App.Diagnostics;

#if DEBUG
internal sealed record DebugUiSnapshotOptions(
    string OutputDirectory,
    IReadOnlyList<string> Targets,
    ElementTheme? Theme,
    int Width,
    int Height,
    bool CaptureFlyouts = false,
    string? NoticesManifestPath = null,
    string? MetaOutputPath = null,
    bool SkipManifest = false,
    string? Language = null,
    string? Fixture = null);

internal sealed record DebugSnapshotFixtureVmEntry(
    string Id,
    Guid Guid,
    string Name,
    string? GroupName,
    VmState State,
    string OsType,
    string OsDisplayName,
    string Uptime,
    int Generation,
    string ConfigurationVersion);

internal sealed record DebugSnapshotFixtureContext(
    string PresetId,
    string? SourcePath,
    string PrimaryVmSlug,
    Guid PrimaryVmId,
    string Name,
    string OsDisplayName,
    VmState State,
    string Uptime,
    int Generation,
    string ConfigurationVersion,
    int ProcessorCount,
    long MemoryStartupMiB,
    long MemoryAssignedMiB,
    int MemoryUsedPercent,
    bool MemoryDynamicEnabled,
    bool HibernationEnabled,
    bool TurnOffOnGuestRestart,
    bool BatteryEnabled,
    bool ConsoleBasicEnabled,
    bool ConsoleLockOnDisconnect,
    int ConsoleResolutionType,
    int ConsoleResolutionWidth,
    int ConsoleResolutionHeight,
    bool ConsoleResolutionAvailable,
    bool EnhancedClipboard,
    bool BootPciExpress,
    bool FullScsiEnabled,
    bool NumLockEnabled,
    bool SecurityAvailable,
    bool SecuritySecureBootEnabled,
    string SecuritySecureBootTemplateId,
    bool SecurityEncryptEnabled,
    bool SecurityShielded,
    VmWorkspaceConditionsSnapshot Conditions,
    IReadOnlyList<DebugSnapshotFixtureVmEntry> Vms);

internal static partial class DebugUiSnapshot
{
    internal static DebugSnapshotFixtureContext? ActiveFixture { get; private set; }
    private static readonly string[] WizardTargets =
    [
        "wizard-step1",
        "wizard-step2",
        "wizard-step2-more",
        "wizard-step3-creating",
        "wizard-step3-ready",
        "wizard-step4-config",
        "wizard-step4-installing",
        "wizard-step4-installing-icon",
        "wizard-step4-complete",
        "wizard-step4-error"
    ];

    private static readonly string[] NetworkTargets =
    [
        "host-env",
        "host-cpu-shared",
        "host-mem",
        "host-gpu",
        "host-npu",
        "host-storage",
        "host-network",
        "host-network-edit",
        "host-network-focused",
        "host-settings",
        "host-settings-scheduler",
        "host-settings-compat",
        "host-settings-spoof-confirm",
        "host-settings-spoof-client-confirm"
    ];

    internal static bool IsNetworkTarget(string target) => NetworkTargets.Contains(target, StringComparer.OrdinalIgnoreCase);

    private static readonly string[] PageTargets =
    [
        "virtual-machines",
        "dashboard-preview",
        "host",
        "settings"
    ];

    internal static readonly string[] TopologyTargets =
    [
        // 0. Shell Chrome
        "shell-nav-expanded",
        "shell-notice-error",
        "shell-close-failed",

        // 1. Virtual Machines: List & Overview States
        "vm-empty",
        "vm-search-empty",
        "virtual-machines",
        "vm-list-create-group",
        "vm-list-delete-confirm",
        "vm-list-purge-confirm",
        "vm-memory",
        "vm-memory-fixed",
        "vm-overview-disk",
        "vm-overview-net",
        "vm-overview-gpu",
        "vm-standby",
        "dashboard-preview",
        "vm-os-picker",
        "vm-power-menu",
        "vm-power-force-confirm",
        "vm-power-repair-gpu",
        "vm-banner-error",
        "vm-notice-details",
        "vm-toast-success",

        // 2. Add & Unattended Install Wizard (10 stages)
        "wizard-step1",
        "wizard-step2",
        "wizard-step2-more",
        "wizard-step3-creating",
        "wizard-step3-ready",
        "wizard-step4-config",
        "wizard-step4-installing",
        "wizard-step4-installing-icon",
        "wizard-step4-complete",
        "wizard-step4-error",

        // 3. VM Processor Settings (9 sections + Info Flyout)
        "vm-proc-compute",
        "vm-proc-affinity",
        "vm-proc-isa",
        "vm-proc-topology",
        "vm-proc-interrupt",
        "vm-proc-perfmon",
        "vm-proc-freq",
        "vm-proc-addressing",
        "vm-proc-security",
        "vm-info-flyout",

        // 4. VM Memory Settings (6 sections)
        "vm-mem-compute",
        "vm-mem-mmio",
        "vm-mem-pages",
        "vm-mem-mapping",
        "vm-mem-security",
        "vm-mem-ext",

        // 5. VM Devices: GPU (8 stages)
        "vm-dev-gpu",
        "vm-gpu-select",
        "vm-gpu-redeploy",
        "vm-gpu-update",
        "vm-gpu-empty",
        "vm-npu-empty",
        "vm-gpu-poweroff",
        "vm-gpu-partition-bitlocker",
        "vm-gpu-bundle-online",
        "vm-gpu-bundle-local",
        "vm-gpu-linux-done",
        "vm-gpu-full-fallback",
        "vm-gpu-failed",

        // 6. VM Devices: Storage (11 stages)
        "vm-dev-storage",
        "vm-storage-expanded",
        "vm-storage-add-disk",
        "vm-storage-add-new",
        "vm-storage-add-diff",
        "vm-storage-add-dvd",
        "vm-storage-physical",
        "vm-storage-detail-vhdx",
        "vm-storage-detail-diff",
        "vm-storage-task",
        "vm-storage-remove-confirm",

        // 7. VM Devices: Network (6 stages)
        "vm-dev-network",
        "vm-net-expanded",
        "vm-net-add",
        "vm-net-policy-conn",
        "vm-net-policy-vlan",
        "vm-net-policy-sec",

        // 8. VM Devices: Serial, vTPM, PCIe, Camera & USB (11 stages)
        "vm-dev-serial",
        "vm-serial-edit",
        "vm-dev-vtpm",
        "vm-vtpm-keys",
        "vm-vtpm-pfx-dialog",
        "vm-vtpm-guardian-dialog",
        "vm-vtpm-policy",
        "vm-dev-pcie",
        "vm-pcie-picker",
        "vm-pcie-poweroff",
        "vm-pcie-workflow",
        "vm-pcie-permanent-confirm",
        "vm-dev-camera",
        "vm-dev-usb",
        "vm-usb-picker",

        // 9. VM Checkpoints DAG (6 stages)
        "vm-tab-checkpoints",
        "vm-checkpoints-menu",
        "vm-checkpoints-disabled",
        "vm-checkpoints-fullscreen",
        "vm-checkpoints-delete-confirm",
        "vm-checkpoints-recheck-confirm",

        // 10. VM Advanced Settings (8 stages)
        "vm-adv-power",
        "vm-adv-security",
        "vm-adv-boot",
        "vm-adv-console",
        "vm-adv-console-basic",
        "vm-adv-console-enhanced",
        "vm-adv-console-extreme",
        "vm-adv-compat",

        // 11. Host Inventory, Topology & Settings (11 stages)
        "host-env",
        "host-cpu-shared",
        "host-mem",
        "host-gpu",
        "host-npu",
        "host-storage",
        "host-network",
        "host-network-focused",
        "host-network-edit",
        "host-settings",
        "host-settings-scheduler",
        "host-settings-compat",
        "host-settings-spoof-confirm",
        "host-settings-spoof-client-confirm",

        // 12. Application Settings (7 stages)
        "settings",
        "settings-color-picker",
        "settings-system",
        "settings-ext",
        "settings-ext-single",
        "settings-ext-installed",
        "settings-ext-mixed",
        "settings-ext-open",
        "settings-ext-empty",
        "settings-ext-error",
        "settings-logs",
        "settings-logs-confirm",
        "settings-about",

        // 13. Standalone Console Window
        "console-apps",
        "console-apps-opening",
        "console-apps-shortcut-menu",
        "console-apps-switching",
        "console-apps-filtered",
        "console-apps-empty",
        "console-connected",
        "console-connecting",
        "console-stopped",
        "console-session-menu",
        "console-fps-notice",
        "console-power-confirm"
    ];

    internal static bool TryParse(string[] args, out DebugUiSnapshotOptions options)
    {
        string? outputDir = null;
        bool requested = false;
        string targetSpec = "wizard";
        ElementTheme? theme = null;
        int width = 1140;
        int height = 800;
        bool captureFlyouts = false;
        string? noticesPath = null;
        string? metaOutPath = null;
        bool skipManifest = false;
        string? language = null;
        string? fixture = null;

        foreach (string arg in args.Skip(1))
        {
            if (string.Equals(arg, "--ui-snapshot", StringComparison.OrdinalIgnoreCase))
            {
                requested = true;
            }
            else if (arg.StartsWith("--ui-snapshot=", StringComparison.OrdinalIgnoreCase))
            {
                requested = true;
                outputDir = arg["--ui-snapshot=".Length..].Trim('"');
            }
            else if (arg.StartsWith("--snapshot-target=", StringComparison.OrdinalIgnoreCase))
            {
                targetSpec = arg["--snapshot-target=".Length..].Trim('"');
            }
            else if (arg.StartsWith("--snapshot-theme=", StringComparison.OrdinalIgnoreCase))
            {
                string value = arg["--snapshot-theme=".Length..].Trim();
                theme = value.ToLowerInvariant() switch
                {
                    "dark" => ElementTheme.Dark,
                    "light" => ElementTheme.Light,
                    _ => null
                };
            }
            else if (arg.StartsWith("--snapshot-width=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--snapshot-width=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) &&
                     w >= 640)
            {
                width = w;
            }
            else if (arg.StartsWith("--snapshot-height=", StringComparison.OrdinalIgnoreCase) &&
                     int.TryParse(arg["--snapshot-height=".Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out int h) &&
                     h >= 480)
            {
                height = h;
            }
            else if (string.Equals(arg, "--snapshot-flyouts", StringComparison.OrdinalIgnoreCase))
            {
                captureFlyouts = true;
            }
            else if (arg.StartsWith("--snapshot-notices=", StringComparison.OrdinalIgnoreCase))
            {
                noticesPath = arg["--snapshot-notices=".Length..].Trim('"');
            }
            else if (arg.StartsWith("--snapshot-meta-out=", StringComparison.OrdinalIgnoreCase))
            {
                metaOutPath = arg["--snapshot-meta-out=".Length..].Trim('"');
            }
            else if (string.Equals(arg, "--snapshot-skip-manifest", StringComparison.OrdinalIgnoreCase))
            {
                skipManifest = true;
            }
            else if (arg.StartsWith("--snapshot-lang=", StringComparison.OrdinalIgnoreCase))
            {
                language = arg["--snapshot-lang=".Length..].Trim();
            }
            else if (arg.StartsWith("--snapshot-fixture=", StringComparison.OrdinalIgnoreCase))
            {
                fixture = arg["--snapshot-fixture=".Length..].Trim().Trim('"');
            }
        }

        if (!requested)
        {
            options = null!;
            return false;
        }

        string resolvedOutput = string.IsNullOrWhiteSpace(outputDir)
            ? ResolveDefaultOutputDirectory()
            : Path.GetFullPath(outputDir);
        IReadOnlyList<string> targets = ExpandTargets(targetSpec);
        options = new DebugUiSnapshotOptions(
            resolvedOutput,
            targets,
            theme,
            width,
            height,
            captureFlyouts,
            string.IsNullOrWhiteSpace(noticesPath) ? null : Path.GetFullPath(noticesPath),
            string.IsNullOrWhiteSpace(metaOutPath) ? null : Path.GetFullPath(metaOutPath),
            skipManifest,
            string.IsNullOrWhiteSpace(language) ? null : language,
            string.IsNullOrWhiteSpace(fixture) ? null : fixture);
        return true;
    }

    internal static async Task RunAsync(MainWindow window, DebugUiSnapshotOptions options)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        var entries = new List<(string Target, string Path, string LayoutPath, int PixelWidth, int PixelHeight, string? NetworkData, DebugSnapshotFrameMetrics Metrics)>();
        var extraShots = new List<DebugCopyReviewShot>();
        var noticesByTarget = LoadNoticeSpecs(options.NoticesManifestPath);
        ConsoleWindow? debugConsoleWindow = null;
        try
        {
            ActiveFixture = string.IsNullOrWhiteSpace(options.Fixture)
                ? null
                : LoadFixtureContext(options.Fixture);

            await window.WaitUntilDebugLoadedAsync().WaitAsync(TimeSpan.FromSeconds(20));
            window.ApplyDebugSnapshotViewport(options.Width, options.Height, options.Theme);
            await WaitForRenderAsync(window.DebugSnapshotRoot);

            foreach (string target in options.Targets)
            {
                CloseOpenPopups(window.DebugSnapshotRoot);
                if (debugConsoleWindow != null)
                    CloseOpenPopups(debugConsoleWindow.DebugSnapshotRoot);
                window.ResetDebugShellChromeForSnapshot();

                L10n.BeginDebugCapture();
                ApiFieldHelp.BeginDebugCapture();

                string? networkData = null;
                FrameworkElement captureRoot = window.DebugSnapshotRoot;

                if (target.StartsWith("console-", StringComparison.OrdinalIgnoreCase))
                {
                    debugConsoleWindow ??= await ConsoleWindow.CreateDebugSnapshotWindowAsync(options.Theme);
                    await debugConsoleWindow.ApplyDebugSnapshotStageAsync(target, options.Theme);
                    captureRoot = debugConsoleWindow.DebugSnapshotRoot;
                }
                else if (target.StartsWith("wizard-", StringComparison.OrdinalIgnoreCase))
                {
                    await window.OpenWizardForSnapshotAsync(target);
                }
                else
                {
                    networkData = await window.NavigateDebugSnapshotPageAsync(target);
                    if (ActiveFixture != null
                        && IsVmFixtureTarget(target)
                        && FindVisualDescendant<VirtualMachinesPage>(window.DebugSnapshotRoot) is { } vmPage)
                    {
                        vmPage.ApplyDebugSnapshotFixtureSidebar(ActiveFixture);
                    }
                    if (FindVisualDescendant<VmDashboardView>(window.DebugSnapshotRoot) is { } dashboard)
                    {
                        if (ActiveFixture != null && IsVmFixtureTarget(target))
                        {
                            bool preserveFeedback = string.Equals(target, "vm-banner-error", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(target, "vm-notice-details", StringComparison.OrdinalIgnoreCase)
                                || string.Equals(target, "vm-toast-success", StringComparison.OrdinalIgnoreCase);
                            await dashboard.ApplyDebugSnapshotFixtureAsync(ActiveFixture, preserveFeedback);
                            networkData = $"fixture:{ActiveFixture.PresetId}";
                        }
                        dashboard.SyncDebugSubNavigationSelection();
                    }
                }

                bool hasOpenPopup = captureRoot.XamlRoot != null &&
                                    VisualTreeHelper.GetOpenPopupsForXamlRoot(captureRoot.XamlRoot).Count > 0;
                bool settleSubNav = target.StartsWith("vm-adv-", StringComparison.OrdinalIgnoreCase)
                    || target.StartsWith("vm-dev-", StringComparison.OrdinalIgnoreCase);
                await WaitForRenderAsync(captureRoot, expanding: hasOpenPopup || settleSubNav);

                var l10nEntries = L10n.EndDebugCapture();
                var fieldHelpEntries = ApiFieldHelp.EndDebugCapture();

                string filePath = Path.Combine(options.OutputDirectory, $"{target}.png");
                string layoutPath = Path.Combine(options.OutputDirectory, $"{target}.layout.json");
                CleanupStaleScrollFrames(options.OutputDirectory, target);
                var size = await CaptureElementAsync(captureRoot, filePath);
                var metrics = DebugUiLayoutDump.Export(captureRoot, target, layoutPath, l10nEntries, fieldHelpEntries);
                entries.Add((target, filePath, layoutPath, size.PixelWidth, size.PixelHeight, networkData, metrics));

                if (!hasOpenPopup)
                    await CaptureScrollFramesAsync(captureRoot, options.OutputDirectory, target);

                if (!hasOpenPopup && options.CaptureFlyouts)
                    await CaptureSettingInfoFlyoutsAsync(captureRoot, options.OutputDirectory, target, extraShots);

                if (noticesByTarget.TryGetValue(target, out var targetNotices) && targetNotices.Count > 0)
                    await CaptureVerifiedNoticesAsync(window, debugConsoleWindow, captureRoot, options.OutputDirectory, target, targetNotices, extraShots);

                CloseOpenPopups(captureRoot);
                window.ClearDebugFeedbackForSnapshot();
                debugConsoleWindow?.ClearDebugFeedbackForSnapshot();
            }

            if (!options.SkipManifest)
            {
                WriteManifest(options, window.DebugSnapshotRoot.ActualTheme, entries);
                WriteL10nCatalog(options.OutputDirectory);
            }
            if (!string.IsNullOrWhiteSpace(options.MetaOutputPath))
                WriteCopyReviewShots(options.MetaOutputPath, extraShots);
            else if (options.CaptureFlyouts || noticesByTarget.Count > 0)
                WriteCopyReviewShots(Path.Combine(options.OutputDirectory, "review-shots.json"), extraShots);
            AppDiagnostics.Write("Diagnostics", "UiSnapshotCompleted", $"count={entries.Count} extra={extraShots.Count} dir={options.OutputDirectory}");
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            AppDiagnostics.Failure("Diagnostics", "UiSnapshotFailed", ex);
            File.WriteAllText(Path.Combine(options.OutputDirectory, "error.txt"), ex.ToString());
        }
        finally
        {
            ActiveFixture = null;
            if (debugConsoleWindow != null)
            {
                try { await debugConsoleWindow.ShutdownDebugSnapshotWindowAsync(); } catch { }
            }
            await window.ShutdownFromDebugSnapshotAsync();
        }
    }

    private static void CleanupStaleScrollFrames(string outputDir, string target)
    {
        try
        {
            foreach (string stale in Directory.GetFiles(outputDir, $"{target}__scroll-*.png"))
                File.Delete(stale);
        }
        catch { }
    }

    private static async Task CaptureScrollFramesAsync(FrameworkElement root, string outputDir, string target)
    {
        ScrollViewer? primary = FindPrimaryVerticalScrollViewer(root);
        if (primary == null) return;

        double scrollable = primary.ScrollableHeight;
        double viewport = primary.ViewportHeight;
        if (scrollable <= 28 || viewport <= 120) return;

        double step = Math.Max(140, viewport * 0.85);
        var offsets = new List<double>();
        for (double y = step; y < scrollable - 24 && offsets.Count < 4; y += step)
            offsets.Add(Math.Round(y));
        offsets.Add(Math.Ceiling(scrollable));

        try
        {
            int frameIndex = 2;
            foreach (double offset in offsets)
            {
                primary.ChangeView(null, offset, null, disableAnimation: true);
                root.UpdateLayout();
                await AwaitNextFrameAsync();
                await AwaitNextFrameAsync();
                string scrollPath = Path.Combine(outputDir, $"{target}__scroll-{frameIndex}.png");
                await CaptureElementAsync(root, scrollPath);
                frameIndex++;
            }
        }
        finally
        {
            primary.ChangeView(null, 0, null, disableAnimation: true);
            root.UpdateLayout();
        }
    }

    private static ScrollViewer? FindPrimaryVerticalScrollViewer(DependencyObject root)
    {
        ScrollViewer? best = null;
        double bestScore = 0;

        void Visit(DependencyObject node)
        {
            if (node is UIElement ui && ui.Visibility != Visibility.Visible)
                return;

            if (node is ScrollViewer sv &&
                sv.ActualWidth >= 420 &&
                sv.ViewportHeight > 120 &&
                sv.ScrollableHeight > 28 &&
                sv.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
            {
                double score = sv.ActualWidth * sv.ViewportHeight;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = sv;
                }
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }

        Visit(root);
        return best;
    }

    private static void CloseOpenPopups(FrameworkElement root)
    {
        if (root.XamlRoot == null) return;
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).ToArray())
        {
            try
            {
                if (popup.Child is ContentDialog cd) cd.Hide();
                popup.IsOpen = false;
            }
            catch
            {
            }
        }
    }

    private static IReadOnlyList<string> ExpandTargets(string spec)
    {
        var result = new List<string>();
        foreach (string raw in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string token = raw.ToLowerInvariant();
            if (token == "wizard")
            {
                result.AddRange(WizardTargets);
            }
            else if (token == "network")
            {
                result.AddRange(NetworkTargets);
            }
            else if (token == "topology")
            {
                result.AddRange(TopologyTargets);
            }
            else if (token == "all")
            {
                result.AddRange(PageTargets);
                result.AddRange(NetworkTargets);
                result.AddRange(WizardTargets);
            }
            else
            {
                result.Add(token);
            }
        }

        if (result.Count == 0) result.AddRange(WizardTargets);
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string ResolveDefaultOutputDirectory()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "ExHyperV.slnx")) ||
                    Directory.Exists(Path.Combine(dir.FullName, ".git")))
                {
                    return Path.Combine(dir.FullName, ".cache", "ui-snapshots");
                }
            }
        }

        return Path.Combine(Directory.GetCurrentDirectory(), ".cache", "ui-snapshots");
    }

    private static async Task WaitForRenderAsync(FrameworkElement element, bool expanding = false)
    {
        element.UpdateLayout();
        await AwaitNextFrameAsync();
        element.UpdateLayout();
        await AwaitNextFrameAsync();
        if (element.XamlRoot != null)
        {
            foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(element.XamlRoot))
            {
                if (popup.Child is FrameworkElement child)
                    child.UpdateLayout();
            }
        }
        await Task.Delay(expanding ? 260 : 80);
    }

    private static async Task AwaitNextFrameAsync()
    {
        var next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnFrame(object? sender, object args) => next.TrySetResult();
        CompositionTarget.Rendering += OnFrame;
        try { await Task.WhenAny(next.Task, Task.Delay(TimeSpan.FromSeconds(1))); }
        finally { CompositionTarget.Rendering -= OnFrame; }
    }

    private static async Task<(int PixelWidth, int PixelHeight)> CaptureElementAsync(FrameworkElement element, string filePath)
    {
        double scale = element.XamlRoot?.RasterizationScale ?? 1.0;
        var bitmap = new RenderTargetBitmap();
        await bitmap.RenderAsync(element);
        int mainW = bitmap.PixelWidth;
        int mainH = bitmap.PixelHeight;
        byte[] raw = (await bitmap.GetPixelsAsync()).ToArray();

        if (element.XamlRoot != null)
        {
            var popups = VisualTreeHelper.GetOpenPopupsForXamlRoot(element.XamlRoot)
                .Where(p => p.Visibility == Visibility.Visible && p.Child is FrameworkElement { ActualWidth: > 1, ActualHeight: > 1 })
                .Reverse()
                .ToArray();

            if (popups.Any(ContainsContentDialog))
            {
                // Apply standard modal smoke dim behind ContentDialog (premultiplied BGRA8).
                for (int i = 0; i + 3 < raw.Length; i += 4)
                {
                    raw[i] = (byte)((raw[i] * 133) >> 8);
                    raw[i + 1] = (byte)((raw[i + 1] * 133) >> 8);
                    raw[i + 2] = (byte)((raw[i + 2] * 133) >> 8);
                }
            }

            foreach (var popup in popups)
            {
                if (popup.Child is not FrameworkElement child) continue;
                var restoredBrushes = ReplaceAcrylicWithOpaqueFallback(child, element.ActualTheme);
                try
                {
                    child.UpdateLayout();
                    if (restoredBrushes.Count > 0)
                    {
                        await AwaitNextFrameAsync();
                        child.UpdateLayout();
                    }

                    FrameworkElement renderTarget = child;
                    var popBitmap = new RenderTargetBitmap();
                    await popBitmap.RenderAsync(renderTarget);
                    int popW = popBitmap.PixelWidth;
                    int popH = popBitmap.PixelHeight;
                    byte[] popPixels = popW > 0 && popH > 0 ? (await popBitmap.GetPixelsAsync()).ToArray() : [];

                    if (!HasVisiblePixels(popPixels) && VisualTreeHelper.GetChildrenCount(child) > 0 &&
                        VisualTreeHelper.GetChild(child, 0) is FrameworkElement innerBorder &&
                        innerBorder.ActualWidth > 1 && innerBorder.ActualHeight > 1)
                    {
                        await Task.Delay(60);
                        await AwaitNextFrameAsync();
                        innerBorder.UpdateLayout();
                        var fallbackBitmap = new RenderTargetBitmap();
                        await fallbackBitmap.RenderAsync(innerBorder);
                        if (fallbackBitmap.PixelWidth > 0 && fallbackBitmap.PixelHeight > 0)
                        {
                            byte[] fbPixels = (await fallbackBitmap.GetPixelsAsync()).ToArray();
                            if (HasVisiblePixels(fbPixels))
                            {
                                popW = fallbackBitmap.PixelWidth;
                                popH = fallbackBitmap.PixelHeight;
                                popPixels = fbPixels;
                                renderTarget = innerBorder;
                            }
                        }
                    }

                    if (popW <= 0 || popH <= 0 || !HasVisiblePixels(popPixels))
                    {
                        AppDiagnostics.Write("Diagnostics", "PopupCaptureEmpty",
                            $"type={child.GetType().Name} size={child.ActualWidth:F0}x{child.ActualHeight:F0} pop={popW}x{popH} off=({popup.HorizontalOffset:F1},{popup.VerticalOffset:F1}) opacity={child.Opacity:F2}");
                        continue;
                    }

                    Rect dipBounds;
                    try
                    {
                        dipBounds = renderTarget.TransformToVisual(element).TransformBounds(new Rect(0, 0, renderTarget.ActualWidth, renderTarget.ActualHeight));
                        if (Math.Abs(dipBounds.X) < 0.1 && Math.Abs(dipBounds.Y) < 0.1 &&
                            (Math.Abs(popup.HorizontalOffset) > 0.5 || Math.Abs(popup.VerticalOffset) > 0.5))
                        {
                            dipBounds = new Rect(popup.HorizontalOffset, popup.VerticalOffset, renderTarget.ActualWidth, renderTarget.ActualHeight);
                        }
                    }
                    catch
                    {
                        dipBounds = new Rect(popup.HorizontalOffset, popup.VerticalOffset, renderTarget.ActualWidth, renderTarget.ActualHeight);
                    }

                    int ox = (int)Math.Round(dipBounds.X * scale);
                    int oy = (int)Math.Round(dipBounds.Y * scale);
                    BlendPremultipliedBgra(raw, mainW, mainH, popPixels, popW, popH, ox, oy);
                }
                catch (Exception ex)
                {
                    AppDiagnostics.Write("Diagnostics", "PopupCaptureError", $"type={child.GetType().Name} err={ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    foreach (var restore in restoredBrushes)
                        restore();
                }
            }
        }

        using var stream = File.Create(filePath);
        using var randomStream = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomStream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)mainW,
            (uint)mainH,
            96.0 * scale,
            96.0 * scale,
            raw);
        await encoder.FlushAsync();
        return (mainW, mainH);
    }

    private static List<Action> ReplaceAcrylicWithOpaqueFallback(DependencyObject root, ElementTheme theme)
    {
        var restorations = new List<Action>();
        var defaultColor = theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(0xFF, 0xF9, 0xF9, 0xF9)
            : Windows.UI.Color.FromArgb(0xFF, 0x2C, 0x2C, 0x2C);

        void Visit(DependencyObject node)
        {
            if (node is MenuFlyoutPresenter or FlyoutPresenter)
            {
                var ctrl = (Control)node;
                var orig = ctrl.Background;
                var c = orig is AcrylicBrush ab && ab.FallbackColor.A > 0 ? ab.FallbackColor : defaultColor;
                var solid = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B));
                ctrl.Background = solid;
                restorations.Add(() => ctrl.Background = orig);
                if (VisualTreeHelper.GetChildrenCount(ctrl) > 0 && VisualTreeHelper.GetChild(ctrl, 0) is Border rootBorder)
                {
                    var bOrig = rootBorder.Background;
                    rootBorder.Background = solid;
                    restorations.Add(() => rootBorder.Background = bOrig);
                    if (rootBorder.BorderThickness == default)
                    {
                        var tOrig = rootBorder.BorderThickness;
                        var brOrig = rootBorder.BorderBrush;
                        rootBorder.BorderThickness = new Thickness(1);
                        rootBorder.BorderBrush = new SolidColorBrush(theme == ElementTheme.Light
                            ? Windows.UI.Color.FromArgb(0x22, 0x00, 0x00, 0x00)
                            : Windows.UI.Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
                        restorations.Add(() => { rootBorder.BorderThickness = tOrig; rootBorder.BorderBrush = brOrig; });
                    }
                }
            }
            else if (node is Control ctrl && ctrl.Background is AcrylicBrush ctrlAcrylic)
            {
                var orig = ctrl.Background;
                var c = ctrlAcrylic.FallbackColor.A > 0 ? ctrlAcrylic.FallbackColor : defaultColor;
                ctrl.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B));
                restorations.Add(() => ctrl.Background = orig);
            }
            else if (node is Border border && border.Background is AcrylicBrush borderAcrylic)
            {
                var orig = border.Background;
                var c = borderAcrylic.FallbackColor.A > 0 ? borderAcrylic.FallbackColor : defaultColor;
                border.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B));
                restorations.Add(() => border.Background = orig);
            }
            else if (node is Panel panel && panel.Background is AcrylicBrush panelAcrylic)
            {
                var orig = panel.Background;
                var c = panelAcrylic.FallbackColor.A > 0 ? panelAcrylic.FallbackColor : defaultColor;
                panel.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, c.R, c.G, c.B));
                restorations.Add(() => panel.Background = orig);
            }

            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }

        Visit(root);
        return restorations;
    }

    private static bool ContainsContentDialog(DependencyObject root)
    {
        if (root is ContentDialog) return true;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            if (ContainsContentDialog(VisualTreeHelper.GetChild(root, i)))
                return true;
        }
        return false;
    }

    private static void BlendPremultipliedBgra(
        byte[] dst, int dstW, int dstH,
        byte[] src, int srcW, int srcH,
        int offsetX, int offsetY)
    {
        for (int sy = 0; sy < srcH; sy++)
        {
            int dy = offsetY + sy;
            if ((uint)dy >= (uint)dstH) continue;
            for (int sx = 0; sx < srcW; sx++)
            {
                int dx = offsetX + sx;
                if ((uint)dx >= (uint)dstW) continue;
                int sIdx = (sy * srcW + sx) * 4;
                byte sa = src[sIdx + 3];
                if (sa == 0) continue;
                int dIdx = (dy * dstW + dx) * 4;
                if (sa == 255)
                {
                    dst[dIdx] = src[sIdx];
                    dst[dIdx + 1] = src[sIdx + 1];
                    dst[dIdx + 2] = src[sIdx + 2];
                    dst[dIdx + 3] = 255;
                }
                else
                {
                    int inv = 255 - sa;
                    dst[dIdx] = (byte)Math.Min(255, src[sIdx] + ((dst[dIdx] * inv + 127) / 255));
                    dst[dIdx + 1] = (byte)Math.Min(255, src[sIdx + 1] + ((dst[dIdx + 1] * inv + 127) / 255));
                    dst[dIdx + 2] = (byte)Math.Min(255, src[sIdx + 2] + ((dst[dIdx + 2] * inv + 127) / 255));
                    dst[dIdx + 3] = (byte)Math.Min(255, sa + ((dst[dIdx + 3] * inv + 127) / 255));
                }
            }
        }
    }

    private static void WriteManifest(
        DebugUiSnapshotOptions options,
        ElementTheme actualTheme,
        IReadOnlyList<(string Target, string Path, string LayoutPath, int PixelWidth, int PixelHeight, string? NetworkData, DebugSnapshotFrameMetrics Metrics)> entries)
    {
        string manifestPath = Path.Combine(options.OutputDirectory, "manifest.json");
        using var stream = File.Create(manifestPath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("capturedAtUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        writer.WriteString("theme", actualTheme.ToString());
        if (!string.IsNullOrWhiteSpace(options.Fixture))
        {
            writer.WriteString("fixture", ActiveFixture?.PresetId ?? options.Fixture.Trim().ToLowerInvariant());
            if (ActiveFixture != null)
            {
                writer.WriteString("fixtureVmId", ActiveFixture.PrimaryVmId.ToString("D", CultureInfo.InvariantCulture));
                writer.WriteString("fixtureVmName", ActiveFixture.Name);
                writer.WriteString("fixtureVmState", ActiveFixture.State.ToString());
                writer.WriteNumber("fixtureVmGeneration", ActiveFixture.Generation);
                writer.WriteString("fixtureVmVersion", ActiveFixture.ConfigurationVersion);
                writer.WriteString("fixtureVmRevision", ActiveFixture.Conditions.VmRevision);
                writer.WriteNumber("fixtureVmCount", ActiveFixture.Vms.Count);
                if (!string.IsNullOrWhiteSpace(ActiveFixture.SourcePath))
                    writer.WriteString("fixtureSource", ActiveFixture.SourcePath);
            }
        }
        writer.WriteNumber("dipWidth", options.Width);
        writer.WriteNumber("dipHeight", options.Height);
        if (entries.Count > 0)
        {
            var primary = entries.FirstOrDefault(e => !e.Target.StartsWith("console-", StringComparison.OrdinalIgnoreCase));
            var m = primary.Target != null ? primary.Metrics : entries[0].Metrics;
            writer.WriteNumber("scale", m.Scale);
            writer.WriteNumber("clientDipWidth", m.DipWidth);
            writer.WriteNumber("clientDipHeight", m.DipHeight);
            writer.WriteNumber("contentDipX", m.ContentX);
            writer.WriteNumber("contentDipY", m.ContentY);
            writer.WriteNumber("contentDipWidth", m.ContentWidth);
            writer.WriteNumber("contentDipHeight", m.ContentHeight);
        }
        writer.WriteStartArray("snapshots");
        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("target", entry.Target);
            if (entry.NetworkData != null) writer.WriteString("networkData", entry.NetworkData);
            writer.WriteString("file", Path.GetFileName(entry.Path));
            writer.WriteString("path", entry.Path);
            writer.WriteString("layoutFile", Path.GetFileName(entry.LayoutPath));
            writer.WriteString("layoutPath", entry.LayoutPath);
            writer.WriteNumber("pixelWidth", entry.PixelWidth);
            writer.WriteNumber("pixelHeight", entry.PixelHeight);
            writer.WriteNumber("clientDipWidth", entry.Metrics.DipWidth);
            writer.WriteNumber("clientDipHeight", entry.Metrics.DipHeight);
            writer.WriteNumber("contentDipX", entry.Metrics.ContentX);
            writer.WriteNumber("contentDipY", entry.Metrics.ContentY);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteL10nCatalog(string outputDir)
    {
        string catalogPath = Path.Combine(outputDir, "l10n-catalog.json");
        using var stream = File.Create(catalogPath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("culture", L10n.UiCulture.Name);
        writer.WritePropertyName("strings");
        writer.WriteStartObject();
        foreach (var (k, v) in L10n.DumpAllForDebug())
            writer.WriteString(k, v);
        writer.WriteEndObject();
        writer.WritePropertyName("fieldHelp");
        writer.WriteStartObject();
        foreach (var (k, v) in ApiFieldHelp.DumpAllForDebug().OrderBy(p => p.Key, StringComparer.Ordinal))
            writer.WriteString(k, v);
        writer.WriteEndObject();
        writer.WriteEndObject();
    }

    private static bool IsVmFixtureTarget(string target) =>
        string.Equals(target, "virtual-machines", StringComparison.OrdinalIgnoreCase)
        || string.Equals(target, "dashboard-preview", StringComparison.OrdinalIgnoreCase)
        || (target.StartsWith("vm-", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(target, "vm-empty", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(target, "vm-search-empty", StringComparison.OrdinalIgnoreCase));

    private static T? FindVisualDescendant<T>(DependencyObject? root) where T : DependencyObject
    {
        if (root == null) return null;
        if (root is T self) return self;
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var found = FindVisualDescendant<T>(VisualTreeHelper.GetChild(root, i));
            if (found != null) return found;
        }
        return null;
    }

    private static string? TryResolveFixtureFilePath(string normalizedPreset)
    {
        string fileName = normalizedPreset + ".json";
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, "src", "ExHyperV.Core", "Contracts", "Fixtures", fileName);
                if (File.Exists(candidate))
                    return candidate;
            }
        }
        return null;
    }

    private static DebugSnapshotFixtureContext LoadFixtureContext(string presetName)
    {
        string normalized = presetName.Trim().ToLowerInvariant();
        if (normalized.IndexOfAny(['/', '\\', '.']) >= 0 || !VmWorkspaceFixtureCatalog.PresetIds.Contains(normalized, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown --snapshot-fixture preset '{presetName}'. Supported presets: {string.Join(", ", VmWorkspaceFixtureCatalog.PresetIds)}.");
        }

        string? filePath = TryResolveFixtureFilePath(normalized);
        if (filePath != null)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(filePath));
            return ParseFixturePresetElement(doc.RootElement, normalized, filePath);
        }

        var preset = VmWorkspaceFixtureCatalog.GetPreset(normalized)
            ?? throw new ArgumentException($"Failed to load embedded fixture preset '{normalized}'.");
        var primary = preset.Vms.FirstOrDefault(v => string.Equals(v.Id, preset.DefaultVmId, StringComparison.Ordinal))
            ?? preset.Vms[0];
        var vmEntries = preset.Vms
            .Select(v => new DebugSnapshotFixtureVmEntry(
                Id: v.Id,
                Guid: v.Guid,
                Name: v.Name,
                GroupName: string.IsNullOrWhiteSpace(v.GroupName) ? null : v.GroupName.Trim(),
                State: v.State,
                OsType: v.OsType,
                OsDisplayName: v.OsDisplayName,
                Uptime: v.Uptime,
                Generation: v.Generation,
                ConfigurationVersion: v.ConfigurationVersion))
            .ToArray();

        return new DebugSnapshotFixtureContext(
            PresetId: preset.Id,
            SourcePath: "embedded:VmWorkspaceFixtureCatalog",
            PrimaryVmSlug: primary.Id,
            PrimaryVmId: primary.Guid,
            Name: primary.Name,
            OsDisplayName: primary.OsDisplayName,
            State: primary.State,
            Uptime: primary.Uptime,
            Generation: primary.Generation,
            ConfigurationVersion: primary.ConfigurationVersion,
            ProcessorCount: primary.Processor.Count,
            MemoryStartupMiB: primary.Memory.Startup,
            MemoryAssignedMiB: primary.Memory.Assigned,
            MemoryUsedPercent: primary.Memory.UsedPercent,
            MemoryDynamicEnabled: primary.Memory.DynamicMemoryEnabled,
            HibernationEnabled: primary.Power.HibernationEnabled,
            TurnOffOnGuestRestart: primary.Power.TurnOffOnGuestRestart,
            BatteryEnabled: primary.Power.BatteryEnabled,
            ConsoleBasicEnabled: primary.Console.BasicEnabled,
            ConsoleLockOnDisconnect: primary.Console.LockOnDisconnect,
            ConsoleResolutionType: primary.Console.ResolutionType,
            ConsoleResolutionWidth: primary.Console.Width,
            ConsoleResolutionHeight: primary.Console.Height,
            ConsoleResolutionAvailable: primary.Console.ResolutionAvailable,
            EnhancedClipboard: primary.Console.EnhancedClipboard,
            BootPciExpress: primary.Compat.BootPciExpress,
            FullScsiEnabled: primary.Compat.FullScsiEnabled,
            NumLockEnabled: primary.Compat.NumLockEnabled,
            SecurityAvailable: primary.Security.Available,
            SecuritySecureBootEnabled: primary.Security.SecureBootEnabled,
            SecuritySecureBootTemplateId: primary.Security.SecureBootTemplateId,
            SecurityEncryptEnabled: primary.Security.EncryptEnabled,
            SecurityShielded: primary.Security.Shielded,
            Conditions: primary.Conditions,
            Vms: vmEntries);
    }

    private static DebugSnapshotFixtureContext ParseFixturePresetElement(JsonElement root, string fallbackId, string sourcePath)
    {
        string presetId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
            ? idEl.GetString() ?? fallbackId
            : fallbackId;
        string defaultVmId = root.TryGetProperty("defaultVmId", out var defEl) && defEl.ValueKind == JsonValueKind.String
            ? defEl.GetString() ?? string.Empty
            : string.Empty;

        var vmEntries = new List<DebugSnapshotFixtureVmEntry>();
        JsonElement primary = default;
        bool foundPrimary = false;
        bool matchedDefault = false;
        foreach (var vm in root.GetProperty("vms").EnumerateArray())
        {
            string entryId = vm.TryGetProperty("id", out var vmIdEl) && vmIdEl.ValueKind == JsonValueKind.String
                ? vmIdEl.GetString() ?? string.Empty
                : string.Empty;
            Guid entryGuid = Guid.Parse(vm.GetProperty("guid").GetString()!);
            string entryName = vm.GetProperty("name").GetString() ?? string.Empty;
            string? entryGroupName = vm.TryGetProperty("groupName", out var grpEl) && grpEl.ValueKind == JsonValueKind.String
                ? grpEl.GetString()?.Trim()
                : null;
            if (string.IsNullOrWhiteSpace(entryGroupName)) entryGroupName = null;
            VmState entryState = Enum.Parse<VmState>(vm.GetProperty("state").GetString()!, ignoreCase: false);
            string entryOsType = vm.TryGetProperty("osType", out var osTypeEl) && osTypeEl.ValueKind == JsonValueKind.String
                ? osTypeEl.GetString() ?? "windows"
                : "windows";
            string entryOsDisplayName = vm.TryGetProperty("osDisplayName", out var osDispEl) && osDispEl.ValueKind == JsonValueKind.String
                ? osDispEl.GetString() ?? "Windows"
                : "Windows";
            string entryUptime = vm.TryGetProperty("uptime", out var entryUpEl) && entryUpEl.ValueKind == JsonValueKind.String
                ? entryUpEl.GetString() ?? "00:00:00"
                : "00:00:00";
            int entryGeneration = vm.GetProperty("generation").GetInt32();
            string entryConfigVersion = vm.TryGetProperty("configurationVersion", out var entryVerEl) && entryVerEl.ValueKind == JsonValueKind.String
                ? entryVerEl.GetString() ?? string.Empty
                : string.Empty;

            vmEntries.Add(new DebugSnapshotFixtureVmEntry(
                Id: entryId,
                Guid: entryGuid,
                Name: entryName,
                GroupName: entryGroupName,
                State: entryState,
                OsType: entryOsType,
                OsDisplayName: entryOsDisplayName,
                Uptime: entryUptime,
                Generation: entryGeneration,
                ConfigurationVersion: entryConfigVersion));

            if (!foundPrimary)
            {
                primary = vm;
                foundPrimary = true;
            }
            if (!matchedDefault && string.Equals(entryId, defaultVmId, StringComparison.Ordinal))
            {
                primary = vm;
                matchedDefault = true;
            }
        }
        if (!foundPrimary)
            throw new InvalidDataException($"Fixture '{sourcePath}' contains no virtual machines.");

        Guid vmGuid = Guid.Parse(primary.GetProperty("guid").GetString()!);
        VmState vmState = Enum.Parse<VmState>(primary.GetProperty("state").GetString()!, ignoreCase: false);
        int generation = primary.GetProperty("generation").GetInt32();
        string configVersion = primary.GetProperty("configurationVersion").GetString() ?? string.Empty;

        var proc = primary.GetProperty("processor");
        var mem = primary.GetProperty("memory");
        var power = primary.GetProperty("power");
        var console = primary.GetProperty("console");
        var compat = primary.GetProperty("compat");
        var security = primary.GetProperty("security");
        var conditionsEl = primary.GetProperty("conditions");

        var fields = new Dictionary<string, VmFieldConditionSnapshot>(128, StringComparer.Ordinal);
        foreach (var entry in conditionsEl.GetProperty("fields").EnumerateObject())
        {
            var f = entry.Value;
            var reasonCode = Enum.TryParse<ConditionReasonCode>(f.GetProperty("reasonCode").GetString(), ignoreCase: false, out var parsedCode)
                ? parsedCode
                : ConditionReasonCode.None;
            string[] reasonArgs = f.TryGetProperty("reasonArgs", out var argsEl) && argsEl.ValueKind == JsonValueKind.Array
                ? argsEl.EnumerateArray().Select(a => a.GetString() ?? string.Empty).ToArray()
                : [];
            string? reason = f.TryGetProperty("reason", out var reasonEl) && reasonEl.ValueKind == JsonValueKind.String
                ? reasonEl.GetString()
                : null;
            VmState? requiredState = f.TryGetProperty("requiredState", out var reqEl)
                && reqEl.ValueKind == JsonValueKind.String
                && Enum.TryParse<VmState>(reqEl.GetString(), ignoreCase: false, out var parsedReq)
                ? parsedReq
                : null;
            fields[entry.Name] = new VmFieldConditionSnapshot(
                Available: f.GetProperty("available").GetBoolean(),
                CanModify: f.GetProperty("canModify").GetBoolean(),
                ReasonCode: reasonCode,
                ReasonArgs: reasonArgs,
                Reason: reason,
                RequiredState: requiredState,
                IsHardUnsupported: f.GetProperty("isHardUnsupported").GetBoolean());
        }

        var conditions = new VmWorkspaceConditionsSnapshot(
            VmId: Guid.Parse(conditionsEl.GetProperty("vmId").GetString()!),
            State: Enum.Parse<VmState>(conditionsEl.GetProperty("state").GetString()!, ignoreCase: false),
            Generation: conditionsEl.GetProperty("generation").GetInt32(),
            ConfigurationVersion: conditionsEl.GetProperty("configurationVersion").GetString() ?? configVersion,
            VmRevision: conditionsEl.GetProperty("vmRevision").GetString() ?? string.Empty,
            Fields: new ReadOnlyDictionary<string, VmFieldConditionSnapshot>(fields));

        return new DebugSnapshotFixtureContext(
            PresetId: presetId,
            SourcePath: sourcePath,
            PrimaryVmSlug: primary.GetProperty("id").GetString() ?? string.Empty,
            PrimaryVmId: vmGuid,
            Name: primary.GetProperty("name").GetString() ?? string.Empty,
            OsDisplayName: primary.TryGetProperty("osDisplayName", out var osEl) && osEl.ValueKind == JsonValueKind.String
                ? osEl.GetString() ?? "Windows"
                : "Windows",
            State: vmState,
            Uptime: primary.TryGetProperty("uptime", out var upEl) && upEl.ValueKind == JsonValueKind.String
                ? upEl.GetString() ?? "00:00:00"
                : "00:00:00",
            Generation: generation,
            ConfigurationVersion: configVersion,
            ProcessorCount: proc.GetProperty("count").GetInt32(),
            MemoryStartupMiB: mem.GetProperty("startup").GetInt64(),
            MemoryAssignedMiB: mem.TryGetProperty("assigned", out var assEl) ? assEl.GetInt64() : mem.GetProperty("startup").GetInt64(),
            MemoryUsedPercent: mem.TryGetProperty("usedPercent", out var usedEl) ? usedEl.GetInt32() : 0,
            MemoryDynamicEnabled: mem.GetProperty("dynamicMemoryEnabled").GetBoolean(),
            HibernationEnabled: power.GetProperty("hibernationEnabled").GetBoolean(),
            TurnOffOnGuestRestart: power.GetProperty("turnOffOnGuestRestart").GetBoolean(),
            BatteryEnabled: power.GetProperty("batteryEnabled").GetBoolean(),
            ConsoleBasicEnabled: console.GetProperty("basicEnabled").GetBoolean(),
            ConsoleLockOnDisconnect: console.GetProperty("lockOnDisconnect").GetBoolean(),
            ConsoleResolutionType: console.GetProperty("resolutionType").GetInt32(),
            ConsoleResolutionWidth: console.GetProperty("width").GetInt32(),
            ConsoleResolutionHeight: console.GetProperty("height").GetInt32(),
            ConsoleResolutionAvailable: console.GetProperty("resolutionAvailable").GetBoolean(),
            EnhancedClipboard: console.GetProperty("enhancedClipboard").GetBoolean(),
            BootPciExpress: compat.GetProperty("bootPciExpress").GetBoolean(),
            FullScsiEnabled: compat.GetProperty("fullScsiEnabled").GetBoolean(),
            NumLockEnabled: compat.GetProperty("numLockEnabled").GetBoolean(),
            SecurityAvailable: security.GetProperty("available").GetBoolean(),
            SecuritySecureBootEnabled: security.GetProperty("secureBootEnabled").GetBoolean(),
            SecuritySecureBootTemplateId: security.GetProperty("secureBootTemplateId").GetString() ?? string.Empty,
            SecurityEncryptEnabled: security.GetProperty("encryptEnabled").GetBoolean(),
            SecurityShielded: security.GetProperty("shielded").GetBoolean(),
            Conditions: conditions,
            Vms: vmEntries);
    }
}
#endif
