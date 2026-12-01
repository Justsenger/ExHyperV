#if DEBUG
using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.Json;
using ExHyperV.App.UI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
#endif

namespace ExHyperV.App.Diagnostics;

#if DEBUG
internal sealed record DebugUiSnapshotOptions(
    string OutputDirectory,
    IReadOnlyList<string> Targets,
    ElementTheme? Theme,
    int Width,
    int Height);

internal static class DebugUiSnapshot
{
    private static readonly string[] WizardTargets =
    [
        "wizard-step1",
        "wizard-step2",
        "wizard-step2-more",
        "wizard-step3-creating",
        "wizard-step3-ready",
        "wizard-step4-config",
        "wizard-step4-installing",
        "wizard-step4-complete"
    ];

    private static readonly string[] NetworkTargets =
        ["host-network", "host-network-focused", "host-switches"];

    internal static bool IsNetworkTarget(string target) => NetworkTargets.Contains(target) || target == "host-cpu-shared";

    private static readonly string[] PageTargets =
    [
        "virtual-machines",
        "dashboard-preview",
        "host",
        "settings"
    ];

    internal static bool TryParse(string[] args, out DebugUiSnapshotOptions options)
    {
        string? outputDir = null;
        bool requested = false;
        string targetSpec = "wizard";
        ElementTheme? theme = null;
        int width = 1140;
        int height = 800;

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
        options = new DebugUiSnapshotOptions(resolvedOutput, targets, theme, width, height);
        return true;
    }

    internal static async Task RunAsync(MainWindow window, DebugUiSnapshotOptions options)
    {
        Directory.CreateDirectory(options.OutputDirectory);
        var entries = new List<(string Target, string Path, int PixelWidth, int PixelHeight, string? NetworkData)>();
        try
        {
            await window.WaitUntilDebugLoadedAsync().WaitAsync(TimeSpan.FromSeconds(20));
            window.ApplyDebugSnapshotViewport(options.Width, options.Height, options.Theme);
            await WaitForRenderAsync(window.DebugSnapshotRoot);

            foreach (string target in options.Targets)
            {
                string? networkData = null;
                if (target.StartsWith("wizard-", StringComparison.OrdinalIgnoreCase))
                {
                    await window.OpenWizardForSnapshotAsync(target);
                }
                else
                {
                    networkData = await window.NavigateDebugSnapshotPageAsync(target);
                }

                await WaitForRenderAsync(window.DebugSnapshotRoot, expanding: target == "host-switches");
                string filePath = Path.Combine(options.OutputDirectory, $"{target}.png");
                var size = await CaptureElementAsync(window.DebugSnapshotRoot, filePath);
                entries.Add((target, filePath, size.PixelWidth, size.PixelHeight, networkData));
            }

            WriteManifest(options, window.DebugSnapshotRoot.ActualTheme, entries);
            AppDiagnostics.Write("Diagnostics", "UiSnapshotCompleted", $"count={entries.Count} dir={options.OutputDirectory}");
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            AppDiagnostics.Failure("Diagnostics", "UiSnapshotFailed", ex);
            File.WriteAllText(Path.Combine(options.OutputDirectory, "error.txt"), ex.ToString());
        }
        finally
        {
            await window.ShutdownFromDebugSnapshotAsync();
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
        // The native Expander translates its contents on the compositor after layout.
        await Task.Delay(expanding ? 450 : 80);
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
        var pixels = await bitmap.GetPixelsAsync();
        byte[] raw = pixels.ToArray();

        using var stream = File.Create(filePath);
        using var randomStream = stream.AsRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, randomStream);
        encoder.SetPixelData(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            (uint)bitmap.PixelWidth,
            (uint)bitmap.PixelHeight,
            96.0 * scale,
            96.0 * scale,
            raw);
        await encoder.FlushAsync();
        return (bitmap.PixelWidth, bitmap.PixelHeight);
    }

    private static void WriteManifest(
        DebugUiSnapshotOptions options,
        ElementTheme actualTheme,
        IReadOnlyList<(string Target, string Path, int PixelWidth, int PixelHeight, string? NetworkData)> entries)
    {
        string manifestPath = Path.Combine(options.OutputDirectory, "manifest.json");
        using var stream = File.Create(manifestPath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        writer.WriteString("capturedAtUtc", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        writer.WriteString("theme", actualTheme.ToString());
        writer.WriteNumber("dipWidth", options.Width);
        writer.WriteNumber("dipHeight", options.Height);
        writer.WriteStartArray("snapshots");
        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("target", entry.Target);
            if (entry.NetworkData != null) writer.WriteString("networkData", entry.NetworkData);
            writer.WriteString("file", Path.GetFileName(entry.Path));
            writer.WriteString("path", entry.Path);
            writer.WriteNumber("pixelWidth", entry.PixelWidth);
            writer.WriteNumber("pixelHeight", entry.PixelHeight);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
#endif
