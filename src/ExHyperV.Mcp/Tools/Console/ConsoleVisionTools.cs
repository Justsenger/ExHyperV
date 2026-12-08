using System.ComponentModel;
using System.Diagnostics;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
public sealed class ConsoleVisionTools
{
    private readonly ConsoleSessions sessions;
    private readonly IConsoleOcrEngine ocrEngine;
    private readonly ConsoleInputExecutor executor;
    private readonly Action requireAdministrator;
    private readonly Func<Guid, CancellationToken, Task<object?>> queryHostVmDiagnostic;
    private readonly bool isLite;
    private readonly bool textOnlyVision;

    public ConsoleVisionTools(
        ConsoleSessions sessions,
        IConsoleOcrEngine ocrEngine,
        ConsoleInputExecutor executor,
        VmQueryService queryService,
        McpLaunchOptions launch)
        : this(
            sessions,
            ocrEngine,
            executor,
            ToolReply.RequireAdministrator,
            (vmId, ct) => QueryHostDiagnosticCoreAsync(queryService, vmId, ct),
            launch)
    { }

    internal ConsoleVisionTools(
        ConsoleSessions sessions,
        IConsoleOcrEngine ocrEngine,
        ConsoleInputExecutor executor,
        Action requireAdministrator,
        Func<Guid, CancellationToken, Task<object?>>? queryHostVmDiagnostic = null,
        McpLaunchOptions? launch = null)
    {
        this.sessions = sessions;
        this.ocrEngine = ocrEngine;
        this.executor = executor;
        this.requireAdministrator = requireAdministrator;
        this.queryHostVmDiagnostic = queryHostVmDiagnostic ?? ((_, _) => Task.FromResult<object?>(null));
        this.isLite = launch?.IsLite == true;
        this.textOnlyVision = launch?.TextOnlyVision == true;
    }

    [McpServerTool(Name = "console_screenshot", Title = "Capture VM Console Screenshot", ReadOnly = true, OpenWorld = false)]
    [Description("Atomically capture the current frame with optional Set-of-Mark boxes (text and icons) and coordinate grid. Supports cropToChanged 1:1 region inspection, skipUnchangedImage to save vision tokens, showLastAction crosshair, and waiting for frame change or idle before capture.")]
    public Task<CallToolResult> Screenshot(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Image format: jpeg or png, default jpeg.")] string format = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int quality = 85,
        [Description("Maximum output width in pixels (0 keeps native resolution), default 1280.")] int maxWidth = 1280,
        [Description("Optional crop origin X in guest pixels. All four crop parameters must be set together or omitted.")] int? cropX = null,
        [Description("Optional crop origin Y in guest pixels.")] int? cropY = null,
        [Description("Optional crop width in guest pixels.")] int? cropWidth = null,
        [Description("Optional crop height in guest pixels.")] int? cropHeight = null,
        [Description("Automatically crop 1:1 around the changed screen region with padding when no explicit crop is provided, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels around cropToChanged region (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Overlay a faint 0 to 1000 coordinate ruler grid, default false.")] bool showGrid = false,
        [Description("Baseline frame sequence used with waitForChangeMs, waitForIdleMs, cropToChanged, or skipUnchangedImage. Omit to use current frame.")] long? sinceSequence = null,
        [Description("Maximum wait time in milliseconds for a new frame after baseline (0 to 30000), default 0 captures immediately.")] int waitForChangeMs = 0,
        [Description("Maximum wait time in milliseconds for screen change followed by quiet idle (0 to 30000), takes precedence over waitForChangeMs when > 0.")] int waitForIdleMs = 0,
        [Description("Quiet idle duration in milliseconds used with waitForIdleMs (40 to 2000), default 180.")] int settleMs = 180,
        [Description("Atomically overlay Set-of-Mark boxes on the screenshot and return the marks table for markId clicking, default false.")] bool showMarks = false,
        [Description("Optional BCP-47 OCR language tag used with showMarks.")] string? ocrLanguage = null,
        [Description("Minimum wait time in milliseconds before idle can complete (0 to 10000), default 0.")] int minWaitMs = 0,
        [Description("Minimum changed pixel area required to count as activity (ignores blinking carets), default 0.")] int minChangedArea = 0,
        [Description("Also detect unlabeled icons, buttons, and switches when showMarks is true, default true.")] bool includeIcons = true,
        [Description("Skip returning image bytes when sinceSequence is provided and no new frame arrived, default false.")] bool skipUnchangedImage = false,
        [Description("Overlay a red crosshair at the most recent mouse click location, default false.")] bool showLastAction = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (waitForChangeMs is < 0 or > 30000) throw new ArgumentException(L.Get("Vis_WaitChange30sRange"));
        if (waitForIdleMs is < 0 or > 30000) throw new ArgumentException(L.Get("Vis_WaitIdle30sRange"));
        if (settleMs is < 40 or > 2000) throw new ArgumentException(L.Get("Geom_SettleRange"));
        if (minWaitMs is < 0 or > 10000) throw new ArgumentException(L.Get("Vis_MinWaitRange"));
        if (minChangedArea < 0) throw new ArgumentException(L.Get("Vis_MinAreaNegative"));
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        ConsoleCropRect? explicitCrop = ConsoleGeometry.ParseCrop(cropX, cropY, cropWidth, cropHeight);
        if (isLite)
        {
            if (quality == 85) quality = 75;
            if (maxWidth == 1280) maxWidth = 1024;
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        long baseline = sinceSequence ?? session.LastFrameSequence;
        if (waitForIdleMs > 0)
            await session.WaitForIdleAsync(baseline, waitForIdleMs, settleMs, cancellationToken, requireChange: true, minWaitMs: minWaitMs, minChangedArea: minChangedArea);
        else if (waitForChangeMs > 0)
            await session.WaitForFrameAfterAsync(baseline, waitForChangeMs, cancellationToken, minChangedArea);

        if (session.IsDisconnected)
        {
            var closed = session.Snapshot();
            var hostDiag = await queryHostVmDiagnostic(session.VmId, cancellationToken);
            return ToolReply.Result(new
            {
                error = L.Format("Vis_DisconnectedStatus", closed.LastDisconnectCode ?? 0, closed.LastDisconnectError ?? L.Get("Vis_ClosedFallback")),
                errorKind = "InvalidState",
                session = ConsoleGeometry.DescribeSession(closed, isLite),
                hostDiagnostic = hostDiag
            }, failed: true);
        }

        if (skipUnchangedImage && sinceSequence.HasValue && session.LastFrameSequence <= baseline && baseline > 0)
        {
            var unchangedSnap = session.Snapshot();
            return ToolReply.Result(new
            {
                session = ConsoleGeometry.DescribeSession(unchangedSnap, isLite),
                hasImage = false,
                changed = false,
                skippedUnchanged = true,
                changedRegion = (object?)null,
                marks = (object?)null,
                image = (object?)null
            });
        }

        var snapshotBefore = session.Snapshot();
        var rawRegion = session.GetChangedRegionSince(baseline);
        ConsoleCropRect? effectiveCrop = explicitCrop
            ?? (cropToChanged ? ConsoleGeometry.BuildChangedCrop(rawRegion, snapshotBefore.GuestWidth, snapshotBefore.GuestHeight, cropPadding) : null);
        if (showMarks || textOnlyVision)
            session.RecordScreenInspection();
        var (image, marks) = textOnlyVision
            ? ((EncodedConsoleImage?)null, await session.CaptureMarksOnlyAsync(
                ocrEngine, effectiveCrop, includeIcons: showMarks || includeIcons, ocrLanguage, cancellationToken))
            : await session.CaptureAtomicWithMarksAsync(
                ocrEngine, format, quality, maxWidth, effectiveCrop,
                showGrid, showMarks, includeIcons, ocrLanguage, showLastAction, cancellationToken);
        var snapshot = session.Snapshot();
        bool changed = !session.IsDisconnected && (image is not null ? image.FrameSequence : snapshot.LastFrameSequence) > baseline;
        var payload = new
        {
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed,
            skippedUnchanged = false,
            changedRegion = ConsoleGeometry.DescribeRegion(rawRegion, snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    [McpServerTool(Name = "console_ocr", Title = "Recognize Screen Text and Coordinates", ReadOnly = true, OpenWorld = false)]
    [Description("Run offline host Windows OCR on the current VM frame (or crop region) to extract lines, word segments, and 0 to 1000 normalized center coordinates with per-frame caching. Returns raw text and installed languages without local keyword filtering.")]
    public Task<CallToolResult> Ocr(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Optional BCP-47 OCR language tag (such as zh-Hans, en-US, or ja), omit to use host default.")] string? language = null,
        [Description("Optional crop origin X in guest pixels. All four crop parameters must be set together or omitted.")] int? cropX = null,
        [Description("Optional crop origin Y in guest pixels.")] int? cropY = null,
        [Description("Optional crop width in guest pixels.")] int? cropWidth = null,
        [Description("Optional crop height in guest pixels.")] int? cropHeight = null,
        [Description("Include word-level bounding boxes in each line, default false.")] bool includeWords = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        ConsoleCropRect? crop = ConsoleGeometry.ParseCrop(cropX, cropY, cropWidth, cropHeight);
        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        if (session.IsDisconnected)
            return ToolReply.Error(L.Get("Vis_ReconnectFirst"), ApiErrorKind.InvalidState);

        var result = await session.RecognizeOcrAsync(ocrEngine, crop, language, includeWords, cancellationToken);
        if (result is null)
            return ToolReply.Error(L.Get("Vis_NoFrameYet"), ApiErrorKind.InvalidState);
        session.RecordScreenInspection();

        return ToolReply.Result(new
        {
            usedLanguage = result.UsedLanguage,
            availableLanguages = result.AvailableLanguages,
            guestWidth = result.GuestWidth,
            guestHeight = result.GuestHeight,
            cropX = result.CropX,
            cropY = result.CropY,
            cropWidth = result.CropWidth,
            cropHeight = result.CropHeight,
            frameSequence = result.FrameSequence,
            fullText = result.FullText,
            lineCount = result.Lines.Count,
            lines = result.Lines
        });
    });

    [McpServerTool(Name = "console_wait", Title = "Wait Locally for Screen Condition", ReadOnly = true, OpenWorld = false)]
    [Description("Poll locally inside the MCP process at zero vision-token cost until the VM screen satisfies conditions (non-blank, frame change, idle stability, or literal OCR text appearing or disappearing, skipping duplicate OCR on static frames), then return once with an optional screenshot.")]
    public Task<CallToolResult> Wait(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Maximum wait timeout in milliseconds (100 to 60000), default 15000.")] int timeoutMs = 15000,
        [Description("Wait until the frame is no longer solid black or blank, default false.")] bool untilNonBlank = false,
        [Description("Wait until a new frame arrives after sinceSequence, default false.")] bool untilChanged = false,
        [Description("Wait until the screen stays quiet for settleMs milliseconds, default false.")] bool untilIdle = false,
        [Description("Quiet settle duration in milliseconds used with untilIdle (40 to 2000), default 200.")] int settleMs = 200,
        [Description("Optional baseline frame sequence, omit to use current frame.")] long? sinceSequence = null,
        [Description("Optional literal text expected to appear on screen via host offline OCR.")] string? untilTextContains = null,
        [Description("Optional literal text expected to disappear from screen via host offline OCR.")] string? untilTextDisappears = null,
        [Description("Optional BCP-47 OCR language tag, omit to use host default.")] string? ocrLanguage = null,
        [Description("OCR polling interval in milliseconds (100 to 5000), default 400.")] int pollIntervalMs = 400,
        [Description("Attach the current screenshot when waiting finishes, default true.")] bool includeScreenshot = true,
        [Description("Automatically crop around the changed region, default false.")] bool cropToChanged = false,
        [Description("Padding in pixels for cropToChanged (0 to 200), default 24.")] int cropPadding = 24,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Minimum wait time in milliseconds used with untilIdle (0 to 10000), default 0.")] int minWaitMs = 0,
        [Description("Minimum changed pixel area threshold used with untilIdle, default 0.")] int minChangedArea = 0,
        [Description("Ignore whitespace differences when matching OCR literal text, default true.")] bool ignoreSpaces = true,
        [Description("Overlay numbered Set-of-Mark boxes on the screenshot, default false.")] bool showMarks = false,
        [Description("Optional alternative literal texts expected to appear via OCR (matches if any matches).")] string[]? untilTextAnyOf = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (timeoutMs is < 100 or > 60000) throw new ArgumentException(L.Get("Vis_Timeout60sRange"));
        if (settleMs is < 40 or > 2000) throw new ArgumentException(L.Get("Geom_SettleRange"));
        if (minWaitMs is < 0 or > 10000) throw new ArgumentException(L.Get("Vis_MinWaitRange"));
        if (minChangedArea < 0) throw new ArgumentException(L.Get("Vis_MinAreaNegative"));
        if (pollIntervalMs is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
        if (cropPadding is < 0 or > 200) throw new ArgumentException(L.Get("Vis_CropPaddingRange"));
        if (isLite)
        {
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        string[] appearTargets = ConsoleVisualDetector.ParseTargetCandidates(untilTextContains, untilTextAnyOf);
        string[] disappearTargets = ConsoleVisualDetector.ParseTargetCandidates(untilTextDisappears);
        bool hasTextCond = appearTargets.Length > 0 || disappearTargets.Length > 0;
        if (!untilNonBlank && !untilChanged && !untilIdle && !hasTextCond)
        {
            if (isLite)
            {
                untilIdle = true;
                if (minWaitMs == 0) minWaitMs = Math.Min(timeoutMs, 800);
            }
            else
            {
                throw new ArgumentException(L.Get("Vis_WaitCondRequired"));
            }
        }

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        long baseline = sinceSequence ?? session.LastFrameSequence;
        var sw = Stopwatch.StartNew();
        long deadline = Environment.TickCount64 + timeoutMs;
        bool matched = false;
        string reason = "timeout";
        string? lastOcrText = null;
        long lastOcrSeq = -1;

        while (!session.IsDisconnected)
        {
            long remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) break;

            if (untilNonBlank && (session.LastFrameSequence == 0 || session.LastFrameIsBlank))
            {
                await session.WaitForNonBlankAsync((int)Math.Min(remaining, pollIntervalMs), cancellationToken);
                if (session.LastFrameSequence == 0 || session.LastFrameIsBlank) continue;
            }

            remaining = deadline - Environment.TickCount64;
            if (remaining <= 0) break;

            if (untilIdle)
            {
                bool settled = await session.WaitForIdleAsync(
                    baseline, (int)remaining, settleMs, cancellationToken,
                    requireChange: untilChanged, minWaitMs: minWaitMs, minChangedArea: minChangedArea);
                if (!settled || session.IsDisconnected) break;
            }
            else if (untilChanged && session.LastFrameSequence <= baseline)
            {
                bool gotChange = await session.WaitForFrameAfterAsync(baseline, (int)Math.Min(remaining, pollIntervalMs), cancellationToken, minChangedArea);
                if (!gotChange) continue;
            }

            if (hasTextCond)
            {
                long curSeq = session.LastFrameSequence;
                if (curSeq != lastOcrSeq || lastOcrText is null)
                {
                    var ocr = await session.RecognizeOcrAsync(ocrEngine, null, ocrLanguage, includeWords: false, cancellationToken);
                    if (ocr is not null)
                    {
                        lastOcrText = ocr.FullText;
                        lastOcrSeq = ocr.FrameSequence;
                    }
                    else
                    {
                        lastOcrText = null;
                        lastOcrSeq = curSeq;
                    }
                }
                if (lastOcrText is not null)
                {
                    bool containsOk = appearTargets.Length == 0
                        || ConsoleVisualDetector.ContainsAnyLiteralText(lastOcrText, appearTargets, ignoreSpaces);
                    bool disappearsOk = disappearTargets.Length == 0
                        || !ConsoleVisualDetector.ContainsAnyLiteralText(lastOcrText, disappearTargets, ignoreSpaces);
                    if (containsOk && disappearsOk)
                    {
                        matched = true;
                        reason = "matched";
                        break;
                    }
                }

                long left = deadline - Environment.TickCount64;
                if (left <= 0) break;
                await session.WaitForFrameAfterAsync(lastOcrSeq, (int)Math.Min(pollIntervalMs, left), cancellationToken);
                continue;
            }

            matched = true;
            reason = "matched";
            break;
        }

        if (session.IsDisconnected)
        {
            matched = false;
            reason = "disconnected";
        }
        sw.Stop();

        object? hostDiagnostic = (!matched || session.IsDisconnected)
            ? await queryHostVmDiagnostic(session.VmId, cancellationToken)
            : null;

        var snapshotBefore = session.Snapshot();
        var rawRegion = session.GetChangedRegionSince(baseline);
        ConsoleCropRect? crop = cropToChanged
            ? ConsoleGeometry.BuildChangedCrop(rawRegion, snapshotBefore.GuestWidth, snapshotBefore.GuestHeight, cropPadding)
            : null;
        var (image, marks) = includeScreenshot && !session.IsDisconnected
            ? (textOnlyVision
                ? ((EncodedConsoleImage?)null, await session.CaptureMarksOnlyAsync(
                    ocrEngine, crop, includeIcons: true, ocrLanguage, cancellationToken))
                : await session.CaptureAtomicWithMarksAsync(
                    ocrEngine, imageFormat, imageQuality, maxImageWidth, crop,
                    showGrid, showMarks, includeIcons: true, ocrLanguage, showLastClick: false, cancellationToken))
            : (null, null);
        var snapshot = session.Snapshot();
        var payload = new
        {
            matched,
            timedOut = !matched && !session.IsDisconnected,
            elapsedMs = (int)sw.ElapsedMilliseconds,
            reason,
            ocrText = lastOcrText,
            hostDiagnostic,
            session = ConsoleGeometry.DescribeSession(snapshot, isLite),
            hasImage = image is not null,
            changed = !session.IsDisconnected && (image is not null ? image.FrameSequence : snapshot.LastFrameSequence) > baseline,
            changedRegion = ConsoleGeometry.DescribeRegion(rawRegion, snapshot.GuestWidth, snapshot.GuestHeight, isLite),
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    [McpServerTool(Name = "console_capture_scroll", Title = "Auto-Scroll and Extract Full Page Text", Destructive = false, OpenWorld = false)]
    [Description("Automatically scroll down or up across multiple screens in one call, running offline host OCR, filtering out stationary sidebars or taskbars, and deduplicating overlapping page lines to read long settings pages, lists, or logs without multi-turn screenshots.")]
    public Task<CallToolResult> CaptureScroll(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Number of scroll steps (1 to 12), default 4.")] int scrollCount = 4,
        [Description("Mouse wheel delta per step (negative scrolls down, positive scrolls up, 120 per notch), default -600.")] int wheelDelta = -600,
        [Description("Pointer X position for scrolling (normalized 0 to 1000), default 500.")] double normalizedX = 500,
        [Description("Pointer Y position for scrolling (normalized 0 to 1000), default 500.")] double normalizedY = 500,
        [Description("Settle delay after each scroll in milliseconds (100 to 3000), default 350.")] int settleDelayMs = 350,
        [Description("Optional BCP-47 OCR language tag.")] string? language = null,
        [Description("Attach the final screenshot when scrolling finishes, default true.")] bool includeFinalScreenshot = true,
        [Description("Optional OCR crop origin X in guest pixels to exclude fixed sidebars or headers. All four crop parameters must be set together or omitted.")] int? cropX = null,
        [Description("Optional OCR crop origin Y in guest pixels.")] int? cropY = null,
        [Description("Optional OCR crop width in guest pixels.")] int? cropWidth = null,
        [Description("Optional OCR crop height in guest pixels.")] int? cropHeight = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (scrollCount is < 1 or > 12) throw new ArgumentException(L.Get("Vis_ScrollCountRange"));
        if (wheelDelta == 0) throw new ArgumentException(L.Get("Vis_WheelZero"));
        if (settleDelayMs is < 100 or > 3000) throw new ArgumentException(L.Get("Vis_SettleDelayRange"));
        ConsoleCropRect? ocrCrop = ConsoleGeometry.ParseCrop(cropX, cropY, cropWidth, cropHeight);

        using var lease = await sessions.UseAsync(sessionId, cancellationToken);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        var mergedLines = new List<string>();
        IReadOnlyList<ConsoleOcrLine>? prevOcrLines = null;
        int screensCaptured = 0;
        bool reachedEnd = false;

        async Task CollectCurrentScreenAsync()
        {
            var ocr = await session.RecognizeOcrAsync(ocrEngine, ocrCrop, language, includeWords: false, cancellationToken);
            if (ocr is null) return;
            screensCaptured++;
            var pageLines = ConsoleVisualDetector.FilterStationaryScrollLines(ocr.Lines, prevOcrLines);
            prevOcrLines = ocr.Lines;
            ConsoleVisualDetector.MergeScrollLines(mergedLines, pageLines);
        }

        await CollectCurrentScreenAsync();
        for (int i = 0; i < scrollCount; i++)
        {
            long seqBefore = session.LastFrameSequence;
            await executor.ExecuteMouseAsync(session, "wheel", normalizedX, normalizedY, "normalized", ConsolePointerButton.None, null, null, 10, wheelDelta, 30, null, cancellationToken);
            await Task.Delay(settleDelayMs, cancellationToken);
            if (session.LastFrameSequence == seqBefore)
            {
                reachedEnd = true;
                break;
            }
            await CollectCurrentScreenAsync();
        }

        var (image, _) = includeFinalScreenshot && !session.IsDisconnected && !textOnlyVision
            ? await session.CaptureAtomicWithMarksAsync(ocrEngine, "jpeg", 85, 1280, null, false, false, false, language, false, cancellationToken)
            : (null, null);

        var payload = new
        {
            screensCaptured,
            reachedEnd,
            lineCount = mergedLines.Count,
            lines = mergedLines,
            combinedText = string.Join("\n", mergedLines),
            session = session.Snapshot(),
            hasImage = image is not null,
            image = ConsoleGeometry.DescribeImage(image)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    private static async Task<object?> QueryHostDiagnosticCoreAsync(VmQueryService queryService, Guid vmId, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await queryService.QueryAsync(
                new VmQueryRequest([VmIdentityFields.State, VmIdentityFields.Uptime, VmProcessorFields.UsagePercent], [vmId]),
                cancellationToken);
            if (!reply.HasData || reply.Data.VirtualMachines.Count == 0) return null;
            return FormatHostDiagnostic(reply.Data.VirtualMachines[0]);
        }
        catch { return null; }
    }

    internal static object FormatHostDiagnostic(VmQueryRow vm)
    {
        var stateCell = vm.Get(VmIdentityFields.State);
        var uptimeCell = vm.Get(VmIdentityFields.Uptime);
        var cpuCell = vm.Get(VmProcessorFields.UsagePercent);
        return new
        {
            vmState = stateCell is { HasValue: true } ? stateCell.Value.ToString() : null,
            uptime = uptimeCell is { HasValue: true } ? uptimeCell.Value.ToString() : null,
            cpuUsagePercent = cpuCell is { HasValue: true } ? (double?)cpuCell.Value : null
        };
    }
}
