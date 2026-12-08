using System.Buffers.Binary;
using ExHyperV.Mcp.Console;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Fakes;

internal sealed class FakeConsoleOcrEngine : IConsoleOcrEngine
{
    public int RecognizeCallCount { get; private set; }
    public string NextText { get; set; } = "Sample";
    public IReadOnlyList<ConsoleOcrLine>? NextLines { get; set; }

    public Task<ConsoleOcrResult> RecognizeAsync(
        ConsoleFrame frame,
        ConsoleCropRect? crop = null,
        string? languageTag = null,
        bool includeWords = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        int cropX = 0, cropY = 0, cropW = frame.Width, cropH = frame.Height;
        if (crop is not null)
        {
            if (crop.X < 0 || crop.Y < 0 || crop.Width <= 0 || crop.Height <= 0
                || (long)crop.X + crop.Width > frame.Width || (long)crop.Y + crop.Height > frame.Height)
            {
                throw new ArgumentException($"Crop rectangle ({crop.X},{crop.Y},{crop.Width}x{crop.Height}) exceeds frame bounds ({frame.Width}x{frame.Height}).");
            }
            cropX = crop.X;
            cropY = crop.Y;
            cropW = crop.Width;
            cropH = crop.Height;
        }

        RecognizeCallCount++;
        bool IntersectsCrop(ConsoleOcrLine line) =>
            line.X < cropX + cropW
            && line.X + Math.Max(1, line.Width) > cropX
            && line.Y < cropY + cropH
            && line.Y + Math.Max(1, line.Height) > cropY;

        if (NextLines is { Count: > 0 } custom)
        {
            var filtered = custom
                .Where(IntersectsCrop)
                .Select(l => includeWords ? l : l with { Words = null })
                .ToArray();
            string full = string.Join(" ", filtered.Select(l => l.Text));
            return Task.FromResult(new ConsoleOcrResult(
                languageTag ?? "zh-Hans",
                ["zh-Hans", "en-US"],
                frame.Width,
                frame.Height,
                cropX,
                cropY,
                cropW,
                cropH,
                frame.Sequence,
                full,
                filtered));
        }

        string text = NextText;
        var line = new ConsoleOcrLine(
            text,
            10, 10, 100, 20,
            31, 63, 313, 125,
            188, 125,
            includeWords ? [new ConsoleOcrWord(text, 10, 10, 100, 20, 31, 63, 313, 125, 188, 125)] : null);
        ConsoleOcrLine[] lines = IntersectsCrop(line) ? [line] : [];
        return Task.FromResult(new ConsoleOcrResult(
            languageTag ?? "en-US",
            ["en-US", "zh-Hans"],
            frame.Width,
            frame.Height,
            cropX,
            cropY,
            cropW,
            cropH,
            frame.Sequence,
            lines.Length > 0 ? text : string.Empty,
            lines));
    }
}

internal static class SyntheticConsoleFixtures
{
    public static ConsoleCursor CreateIBeamCursor()
    {
        // 16x20 I-beam: top serif y=1..2 (x=5..10), thin vertical stem x=7..8 (y=2..17), bottom serif y=17..18 (x=5..10), centered hotspot (7,10).
        byte[] px = new byte[16 * 20 * 4];
        void Set(int x, int y) { int o = (y * 16 + x) * 4; px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 255; }
        for (int x = 5; x <= 10; x++) { Set(x, 1); Set(x, 18); }
        for (int y = 2; y <= 17; y++) { Set(7, y); Set(8, y); }
        return new ConsoleCursor(16, 20, 7, 10, px);
    }

    public static ConsoleCursor CreateArrowCursor()
    {
        // 16x20 classic arrow with hotspot at (0, 0).
        byte[] px = new byte[16 * 20 * 4];
        for (int y = 0; y < 17; y++)
        for (int x = 0; x <= y / 2; x++)
        {
            int o = (y * 16 + x) * 4;
            px[o] = px[o + 1] = px[o + 2] = px[o + 3] = 255;
        }
        return new ConsoleCursor(16, 20, 0, 0, px);
    }

    public static byte[] CreateTinyDib()
    {
        // Minimal 2x2 32-bit BI_RGB DIB (40-byte BITMAPINFOHEADER + 16 bytes pixels).
        byte[] dib = new byte[40 + 16];
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), 2);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14, 2), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20, 4), 16);
        return dib;
    }

    public static byte[] CreateTinyBitfieldsDib()
    {
        // 2x2 32-bit BI_BITFIELDS (compression=3) DIB: 40-byte header + 12-byte RGB masks + 16-byte pixels.
        byte[] dib = new byte[40 + 12 + 16];
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(0, 4), 40);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4, 4), 2);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8, 4), 2);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(12, 2), 1);
        BinaryPrimitives.WriteInt16LittleEndian(dib.AsSpan(14, 2), 32);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(16, 4), 3); // BI_BITFIELDS
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(20, 4), 16);
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(40, 4), 0x00FF0000); // R
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(44, 4), 0x0000FF00); // G
        BinaryPrimitives.WriteUInt32LittleEndian(dib.AsSpan(48, 4), 0x000000FF); // B
        return dib;
    }
}
