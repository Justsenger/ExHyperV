using System.Runtime.InteropServices;
using ExHyperV.Infrastructure.Interop;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed record ConsoleCropRect(int X, int Y, int Width, int Height);

public sealed record ConsoleClickMarker(int X, int Y);

public sealed record ConsoleScreenMark(
    int MarkId,
    string Text,
    int X,
    int Y,
    int Width,
    int Height,
    int CenterX,
    int CenterY,
    string Kind = "text",
    int GuestCenterX = 0,
    int GuestCenterY = 0);

public sealed record ConsoleImageOptions(
    string Format = "jpeg",
    int Quality = 85,
    int? MaxWidth = 1280,
    ConsoleCropRect? Crop = null,
    bool ShowGrid = false,
    IReadOnlyList<ConsoleScreenMark>? Marks = null,
    ConsoleClickMarker? LastClick = null);

public sealed record EncodedConsoleImage(
    byte[] Bytes,
    string MimeType,
    int GuestWidth,
    int GuestHeight,
    int ImageWidth,
    int ImageHeight,
    int CropX,
    int CropY,
    int CropWidth,
    int CropHeight,
    long FrameSequence,
    bool GridOverlay,
    bool IsBlank,
    bool MarksOverlay = false);

internal static partial class ConsoleImageEncoder
{
    private const int UnitPixel = 2;
    private const int CompositingModeSourceOver = 0;
    private const int TextRenderingHintClearTypeGridFit = 5;

    public static bool IsBlankFrame(ConsoleFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ReadOnlySpan<byte> pixels = frame.Pixels;
        if (frame.Width <= 0 || frame.Height <= 0 || pixels.Length < 4) return true;

        // Pick the majority color from 5 anchor points so neither a (0,0) mouse cursor nor a center spinner skews the baseline.
        (int ax, int ay)[] anchors =
        [
            (frame.Width / 4, frame.Height / 4),
            (frame.Width * 3 / 4, frame.Height / 4),
            (frame.Width / 2, frame.Height / 2),
            (frame.Width / 4, frame.Height * 3 / 4),
            (frame.Width * 3 / 4, frame.Height * 3 / 4)
        ];
        byte b0 = 0, g0 = 0, r0 = 0;
        int bestVotes = -1;
        const int channelTolerance = 8;
        foreach (var (ax, ay) in anchors)
        {
            int off = ay * frame.Stride + ax * 4;
            byte cb = pixels[off], cg = pixels[off + 1], cr = pixels[off + 2];
            int votes = 0;
            foreach (var (ox, oy) in anchors)
            {
                int o = oy * frame.Stride + ox * 4;
                if (Math.Abs(pixels[o] - cb) <= channelTolerance
                    && Math.Abs(pixels[o + 1] - cg) <= channelTolerance
                    && Math.Abs(pixels[o + 2] - cr) <= channelTolerance)
                    votes++;
            }
            if (votes > bestVotes) { bestVotes = votes; b0 = cb; g0 = cg; r0 = cr; }
        }

        int stepX = Math.Max(1, frame.Width / 64);
        int stepY = Math.Max(1, frame.Height / 36);
        int diffCount = 0;
        const int maxIsolatedDiffs = 2;
        for (int y = 0; y < frame.Height; y += stepY)
        {
            int row = y * frame.Stride;
            for (int x = 0; x < frame.Width; x += stepX)
            {
                int offset = row + x * 4;
                if (Math.Abs(pixels[offset] - b0) > channelTolerance
                    || Math.Abs(pixels[offset + 1] - g0) > channelTolerance
                    || Math.Abs(pixels[offset + 2] - r0) > channelTolerance)
                {
                    if (++diffCount > maxIsolatedDiffs)
                    {
                        GC.KeepAlive(frame);
                        return false;
                    }
                }
            }
        }
        GC.KeepAlive(frame);
        return true;
    }

    public static EncodedConsoleImage Encode(ConsoleFrame frame, ConsoleImageOptions? options = null, bool? precomputedIsBlank = null)
    {
        ArgumentNullException.ThrowIfNull(frame);
        options ??= new ConsoleImageOptions();

        string format = (options.Format ?? "jpeg").Trim().ToLowerInvariant();
        bool isJpeg = format switch
        {
            "jpeg" or "jpg" => true,
            "png" => false,
            _ => throw new ArgumentException(Mcp.Localization.L.Get("Err_ImageFormatInvalid"))
        };

        if (options.Quality is < 10 or > 100)
            throw new ArgumentException(Mcp.Localization.L.Get("Err_JpegQualityRange"));

        int cropX = 0;
        int cropY = 0;
        int cropW = frame.Width;
        int cropH = frame.Height;
        if (options.Crop is { } crop)
        {
            if (crop.X < 0 || crop.Y < 0 || crop.Width <= 0 || crop.Height <= 0
                || (long)crop.X + crop.Width > frame.Width || (long)crop.Y + crop.Height > frame.Height)
            {
                throw new ArgumentException(Mcp.Localization.L.Format("Err_CropOutOfBounds", frame.Width, frame.Height));
            }
            cropX = crop.X;
            cropY = crop.Y;
            cropW = crop.Width;
            cropH = crop.Height;
        }

        int imageW = cropW;
        int imageH = cropH;
        if (options.MaxWidth is int maxW and > 0)
        {
            if (maxW < 16)
                throw new ArgumentException(Mcp.Localization.L.Get("Err_MaxWidthTooSmall"));
            if (cropW > maxW)
            {
                imageW = maxW;
                imageH = Math.Max(1, (int)Math.Round((double)cropH * maxW / cropW));
            }
        }
        else if (options.MaxWidth is < 0)
        {
            throw new ArgumentException(Mcp.Localization.L.Get("Err_MaxWidthNegative"));
        }

        bool isBlank = precomputedIsBlank ?? IsBlankFrame(frame);
        bool hasMarks = options.Marks is { Count: > 0 };
        bool hasClick = options.LastClick is not null;
        Action<nint>? overlay = (options.ShowGrid || hasMarks || hasClick)
            ? graphics =>
            {
                if (options.ShowGrid && imageW >= 64 && imageH >= 64)
                    DrawNormalizedGrid(graphics, frame.Width, frame.Height, cropX, cropY, cropW, cropH, imageW, imageH);
                if (hasMarks && imageW >= 32 && imageH >= 32)
                    DrawMarks(graphics, options.Marks!, cropX, cropY, cropW, cropH, imageW, imageH);
                if (hasClick && imageW >= 32 && imageH >= 32)
                    DrawLastClickCrosshair(graphics, options.LastClick!, cropX, cropY, cropW, cropH, imageW, imageH);
            }
            : null;

        byte[] encoded = WindowsImageCodec.CropAndEncodeBgra32(
            frame.Pixels, frame.Width, frame.Height, frame.Stride,
            cropX, cropY, cropW, cropH, imageW, imageH,
            isJpeg, options.Quality, overlay);
        GC.KeepAlive(frame);

        return new EncodedConsoleImage(
            encoded,
            isJpeg ? "image/jpeg" : "image/png",
            frame.Width,
            frame.Height,
            imageW,
            imageH,
            cropX,
            cropY,
            cropW,
            cropH,
            frame.Sequence,
            options.ShowGrid,
            isBlank,
            hasMarks);
    }

    public static byte[] EncodeDibAsPng(byte[] dib, int? maxWidth = null)
    {
        if (dib is null || dib.Length < 40)
            throw new ArgumentException(Mcp.Localization.L.Get("Err_ClipboardDibInvalid"));
        return WindowsImageCodec.PngFromDib(dib, maxWidth);
    }

    private static void DrawNormalizedGrid(
        nint graphics,
        int guestW, int guestH,
        int cropX, int cropY, int cropW, int cropH,
        int targetW, int targetH)
    {
        WindowsImageCodec.Check(GdipSetCompositingMode(graphics, CompositingModeSourceOver));
        WindowsImageCodec.Check(GdipSetTextRenderingHint(graphics, TextRenderingHintClearTypeGridFit));

        int stepX = cropW * 1000 / Math.Max(1, guestW) < 400 ? 50 : 100;
        int stepY = cropH * 1000 / Math.Max(1, guestH) < 400 ? 50 : 100;

        nint lightPen = 0;
        nint darkPen = 0;
        nint labelBg = 0;
        nint labelFg = 0;
        nint fontFamily = 0;
        nint font = 0;
        try
        {
            WindowsImageCodec.Check(GdipCreatePen1(0x30FFFFFF, 1.0f, UnitPixel, out lightPen));
            WindowsImageCodec.Check(GdipCreatePen1(0x30000000, 1.0f, UnitPixel, out darkPen));
            WindowsImageCodec.Check(GdipCreateSolidFill(0xA8000000, out labelBg));
            WindowsImageCodec.Check(GdipCreateSolidFill(0xE6FFFFFF, out labelFg));
            if (GdipCreateFontFamilyFromName("Segoe UI", 0, out fontFamily) != 0)
                GdipGetGenericFontFamilySansSerif(out fontFamily);
            if (fontFamily != 0)
                GdipCreateFont(fontFamily, 11.0f, 0, UnitPixel, out font);

            for (int n = stepX; n < 1000; n += stepX)
            {
                double gx = n / 1000.0 * (guestW - 1);
                if (gx < cropX || gx > cropX + cropW) continue;
                int ix = (int)Math.Round((gx - cropX) / cropW * targetW);
                if (ix <= 1 || ix >= targetW - 1) continue;

                GdipDrawLineI(graphics, darkPen, ix + 1, 0, ix + 1, targetH);
                GdipDrawLineI(graphics, lightPen, ix, 0, ix, targetH);
                if (font != 0)
                    DrawLabel(graphics, font, labelBg, labelFg, n.ToString(), Math.Clamp(ix - 12, 2, targetW - 28), 2, 26, 15);
            }

            for (int n = stepY; n < 1000; n += stepY)
            {
                double gy = n / 1000.0 * (guestH - 1);
                if (gy < cropY || gy > cropY + cropH) continue;
                int iy = (int)Math.Round((gy - cropY) / cropH * targetH);
                if (iy <= 1 || iy >= targetH - 1) continue;

                GdipDrawLineI(graphics, darkPen, 0, iy + 1, targetW, iy + 1);
                GdipDrawLineI(graphics, lightPen, 0, iy, targetW, iy);
                if (font != 0)
                    DrawLabel(graphics, font, labelBg, labelFg, n.ToString(), 2, Math.Clamp(iy - 7, 18, targetH - 17), 26, 15);
            }
        }
        finally
        {
            if (font != 0) GdipDeleteFont(font);
            if (fontFamily != 0) GdipDeleteFontFamily(fontFamily);
            if (labelFg != 0) GdipDeleteBrush(labelFg);
            if (labelBg != 0) GdipDeleteBrush(labelBg);
            if (darkPen != 0) GdipDeletePen(darkPen);
            if (lightPen != 0) GdipDeletePen(lightPen);
        }
    }

    private static void DrawMarks(
        nint graphics,
        IReadOnlyList<ConsoleScreenMark> marks,
        int cropX, int cropY, int cropW, int cropH,
        int targetW, int targetH)
    {
        WindowsImageCodec.Check(GdipSetCompositingMode(graphics, CompositingModeSourceOver));
        WindowsImageCodec.Check(GdipSetTextRenderingHint(graphics, TextRenderingHintClearTypeGridFit));

        nint textBoxPen = 0;
        nint iconBoxPen = 0;
        nint tagBg = 0;
        nint textTagFg = 0;
        nint iconTagFg = 0;
        nint fontFamily = 0;
        nint font = 0;
        var placedTags = new List<(int X, int Y, int W, int H)>(marks.Count);
        try
        {
            WindowsImageCodec.Check(GdipCreatePen1(0xCCFF6A00, 1.5f, UnitPixel, out textBoxPen));
            WindowsImageCodec.Check(GdipCreatePen1(0xCC00D4FF, 1.5f, UnitPixel, out iconBoxPen));
            WindowsImageCodec.Check(GdipCreateSolidFill(0xDC111111, out tagBg));
            WindowsImageCodec.Check(GdipCreateSolidFill(0xFFFFD166, out textTagFg));
            WindowsImageCodec.Check(GdipCreateSolidFill(0xFF7CE8FF, out iconTagFg));
            if (GdipCreateFontFamilyFromName("Segoe UI", 0, out fontFamily) != 0)
                GdipGetGenericFontFamilySansSerif(out fontFamily);
            if (fontFamily != 0)
                GdipCreateFont(fontFamily, 10.0f, 1, UnitPixel, out font);

            double scaleX = (double)targetW / Math.Max(1, cropW);
            double scaleY = (double)targetH / Math.Max(1, cropH);

            foreach (var mark in marks)
            {
                if (mark.X + mark.Width <= cropX || mark.X >= cropX + cropW
                    || mark.Y + mark.Height <= cropY || mark.Y >= cropY + cropH)
                    continue;

                int ix = Math.Clamp((int)Math.Round((mark.X - cropX) * scaleX), 0, targetW - 2);
                int iy = Math.Clamp((int)Math.Round((mark.Y - cropY) * scaleY), 0, targetH - 2);
                int ix2 = Math.Clamp((int)Math.Round((mark.X + mark.Width - cropX) * scaleX), ix + 2, targetW - 1);
                int iy2 = Math.Clamp((int)Math.Round((mark.Y + mark.Height - cropY) * scaleY), iy + 2, targetH - 1);

                bool isIcon = string.Equals(mark.Kind, "icon", StringComparison.OrdinalIgnoreCase);
                GdipDrawRectangleI(graphics, isIcon ? iconBoxPen : textBoxPen, ix, iy, ix2 - ix, iy2 - iy);
                if (font != 0)
                {
                    string label = mark.MarkId.ToString();
                    int tagW = Math.Max(16, label.Length * 7 + 6);
                    const int tagH = 14;
                    var (tx, ty) = PlaceTagWithoutOverlap(ix, iy, ix2, iy2, tagW, tagH, targetW, targetH, placedTags);
                    placedTags.Add((tx, ty, tagW, tagH));
                    DrawLabel(graphics, font, tagBg, isIcon ? iconTagFg : textTagFg, label, tx, ty, tagW, tagH);
                }
            }
        }
        finally
        {
            if (font != 0) GdipDeleteFont(font);
            if (fontFamily != 0) GdipDeleteFontFamily(fontFamily);
            if (iconTagFg != 0) GdipDeleteBrush(iconTagFg);
            if (textTagFg != 0) GdipDeleteBrush(textTagFg);
            if (tagBg != 0) GdipDeleteBrush(tagBg);
            if (iconBoxPen != 0) GdipDeletePen(iconBoxPen);
            if (textBoxPen != 0) GdipDeletePen(textBoxPen);
        }
    }

    private static (int X, int Y) PlaceTagWithoutOverlap(
        int ix, int iy, int ix2, int iy2, int tagW, int tagH, int targetW, int targetH,
        List<(int X, int Y, int W, int H)> placed)
    {
        (int X, int Y)[] candidates =
        [
            (Math.Clamp(ix, 0, Math.Max(0, targetW - tagW)), iy >= tagH + 1 ? iy - tagH : Math.Clamp(iy, 0, Math.Max(0, targetH - tagH))),
            (Math.Clamp(ix2 - tagW, 0, Math.Max(0, targetW - tagW)), iy >= tagH + 1 ? iy - tagH : Math.Clamp(iy, 0, Math.Max(0, targetH - tagH))),
            (Math.Clamp(ix - tagW - 1, 0, Math.Max(0, targetW - tagW)), Math.Clamp(iy, 0, Math.Max(0, targetH - tagH))),
            (Math.Clamp(ix2 + 1, 0, Math.Max(0, targetW - tagW)), Math.Clamp(iy, 0, Math.Max(0, targetH - tagH))),
            (Math.Clamp(ix, 0, Math.Max(0, targetW - tagW)), Math.Clamp(iy2 + 1, 0, Math.Max(0, targetH - tagH)))
        ];

        foreach (var cand in candidates)
        {
            bool collides = false;
            foreach (var p in placed)
            {
                if (cand.X < p.X + p.W && cand.X + tagW > p.X && cand.Y < p.Y + p.H && cand.Y + tagH > p.Y)
                {
                    collides = true;
                    break;
                }
            }
            if (!collides) return cand;
        }
        return candidates[0];
    }

    private static void DrawLastClickCrosshair(
        nint graphics, ConsoleClickMarker click,
        int cropX, int cropY, int cropW, int cropH, int targetW, int targetH)
    {
        if (click.X < cropX || click.X > cropX + cropW || click.Y < cropY || click.Y > cropY + cropH)
            return;
        int cx = Math.Clamp((int)Math.Round((click.X - cropX) * ((double)targetW / Math.Max(1, cropW))), 0, targetW - 1);
        int cy = Math.Clamp((int)Math.Round((click.Y - cropY) * ((double)targetH / Math.Max(1, cropH))), 0, targetH - 1);
        nint outerPen = 0;
        nint innerPen = 0;
        try
        {
            WindowsImageCodec.Check(GdipSetCompositingMode(graphics, CompositingModeSourceOver));
            WindowsImageCodec.Check(GdipCreatePen1(0xE0FF2D55, 2.0f, UnitPixel, out outerPen));
            WindowsImageCodec.Check(GdipCreatePen1(0xE0FFFFFF, 1.0f, UnitPixel, out innerPen));
            const int r = 10;
            GdipDrawLineI(graphics, outerPen, Math.Max(0, cx - r), cy, Math.Min(targetW - 1, cx + r), cy);
            GdipDrawLineI(graphics, outerPen, cx, Math.Max(0, cy - r), cx, Math.Min(targetH - 1, cy + r));
            GdipDrawRectangleI(graphics, innerPen, Math.Max(0, cx - 5), Math.Max(0, cy - 5), 10, 10);
        }
        finally
        {
            if (innerPen != 0) GdipDeletePen(innerPen);
            if (outerPen != 0) GdipDeletePen(outerPen);
        }
    }

    private static void DrawLabel(nint graphics, nint font, nint bgBrush, nint fgBrush, string text, int x, int y, int w, int h)
    {
        GdipFillRectangleI(graphics, bgBrush, x, y, w, h);
        var rect = new RectF { X = x + 1, Y = y, Width = w, Height = h };
        GdipDrawString(graphics, text, text.Length, font, in rect, 0, fgBrush);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RectF { internal float X, Y, Width, Height; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipSetCompositingMode(nint graphics, int compositingMode);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipSetTextRenderingHint(nint graphics, int hint);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipCreatePen1(uint color, float width, int unit, out nint pen);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDeletePen(nint pen);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawLineI(nint graphics, nint pen, int x1, int y1, int x2, int y2);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDrawRectangleI(nint graphics, nint pen, int x, int y, int width, int height);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateSolidFill(uint color, out nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteBrush(nint brush);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipFillRectangleI(nint graphics, nint brush, int x, int y, int width, int height);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GdipCreateFontFamilyFromName(string name, nint fontCollection, out nint fontFamily);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipGetGenericFontFamilySansSerif(out nint nativeFamily);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteFontFamily(nint fontFamily);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipCreateFont(nint fontFamily, float emSize, int style, int unit, out nint font);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll")]
    private static partial int GdipDeleteFont(nint font);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32), LibraryImport("gdiplus.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GdipDrawString(nint graphics, string text, int length, nint font, in RectF layoutRect, nint stringFormat, nint brush);
}
