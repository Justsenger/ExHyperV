using ExHyperV.App.UI.Shared.Appearance;
using ExHyperV.Models;
using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.VirtualMachines.Console;

internal readonly record struct CursorScaleMetrics(
    int Width,
    int Height,
    int HotX,
    int HotY,
    double DipWidth,
    double DipHeight,
    double DipHotX,
    double DipHotY);

internal sealed class ConsoleWindowResizeTracker
{
    internal const int Tolerance = 12;
    private readonly List<PendingResize> pending = [];
    private readonly record struct PendingResize(int FromW, int FromH, int ToW, int ToH, long ExpiresAt, bool Settled);

    internal void Clear() => pending.Clear();

    internal void Track(int fromW, int fromH, int toW, int toH, long expiresAt)
    {
        if (toW <= 0 || toH <= 0) return;
        int safeFromW = fromW > 0 ? fromW : toW;
        int safeFromH = fromH > 0 ? fromH : toH;
        pending.Add(new(safeFromW, safeFromH, toW, toH, expiresAt, Settled: false));
        if (pending.Count > 16) pending.RemoveRange(0, pending.Count - 8);
    }

    internal bool TryConsume(int actualW, int actualH, long now)
    {
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            if (pending[i].Settled && now > pending[i].ExpiresAt)
                pending.RemoveAt(i);
        }

        int matched = pending.FindIndex(expected => Matches(expected, actualW, actualH, now));
        if (matched < 0)
        {
            pending.Clear();
            return false;
        }

        var hit = pending[matched];
        if (matched > 0) pending.RemoveRange(0, matched);
        bool reachedTarget = Math.Abs(actualW - hit.ToW) <= Tolerance && Math.Abs(actualH - hit.ToH) <= Tolerance;
        if (reachedTarget)
        {
            if (now <= hit.ExpiresAt)
                pending[0] = new(hit.ToW, hit.ToH, hit.ToW, hit.ToH, hit.ExpiresAt, Settled: true);
            else
                pending.RemoveAt(0);
        }
        return true;
    }

    private static bool Matches(PendingResize expected, int actualW, int actualH, long now)
    {
        if (Math.Abs(actualW - expected.ToW) <= Tolerance &&
            Math.Abs(actualH - expected.ToH) <= Tolerance)
            return !expected.Settled || now <= expected.ExpiresAt;
        if (expected.Settled || now > expected.ExpiresAt) return false;
        int minW = Math.Min(expected.FromW, expected.ToW) - Tolerance;
        int maxW = Math.Max(expected.FromW, expected.ToW) + Tolerance;
        int minH = Math.Min(expected.FromH, expected.ToH) - Tolerance;
        int maxH = Math.Max(expected.FromH, expected.ToH) + Tolerance;
        return actualW >= minW && actualW <= maxW && actualH >= minH && actualH <= maxH;
    }
}

internal static class ConsoleDisplayPolicy
{
    private const int DefaultCursorBaseSize = 32;
    private const int ReferenceDesktopWidth = 960;
    private const ulong MaxFrameBufferBytes = 64UL * 1024 * 1024 - 64;
    private static readonly int[] ScaleSteps = [300, 250, 225, 200, 175, 150, 125, 100];

    internal static ConsoleEnhancedQuality NormalizeEnhancedQualityPreference(ConsoleEnhancedQuality preference) =>
        AppearanceSettings.NormalizeEnhancedQualityPreference(preference);

    internal static ConsoleEnhancedQuality ResolveEnhancedQuality(ConsoleEnhancedQuality preference, bool hasDisplayGpu) =>
        !hasDisplayGpu
            ? ConsoleEnhancedQuality.Balanced
            : NormalizeEnhancedQualityPreference(preference) == ConsoleEnhancedQuality.Quality
                ? ConsoleEnhancedQuality.Quality
                : ConsoleEnhancedQuality.FrameRate;

    internal static bool HasDisplayGpuPartition(VmQueryRow? settings)
    {
        if (settings == null) return false;
        var gpuAssignments = settings.GetCollection(VmQueryCollection.GpuAssignments);
        if (gpuAssignments.Rows.Count == 0) return false;
        foreach (var row in gpuAssignments.Rows)
        {
            if (row.Get(VmGpuFields.DeviceKind) is not { HasValue: true, Value: GpuDeviceKind.Npu })
                return true;
        }
        return false;
    }

    internal static int HostDisplayScalePercent(double rasterizationScale)
    {
        double safe = rasterizationScale > 0 ? rasterizationScale : 1.0;
        return Math.Clamp((int)Math.Round(safe * 4.0) * 25, 100, 300);
    }

    internal static uint ResolveDesktopScale(int width, int requestedDesktopScale, double hostRasterizationScale)
    {
        if (requestedDesktopScale >= 100)
            return (uint)Math.Clamp(requestedDesktopScale, 100, 500);

        int hostPercent = HostDisplayScalePercent(hostRasterizationScale);
        int safeWidth = Math.Max(320, width);
        foreach (int step in ScaleSteps)
        {
            if (step <= hostPercent && (long)safeWidth * 100 >= (long)step * ReferenceDesktopWidth)
                return (uint)step;
        }
        return 100u;
    }

    internal static (int Width, int Height, uint Scale) GuestDisplayTarget(
        int width, int height, uint scale, bool localScale)
    {
        if (!localScale || scale <= 100) return (width, height, scale);
        // Fit the smaller frame to the same viewport. Keep even dimensions and the
        // aspect ratio when the minimum usable desktop size limits magnification.
        double ratio = Math.Max(100.0 / scale, Math.Max(320.0 / width, 200.0 / height));
        var size = ClampBufferBytes((int)Math.Round(width * ratio), (int)Math.Round(height * ratio));
        return (size.Width, size.Height, 100u);
    }

    internal static (int Width, int Height) ComputeDefaultAutoSize(double rasterizationScale, (int Width, int Height) aspect)
    {
        double scale = rasterizationScale > 0 ? rasterizationScale : 1.0;
        int w = Math.Clamp(((int)Math.Round(1024.0 * scale)) & ~1, 1024, 8192);
        int aw = Math.Max(1, aspect.Width);
        int ah = Math.Max(1, aspect.Height);
        int h = Math.Clamp(((int)Math.Round(w * (double)ah / aw)) & ~1, 200, 8192);
        return ClampBufferBytes(w, h);
    }

    internal static bool TryComputeViewportPixelSize(double viewportDipWidth, double viewportDipHeight, double rasterizationScale, out int width, out int height)
    {
        width = height = 0;
        if (viewportDipWidth <= 0 || viewportDipHeight <= 0) return false;
        double scale = rasterizationScale > 0 ? rasterizationScale : 1.0;
        int rawW = (int)Math.Floor(viewportDipWidth * scale + 0.05);
        int rawH = (int)Math.Floor(viewportDipHeight * scale + 0.05);
        if (rawW <= 0 || rawH <= 0) return false;
        (width, height) = ClampBufferBytes(rawW, rawH);
        return true;
    }

    internal static (int Width, int Height) ComputeDynamicDisplaySize(int viewportWidth, int viewportHeight, int maxWidth, int maxHeight)
    {
        int safeMaxW = Math.Clamp(maxWidth > 0 ? maxWidth & ~1 : 3840, 640, 8192);
        int safeMaxH = Math.Clamp(maxHeight > 0 ? maxHeight & ~1 : 2160, 480, 8192);
        int w = Math.Clamp(viewportWidth & ~1, 640, safeMaxW);
        int h = Math.Clamp(viewportHeight & ~1, 480, safeMaxH);
        (w, h) = ClampBufferBytes(w, h);
        return (Math.Max(640, w), Math.Max(480, h));
    }

    internal static (int Width, int Height) SnapDynamicDisplaySize(int width, int height,
        IReadOnlyList<(int Width, int Height)> presets, int tolerance = 4, int maxWidth = 8192, int maxHeight = 8192)
    {
        var best = ComputeDynamicDisplaySize(width, height, maxWidth, maxHeight);
        (long Squared, long Manhattan, long NegativeArea) bestRank = (long.MaxValue, long.MaxValue, 0);
        foreach (var mode in presets)
        {
            long dx = Math.Abs((long)mode.Width - width), dy = Math.Abs((long)mode.Height - height);
            if (dx > tolerance || dy > tolerance ||
                ComputeDynamicDisplaySize(mode.Width, mode.Height, maxWidth, maxHeight) != mode) continue;

            var rank = (dx * dx + dy * dy, dx + dy, -(long)mode.Width * mode.Height);
            if (rank.CompareTo(bestRank) >= 0) continue;
            best = mode;
            bestRank = rank;
        }
        return best;
    }

    private static (int Width, int Height) ClampBufferBytes(int rawW, int rawH)
    {
        if ((ulong)rawW * (ulong)rawH * 4UL > MaxFrameBufferBytes)
        {
            double shrink = Math.Sqrt(MaxFrameBufferBytes / ((double)rawW * rawH * 4.0));
            rawW = (int)Math.Floor(rawW * shrink);
            rawH = (int)Math.Floor(rawH * shrink);
        }
        return (Math.Clamp(rawW & ~1, 320, 8192), Math.Clamp(rawH & ~1, 200, 8192));
    }

    internal static (int Width, int Height) ComputeRestoredViewportSize(
        int frameW, int frameH, double rasterizationScale, bool matchFramePixels,
        int minViewW, int maxViewW, int minViewH, int maxViewH)
    {
        double scale = rasterizationScale > 0 ? rasterizationScale : 1.0;
        int targetW = matchFramePixels ? frameW : (int)Math.Round(1024 * scale);
        int viewW = Math.Clamp(targetW, minViewW, maxViewW);
        int viewH = (int)Math.Round(viewW * (double)frameH / frameW);
        if (viewH > maxViewH)
        {
            viewH = maxViewH;
            viewW = Math.Clamp((int)Math.Round(viewH * (double)frameW / frameH), minViewW, maxViewW);
            viewH = Math.Clamp((int)Math.Round(viewW * (double)frameH / frameW), minViewH, maxViewH);
        }
        else if (viewH < minViewH)
        {
            viewH = minViewH;
            viewW = Math.Clamp((int)Math.Round(viewH * (double)frameW / frameH), minViewW, maxViewW);
        }
        return (viewW, viewH);
    }

    internal static (double Width, double Height) ComputeSurfaceDipSize(
        int frameW, int frameH, double viewportDipW, double viewportDipH,
        double rasterScale, int zoom, bool fitToViewport, bool preferExactPixelMatch)
    {
        double safeScale = rasterScale > 0 ? rasterScale : 1.0;
        if (fitToViewport && preferExactPixelMatch)
        {
            double exactDipW = frameW / safeScale;
            double exactDipH = frameH / safeScale;
            double diffPxW = (viewportDipW - exactDipW) * safeScale;
            double diffPxH = (viewportDipH - exactDipH) * safeScale;
            if (diffPxW is >= -0.05 and <= 4.5 && diffPxH is >= -0.05 and <= 4.5)
                return (exactDipW, exactDipH);
        }

        double factor = fitToViewport
            ? Math.Min(viewportDipW / frameW, viewportDipH / frameH)
            : zoom / (100.0 * safeScale);
        double width = frameW * factor;
        double height = frameH * factor;
        if (fitToViewport && Math.Abs(width - viewportDipW) <= 1.5 && Math.Abs(height - viewportDipH) <= 1.5)
        {
            width = viewportDipW;
            height = viewportDipH;
        }
        return (width, height);
    }

    internal static double ComputeHostCursorFactor(double hostRasterScale, int systemMetricsCursorPx, int cursorBaseSize)
    {
        double safeScale = hostRasterScale > 0 ? hostRasterScale : 1.0;
        double dpiCursorPx = systemMetricsCursorPx >= 16 ? systemMetricsCursorPx : DefaultCursorBaseSize * safeScale;
        int normalizedBase = cursorBaseSize is >= 16 and <= 256 ? cursorBaseSize : DefaultCursorBaseSize;
        return (dpiCursorPx / DefaultCursorBaseSize) * ((double)normalizedBase / DefaultCursorBaseSize);
    }

    internal static double ComputeNativeCursorCreationFactor(
        double monitorCursorFactor,
        int monitorMetricsCursorPx,
        int systemMetricsCursorPx,
        bool threadScalingDisabled)
    {
        if (threadScalingDisabled || monitorMetricsCursorPx < 16 || systemMetricsCursorPx < 16)
            return monitorCursorFactor;
        // Without SetThreadCursorCreationScaling(CURSOR_CREATION_SCALING_NONE), WinUI's
        // CreateFromHCursor -> CopyImage -> CreateDpiCursors rescales custom cursors by
        // (monitorMetricsCursorPx / systemMetricsCursorPx) assuming System DPI authoring.
        return monitorCursorFactor * ((double)systemMetricsCursorPx / monitorMetricsCursorPx);
    }

    internal static double EstimateGuestCursorFactor(int width, int height, double fallbackGuestScale)
    {
        if (width == height && width >= DefaultCursorBaseSize && width % 8 == 0)
            return (double)width / DefaultCursorBaseSize;
        // Windows cursor shadow (SPI_SETCURSORSHADOW) expands standard 8px-step DPI cursors by (+9, +7)
        // (e.g. 32->41x39, 48->57x55, 64->73x71) or symmetric (+6, +6) (e.g. 32->38x38, 64->70x70).
        if (width - height == 2 && width >= DefaultCursorBaseSize + 9 && (width - 9) % 8 == 0)
            return (double)(width - 9) / DefaultCursorBaseSize;
        if (width == height && width >= DefaultCursorBaseSize + 6 && (width - 6) % 8 == 0)
            return (double)(width - 6) / DefaultCursorBaseSize;
        if (width < DefaultCursorBaseSize && height < DefaultCursorBaseSize)
            return 1.0;

        double fallback = fallbackGuestScale > 0.5 ? fallbackGuestScale : 1.0;
        int maxDim = Math.Max(width, height);
        if (fallback <= 1.0 && maxDim > DefaultCursorBaseSize + 10)
            return Math.Max(fallback, (double)maxDim / (DefaultCursorBaseSize + 8));
        return fallback;
    }

    internal static CursorScaleMetrics ComputeCursorMetrics(
        int width, int height, int hotX, int hotY,
        double hostRasterScale, double hostCursorFactor, double fallbackGuestScale)
    {
        double safeRaster = hostRasterScale > 0 ? hostRasterScale : 1.0;
        double guestFactor = EstimateGuestCursorFactor(width, height, fallbackGuestScale);
        double pixelFactor = hostCursorFactor / guestFactor;

        int dstW = Math.Clamp((int)Math.Round(width * pixelFactor), 1, 384);
        int dstH = Math.Clamp((int)Math.Round(height * pixelFactor), 1, 384);
        int dstHotX = Math.Clamp((int)Math.Round(hotX * ((double)dstW / width)), 0, dstW - 1);
        int dstHotY = Math.Clamp((int)Math.Round(hotY * ((double)dstH / height)), 0, dstH - 1);

        double dipFactor = pixelFactor / safeRaster;
        return new(dstW, dstH, dstHotX, dstHotY,
            width * dipFactor, height * dipFactor,
            hotX * dipFactor, hotY * dipFactor);
    }

    internal static byte[] ScaleBgraCursor(int srcW, int srcH, ReadOnlySpan<byte> srcBgra, int dstW, int dstH)
    {
        if (srcW == dstW && srcH == dstH)
            return srcBgra.ToArray();

        byte[] dst = new byte[dstW * dstH * 4];
        for (int dy = 0; dy < dstH; dy++)
        {
            double sy = Math.Clamp(((dy + 0.5) * srcH / dstH) - 0.5, 0.0, srcH - 1.0);
            int y0 = (int)Math.Floor(sy);
            int y1 = Math.Min(y0 + 1, srcH - 1);
            double fy = sy - y0;
            double wy0 = 1.0 - fy;

            int dstRow = dy * dstW * 4;
            int srcRow0 = y0 * srcW * 4;
            int srcRow1 = y1 * srcW * 4;

            for (int dx = 0; dx < dstW; dx++)
            {
                double sx = Math.Clamp(((dx + 0.5) * srcW / dstW) - 0.5, 0.0, srcW - 1.0);
                int x0 = (int)Math.Floor(sx);
                int x1 = Math.Min(x0 + 1, srcW - 1);
                double fx = sx - x0;
                double wx0 = 1.0 - fx;

                double w00 = wx0 * wy0;
                double w10 = fx * wy0;
                double w01 = wx0 * fy;
                double w11 = fx * fy;

                int i00 = srcRow0 + x0 * 4;
                int i10 = srcRow0 + x1 * 4;
                int i01 = srcRow1 + x0 * 4;
                int i11 = srcRow1 + x1 * 4;

                double a00 = srcBgra[i00 + 3], a10 = srcBgra[i10 + 3], a01 = srcBgra[i01 + 3], a11 = srcBgra[i11 + 3];
                double outA = a00 * w00 + a10 * w10 + a01 * w01 + a11 * w11;
                int outIdx = dstRow + dx * 4;
                if (outA <= 0.5) continue;

                // Blend in premultiplied space so transparent edges cannot bleed dark RGB fringes.
                double pw00 = (a00 / 255.0) * w00;
                double pw10 = (a10 / 255.0) * w10;
                double pw01 = (a01 / 255.0) * w01;
                double pw11 = (a11 / 255.0) * w11;

                double pb = srcBgra[i00] * pw00 + srcBgra[i10] * pw10 + srcBgra[i01] * pw01 + srcBgra[i11] * pw11;
                double pg = srcBgra[i00 + 1] * pw00 + srcBgra[i10 + 1] * pw10 + srcBgra[i01 + 1] * pw01 + srcBgra[i11 + 1] * pw11;
                double pr = srcBgra[i00 + 2] * pw00 + srcBgra[i10 + 2] * pw10 + srcBgra[i01 + 2] * pw01 + srcBgra[i11 + 2] * pw11;

                double invAlpha = 255.0 / outA;
                dst[outIdx] = (byte)Math.Clamp((int)Math.Round(pb * invAlpha), 0, 255);
                dst[outIdx + 1] = (byte)Math.Clamp((int)Math.Round(pg * invAlpha), 0, 255);
                dst[outIdx + 2] = (byte)Math.Clamp((int)Math.Round(pr * invAlpha), 0, 255);
                dst[outIdx + 3] = (byte)Math.Clamp((int)Math.Round(outA), 1, 255);
            }
        }
        return dst;
    }

    internal const int BlankProbePointCount = 12;

    internal static void GetBlankProbeCoordinates(int width, int height, Span<(int X, int Y)> points)
    {
        int maxX = Math.Max(0, width - 1);
        int maxY = Math.Max(0, height - 1);
        int x0 = Math.Clamp(width / 6, 0, maxX);
        int x1 = Math.Clamp(width / 2, 0, maxX);
        int x2 = Math.Clamp((width * 5) / 6, 0, maxX);
        int y0 = Math.Clamp(height / 6, 0, maxY);
        int y1 = Math.Clamp(height / 2, 0, maxY);
        int y2 = Math.Clamp((height * 5) / 6, 0, maxY);
        int yTaskbar = Math.Clamp(height - Math.Max(8, height / 48), 0, maxY);

        points[0] = (x0, y0);
        points[1] = (x1, y0);
        points[2] = (x2, y0);
        points[3] = (x0, y1);
        points[4] = (x1, y1);
        points[5] = (x2, y1);
        points[6] = (x0, y2);
        points[7] = (x1, y2);
        points[8] = (x2, y2);
        points[9] = (x0, yTaskbar);
        points[10] = (x1, yTaskbar);
        points[11] = (x2, yTaskbar);
    }

    internal static bool IsTransitionalBlankBgraSamples(ReadOnlySpan<byte> bgraSamples)
    {
        int count = bgraSamples.Length / 4;
        if (count == 0) return false;

        int minB = 255, maxB = 0;
        int minG = 255, maxG = 0;
        int minR = 255, maxR = 0;
        for (int i = 0; i < count; i++)
        {
            int offset = i * 4;
            int b = bgraSamples[offset];
            int g = bgraSamples[offset + 1];
            int r = bgraSamples[offset + 2];
            if (b < minB) minB = b;
            if (b > maxB) maxB = b;
            if (g < minG) minG = g;
            if (g > maxG) maxG = g;
            if (r < minR) minR = r;
            if (r > maxR) maxR = r;
        }

        int maxChannel = Math.Max(maxR, Math.Max(maxG, maxB));
        if (maxChannel <= 4) return true;
        int spread = Math.Max(maxR - minR, Math.Max(maxG - minG, maxB - minB));
        return maxChannel <= 20 && spread <= 4;
    }

    internal static bool IsTransitionalBlankFrame(int width, int height, int stride, ReadOnlySpan<byte> pixels)
    {
        if (width < 8 || height < 8 || stride < width * 4 || pixels.Length < (long)(height - 1) * stride + width * 4)
            return false;

        Span<(int X, int Y)> points = stackalloc (int X, int Y)[BlankProbePointCount];
        GetBlankProbeCoordinates(width, height, points);
        Span<byte> samples = stackalloc byte[BlankProbePointCount * 4];
        for (int i = 0; i < BlankProbePointCount; i++)
        {
            int srcOffset = points[i].Y * stride + points[i].X * 4;
            int dstOffset = i * 4;
            samples[dstOffset] = pixels[srcOffset];
            samples[dstOffset + 1] = pixels[srcOffset + 1];
            samples[dstOffset + 2] = pixels[srcOffset + 2];
            samples[dstOffset + 3] = pixels[srcOffset + 3];
        }
        return IsTransitionalBlankBgraSamples(samples);
    }
}
