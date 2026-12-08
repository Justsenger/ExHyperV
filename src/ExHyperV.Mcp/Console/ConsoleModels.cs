using System.ComponentModel;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed record ConsoleSessionSnapshot(
    Guid SessionId,
    Guid VmId,
    string Backend,
    string State,
    bool Connected,
    bool LoginCompleted,
    bool SupportsResize,
    bool ClipboardAvailable,
    bool AudioOutputAvailable,
    bool AudioInputAvailable,
    int GuestWidth,
    int GuestHeight,
    long LastFrameSequence,
    bool LastFrameIsBlank,
    ConsoleCursorInfo Cursor,
    string? BoundCheckpointId,
    DateTimeOffset CreatedAt,
    uint? LastDisconnectCode,
    string? LastDisconnectError);

public sealed record ConsoleClipboardSnapshot(
    bool Available,
    bool HasText,
    string? Text,
    bool HasHtml,
    string? Html,
    bool HasImage,
    int ImageByteLength,
    long UpdateCount,
    DateTimeOffset? UpdatedAt);

public sealed record ConsoleLastImageMapping(
    int ImageWidth,
    int ImageHeight,
    int CropX,
    int CropY,
    int CropWidth,
    int CropHeight,
    int GuestWidth,
    int GuestHeight);

public sealed record ConsoleTraceEntry(
    DateTimeOffset Timestamp,
    string Action,
    int? GuestX,
    int? GuestY,
    bool Changed,
    long FrameSequence,
    string? Note);

public sealed record ConsoleConnectOutcome(
    ManagedConsoleSession Session,
    string RequestedBackend,
    bool FallbackUsed,
    string? FallbackReason);

public sealed record ConsoleClickTextHit(
    ConsoleOcrLine Line,
    int MatchCount,
    int SelectedIndex,
    ushort GuestX,
    ushort GuestY);

public sealed record ConsoleBatchStep
{
    [Description("Step action: move, click, double_click, down, up, drag, wheel, key, type, clipboard_set, wait, wait_idle, wait_change, wait_text, or click_text.")]
    public string Op { get; init; } = string.Empty;
    [Description("Mouse X coordinate (guest pixels, image pixels, or 0 to 1000 normalized), omit when using markId.")]
    public double? X { get; init; }
    [Description("Mouse Y coordinate, omit when using markId.")]
    public double? Y { get; init; }
    [Description("Optional Set-of-Mark ID from a showMarks=true screenshot, clicks the center of that mark box.")]
    public int? MarkId { get; init; }
    [Description("Allow clicking a markId whose screen region changed since capture, default false.")]
    public bool? AllowStaleMark { get; init; }
    [Description("Coordinate space: guest, normalized, or image, defaults to defaultCoordinateSpace.")]
    public string? CoordinateSpace { get; init; }
    [Description("Mouse button: Left, Right, or Middle.")]
    public ConsolePointerButton? Button { get; init; }
    [Description("Optional modifier keys held during mouse action, for example [\"Ctrl\"] or [\"Shift\"].")]
    public string[]? Modifiers { get; init; }
    [Description("Button hold duration in ms (0 to 2000) for click, double_click, or click_text, default 30.")]
    public int? HoldMs { get; init; }
    [Description("Destination X coordinate for drag.")]
    public double? ToX { get; init; }
    [Description("Destination Y coordinate for drag.")]
    public double? ToY { get; init; }
    [Description("Interpolation steps for drag (1 to 60).")]
    public int? Steps { get; init; }
    [Description("Vertical scroll delta for wheel, positive scrolls up and negative scrolls down.")]
    public int? WheelDelta { get; init; }
    [Description("Array of key names or chords for key action.")]
    public string[]? Keys { get; init; }
    [Description("Release all held inputs before key action.")]
    public bool? ReleaseAll { get; init; }
    [Description("Delay in ms between consecutive key chords.")]
    public int? IntervalMs { get; init; }
    [Description("Text payload for type, clipboard_set, wait_text, or click_text.")]
    public string? Text { get; init; }
    [Description("Alternative target texts (any match passes) for wait_text or click_text.")]
    public string[]? TextAnyOf { get; init; }
    [Description("Overlay Set-of-Mark boxes when op is screenshot.")]
    public bool? ShowMarks { get; init; }
    [Description("Include unlabeled icons when op is screenshot and showMarks is true.")]
    public bool? IncludeIcons { get; init; }
    [Description("Overlay 0..1000 coordinate grid when op is screenshot.")]
    public bool? ShowGrid { get; init; }
    [Description("Press Enter after typing text.")]
    public bool? SubmitEnter { get; init; }
    [Description("Typing method: auto, scancode, unicode, or clipboard.")]
    public string? Method { get; init; }
    [Description("Custom paste shortcut when typing via clipboard (default Ctrl+V, use Ctrl+Shift+V for Linux terminals).")]
    public string? PasteShortcut { get; init; }
    [Description("Duration or timeout in ms for wait, wait_idle, wait_change, wait_text, or click_text.")]
    public int? Ms { get; init; }
    [Description("Quiet window in ms (40 to 2000) for wait_idle.")]
    public int? SettleMs { get; init; }
    [Description("Minimum wait in ms (0 to 10000) for wait_idle before checking quiet.")]
    public int? MinWaitMs { get; init; }
    [Description("Minimum changed pixel area threshold for wait_idle or wait_change.")]
    public int? MinChangedArea { get; init; }
    [Description("Wait for text to disappear instead of appear in wait_text, default false.")]
    public bool? Disappear { get; init; }
    [Description("Require exact segment or full-line match in click_text, default false (substring match).")]
    public bool? Exact { get; init; }
    [Description("Ignore whitespace differences in wait_text or click_text, default true.")]
    public bool? IgnoreSpaces { get; init; }
    [Description("Zero-based match index when multiple matches exist in click_text (negative counts from end), default 0.")]
    public int? Occurrence { get; init; }
    [Description("Double-click the matched text in click_text, default false.")]
    public bool? DoubleClick { get; init; }
    [Description("Optional OCR language tag for wait_text or click_text.")]
    public string? Language { get; init; }
    [Description("OCR polling interval in ms (100 to 5000) for wait_text or click_text, default 350.")]
    public int? PollIntervalMs { get; init; }
}

internal static class ConsoleGeometry
{
    public static ConsoleImageOptions BuildImageOptions(
        string format,
        int quality,
        int maxWidth,
        ConsoleCropRect? crop = null,
        bool showGrid = false,
        IReadOnlyList<ConsoleScreenMark>? marks = null) =>
        new(format, quality, maxWidth == 0 ? null : maxWidth, crop, showGrid, marks);

    public static void ValidateImageOptions(string format, int quality, int maxWidth)
    {
        string normalized = (format ?? "jpeg").Trim().ToLowerInvariant();
        if (normalized is not ("jpeg" or "jpg" or "png"))
            throw new ArgumentException(L.Get("Err_ImageFormatInvalid"));
        if (quality is < 10 or > 100)
            throw new ArgumentException(L.Get("Err_JpegQualityRange"));
        if (maxWidth < 0)
            throw new ArgumentException(L.Get("Err_MaxWidthNegative"));
        if (maxWidth is > 0 and < 16)
            throw new ArgumentException(L.Get("Err_MaxWidthTooSmall"));
    }

    public static ConsoleCropRect? ParseCrop(int? x, int? y, int? width, int? height)
    {
        bool any = x.HasValue || y.HasValue || width.HasValue || height.HasValue;
        bool all = x.HasValue && y.HasValue && width.HasValue && height.HasValue;
        if (any && !all)
            throw new ArgumentException(L.Get("Geom_CropAllOrNone"));
        return all ? new ConsoleCropRect(x!.Value, y!.Value, width!.Value, height!.Value) : null;
    }

    public static ConsoleCropRect? BuildChangedCrop(ConsoleFrameRegion? region, int guestWidth, int guestHeight, int padding)
    {
        if (region is not { IsEmpty: false } r || guestWidth <= 0 || guestHeight <= 0) return null;
        int x1 = Math.Max(0, r.X - padding);
        int y1 = Math.Max(0, r.Y - padding);
        int x2 = Math.Min(guestWidth, r.X + r.Width + padding);
        int y2 = Math.Min(guestHeight, r.Y + r.Height + padding);
        int w = x2 - x1;
        int h = y2 - y1;
        if (w <= 0 || h <= 0 || (w >= guestWidth && h >= guestHeight)) return null;
        return new ConsoleCropRect(x1, y1, w, h);
    }

    public static void ValidateCaptureTiming(int? captureAfterMs, int? waitForIdleMs, int settleMs)
    {
        if (captureAfterMs is < 0 or > 10000)
            throw new ArgumentException(L.Get("Geom_CaptureAfterRange"));
        if (waitForIdleMs is < 0 or > 15000)
            throw new ArgumentException(L.Get("Geom_WaitForIdleRange"));
        if (settleMs is < 40 or > 2000)
            throw new ArgumentException(L.Get("Geom_SettleRange"));
    }

    public static (ushort X, ushort Y) ResolvePoint(
        double x,
        double y,
        int guestWidth,
        int guestHeight,
        string coordinateSpace,
        ConsoleLastImageMapping? lastImage)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
            throw new ArgumentException(L.Get("Geom_CoordNotFinite"));
        if (IsFractionalUnitRatio(x) || IsFractionalUnitRatio(y))
            throw new ArgumentException(L.Format("Geom_FractionalRatioCoord", x, y, Math.Clamp((int)Math.Round(x * 1000.0), 0, 1000), Math.Clamp((int)Math.Round(y * 1000.0), 0, 1000)));

        string space = (coordinateSpace ?? "guest").Trim().ToLowerInvariant();
        if (space == "guest")
        {
            int px = (int)Math.Round(x);
            int py = (int)Math.Round(y);
            if (px < 0 || px >= guestWidth || py < 0 || py >= guestHeight)
                throw new ArgumentException(L.Format("Geom_GuestCoordOutOfBounds", px, py, guestWidth, guestHeight));
            return ((ushort)px, (ushort)py);
        }
        if (space == "normalized")
        {
            if (x is < 0 or > 1000 || y is < 0 or > 1000)
                throw new ArgumentException(L.Get("Geom_NormCoordOutOfBounds"));
            int px = Math.Clamp((int)Math.Round(x / 1000.0 * (guestWidth - 1)), 0, guestWidth - 1);
            int py = Math.Clamp((int)Math.Round(y / 1000.0 * (guestHeight - 1)), 0, guestHeight - 1);
            return ((ushort)px, (ushort)py);
        }
        if (space == "image")
        {
            // When no screenshot has been captured yet (or after a resolution switch invalidated the previous image mapping),
            // gracefully fall back to guest pixel coordinates so callers never crash unnecessarily.
            if (lastImage is null || lastImage.ImageWidth <= 0 || lastImage.ImageHeight <= 0
                || lastImage.GuestWidth != guestWidth || lastImage.GuestHeight != guestHeight)
            {
                int px = (int)Math.Round(x);
                int py = (int)Math.Round(y);
                if (px < 0 || px >= guestWidth || py < 0 || py >= guestHeight)
                    throw new ArgumentException(L.Format("Geom_ImageFallbackOutOfBounds", px, py, guestWidth, guestHeight));
                return ((ushort)px, (ushort)py);
            }
            if (x < 0 || x >= lastImage.ImageWidth || y < 0 || y >= lastImage.ImageHeight)
                throw new ArgumentException(L.Format("Geom_ImageCoordOutOfBounds", x, y, lastImage.ImageWidth, lastImage.ImageHeight));
            double gx = lastImage.CropX + (x / Math.Max(1, lastImage.ImageWidth - 1)) * Math.Max(0, lastImage.CropWidth - 1);
            double gy = lastImage.CropY + (y / Math.Max(1, lastImage.ImageHeight - 1)) * Math.Max(0, lastImage.CropHeight - 1);
            return ((ushort)Math.Clamp((int)Math.Round(gx), 0, guestWidth - 1), (ushort)Math.Clamp((int)Math.Round(gy), 0, guestHeight - 1));
        }
        throw new ArgumentException(L.Get("Geom_InvalidCoordSpace"));
    }

    private static bool IsFractionalUnitRatio(double value)
        => value > 0.0 && value < 1.0 && Math.Abs(value - Math.Round(value)) > 1e-6;

    public static int ToNormalized(int value, int total)
        => total <= 1 ? 0 : Math.Clamp((int)Math.Round((double)value / (total - 1) * 1000.0), 0, 1000);

    public static string ResolveEffectiveSpace(
        string? coordinateSpace,
        bool isLite,
        double x,
        double y,
        double? toX = null,
        double? toY = null)
    {
        if (!string.IsNullOrWhiteSpace(coordinateSpace))
            return coordinateSpace.Trim().ToLowerInvariant();
        if (!isLite)
            return "image";

        bool primaryNormalized = x is >= 0 and <= 1000 && y is >= 0 and <= 1000;
        bool destNormalized = (!toX.HasValue || toX.Value is >= 0 and <= 1000)
            && (!toY.HasValue || toY.Value is >= 0 and <= 1000);
        return primaryNormalized && destNormalized ? "normalized" : "image";
    }

    public static object DescribeSession(ConsoleSessionSnapshot snapshot, bool isLite) => !isLite
        ? snapshot
        : new
        {
            sessionId = snapshot.SessionId,
            backend = snapshot.Backend,
            connected = snapshot.Connected,
            guestWidth = snapshot.GuestWidth,
            guestHeight = snapshot.GuestHeight,
            frameSequence = snapshot.LastFrameSequence,
            cursor = snapshot.Cursor.Shape,
            boundCheckpointId = snapshot.BoundCheckpointId
        };

    public static object? DescribeMarks(ConsoleScreenMark[]? marks, bool isLite) => !isLite
        ? marks
        : marks?.Select(m => (object)new
        {
            markId = m.MarkId,
            kind = m.Kind,
            text = m.Text,
            centerX = m.CenterX,
            centerY = m.CenterY
        }).ToArray();

    public static object? DescribeRegion(ConsoleFrameRegion? region, int guestWidth, int guestHeight, bool isLite = false)
    {
        if (region is not { IsEmpty: false } r || guestWidth <= 0 || guestHeight <= 0) return null;
        int denomX = Math.Max(1, guestWidth - 1);
        int denomY = Math.Max(1, guestHeight - 1);
        int normX = Math.Clamp((int)Math.Round((double)r.X / denomX * 1000), 0, 1000);
        int normY = Math.Clamp((int)Math.Round((double)r.Y / denomY * 1000), 0, 1000);
        int normW = Math.Clamp((int)Math.Round((double)r.Width / guestWidth * 1000), 0, 1000);
        int normH = Math.Clamp((int)Math.Round((double)r.Height / guestHeight * 1000), 0, 1000);
        if (isLite)
        {
            return new
            {
                normalizedX = normX,
                normalizedY = normY,
                normalizedWidth = normW,
                normalizedHeight = normH
            };
        }
        return new
        {
            x = r.X,
            y = r.Y,
            width = r.Width,
            height = r.Height,
            normalizedX = normX,
            normalizedY = normY,
            normalizedWidth = normW,
            normalizedHeight = normH
        };
    }

    public static object? DescribeImage(EncodedConsoleImage? image, bool isLite = false) => image is null ? null : isLite
        ? new
        {
            mimeType = image.MimeType,
            imageWidth = image.ImageWidth,
            imageHeight = image.ImageHeight,
            frameSequence = image.FrameSequence,
            marksOverlay = image.MarksOverlay,
            isBlank = image.IsBlank
        }
        : new
        {
            mimeType = image.MimeType,
            byteLength = image.Bytes.Length,
            guestWidth = image.GuestWidth,
            guestHeight = image.GuestHeight,
            imageWidth = image.ImageWidth,
            imageHeight = image.ImageHeight,
            cropX = image.CropX,
            cropY = image.CropY,
            cropWidth = image.CropWidth,
            cropHeight = image.CropHeight,
            frameSequence = image.FrameSequence,
            gridOverlay = image.GridOverlay,
            marksOverlay = image.MarksOverlay,
            isBlank = image.IsBlank
        };
}
