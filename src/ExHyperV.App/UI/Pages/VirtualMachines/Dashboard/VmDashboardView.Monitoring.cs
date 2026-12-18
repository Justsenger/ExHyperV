using ExHyperV.App.Backend;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using ExHyperV.App.Localization;
using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Streams;
using Windows.UI;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Dashboard;

public sealed partial class VmDashboardView
{
    private static readonly TimeSpan MetricInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan GpuWarmupInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan BackgroundMetricGrace = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PreviewInterval = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan UptimeFreshness = TimeSpan.FromSeconds(4);
    private DispatcherQueueTimer uptimeTimer = null!;
    private TimeSpan uptimeAnchor;
    private long uptimeTimestamp;
    private long uptimeExpires;
    private int runtimeVersion;

    private void InitializeUptimeClock()
    {
        uptimeTimer = DispatcherQueue.CreateTimer();
        uptimeTimer.Interval = TimeSpan.FromSeconds(1);
        uptimeTimer.Tick += (_, _) =>
        {
            if (cancellation?.IsCancellationRequested != false || !stateVerified || state != VmState.Running)
            {
                FreezeUptimeClock();
                return;
            }
            long now = Stopwatch.GetTimestamp();
            DisplayUptime(uptimeAnchor + Stopwatch.GetElapsedTime(uptimeTimestamp, Math.Min(now, uptimeExpires)), live: true);
            // A stalled provider must not leave an apparently live clock advancing indefinitely.
            if (now >= uptimeExpires) FreezeUptimeClock();
        };
    }

    private void FreezeUptimeClock() => uptimeTimer.Stop();

    private void UpdateUptimeClock(VmQueryRow row, bool live, TimeSpan queryElapsed)
    {
        var uptime = row.Get(VmIdentityFields.Uptime);
        var observedState = row.Get(VmIdentityFields.State);
        if (!uptime.HasValue || uptime.Value < TimeSpan.Zero)
        {
            FreezeUptimeClock();
            return;
        }
        if (!live || !observedState.HasValue || observedState.Value != VmState.Running)
        {
            FreezeUptimeClock();
            DisplayUptime(uptime.Value, live);
            return;
        }

        // Summary is read before the other providers finish. Bound UTC-derived delivery age
        // by the actual monotonic query duration so a host clock adjustment cannot add hours.
        TimeSpan age = DateTimeOffset.UtcNow - uptime.ObservedAtUtc;
        age = TimeSpan.FromTicks(Math.Clamp(age.Ticks, 0, Math.Max(0, queryElapsed.Ticks)));
        if (age >= UptimeFreshness)
        {
            FreezeUptimeClock();
            // Preserve the last displayed time rather than moving backwards to an expired sample.
            return;
        }
        uptimeAnchor = uptime.Value + age;
        uptimeTimestamp = Stopwatch.GetTimestamp();
        uptimeExpires = uptimeTimestamp + (long)((UptimeFreshness - age).TotalSeconds * Stopwatch.Frequency);
        DisplayUptime(uptimeAnchor, live: true);
        if (!uptimeTimer.IsRunning) uptimeTimer.Start();
    }

    private void DisplayUptime(TimeSpan value, bool live)
    {
        UptimeText.Text = value.ToString(value.Days > 0 ? @"d\.hh\:mm\:ss" : @"hh\:mm\:ss");
        if (live && current != null) current.Uptime = UptimeText.Text;
    }

    private static async Task<long> WaitForNextPollAsync(long previousDeadline, TimeSpan interval, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        long period = (long)(interval.TotalSeconds * Stopwatch.Frequency);
        long next = previousDeadline + period;
        long now = Stopwatch.GetTimestamp();
        // Slow queries skip elapsed time slots, with neither overlap nor queued catch-up work.
        if (next <= now) next += ((now - next) / period + 1) * period;
        await Task.Delay(Stopwatch.GetElapsedTime(now, next), token);
        return next;
    }

    private bool IsCurrentPreview(Guid id, CancellationTokenSource source, int version)
        => pageAttached && !source.IsCancellationRequested && ReferenceEquals(cancellation, source) && current?.Id == id
            && stateVerified && state == VmState.Running && runtimeVersion == version;

    private static readonly SolidColorBrush MonitorScreenFrameIdleBrush = new(Color.FromArgb(255, 38, 38, 38));
    private static readonly TimeSpan PreviewStandbyInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan HoverShowDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan HoverRefreshInterval = TimeSpan.FromSeconds(2);
    private const int SmallPreviewWidth = 320;
    private const int SmallPreviewHeight = 240;
    private const int HdHoverMaxWidth = 1920;
    private const int HdHoverMaxHeight = 1440;
    private byte[]? lastPreviewJpeg;
    private int lastPreviewWidth = 1280;
    private int lastPreviewHeight = 720;
    private ImageSource? lastHoverBitmap;
    private byte[]? lastHoverHash;
    private int lastHoverWidth;
    private int lastHoverHeight;
    private bool previewHovered;
    private DispatcherQueueTimer hoverShowTimer = null!;
    private DispatcherQueueTimer hoverRefreshTimer = null!;
    private CancellationTokenSource? hoverPreviewCts;

    private void ClearPreviewSignal()
    {
        HidePreviewHover();
        PreviewBrush.ImageSource = null;
        lastPreviewJpeg = null;
        lastPreviewWidth = 1280;
        lastPreviewHeight = 720;
        lastHoverBitmap = null;
        lastHoverHash = null;
        lastHoverWidth = 0;
        lastHoverHeight = 0;
        PreviewBorder.Visibility = Visibility.Collapsed;
    }

    private void ShowPreviewSignal(ImageSource source)
    {
        PreviewBrush.ImageSource = source;
        PreviewBorder.Visibility = Visibility.Visible;
    }

    private void InitializePreviewHover()
    {
        hoverShowTimer = DispatcherQueue.CreateTimer();
        hoverShowTimer.Interval = HoverShowDelay;
        hoverShowTimer.IsRepeating = false;
        hoverShowTimer.Tick += (_, _) =>
        {
            if (previewHovered) OpenPreviewHoverCard();
        };

        hoverRefreshTimer = DispatcherQueue.CreateTimer();
        hoverRefreshTimer.Interval = HoverRefreshInterval;
        hoverRefreshTimer.Tick += (_, _) =>
        {
            if (previewHovered && PreviewHoverCard.Visibility == Visibility.Visible)
                StartHdHoverFrameRequest();
        };

        Body.SizeChanged += (_, _) =>
        {
            if (PreviewHoverCard.Visibility == Visibility.Visible)
            {
                int w = lastHoverWidth > 0 ? lastHoverWidth : lastPreviewWidth;
                int h = lastHoverHeight > 0 ? lastHoverHeight : lastPreviewHeight;
                UpdatePreviewHoverCardLayout(w, h);
            }
        };
    }

    private void RefreshMonitorFrameBrush()
    {
        if (MonitorScreenFrame == null) return;
        MonitorScreenFrame.BorderBrush = previewHovered
            ? ThemeHelper.ThemeBrush(this, "VmAccentBrush")
            : MonitorScreenFrameIdleBrush;
    }

    private void OnMonitorPreviewPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (current == null || !stateVerified || state != VmState.Running || PreviewBorder.Visibility != Visibility.Visible)
            return;
        previewHovered = true;
        RefreshMonitorFrameBrush();
        if (lastHoverBitmap == null && hoverPreviewCts == null)
            StartHdHoverFrameRequest();
        hoverShowTimer.Stop();
        hoverShowTimer.Start();
    }

    private void OnMonitorPreviewPointerExited(object sender, PointerRoutedEventArgs e) => HidePreviewHover();

    private void OpenPreviewHoverCard()
    {
        if (!previewHovered || current == null || !stateVerified || state != VmState.Running || PreviewBorder.Visibility != Visibility.Visible)
            return;
        ImageSource? immediate = lastHoverBitmap ?? PreviewBrush.ImageSource;
        int w = lastHoverWidth > 0 ? lastHoverWidth : lastPreviewWidth;
        int h = lastHoverHeight > 0 ? lastHoverHeight : lastPreviewHeight;
        if (immediate != null)
        {
            PreviewHoverBrush.ImageSource = immediate;
            UpdatePreviewHoverCardLayout(w, h);
            PreviewHoverCard.Visibility = Visibility.Visible;
        }
        if (hoverPreviewCts == null)
            StartHdHoverFrameRequest();
        if (!hoverRefreshTimer.IsRunning) hoverRefreshTimer.Start();
    }

    private void StartHdHoverFrameRequest() => _ = TrackDashboardWork(RequestHdHoverFrameAsync());

    private void HidePreviewHover()
    {
        previewHovered = false;
        hoverShowTimer?.Stop();
        hoverRefreshTimer?.Stop();
        var cts = hoverPreviewCts;
        hoverPreviewCts = null;
        cts?.Cancel();
        if (PreviewHoverCard != null)
        {
            PreviewHoverCard.Visibility = Visibility.Collapsed;
        }
        RefreshMonitorFrameBrush();
    }

    private void UpdatePreviewHoverCardLayout(int imageWidth, int imageHeight)
    {
        double hostWidth = Body.ActualWidth > 0 ? Body.ActualWidth : 900;
        double hostHeight = Body.ActualHeight > 0 ? Body.ActualHeight : 680;
        double availableWidth = Math.Max(260, hostWidth - 138);
        double availableHeight = Math.Max(160, hostHeight - 28);
        double aspect = imageWidth > 0 && imageHeight > 0 ? (double)imageWidth / imageHeight : 16.0 / 9.0;

        double targetWidth = Math.Min(600.0, availableWidth);
        double targetHeight = targetWidth / aspect;
        if (targetHeight > availableHeight)
        {
            targetHeight = availableHeight;
            targetWidth = targetHeight * aspect;
        }

        PreviewHoverCard.Width = Math.Round(targetWidth) + 2;
        PreviewHoverCard.Height = Math.Round(targetHeight) + 2;
    }

    private async Task RequestHdHoverFrameAsync()
    {
        if (!previewHovered || current == null || cancellation == null || !stateVerified || state != VmState.Running)
            return;

        Guid vmId = current.Id;
        var mainCts = cancellation;
        int version = runtimeVersion;

        hoverPreviewCts?.Cancel();
        var cts = CancellationTokenSource.CreateLinkedTokenSource(mainCts.Token);
        hoverPreviewCts = cts;
        var token = cts.Token;

        try
        {
            var image = await AppBackend.Current.Query.CaptureScreenshotAsync(vmId, HdHoverMaxWidth, HdHoverMaxHeight).WaitAsync(token);
            if (stopped || token.IsCancellationRequested || !previewHovered || !IsCurrentPreview(vmId, mainCts, version))
                return;
            if (image == null) return;

            byte[] rawBytes = await Task.Run(image.CopyBytes, token);
            if (stopped || token.IsCancellationRequested || !previewHovered || !IsCurrentPreview(vmId, mainCts, version))
                return;
            if (IsBlankFrame(image, rawBytes))
            {
                ClearPreviewSignal();
                return;
            }

            byte[] hash = await Task.Run(() => SHA256.HashData(rawBytes), token);
            if (stopped || token.IsCancellationRequested || !previewHovered || !IsCurrentPreview(vmId, mainCts, version))
                return;

            if (lastHoverBitmap != null && lastHoverWidth == image.Width && lastHoverHeight == image.Height
                && lastHoverHash != null && hash.AsSpan().SequenceEqual(lastHoverHash))
            {
                if (PreviewHoverCard.Visibility != Visibility.Visible)
                {
                    PreviewHoverBrush.ImageSource = lastHoverBitmap;
                    UpdatePreviewHoverCardLayout(lastHoverWidth, lastHoverHeight);
                    PreviewHoverCard.Visibility = Visibility.Visible;
                }
                return;
            }

            ImageSource? decoded = await DecodeHoverBitmapAsync(image, token);
            if (decoded == null || stopped || token.IsCancellationRequested || !previewHovered || !IsCurrentPreview(vmId, mainCts, version))
                return;

            lastHoverBitmap = decoded;
            lastHoverHash = hash;
            lastHoverWidth = image.Width;
            lastHoverHeight = image.Height;
            PreviewHoverBrush.ImageSource = decoded;
            UpdatePreviewHoverCardLayout(image.Width, image.Height);
            PreviewHoverCard.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            Diagnostics.AppDiagnostics.Failure("VmPreview", "HoverCaptureFailed", error);
        }
        finally
        {
            if (ReferenceEquals(hoverPreviewCts, cts))
                hoverPreviewCts = null;
            cts.Dispose();
        }
    }

    private static async Task<ImageSource?> DecodeHoverBitmapAsync(VmScreenshotImage image, CancellationToken token)
    {
        if (image.IsEncoded)
        {
            byte[] jpeg = await Task.Run(image.CopyBytes, token);
            token.ThrowIfCancellationRequested();
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(jpeg);
                await writer.StoreAsync();
            }
            token.ThrowIfCancellationRequested();
            stream.Seek(0);
            var bmp = new BitmapImage();
            await bmp.SetSourceAsync(stream);
            return bmp;
        }

        byte[] bgra = await Task.Run(() => ConvertRgb565ToBgra32(image), token);
        token.ThrowIfCancellationRequested();
        var writeable = new WriteableBitmap(image.Width, image.Height);
        using (var pixelStream = writeable.PixelBuffer.AsStream())
        {
            pixelStream.Write(bgra, 0, bgra.Length);
        }
        writeable.Invalidate();
        return writeable;
    }

    private static byte[] ConvertRgb565ToBgra32(VmScreenshotImage image)
    {
        byte[] src = image.CopyBytes();
        int width = image.Width;
        int height = image.Height;
        int stride = image.Stride;
        var dst = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            int srcRow = y * stride;
            int dstRow = y * width * 4;
            for (int x = 0; x < width; x++)
            {
                ushort px = BinaryPrimitives.ReadUInt16LittleEndian(src.AsSpan(srcRow + x * 2, 2));
                int b5 = px & 31;
                int g6 = (px >> 5) & 63;
                int r5 = (px >> 11) & 31;
                int off = dstRow + x * 4;
                dst[off] = (byte)((b5 << 3) | (b5 >> 2));
                dst[off + 1] = (byte)((g6 << 2) | (g6 >> 4));
                dst[off + 2] = (byte)((r5 << 3) | (r5 >> 2));
                dst[off + 3] = 255;
            }
        }
        return dst;
    }

    internal static bool IsBlankFrame(VmScreenshotImage image, byte[]? rawBytes = null)
    {
        if (image.IsEncoded || image.Width <= 0 || image.Height <= 0) return false;
        byte[] bytes = rawBytes ?? image.CopyBytes();
        int width = image.Width;
        int height = image.Height;
        int stride = image.Stride;
        int minLength = checked((height - 1) * stride + width * 2);
        if (bytes.Length < minLength) return true;

        int stepX = width > 640 ? 2 : 1;
        int stepY = height > 480 ? 2 : 1;
        int sampled = 0;
        int litPixels = 0;

        for (int y = 0; y < height; y += stepY)
        {
            int row = y * stride;
            for (int x = 0; x < width; x += stepX)
            {
                sampled++;
                ushort px = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(row + x * 2, 2));
                if (px == 0) continue;
                int r = ((px >> 11) & 31) * 255 / 31;
                int g = ((px >> 5) & 63) * 255 / 63;
                int b = (px & 31) * 255 / 31;
                if (r > 18 || g > 18 || b > 18) litPixels++;
            }
        }

        return sampled == 0 || litPixels == 0 || litPixels * 4000 < sampled;
    }

    private async Task RunPreviewAsync(Guid id, CancellationTokenSource source)
    {
        Diagnostics.AppDiagnostics.Write("VmPreview", "Started", $"vmId={id:D}");
        var token = source.Token;
        long nextPoll = Stopwatch.GetTimestamp();
        bool hasLiveSignal = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (await WaitWhileHiddenAsync(token))
                    nextPoll = Stopwatch.GetTimestamp();
                int version = runtimeVersion;
                if (IsCurrentPreview(id, source, version))
                {
                    try
                    {
                        // Bound the wait on token so leaving or switching VMs never blocks on screenshot capture.
                        var image = await AppBackend.Current.Query.CaptureScreenshotAsync(id, SmallPreviewWidth, SmallPreviewHeight).WaitAsync(token);
                        token.ThrowIfCancellationRequested();
                        if (IsCurrentPreview(id, source, version))
                        {
                            if (image == null || await Task.Run(() => IsBlankFrame(image), token))
                            {
                                hasLiveSignal = false;
                                ClearPreviewSignal();
                            }
                            else
                            {
                                hasLiveSignal = true;
                                var jpeg = await Task.Run(image.EncodeJpeg, token);
                                token.ThrowIfCancellationRequested();
                                if (lastPreviewJpeg != null && jpeg.AsSpan().SequenceEqual(lastPreviewJpeg))
                                {
                                    if (PreviewBorder.Visibility != Visibility.Visible)
                                        PreviewBorder.Visibility = Visibility.Visible;
                                }
                                else
                                {
                                    using var stream = new InMemoryRandomAccessStream();
                                    using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
                                    {
                                        writer.WriteBytes(jpeg);
                                        await writer.StoreAsync();
                                    }
                                    token.ThrowIfCancellationRequested();
                                    stream.Seek(0);
                                    var bitmap = new BitmapImage();
                                    await bitmap.SetSourceAsync(stream);
                                    token.ThrowIfCancellationRequested();
                                    if (IsCurrentPreview(id, source, version))
                                    {
                                        lastPreviewJpeg = jpeg;
                                        lastPreviewWidth = image.Width;
                                        lastPreviewHeight = image.Height;
                                        ShowPreviewSignal(bitmap);
                                        if (previewHovered && lastHoverBitmap == null && PreviewHoverCard.Visibility != Visibility.Visible)
                                        {
                                            PreviewHoverBrush.ImageSource = bitmap;
                                            UpdatePreviewHoverCardLayout(lastPreviewWidth, lastPreviewHeight);
                                            PreviewHoverCard.Visibility = Visibility.Visible;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception error)
                    {
                        Diagnostics.AppDiagnostics.Failure("VmPreview", "CaptureFailed", error);
                        if (IsCurrentPreview(id, source, version)) ShowError(L10n.Format("Dash_PreviewReadError", current?.Name ?? string.Empty), detail: CoreMessageResolver.ResolveException(error));
                    }
                }
                nextPoll = await WaitForNextPollAsync(nextPoll, hasLiveSignal ? PreviewInterval : PreviewStandbyInterval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Changing the selection stops preview polling.
        }
        finally { Diagnostics.AppDiagnostics.Write("VmPreview", "Stopped", $"vmId={id:D}"); }
    }

#if DEBUG
    internal Task ShowMemorySnapshotAsync(long minMiB = 2048, long maxMiB = 1048576)
    {
        SelectOverviewResource("mem");
        memDynamicEnabled = true;
        memMinMiB = minMiB;
        memMaxMiB = maxMiB;
        memPressurePercent ??= 83;
        memDemandMiB ??= 2458;
        stateVerified = true;
        state = VmState.Running;
        lastMemoryKvState = null;
        RenderMemoryKvCard();
        UpdateOverviewDetailHeader();
        return Task.CompletedTask;
    }

    internal Task ShowFixedMemorySnapshotAsync()
    {
        SelectOverviewResource("mem");
        memDynamicEnabled = false;
        memPressurePercent ??= 98;
        memDemandMiB ??= 3011;
        stateVerified = true;
        state = VmState.Running;
        lastMemoryKvState = null;
        RenderMemoryKvCard();
        UpdateOverviewDetailHeader();
        return Task.CompletedTask;
    }

    internal async Task ShowGpuSelectSnapshotAsync(string key)
    {
        // The preceding fixture stops its view. Reopen the tab before exercising the picker.
        if (activeTopKey != "overview") await NavigatePageAsync(0);
        await JumpToSettingsAsync("devices", key == "vm-npu-empty" ? "npu" : "gpu");
        var gpuView = SettingsHost.Content as Settings.Gpu.VmGpuSettingsView
            ?? (SettingsHost.Content as Microsoft.UI.Xaml.Controls.ScrollViewer)?.Content as Settings.Gpu.VmGpuSettingsView;
        if (gpuView != null)
            await gpuView.ShowDebugSelectionSnapshotAsync(key);
    }

    internal async Task ShowGpuDeploymentSnapshotAsync(string stage)
    {
        OpenTopTab("devices", "gpu");
        var gpuView = SettingsHost.Content as Settings.Gpu.VmGpuSettingsView
            ?? (SettingsHost.Content as Microsoft.UI.Xaml.Controls.ScrollViewer)?.Content as Settings.Gpu.VmGpuSettingsView;
        if (gpuView != null)
            await gpuView.ShowDebugDeploymentSnapshotAsync(stage);
    }

    internal async Task ShowTabForSnapshotAsync(string topKey, string? subKey = null)
    {
        await JumpToSettingsAsync(topKey, subKey);
        if (string.Equals(topKey, "devices", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(subKey, "gpu", StringComparison.OrdinalIgnoreCase))
        {
            var gpuView = SettingsHost.Content as Settings.Gpu.VmGpuSettingsView
                ?? (SettingsHost.Content as Microsoft.UI.Xaml.Controls.ScrollViewer)?.Content as Settings.Gpu.VmGpuSettingsView;
            gpuView?.ShowDebugOverviewSnapshot();
        }
        await Task.Delay(450);
        if (settingsWork.Count > 0)
        {
            try { await Task.WhenAll(settingsWork.ToArray()).WaitAsync(TimeSpan.FromSeconds(5)); }
            catch { }
        }
    }

    internal Task ShowPreviewHoverSnapshotAsync()
    {
        ImageSource? source = lastHoverBitmap ?? PreviewBrush.ImageSource ?? CreateDebugSyntheticScreenBitmap(1280, 720);
        int width = lastHoverWidth > 0 ? lastHoverWidth : 1280;
        int height = lastHoverHeight > 0 ? lastHoverHeight : 720;

        SystemIconPanel.Visibility = Visibility.Collapsed;
        MonitorPreview.Visibility = Visibility.Visible;
        ShowPreviewSignal(source);

        previewHovered = true;
        RefreshMonitorFrameBrush();
        PreviewHoverBrush.ImageSource = source;
        UpdatePreviewHoverCardLayout(width, height);
        PreviewHoverCard.Visibility = Visibility.Visible;
        return Task.CompletedTask;
    }

    internal Task ShowPreviewStandbySnapshotAsync()
    {
        SystemIconPanel.Visibility = Visibility.Collapsed;
        MonitorPreview.Visibility = Visibility.Visible;
        ClearPreviewSignal();
        return Task.CompletedTask;
    }

    private static WriteableBitmap CreateDebugSyntheticScreenBitmap(int width, int height)
    {
        var dst = new byte[checked(width * height * 4)];
        for (int y = 0; y < height; y++)
        {
            double ny = (double)y / height;
            for (int x = 0; x < width; x++)
            {
                double nx = (double)x / width;
                byte b = (byte)Math.Clamp(43 + (int)(nx * 46) + (int)(Math.Sin(ny * Math.PI) * 32), 0, 255);
                byte g = (byte)Math.Clamp(21 + (int)(nx * 24) + (int)(Math.Sin(ny * Math.PI) * 18), 0, 255);
                byte r = (byte)Math.Clamp(7 + (int)(nx * 10), 0, 255);

                // Centered mock terminal panel + bottom taskbar strip
                if (x >= 170 && x < 1110 && y >= 92 && y < 584)
                {
                    if (y < 138)
                    {
                        r = 30; g = 36; b = 48;
                    }
                    else
                    {
                        r = 20; g = 24; b = 32;
                    }
                    if (x == 170 || x == 1109 || y == 92 || y == 583)
                    {
                        r = 76; g = 110; b = 160;
                    }
                    else if (y >= 174 && y < 184 && x >= 210 && x < 720)
                    {
                        r = 229; g = 231; b = 235;
                    }
                    else if ((y >= 220 && y < 228 || y >= 256 && y < 264 || y >= 292 && y < 300 || y >= 328 && y < 336) && x >= 210 && x < 640)
                    {
                        r = 96; g = 165; b = 250;
                    }
                    else if (y >= 364 && y < 372 && x >= 210 && x < 760)
                    {
                        r = 52; g = 211; b = 153;
                    }
                }
                else if (y >= 656)
                {
                    r = 16; g = 20; b = 28;
                    if (y >= 672 && y < 700 && x >= 556 && x < 584)
                    {
                        r = 76; g = 194; b = 255;
                    }
                }

                int off = (y * width + x) * 4;
                dst[off] = b;
                dst[off + 1] = g;
                dst[off + 2] = r;
                dst[off + 3] = 255;
            }
        }
        var wb = new WriteableBitmap(width, height);
        using (var stream = wb.PixelBuffer.AsStream())
        {
            stream.Write(dst, 0, dst.Length);
        }
        wb.Invalidate();
        return wb;
    }
#endif
}
