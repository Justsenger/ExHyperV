using System.ComponentModel;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
public sealed class ConsoleInputTools
{
    private readonly ConsoleSessions sessions;
    private readonly ConsoleInputExecutor executor;
    private readonly IConsoleOcrEngine ocrEngine;
    private readonly Action requireAdministrator;
    private readonly bool isLite;
    private readonly bool textOnlyVision;

    public ConsoleInputTools(
        ConsoleSessions sessions,
        ConsoleInputExecutor executor,
        IConsoleOcrEngine ocrEngine,
        McpLaunchOptions launch)
        : this(sessions, executor, ocrEngine, ToolReply.RequireAdministrator, launch)
    { }

    internal ConsoleInputTools(
        ConsoleSessions sessions,
        ConsoleInputExecutor executor,
        IConsoleOcrEngine ocrEngine,
        Action requireAdministrator,
        McpLaunchOptions? launch = null)
    {
        this.sessions = sessions;
        this.executor = executor;
        this.ocrEngine = ocrEngine;
        this.requireAdministrator = requireAdministrator;
        this.isLite = launch?.IsLite == true;
        this.textOnlyVision = launch?.TextOnlyVision == true;
    }

    [McpServerTool(Name = "console_mouse", Title = "Send Mouse Action to VM", Destructive = true, OpenWorld = false)]
    [Description("Perform pointer move, click, double_click, down, up, smooth drag, or wheel scroll. Supports guest pixels, normalized (0 to 1000), image (1:1 with the latest returned screenshot), or markId from showMarks screenshots, plus modifier keys (such as Ctrl+Click or Shift+Click). x and y are required unless markId is provided.")]
    public Task<CallToolResult> Mouse(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Mouse action: move, click, double_click, down, up, drag, or wheel.")] string action,
        [Description("X coordinate (guest pixel, image pixel, or 0 to 1000 normalized), optional when markId is set.")] double? x = null,
        [Description("Y coordinate, optional when markId is set.")] double? y = null,
        [Description("Coordinate space: image (default, 1:1 with latest returned screenshot, falls back to guest if none), guest, or normalized (0 to 1000).")] string? coordinateSpace = null,
        [Description("Mouse button: Left (default), Right, or Middle. Ignored for move and wheel.")] ConsolePointerButton button = ConsolePointerButton.Left,
        [Description("Destination X coordinate for drag.")] double? toX = null,
        [Description("Destination Y coordinate for drag.")] double? toY = null,
        [Description("Interpolation step count for drag (1 to 60), default 10.")] int steps = 10,
        [Description("Vertical wheel delta for wheel action (positive up, negative down, 120 per notch, large deltas are split automatically).")] int wheelDelta = 0,
        [Description("Optional fixed delay in milliseconds (0 to 10000) before capturing a screenshot, omit to skip screenshot.")] int? captureAfterMs = null,
        [Description("Optional wait for screen change and idle stability in milliseconds (0 to 15000) before capturing a screenshot, takes precedence over captureAfterMs.")] int? waitForIdleMs = null,
        [Description("Quiet settle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Automatically crop 1:1 around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Optional Set-of-Mark ID from a showMarks=true screenshot, clicks the mark center.")] int? markId = null,
        [Description("Button press hold duration in milliseconds for click or double_click (0 to 2000), default 30.")] int holdMs = 30,
        [Description("Minimum wait time in milliseconds used with waitForIdleMs (0 to 10000), default 0.")] int minWaitMs = 0,
        [Description("Minimum changed pixel area threshold used with waitForIdleMs, default 0.")] int minChangedArea = 0,
        [Description("Overlay numbered Set-of-Mark boxes on the attached screenshot, default false.")] bool showMarks = false,
        [Description("Optional modifier keys held during the mouse action, such as [\"Ctrl\"], [\"Shift\"], or [\"Alt\"].")] string[]? modifiers = null,
        [Description("Allow clicking a markId whose surrounding screen region changed since annotation, default false.")] bool allowStaleMark = false,
        [Description("Overlay a red crosshair at the clicked position on the attached screenshot, default false.")] bool showLastAction = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        ConsoleGeometry.ValidateCaptureTiming(captureAfterMs, waitForIdleMs, settleMs);
        if (holdMs is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_HoldMsRange"));
        if (minWaitMs is < 0 or > 10000) throw new ArgumentException(L.Get("Vis_MinWaitRange"));
        if (minChangedArea < 0) throw new ArgumentException(L.Get("Vis_MinAreaNegative"));
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        string op = (action ?? string.Empty).Trim().ToLowerInvariant();
        if (op is not ("move" or "click" or "double_click" or "down" or "up" or "drag" or "wheel"))
            throw new ArgumentException(L.Get("Inp_InvalidMouseAction"));
        if (!markId.HasValue && (!x.HasValue || !y.HasValue))
            throw new ArgumentException(L.Get("Inp_MouseCoordOrMarkRequired"));

        if (isLite)
        {
            if (!captureAfterMs.HasValue && !waitForIdleMs.HasValue)
            {
                if (op == "move") captureAfterMs = 150;
                else { waitForIdleMs = 2000; showLastAction = true; }
            }
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        long seqBefore = session.LastFrameSequence;
        long cursorBefore = session.CursorChangeCount;
        string[]? preMarkTexts = markId.HasValue
            ? session.GetMarksSnapshot().Marks.Select(static m => m.Text).ToArray()
            : null;
        double effectiveX;
        double effectiveY;
        string effectiveSpace;
        if (markId.HasValue)
        {
            var mark = session.GetMark(markId.Value, allowStaleMark, isLite);
            effectiveX = mark.X + mark.Width / 2.0;
            effectiveY = mark.Y + mark.Height / 2.0;
            effectiveSpace = "guest";
        }
        else
        {
            effectiveX = x!.Value;
            effectiveY = y!.Value;
            effectiveSpace = ConsoleGeometry.ResolveEffectiveSpace(coordinateSpace, isLite, effectiveX, effectiveY, toX, toY);
        }
        var (px, py, endX, endY) = await executor.ExecuteMouseAsync(session, op, effectiveX, effectiveY, effectiveSpace, button, toX, toY, steps, wheelDelta, holdMs, modifiers, cancellationToken);

        var (image, marks) = await executor.CaptureAfterActionWithMarksAsync(
            session, seqBefore, captureAfterMs, waitForIdleMs, settleMs, minWaitMs, minChangedArea,
            cropToChanged, cropPadding, imageFormat, imageQuality, maxImageWidth, showGrid, showMarks, includeIcons: true, ocrLanguage: null, showLastAction, cancellationToken,
            firstChangeTimeoutMs: isLite ? 650 : 900, textOnlyVision: textOnlyVision);
        var snapshot = session.Snapshot();
        bool changed = session.LastFrameSequence > seqBefore;
        bool cursorChanged = session.CursorChangeCount > cursorBefore;
        var rawRegion = session.GetChangedRegionSince(seqBefore);
        string? changedText = await executor.CaptureChangedTextSummaryAsync(session, seqBefore, changed, null, cancellationToken);
        string? hint = ConsoleInputExecutor.DetectSelectionOnlyHint(
            op == "click" && button == ConsolePointerButton.Left,
            changed, px, py, rawRegion, snapshot.GuestWidth, snapshot.GuestHeight,
            clickedTextOrMark: markId.HasValue, changedText, preMarkTexts);
        var (warning, circuitBroken) = session.RecordActionWithBreaker($"mouse:{op}", px, py, changed);
        var payload = new
        {
            accepted = true,
            action = op,
            markId,
            guestX = px,
            guestY = py,
            normalizedX = ConsoleGeometry.ToNormalized(px, snapshot.GuestWidth),
            normalizedY = ConsoleGeometry.ToNormalized(py, snapshot.GuestHeight),
            toGuestX = op == "drag" ? (ushort?)endX : null,
            toGuestY = op == "drag" ? (ushort?)endY : null,
            cursorChanged,
            changedText,
            hint,
            warning,
            error = circuitBroken ? warning : null,
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed,
            changedRegion = ConsoleGeometry.DescribeRegion(rawRegion, snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType, failed: circuitBroken)
            : ToolReply.Result(payload, failed: circuitBroken);
    });

    [McpServerTool(Name = "console_click_text", Title = "Click Screen Text via OCR", Destructive = true, OpenWorld = false)]
    [Description("Locate literal text specified by the caller via offline host OCR on the current frame (or search crop) and click its center directly in one call without a separate OCR round-trip.")]
    public Task<CallToolResult> ClickText(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Target literal text to locate and click (supports \"a||b\" alternatives).")] string? text = null,
        [Description("Perform a double-click instead of a single click, default false.")] bool doubleClick = false,
        [Description("Mouse button: Left (default), Right, or Middle.")] ConsolePointerButton button = ConsolePointerButton.Left,
        [Description("Button press hold duration in milliseconds (0 to 2000), default 30.")] int holdMs = 30,
        [Description("Require exact segment or full-line match instead of substring match, default false.")] bool exact = false,
        [Description("Ignore whitespace differences when matching OCR text, default true.")] bool ignoreSpaces = true,
        [Description("0-based match index when multiple matches exist (negative counts from the end, such as -1 for last), default 0.")] int occurrence = 0,
        [Description("Maximum polling wait time in milliseconds if text is not yet visible (0 to 30000), default 0.")] int waitMs = 0,
        [Description("OCR polling interval while waiting in milliseconds (100 to 5000), default 350.")] int pollIntervalMs = 350,
        [Description("Optional BCP-47 OCR language tag.")] string? language = null,
        [Description("Optional search region origin X in guest pixels. All four crop parameters must be set together or omitted.")] int? cropX = null,
        [Description("Optional search region origin Y in guest pixels.")] int? cropY = null,
        [Description("Optional search region width in guest pixels.")] int? cropWidth = null,
        [Description("Optional search region height in guest pixels.")] int? cropHeight = null,
        [Description("Optional fixed delay in milliseconds (0 to 10000) before capturing a screenshot.")] int? captureAfterMs = null,
        [Description("Optional wait for screen change and idle stability in milliseconds (0 to 15000) before capturing a screenshot.")] int? waitForIdleMs = null,
        [Description("Quiet settle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Minimum wait time in milliseconds used with waitForIdleMs (0 to 10000), default 0.")] int minWaitMs = 0,
        [Description("Automatically crop around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Overlay numbered Set-of-Mark boxes on the screenshot, default false.")] bool showMarks = false,
        [Description("Optional modifier keys held during the click, such as [\"Ctrl\"] or [\"Shift\"].")] string[]? modifiers = null,
        [Description("Overlay a red crosshair at the clicked position, default false.")] bool showLastAction = false,
        [Description("Optional alternative literal texts to match via OCR (clicks the first candidate found).")] string[]? textAnyOf = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (ConsoleVisualDetector.ParseTargetCandidates(text, textAnyOf).Length == 0) throw new ArgumentException(L.Get("Inp_TextRequired"));
        if (holdMs is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_HoldMsRange"));
        if (waitMs is < 0 or > 30000) throw new ArgumentException(L.Get("Inp_WaitMs30sRange"));
        if (pollIntervalMs is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
        if (minWaitMs is < 0 or > 10000) throw new ArgumentException(L.Get("Vis_MinWaitRange"));
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        ConsoleGeometry.ValidateCaptureTiming(captureAfterMs, waitForIdleMs, settleMs);
        ConsoleCropRect? searchCrop = ConsoleGeometry.ParseCrop(cropX, cropY, cropWidth, cropHeight);
        if (isLite)
        {
            if (!captureAfterMs.HasValue && !waitForIdleMs.HasValue)
            {
                waitForIdleMs = 2000;
                showLastAction = true;
            }
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        long seqBefore = session.LastFrameSequence;
        long cursorBefore = session.CursorChangeCount;
        string[]? preClickTexts = session.GetMarksSnapshot().Marks.Select(static m => m.Text).ToArray();
        var hit = await executor.ExecuteClickTextAsync(
            session, text, doubleClick, button, holdMs, exact, ignoreSpaces, occurrence,
            waitMs, pollIntervalMs, language, searchCrop, modifiers, cancellationToken, textAnyOf);

        var (image, marks) = await executor.CaptureAfterActionWithMarksAsync(
            session, seqBefore, captureAfterMs, waitForIdleMs, settleMs, minWaitMs, 0,
            cropToChanged, cropPadding, imageFormat, imageQuality, maxImageWidth, showGrid, showMarks, includeIcons: true, language, showLastAction, cancellationToken,
            firstChangeTimeoutMs: isLite ? 650 : 900, textOnlyVision: textOnlyVision);
        var snapshot = session.Snapshot();
        bool changed = session.LastFrameSequence > seqBefore;
        bool cursorChanged = session.CursorChangeCount > cursorBefore;
        var rawRegion = session.GetChangedRegionSince(seqBefore);
        string? changedText = await executor.CaptureChangedTextSummaryAsync(session, seqBefore, changed, language, cancellationToken);
        string[] baselineTexts = preClickTexts.Length > 0 ? preClickTexts : [hit.Line.Text];
        string? hint = ConsoleInputExecutor.DetectSelectionOnlyHint(
            !doubleClick && button == ConsolePointerButton.Left,
            changed, hit.GuestX, hit.GuestY, rawRegion, snapshot.GuestWidth, snapshot.GuestHeight,
            clickedTextOrMark: true, changedText, baselineTexts);
        var (warning, circuitBroken) = session.RecordActionWithBreaker("click_text", hit.GuestX, hit.GuestY, changed, hit.Line.Text);
        var payload = new
        {
            accepted = true,
            matchedText = hit.Line.Text,
            matchCount = hit.MatchCount,
            selectedOccurrence = hit.SelectedIndex,
            guestX = hit.GuestX,
            guestY = hit.GuestY,
            normalizedX = hit.Line.CenterX,
            normalizedY = hit.Line.CenterY,
            cursorChanged,
            changedText,
            hint,
            warning,
            error = circuitBroken ? warning : null,
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed,
            changedRegion = ConsoleGeometry.DescribeRegion(rawRegion, snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType, failed: circuitBroken)
            : ToolReply.Result(payload, failed: circuitBroken);
    });

    [McpServerTool(Name = "console_key", Title = "Send Keys or Shortcuts to VM", Destructive = true, OpenWorld = false)]
    [Description("Send one or more keys or key chords (such as Enter, Esc, Tab, Alt+Tab, Win+R, Ctrl+C, Ctrl+Shift+Esc, Ctrl+Alt+Del, or NumPad0), with releaseAll to clear held states and syncLocks to align CapsLock, NumLock, and ScrollLock.")]
    public Task<CallToolResult> Key(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Ordered list of keys or chords to send, such as [\"Win+R\"] or [\"Ctrl+A\", \"Backspace\"].")] string[]? keys = null,
        [Description("Release all held keyboard and mouse states tracked by this session before sending keys, default false.")] bool releaseAll = false,
        [Description("Delay between key chords in milliseconds (0 to 2000), default 30.")] int intervalMs = 30,
        [Description("Optional fixed delay in milliseconds (0 to 10000) before capturing a screenshot, omit to skip screenshot.")] int? captureAfterMs = null,
        [Description("Optional wait for screen change and idle stability in milliseconds (0 to 15000) before capturing a screenshot, takes precedence over captureAfterMs.")] int? waitForIdleMs = null,
        [Description("Quiet settle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Automatically crop around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Optional lock-key target states (such as [\"None\"] to clear all locks or [\"NumLock\"]), omit to leave unchanged.")] string[]? syncLocks = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        ConsoleGeometry.ValidateCaptureTiming(captureAfterMs, waitForIdleMs, settleMs);
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        if (isLite)
        {
            if (!captureAfterMs.HasValue && !waitForIdleMs.HasValue)
                waitForIdleMs = 2000;
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        long seqBefore = session.LastFrameSequence;
        bool syncedLocks = false;
        if (syncLocks is not null)
        {
            executor.SynchronizeLocks(session, syncLocks);
            syncedLocks = true;
        }

        int sentCount = (keys is { Length: > 0 } || releaseAll || !syncedLocks)
            ? await executor.ExecuteKeyAsync(session, keys, releaseAll, intervalMs, cancellationToken)
            : 0;

        var (image, _) = await executor.CaptureAfterActionWithMarksAsync(
            session, seqBefore, captureAfterMs, waitForIdleMs, settleMs, 0, 0,
            cropToChanged, cropPadding, imageFormat, imageQuality, maxImageWidth, showGrid, showMarks: false, includeIcons: false, ocrLanguage: null, showLastClick: false, cancellationToken,
            firstChangeTimeoutMs: isLite ? 650 : 900, textOnlyVision: textOnlyVision);
        var snapshot = session.Snapshot();
        bool changed = session.LastFrameSequence > seqBefore;
        string? changedText = await executor.CaptureChangedTextSummaryAsync(session, seqBefore, changed, null, cancellationToken);
        var (stuckWarning, circuitBroken) = session.RecordActionWithBreaker("key", null, null, changed, keys is { Length: > 0 } ? string.Join(",", keys) : null);
        string? modifierWarning = ConsoleInputExecutor.FindSeparateModifierWarning(keys);
        string? warning = stuckWarning is not null && modifierWarning is not null
            ? $"{modifierWarning} {stuckWarning}"
            : modifierWarning ?? stuckWarning;
        var payload = new
        {
            accepted = true,
            sentCount,
            releasedAll = releaseAll,
            syncedLocks,
            changedText,
            warning,
            error = circuitBroken ? stuckWarning : null,
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed,
            changedRegion = ConsoleGeometry.DescribeRegion(session.GetChangedRegionSince(seqBefore), snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType, failed: circuitBroken)
            : ToolReply.Result(payload, failed: circuitBroken);
    });

    [McpServerTool(Name = "console_type", Title = "Type Text into VM", Destructive = true, OpenWorld = false)]
    [Description("Type text into the guest window via scancode, native RDP unicode key events (layout-independent and clipboard-free under RdpEnhanced), or clipboard paste (with customizable pasteShortcut for Linux terminals). Optionally pass x and y or markId to click and focus an input field before typing in a single call. Defaults to auto.")]
    public Task<CallToolResult> Type(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Text content to type.")] string text,
        [Description("Press Enter automatically after typing finishes, default false.")] bool submitEnter = false,
        [Description("Input method: auto (default), scancode, unicode, or clipboard.")] string method = "auto",
        [Description("Optional fixed delay in milliseconds (0 to 10000) before capturing a screenshot, omit to skip screenshot.")] int? captureAfterMs = null,
        [Description("Optional wait for screen change and idle stability in milliseconds (0 to 15000) before capturing a screenshot, takes precedence over captureAfterMs.")] int? waitForIdleMs = null,
        [Description("Quiet settle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Automatically crop around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Clipboard paste shortcut, default Ctrl+V (use Ctrl+Shift+V or Shift+Insert for Linux terminals).")] string? pasteShortcut = null,
        [Description("Optional X coordinate to click and focus before typing, omit to type at current focus.")] double? x = null,
        [Description("Optional Y coordinate to click and focus before typing, omit to type at current focus.")] double? y = null,
        [Description("Optional Set-of-Mark ID to click and focus before typing.")] int? markId = null,
        [Description("Coordinate space when x and y are set: image (default, or normalized in lite profile), guest, or normalized (0 to 1000).")] string? coordinateSpace = null,
        [Description("Overlay numbered Set-of-Mark boxes on the attached screenshot, default false.")] bool showMarks = false,
        [Description("Overlay a red crosshair at the clicked focus position on the attached screenshot, default false.")] bool showLastAction = false,
        [Description("Allow clicking a markId whose surrounding screen region changed since annotation, default false.")] bool allowStaleMark = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        ConsoleGeometry.ValidateCaptureTiming(captureAfterMs, waitForIdleMs, settleMs);
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        if (!markId.HasValue && (x.HasValue != y.HasValue))
            throw new ArgumentException(L.Get("Inp_TypeBothXYRequired"));

        bool hasClickTarget = markId.HasValue || (x.HasValue && y.HasValue);
        if (isLite)
        {
            if (!captureAfterMs.HasValue && !waitForIdleMs.HasValue)
                waitForIdleMs = 2000;
            if (hasClickTarget)
                showLastAction = true;
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        long seqBefore = session.LastFrameSequence;
        ushort? clickedX = null;
        ushort? clickedY = null;
        if (hasClickTarget)
        {
            double effectiveX;
            double effectiveY;
            string effectiveSpace;
            if (markId.HasValue)
            {
                var mark = session.GetMark(markId.Value, allowStaleMark, isLite);
                effectiveX = mark.X + mark.Width / 2.0;
                effectiveY = mark.Y + mark.Height / 2.0;
                effectiveSpace = "guest";
            }
            else
            {
                effectiveX = x!.Value;
                effectiveY = y!.Value;
                effectiveSpace = ConsoleGeometry.ResolveEffectiveSpace(coordinateSpace, isLite, effectiveX, effectiveY);
            }
            var (px, py, _, _) = await executor.ExecuteMouseAsync(
                session, "click", effectiveX, effectiveY, effectiveSpace,
                ConsolePointerButton.Left, null, null, 10, 0, 30, null, cancellationToken);
            clickedX = px;
            clickedY = py;
            await Task.Delay(120, cancellationToken);
        }

        var (usedMethod, batchesSent) = await executor.ExecuteTypeAsync(session, text, submitEnter, method, pasteShortcut, cancellationToken);

        var (image, marks) = await executor.CaptureAfterActionWithMarksAsync(
            session, seqBefore, captureAfterMs, waitForIdleMs, settleMs, 0, 0,
            cropToChanged, cropPadding, imageFormat, imageQuality, maxImageWidth, showGrid, showMarks, includeIcons: true, ocrLanguage: null, showLastClick: showLastAction, cancellationToken,
            firstChangeTimeoutMs: isLite ? 650 : 900, textOnlyVision: textOnlyVision);
        var snapshot = session.Snapshot();
        bool changed = session.LastFrameSequence > seqBefore;
        string? changedText = await executor.CaptureChangedTextSummaryAsync(session, seqBefore, changed, null, cancellationToken);
        var (stuckWarning, circuitBroken) = session.RecordActionWithBreaker(
            "type",
            clickedX,
            clickedY,
            changed,
            text.Length > 24 ? text[..24] : text);
        string? imeWarning = await DetectRdpBasicChineseImeWarningAsync(session, snapshot, text, usedMethod, cancellationToken);
        string? warning = stuckWarning is not null && imeWarning is not null
            ? $"{imeWarning} {stuckWarning}"
            : imeWarning ?? stuckWarning;
        var payload = new
        {
            accepted = true,
            method = usedMethod,
            length = text.Length,
            batchesSent,
            submittedEnter = submitEnter,
            markId,
            guestX = clickedX,
            guestY = clickedY,
            normalizedX = clickedX.HasValue ? (int?)ConsoleGeometry.ToNormalized(clickedX.Value, snapshot.GuestWidth) : null,
            normalizedY = clickedY.HasValue ? (int?)ConsoleGeometry.ToNormalized(clickedY.Value, snapshot.GuestHeight) : null,
            changedText,
            warning,
            error = circuitBroken ? stuckWarning : null,
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed,
            changedRegion = ConsoleGeometry.DescribeRegion(session.GetChangedRegionSince(seqBefore), snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType, failed: circuitBroken)
            : ToolReply.Result(payload, failed: circuitBroken);
    });

    private async Task<string?> DetectRdpBasicChineseImeWarningAsync(
        ManagedConsoleSession session,
        ConsoleSessionSnapshot snapshot,
        string typedText,
        string usedMethod,
        CancellationToken cancellationToken)
    {
        if (usedMethod != "scancode"
            || !string.Equals(session.BackendId, ConsoleService.RdpBasicBackendId, StringComparison.Ordinal)
            || !typedText.Any(c => c is >= 'a' and <= 'z'))
        {
            return null;
        }

        return await ConsoleVisualDetector.DetectChineseImeBadgeAsync(session, ocrEngine, snapshot, cancellationToken)
            ? L.Get("Inp_RdpBasicChineseImeActiveWarning")
            : null;
    }

    [McpServerTool(Name = "console_batch", Title = "Execute Batched Console Actions", Destructive = true, OpenWorld = false)]
    [Description("Execute an ordered sequence of actions (click, markId click, OCR click_text, drag, wheel, key, type, clipboard_set, and wait/wait_idle/wait_change/wait_text) in a single tool call. Serialized per session and stops on first error with a diagnostic screenshot by default.")]
    public Task<CallToolResult> Batch(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Ordered action steps to execute (1 to 40 steps).")] ConsoleBatchStep[] steps,
        [Description("Default coordinate space: image (default, 1:1 with latest returned screenshot, falls back to guest if none), guest, or normalized.")] string defaultCoordinateSpace = "image",
        [Description("Abort remaining steps immediately when a step fails, default true.")] bool stopOnError = true,
        [Description("Attach a screenshot after the batch finishes, default true.")] bool includeScreenshot = true,
        [Description("Optional fixed delay in milliseconds (0 to 10000) before capturing the final screenshot.")] int? captureAfterMs = null,
        [Description("Optional wait for screen change and idle stability in milliseconds (0 to 15000) after the batch, takes precedence over captureAfterMs.")] int? waitForIdleMs = null,
        [Description("Quiet settle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Automatically crop around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Overlay numbered Set-of-Mark boxes on the screenshot, default false.")] bool showMarks = false,
        [Description("Optional BCP-47 OCR language tag used with showMarks.")] string? ocrLanguage = null,
        [Description("Also detect unlabeled icons and buttons when showMarks is true, default true.")] bool includeIcons = true,
        [Description("Overlay a red crosshair at the most recent click position, default false.")] bool showLastAction = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        ConsoleGeometry.ValidateCaptureTiming(captureAfterMs, waitForIdleMs, settleMs);
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        if (steps is null || steps.Length == 0) throw new ArgumentException(L.Get("Inp_StepsEmpty"));
        if (steps.Length > 40) throw new ArgumentException(L.Get("Inp_MaxBatchSteps40"));

        string[] allowedOps =
        [
            "move", "click", "double_click", "down", "up", "drag", "wheel",
            "key", "type", "clipboard_set",
            "wait", "wait_idle", "wait_change", "wait_text", "click_text",
            "screenshot"
        ];
        for (int i = 0; i < steps.Length; i++)
        {
            string op = (steps[i]?.Op ?? string.Empty).Trim().ToLowerInvariant();
            if (!allowedOps.Contains(op, StringComparer.Ordinal))
                throw new ArgumentException(L.Format("Inp_InvalidBatchOp", i, steps[i]?.Op));
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        long seqBefore = session.LastFrameSequence;
        int completedSteps = 0;
        int? failedStepIndex = null;
        string? failedStepOp = null;
        string? failedError = null;
        var stepLogs = new List<object>(steps.Length);
        var completedLabels = new List<string>(steps.Length);

        for (int i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            string op = step.Op.Trim().ToLowerInvariant();
            try
            {
                await executor.ExecuteBatchStepAsync(session, step, op, defaultCoordinateSpace, cancellationToken);
                completedSteps++;
                completedLabels.Add(FormatBatchStepLabel(i, op, step));
                stepLogs.Add(new { index = i, op, success = true, error = (string?)null });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failedStepIndex ??= i;
                failedStepOp ??= op;
                failedError ??= error.Message;
                stepLogs.Add(new { index = i, op, success = false, error = error.Message });
                if (stopOnError) break;
            }
        }

        EncodedConsoleImage? image = null;
        ConsoleScreenMark[]? marks = null;
        if (includeScreenshot && !session.IsDisconnected)
        {
            if (waitForIdleMs is int idleMs and > 0)
                await session.WaitForIdleAsync(seqBefore, idleMs, settleMs, cancellationToken);
            else if (captureAfterMs is int delayMs and > 0)
                await Task.Delay(delayMs, cancellationToken);

            var preSnap = session.Snapshot();
            var rawReg = session.GetChangedRegionSince(seqBefore);
            ConsoleCropRect? crop = cropToChanged
                ? ConsoleGeometry.BuildChangedCrop(rawReg, preSnap.GuestWidth, preSnap.GuestHeight, cropPadding)
                : null;
            var lastShotStep = steps.LastOrDefault(static s => string.Equals(s.Op.Trim(), "screenshot", StringComparison.OrdinalIgnoreCase));
            bool effectiveShowMarks = showMarks || (lastShotStep is not null && (lastShotStep.ShowMarks ?? true));
            bool effectiveShowGrid = showGrid || lastShotStep?.ShowGrid == true;
            bool effectiveIncludeIcons = lastShotStep?.IncludeIcons ?? includeIcons;
            string? effectiveOcrLang = ocrLanguage ?? lastShotStep?.Language;
            if (textOnlyVision)
            {
                marks = await session.CaptureMarksOnlyAsync(ocrEngine, crop, includeIcons: true, effectiveOcrLang, cancellationToken);
            }
            else
            {
                (image, marks) = await session.CaptureAtomicWithMarksAsync(
                    ocrEngine, imageFormat, imageQuality, maxImageWidth, crop,
                    effectiveShowGrid, effectiveShowMarks, effectiveIncludeIcons, effectiveOcrLang, showLastAction, cancellationToken);
            }
        }

        var snapshot = session.Snapshot();
        bool changed = session.LastFrameSequence > seqBefore;
        string? changedText = await executor.CaptureChangedTextSummaryAsync(session, seqBefore, changed, ocrLanguage, cancellationToken);
        var (warning, circuitBroken) = session.RecordActionWithBreaker("batch", session.LastClick?.X, session.LastClick?.Y, changed, $"{completedSteps}/{steps.Length}");
        bool allSucceeded = failedStepIndex is null && !circuitBroken;
        string? completedStepsSummary = failedStepIndex.HasValue && completedLabels.Count > 0
            ? string.Join(" -> ", completedLabels)
            : null;
        string? summaryError = null;
        if (failedStepIndex is not null)
        {
            summaryError = L.Format("Inp_BatchStepFailedSummary", failedStepIndex.Value, failedStepOp ?? string.Empty, failedError ?? L.Get("Reply_DefaultFailure"));
            if (completedStepsSummary is not null)
                summaryError += " " + L.Format("Inp_BatchCompletedResumeHint", completedStepsSummary);
        }
        else if (circuitBroken)
        {
            summaryError = warning;
        }
        var payload = new
        {
            completedSteps,
            totalSteps = steps.Length,
            failedStepIndex,
            failedStepOp,
            failedError,
            completedStepsSummary,
            error = summaryError,
            results = stepLogs,
            changedText,
            warning,
            session = snapshot,
            hasImage = image is not null,
            changed,
            changedRegion = ConsoleGeometry.DescribeRegion(session.GetChangedRegionSince(seqBefore), snapshot.GuestWidth, snapshot.GuestHeight),
            marks,
            image = ConsoleGeometry.DescribeImage(image)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType, failed: !allSucceeded)
            : ToolReply.Result(payload, failed: !allSucceeded);
    });

    private static string FormatBatchStepLabel(int index, string op, ConsoleBatchStep step)
    {
        string? arg = op switch
        {
            "key" when step.Keys is { Length: > 0 } => string.Join("+", step.Keys),
            "type" or "wait_text" or "click_text" => string.Join("||", ConsoleVisualDetector.ParseTargetCandidates(step.Text, step.TextAnyOf)),
            _ => null
        };
        if (string.IsNullOrWhiteSpace(arg))
            return $"{index}:{op}";
        if (arg.Length > 18)
            arg = arg[..18];
        return $"{index}:{op}({arg})";
    }
}
