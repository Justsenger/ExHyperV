using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed record ConsoleCursorInfo(
    bool Visible,
    string Shape,
    int Width,
    int Height,
    int HotX,
    int HotY,
    string? ShapeHash,
    long ChangeCount);

internal static class ConsoleCursorAnalyzer
{
    public static ConsoleCursorInfo Hidden(long changeCount)
        => new(false, "hidden", 0, 0, 0, 0, null, changeCount);

    public static ConsoleCursorInfo Analyze(ConsoleCursor? cursor, long changeCount)
    {
        if (cursor is null || cursor.Width <= 0 || cursor.Height <= 0 || cursor.Pixels.Length < cursor.Width * cursor.Height * 4)
            return Hidden(changeCount);

        int w = cursor.Width;
        int h = cursor.Height;
        byte[] pixels = cursor.Pixels;

        // Compute deterministic FNV-1a 64-bit hash so AI detects any shape transition even for custom cursors.
        ulong hash = 14695981039346656037UL;
        hash = Mix(hash, (uint)w);
        hash = Mix(hash, (uint)h);
        hash = Mix(hash, (uint)cursor.HotX);
        hash = Mix(hash, (uint)cursor.HotY);

        int minX = w, maxX = -1, minY = h, maxY = -1;
        int visibleCount = 0;

        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                int off = row + x * 4;
                byte a = pixels[off + 3];
                if (a >= 40)
                {
                    visibleCount++;
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                    uint packed = (uint)(pixels[off] | (pixels[off + 1] << 8) | (pixels[off + 2] << 16) | (a << 24));
                    hash = Mix(hash, packed ^ (uint)((y << 10) | x));
                }
            }
        }

        if (visibleCount == 0 || maxX < minX || maxY < minY)
            return Hidden(changeCount);

        string shapeHash = ((uint)(hash ^ (hash >> 32))).ToString("x8");
        string shape = ClassifyShape(cursor, pixels, w, minX, maxX, minY, maxY, visibleCount);
        return new ConsoleCursorInfo(true, shape, w, h, cursor.HotX, cursor.HotY, shapeHash, changeCount);
    }

    private static string ClassifyShape(
        ConsoleCursor cursor, byte[] pixels, int strideW,
        int minX, int maxX, int minY, int maxY, int visibleCount)
    {
        int visW = maxX - minX + 1;
        int visH = maxY - minY + 1;
        double aspect = (double)visW / Math.Max(1, visH);
        int hotDx = cursor.HotX - minX;
        int hotDy = cursor.HotY - minY;
        double relHotX = (double)hotDx / Math.Max(1, visW - 1);
        double relHotY = (double)hotDy / Math.Max(1, visH - 1);

        // 1. Top-left hotspot: Arrow or Progress (arrow + spinner).
        if (hotDx <= 4 && hotDy <= 4 && visH >= 10)
        {
            int rightHalfInk = CountInk(pixels, strideW, minX + (int)(visW * 0.58), maxX, minY, maxY);
            if (visW >= 20 && aspect >= 0.72 && rightHalfInk >= visibleCount * 0.28)
                return "progress";
            return "arrow";
        }

        // 2. Top-middle hotspot with narrow upper finger and wider lower palm: Hand pointer (clickable link/button).
        if (hotDy <= 5 && relHotX is >= 0.16 and <= 0.65 && visH >= 14 && visW >= 10)
        {
            int topBandH = Math.Max(2, visH / 4);
            int topWidth = MaxRowSpan(pixels, strideW, minX, maxX, minY, minY + topBandH - 1);
            int lowWidth = MaxRowSpan(pixels, strideW, minX, maxX, minY + visH / 2, maxY);
            if (topWidth > 0 && lowWidth >= topWidth + 4 && topWidth <= visW * 0.6)
                return "hand";
        }

        // 3. Centered hotspot family: I-beam, Resize H/V/Diag, Crosshair, Wait.
        if (relHotX is >= 0.22 and <= 0.78 && relHotY is >= 0.22 and <= 0.78)
        {
            // Wide horizontal double-arrow -> resize_h.
            if (aspect >= 1.45 && visW >= 12)
                return "resize_h";

            // Narrow vertical glyph -> distinguish I-beam (thin stem, small serifs) vs resize_v (wider arrowheads).
            if (aspect <= 0.68 && visH >= 12)
            {
                int midSpan = MaxRowSpan(pixels, strideW, minX, maxX, minY + visH / 3, maxY - visH / 3);
                if (midSpan <= 4 && visW <= 13)
                    return "ibeam";
                return "resize_v";
            }

            // Roughly square centered cursor -> check crosshair vs diagonal resize vs wait spinner.
            if (visW >= 11 && visH >= 11)
            {
                int crossInk = 0;
                int diagMainInk = 0;
                int diagAntiInk = 0;
                int centerVoid = 0;
                int centerTotal = 0;
                double cx = (minX + maxX) / 2.0;
                double cy = (minY + maxY) / 2.0;
                double innerR = Math.Min(visW, visH) * 0.22;

                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * strideW * 4;
                    for (int x = minX; x <= maxX; x++)
                    {
                        bool ink = pixels[row + x * 4 + 3] >= 40;
                        double dx = x - cx;
                        double dy = y - cy;
                        if (dx * dx + dy * dy <= innerR * innerR)
                        {
                            centerTotal++;
                            if (!ink) centerVoid++;
                        }
                        if (!ink) continue;
                        if (Math.Abs(x - cursor.HotX) <= 2 || Math.Abs(y - cursor.HotY) <= 2) crossInk++;
                        if (Math.Abs((x - minX) - (y - minY)) <= 3) diagMainInk++;
                        if (Math.Abs((x - minX) - (maxY - y)) <= 3) diagAntiInk++;
                    }
                }

                if (crossInk >= visibleCount * 0.78)
                    return "crosshair";
                if (Math.Max(diagMainInk, diagAntiInk) >= visibleCount * 0.65)
                    return "resize_diag";
                if (centerTotal >= 4 && centerVoid >= centerTotal * 0.5)
                    return "wait";
            }
        }

        return "custom";
    }

    private static int CountInk(byte[] pixels, int strideW, int x1, int x2, int y1, int y2)
    {
        int count = 0;
        for (int y = y1; y <= y2; y++)
        {
            int row = y * strideW * 4;
            for (int x = x1; x <= x2; x++)
            {
                if (pixels[row + x * 4 + 3] >= 40) count++;
            }
        }
        return count;
    }

    private static int MaxRowSpan(byte[] pixels, int strideW, int x1, int x2, int y1, int y2)
    {
        int best = 0;
        for (int y = y1; y <= y2; y++)
        {
            int row = y * strideW * 4;
            int left = -1, right = -1;
            for (int x = x1; x <= x2; x++)
            {
                if (pixels[row + x * 4 + 3] >= 40)
                {
                    if (left < 0) left = x;
                    right = x;
                }
            }
            if (left >= 0) best = Math.Max(best, right - left + 1);
        }
        return best;
    }

    private static ulong Mix(ulong hash, uint value)
    {
        hash ^= value;
        return hash * 1099511628211UL;
    }
}
