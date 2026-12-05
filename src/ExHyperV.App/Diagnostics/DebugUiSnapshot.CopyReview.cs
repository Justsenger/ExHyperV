#if DEBUG
using System.Text.Json;
using ExHyperV.App.UI.Pages.VirtualMachines.Console;
using ExHyperV.App.UI.Shared.Controls;
using ExHyperV.App.UI.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
#endif

namespace ExHyperV.App.Diagnostics;

#if DEBUG
internal sealed record DebugNoticeShotSpec(
    string Id,
    string Target,
    string Kind,
    string Key,
    string Label,
    string Text,
    string Source,
    bool HidePower,
    string? InfoRowMatch);

internal sealed record DebugCopyReviewShot(
    string Id,
    string ParentTarget,
    string Kind,
    string Key,
    string Label,
    string Text,
    string Source,
    string File);

internal static partial class DebugUiSnapshot
{
    private static bool HasVisiblePixels(byte[] bgra)
    {
        for (int i = 3; i < bgra.Length; i += 16)
        {
            if (bgra[i] > 4) return true;
        }
        return false;
    }

    private static Dictionary<string, List<DebugNoticeShotSpec>> LoadNoticeSpecs(string? path)
    {
        var map = new Dictionary<string, List<DebugNoticeShotSpec>>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return map;

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return map;

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            string id = el.TryGetProperty("id", out var pId) ? pId.GetString() ?? "" : "";
            string target = el.TryGetProperty("target", out var pTarget) ? pTarget.GetString() ?? "" : "";
            string kind = el.TryGetProperty("kind", out var pKind) ? pKind.GetString() ?? "" : "";
            string key = el.TryGetProperty("key", out var pKey) ? pKey.GetString() ?? "" : "";
            string label = el.TryGetProperty("label", out var pLabel) ? pLabel.GetString() ?? "" : "";
            string text = el.TryGetProperty("text", out var pText) ? pText.GetString() ?? "" : "";
            string source = el.TryGetProperty("source", out var pSrc) ? pSrc.GetString() ?? "" : "";
            bool hidePower = el.TryGetProperty("hidePower", out var pHp) && pHp.ValueKind == JsonValueKind.True;
            string? infoRowMatch = el.TryGetProperty("infoRowMatch", out var pIrm) && pIrm.ValueKind == JsonValueKind.String
                ? pIrm.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(text))
                continue;

            if (!map.TryGetValue(target, out var list))
            {
                list = [];
                map[target] = list;
            }
            list.Add(new DebugNoticeShotSpec(id, target, kind, key, label, text, source, hidePower, infoRowMatch));
        }

        return map;
    }

    private static void CleanupStaleInfoFrames(string outputDir, string target)
    {
        try
        {
            foreach (string stale in Directory.GetFiles(outputDir, $"{target}__info-*.png"))
                File.Delete(stale);
        }
        catch { }
    }

    private static async Task CaptureSettingInfoFlyoutsAsync(
        FrameworkElement root,
        string outputDir,
        string target,
        List<DebugCopyReviewShot> extraShots)
    {
        // Skip targets that are dedicated modal/popup/error snapshots to avoid duplicate flyouts.
        if (target is "shell-nav-expanded" or "shell-notice-error" or "vm-empty" or "vm-search-empty"
            or "vm-banner-error" or "vm-notice-details" or "vm-toast-success" or "vm-info-flyout"
            or "vm-standby" or "dashboard-preview" or "vm-os-picker" or "vm-power-menu"
            or "vm-memory-fixed" or "vm-checkpoints-disabled" or "vm-checkpoints-fullscreen"
            or "host-network-focused" or "wizard-step2-more" or "wizard-step4-installing-icon"
            || target.EndsWith("-confirm", StringComparison.OrdinalIgnoreCase)
            || target.EndsWith("-dialog", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        CleanupStaleInfoFrames(outputDir, target);

        var buttons = CollectVisibleInfoButtons(root);
        if (buttons.Count == 0) return;

        ScrollViewer? scroller = FindPrimaryVerticalScrollViewer(root);
        var seenHelp = new HashSet<string>(StringComparer.Ordinal);
        int seq = 0;

        try
        {
            foreach (var btn in buttons)
            {
                string help = (AutomationProperties.GetHelpText(btn) ?? string.Empty).Trim();
                if (string.IsNullOrWhiteSpace(help) || !seenHelp.Add(help)) continue;
                if (btn.Flyout is not Flyout flyout) continue;

                // Ensure the (i) button is scrolled cleanly into the live viewport before opening its real Flyout.
                if (scroller != null)
                {
                    var pos = TryGetBounds(btn, root);
                    if (pos.Y < 80 || pos.Y + pos.Height > root.ActualHeight - 110)
                    {
                        var inScroll = TryGetBounds(btn, scroller);
                        double desired = Math.Clamp(scroller.VerticalOffset + inScroll.Y - scroller.ViewportHeight * 0.32, 0, scroller.ScrollableHeight);
                        scroller.ChangeView(null, desired, null, disableAnimation: true);
                        root.UpdateLayout();
                        await AwaitNextFrameAsync();
                    }
                }

                var finalBounds = TryGetBounds(btn, root);
                if (finalBounds.Width < 1 || finalBounds.Height < 1 ||
                    finalBounds.X < 0 || finalBounds.Y < 0 ||
                    finalBounds.X > root.ActualWidth || finalBounds.Y > root.ActualHeight)
                {
                    continue;
                }

                seq++;
                string shotId = $"{target}__info-{seq:D2}";
                string fileName = $"{shotId}.png";
                string filePath = Path.Combine(outputDir, fileName);

                var origPlacement = flyout.Placement;
                flyout.ShouldConstrainToRootBounds = true;
                flyout.AreOpenCloseAnimationsEnabled = false;
                flyout.Placement = finalBounds.Y > root.ActualHeight * 0.68
                    ? FlyoutPlacementMode.Top
                    : FlyoutPlacementMode.Bottom;

                flyout.ShowAt(btn);
                for (int w = 0; w < 12 && root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0; w++)
                    await Task.Delay(25);
                await WaitForRenderAsync(root, expanding: false);
                await Task.Delay(70);
                await CaptureElementAsync(root, filePath);
                flyout.Hide();
                CloseOpenPopups(root);
                for (int w = 0; w < 10 && root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count > 0; w++)
                    await Task.Delay(20);
                await AwaitNextFrameAsync();
                flyout.Placement = origPlacement;

                string ariaName = (AutomationProperties.GetName(btn) ?? string.Empty).Trim();
                string firstLine = help.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? help;
                string label = string.IsNullOrWhiteSpace(ariaName) ? firstLine : $"{ariaName}：{firstLine}";
                extraShots.Add(new DebugCopyReviewShot(
                    shotId,
                    target,
                    "info",
                    string.Empty,
                    label.Length > 72 ? label[..72] + "…" : label,
                    help,
                    target,
                    fileName));
            }
        }
        finally
        {
            CloseOpenPopups(root);
            if (scroller != null)
            {
                scroller.ChangeView(null, 0, null, disableAnimation: true);
                root.UpdateLayout();
            }
        }
    }

    private static async Task CaptureVerifiedNoticesAsync(
        MainWindow window,
        ConsoleWindow? consoleWindow,
        FrameworkElement root,
        string outputDir,
        string target,
        List<DebugNoticeShotSpec> specs,
        List<DebugCopyReviewShot> extraShots)
    {
        bool isConsole = target.StartsWith("console-", StringComparison.OrdinalIgnoreCase);

        foreach (var spec in specs)
        {
            CloseOpenPopups(root);
            if (isConsole) consoleWindow?.ClearDebugFeedbackForSnapshot();
            else window.ClearDebugFeedbackForSnapshot();

            string fileName = $"{spec.Id}.png";
            string filePath = Path.Combine(outputDir, fileName);

            if (spec.Kind == "info-alt" && !string.IsNullOrWhiteSpace(spec.InfoRowMatch))
            {
                var btn = CollectVisibleInfoButtons(root).FirstOrDefault(b =>
                    (AutomationProperties.GetName(b) ?? string.Empty).Contains(spec.InfoRowMatch, StringComparison.OrdinalIgnoreCase));
                if (btn?.Flyout is not Flyout flyout) continue;

                string origHelp = AutomationProperties.GetHelpText(btn) ?? string.Empty;
                string[] origParts = origHelp.Split(["\n\n"], StringSplitOptions.None);
                try
                {
                    btn.SetDescription(spec.Text);
                    flyout.ShouldConstrainToRootBounds = true;
                    flyout.AreOpenCloseAnimationsEnabled = false;
                    // Re-opening the same Flyout requires a clean closed frame between iterations.
                    await AwaitNextFrameAsync();
                    flyout.ShowAt(btn);
                    for (int w = 0; w < 12 && root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0; w++)
                        await Task.Delay(25);
                    if (root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0)
                    {
                        await Task.Delay(80);
                        flyout.ShowAt(btn);
                        for (int w = 0; w < 12 && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count == 0; w++)
                            await Task.Delay(25);
                    }
                    await WaitForRenderAsync(root, expanding: false);
                    await Task.Delay(80);
                    await CaptureElementAsync(root, filePath);
                    flyout.Hide();
                    CloseOpenPopups(root);
                    for (int w = 0; w < 10 && root.XamlRoot != null && VisualTreeHelper.GetOpenPopupsForXamlRoot(root.XamlRoot).Count > 0; w++)
                        await Task.Delay(20);
                    await AwaitNextFrameAsync();
                    await Task.Delay(50);
                    extraShots.Add(new DebugCopyReviewShot(spec.Id, target, "info", spec.Key, spec.Label, spec.Text, spec.Source, fileName));
                }
                finally
                {
                    btn.SetDescription(
                        origParts.Length > 0 ? origParts[0] : string.Empty,
                        origParts.Length > 1 ? string.Join("\n\n", origParts.Skip(1)) : null);
                }
                continue;
            }

            bool openDetails = spec.Kind != "toast" && !isConsole && (spec.Text.Contains('\n') || spec.Text.Length > 60);
            if (isConsole)
            {
                consoleWindow?.ShowDebugFeedbackForSnapshot(spec.Text);
            }
            else
            {
                window.ShowDebugFeedbackForSnapshot(target, spec.Kind, spec.Text, openDetails, spec.HidePower);
            }

            await WaitForRenderAsync(root, expanding: openDetails);
            await CaptureElementAsync(root, filePath);
            extraShots.Add(new DebugCopyReviewShot(spec.Id, target, spec.Kind, spec.Key, spec.Label, spec.Text, spec.Source, fileName));

            CloseOpenPopups(root);
            if (isConsole) consoleWindow?.ClearDebugFeedbackForSnapshot();
            else window.ClearDebugFeedbackForSnapshot();
            await AwaitNextFrameAsync();
        }
    }

    private static List<SettingInfoButton> CollectVisibleInfoButtons(DependencyObject root)
    {
        var result = new List<SettingInfoButton>();
        void Visit(DependencyObject node)
        {
            if (node is UIElement ui && ui.Visibility != Visibility.Visible) return;
            if (node is SettingInfoButton sib && sib.ActualWidth > 1 && sib.ActualHeight > 1)
            {
                result.Add(sib);
                return;
            }
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++)
                Visit(VisualTreeHelper.GetChild(node, i));
        }
        Visit(root);
        return result;
    }

    private static Rect TryGetBounds(FrameworkElement el, FrameworkElement relativeTo)
    {
        try
        {
            return el.TransformToVisual(relativeTo).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
        }
        catch
        {
            return new Rect(-1000, -1000, 0, 0);
        }
    }

    private static void WriteCopyReviewShots(string outputPath, IReadOnlyList<DebugCopyReviewShot> shots)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
        using var stream = File.Create(outputPath);
        using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        writer.WriteStartArray();
        foreach (var s in shots)
        {
            writer.WriteStartObject();
            writer.WriteString("id", s.Id);
            writer.WriteString("parentTarget", s.ParentTarget);
            writer.WriteString("kind", s.Kind);
            writer.WriteString("key", s.Key);
            writer.WriteString("label", s.Label);
            writer.WriteString("text", s.Text);
            writer.WriteString("source", s.Source);
            writer.WriteString("file", s.File);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}
#endif
