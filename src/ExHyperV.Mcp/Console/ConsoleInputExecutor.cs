using System.Text;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Console;

public sealed class ConsoleInputExecutor
{
    private readonly IConsoleOcrEngine ocrEngine;
    private readonly Func<Guid, Task<ApiResponse>> sendCtrlAltDel;

    public ConsoleInputExecutor(IConsoleOcrEngine ocrEngine)
        : this(ocrEngine, VmInputService.SendCtrlAltDelAsync)
    { }

    internal ConsoleInputExecutor(IConsoleOcrEngine ocrEngine, Func<Guid, Task<ApiResponse>> sendCtrlAltDel)
    {
        this.ocrEngine = ocrEngine;
        this.sendCtrlAltDel = sendCtrlAltDel;
    }

    public void SynchronizeLocks(ManagedConsoleSession session, IReadOnlyList<string> syncLocks)
    {
        var input = session.Connection.Input ?? throw new InvalidOperationException(L.Get("Inp_NoInputChannel"));
        var flags = ConsoleKeyMap.ParseToggleState(syncLocks);
        EnsureAccepted(input.SynchronizeKeyboard(flags), L.Get("Inp_OpSyncLocks"), session);
    }

    public async Task<(ushort Px, ushort Py, ushort EndX, ushort EndY)> ExecuteMouseAsync(
        ManagedConsoleSession session,
        string op,
        double x,
        double y,
        string coordinateSpace,
        ConsolePointerButton button,
        double? toX,
        double? toY,
        int steps,
        int wheelDelta,
        int holdMs,
        IReadOnlyList<string>? modifiers,
        CancellationToken cancellationToken)
    {
        var input = session.Connection.Input ?? throw new InvalidOperationException(L.Get("Inp_NoInputChannel"));
        var (guestW, guestH) = session.GuestSize;
        if (guestW <= 0 || guestH <= 0)
            throw new InvalidOperationException(L.Get("Inp_NoFirstFrame"));

        (ushort px, ushort py) = ConsoleGeometry.ResolvePoint(x, y, guestW, guestH, coordinateSpace, session.LastImageMapping);
        (ushort endX, ushort endY) = (px, py);

        var modDown = ConsoleKeyMap.BuildModifierEvents(modifiers, down: true);
        var modUp = ConsoleKeyMap.BuildModifierEvents(modifiers, down: false);
        bool modsPressed = false;
        try
        {
            if (modDown.Count > 0)
            {
                await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(modDown), L.Get("Inp_OpPressModifiers"), cancellationToken);
                modsPressed = true;
                await Task.Delay(15, cancellationToken);
            }

            switch (op)
            {
                case "move":
                    EnsureAccepted(input.SendPointer(px, py, ConsolePointerButton.None, false, 0), L.Get("Inp_OpMouseMove"), session);
                    break;
                case "click":
                    RequireButton(button);
                    await SendReliableClickAsync(session, input, px, py, button, holdMs, cancellationToken);
                    session.RecordLastClick(px, py);
                    break;
                case "double_click":
                    RequireButton(button);
                    int tapHold = Math.Min(holdMs, 30);
                    await SendReliableClickAsync(session, input, px, py, button, tapHold, cancellationToken);
                    await Task.Delay(40, cancellationToken);
                    await SendReliableClickAsync(session, input, px, py, button, tapHold, cancellationToken, skipInitialMove: true);
                    session.RecordLastClick(px, py);
                    break;
                case "down":
                    RequireButton(button);
                    EnsureAccepted(input.SendPointer(px, py, button, true, 0), L.Get("Inp_OpMouseDown"), session);
                    break;
                case "up":
                    RequireButton(button);
                    EnsureAccepted(input.SendPointer(px, py, button, false, 0), L.Get("Inp_OpMouseUp"), session);
                    break;
                case "drag":
                    RequireButton(button);
                    if (!toX.HasValue || !toY.HasValue)
                        throw new ArgumentException(L.Get("Inp_DragRequiresToXY"));
                    if (steps is < 1 or > 60)
                        throw new ArgumentException(L.Get("Inp_DragStepsRange"));
                    (endX, endY) = ConsoleGeometry.ResolvePoint(toX.Value, toY.Value, guestW, guestH, coordinateSpace, session.LastImageMapping);
                    EnsureAccepted(input.SendPointer(px, py, ConsolePointerButton.None, false, 0), L.Get("Inp_OpDragStartMove"), session);
                    EnsureAccepted(input.SendPointer(px, py, button, true, 0), L.Get("Inp_OpDragDown"), session);
                    bool released = false;
                    try
                    {
                        for (int step = 1; step <= steps; step++)
                        {
                            double t = (double)step / steps;
                            ushort curX = (ushort)Math.Clamp((int)Math.Round(px + (endX - px) * t), 0, guestW - 1);
                            ushort curY = (ushort)Math.Clamp((int)Math.Round(py + (endY - py) * t), 0, guestH - 1);
                            await Task.Delay(12, cancellationToken);
                            EnsureAccepted(input.SendPointer(curX, curY, ConsolePointerButton.None, false, 0), L.Get("Inp_OpDragMove"), session);
                        }
                        EnsureAccepted(input.SendPointer(endX, endY, button, false, 0), L.Get("Inp_OpDragUp"), session);
                        released = true;
                        session.RecordLastClick(endX, endY);
                    }
                    finally
                    {
                        if (!released)
                        {
                            try { input.SendPointer(endX, endY, button, false, 0); } catch { }
                        }
                    }
                    break;
                case "wheel":
                    if (wheelDelta is 0 or < -12000 or > 12000)
                        throw new ArgumentException(L.Get("Inp_WheelDeltaRange"));
                    EnsureAccepted(input.SendPointer(px, py, ConsolePointerButton.None, false, 0), L.Get("Inp_OpWheelMove"), session);
                    await Task.Delay(20, cancellationToken);
                    int remaining = wheelDelta;
                    while (remaining != 0)
                    {
                        short chunk = (short)Math.Clamp(remaining, -120, 120);
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendPointer(px, py, ConsolePointerButton.None, false, chunk), L.Get("Inp_OpMouseWheel"), cancellationToken);
                        remaining -= chunk;
                        if (remaining != 0) await Task.Delay(25, cancellationToken);
                    }
                    break;
            }
        }
        finally
        {
            if (modsPressed && modUp.Count > 0)
            {
                try { input.SendKeys(modUp); } catch { }
            }
        }

        return (px, py, endX, endY);
    }

    public async Task<int> ExecuteKeyAsync(
        ManagedConsoleSession session,
        string[]? keys,
        bool releaseAll,
        int intervalMs,
        CancellationToken cancellationToken)
    {
        if (intervalMs is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_IntervalRange"));
        if (!releaseAll && (keys is null || keys.Length == 0))
            throw new ArgumentException(L.Get("Inp_KeysOrReleaseRequired"));
        if (keys is { Length: > 64 })
            throw new ArgumentException(L.Get("Inp_MaxKeys64"));

        var chords = keys is null ? [] : keys.Select(ConsoleKeyMap.ParseChord).ToArray();
        var input = session.Connection.Input ?? throw new InvalidOperationException(L.Get("Inp_NoInputChannel"));

        if (releaseAll)
            EnsureAccepted(input.ReleaseAllInputs(), L.Get("Inp_OpReleaseAll"), session);

        for (int i = 0; i < chords.Length; i++)
        {
            if (i > 0 && intervalMs > 0) await Task.Delay(intervalMs, cancellationToken);
            KeyChord chord = chords[i];
            if (chord.IsCtrlAltDel)
            {
                var reply = await sendCtrlAltDel(session.VmId);
                if (!reply.Success)
                    throw new InvalidOperationException(reply.Error ?? L.Get("Inp_CtrlAltDelFailed"));
            }
            else if (chord.IsPause)
            {
                await EnsureAcceptedWithRetryAsync(session, () => input.SendPause(), L.Get("Inp_OpSendPause"), cancellationToken);
            }
            else
            {
                string keyLabel = keys![i];
                await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(chord.Events), L.Format("Inp_OpSendKey", keyLabel), cancellationToken);
            }
        }

        return chords.Length;
    }

    public async Task<(string UsedMethod, int BatchesSent)> ExecuteTypeAsync(
        ManagedConsoleSession session,
        string text,
        bool submitEnter,
        string method,
        string? pasteShortcut,
        CancellationToken cancellationToken)
    {
        if (text is null) throw new ArgumentException(L.Get("Clip_TextNull"));
        if (text.Length == 0 && !submitEnter) throw new ArgumentException(L.Get("Inp_TypeEmptyNoEnter"));
        if (text.Length > 65536) throw new ArgumentException(L.Get("Inp_TypeTooLong"));

        string mode = (method ?? "auto").Trim().ToLowerInvariant();
        if (mode is not ("auto" or "scancode" or "unicode" or "clipboard"))
            throw new ArgumentException(L.Get("Inp_InvalidTypeMethod"));

        var input = session.Connection.Input ?? throw new InvalidOperationException(L.Get("Inp_NoInputChannel"));
        string usedMethod = "none";
        int batchesSent = 0;

        if (text.Length > 0)
        {
            bool pureAscii = ConsoleKeyMap.IsPureAsciiTypeable(text);
            bool isBasic = string.Equals(session.BackendId, ConsoleService.RdpBasicBackendId, StringComparison.Ordinal);
            bool clipboardReady = session.Connection.Clipboard is { IsAvailable: true };

            if (mode == "auto")
            {
                if (pureAscii) usedMethod = "scancode";
                else if (clipboardReady) usedMethod = "clipboard";
                else if (!isBasic) usedMethod = "unicode";
                else usedMethod = "clipboard";
            }
            else
            {
                usedMethod = mode;
            }

            if (usedMethod == "scancode")
            {
                if (isBasic)
                {
                    if (text.Length > 4096)
                        throw new ArgumentException(L.Get("Inp_RdpBasicScancodeLimit"));
                    var batches = ConsoleKeyMap.BuildAsciiBatches(text, 128);
                    bool firstEvent = true;
                    foreach (var batch in batches)
                    {
                        foreach (var ev in batch)
                        {
                            if (!firstEvent) await Task.Delay(12, cancellationToken);
                            var keyEvent = ev;
                            await EnsureAcceptedWithRetryAsync(session, () => input.SendKey(keyEvent.ScanCode, keyEvent.Extended, keyEvent.Down), L.Get("Inp_OpSendScancode"), cancellationToken);
                            firstEvent = false;
                        }
                        batchesSent++;
                    }
                }
                else
                {
                    var batches = ConsoleKeyMap.BuildAsciiBatches(text, ConsoleKeyMap.DefaultTypeBatchEvents);
                    for (int i = 0; i < batches.Count; i++)
                    {
                        if (i > 0) await Task.Delay(15, cancellationToken);
                        var batch = batches[i];
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(batch), L.Format("Inp_OpTypeBatch", i + 1), cancellationToken);
                        batchesSent++;
                    }
                }
            }
            else if (usedMethod == "unicode")
            {
                if (isBasic)
                    throw new NotSupportedException(L.Get("Inp_RdpBasicNoUnicode"));
                if (text.Length > 4096)
                    throw new ArgumentException(L.Get("Inp_UnicodeLengthLimit"));

                int index = 0;
                foreach (char ch in text)
                {
                    if (ch == '\r') continue;
                    if (ch == '\n')
                    {
                        var nlEvents = ConsoleKeyMap.ParseChord("Enter").Events;
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(nlEvents), L.Get("Inp_OpSendNewline"), cancellationToken);
                    }
                    else if (ch == '\t')
                    {
                        var tabEvents = ConsoleKeyMap.ParseChord("Tab").Events;
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(tabEvents), L.Get("Inp_OpSendTab"), cancellationToken);
                    }
                    else
                    {
                        ushort code = ch;
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendUnicodeKey(code, true), L.Get("Inp_OpUnicodeDown"), cancellationToken);
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendUnicodeKey(code, false), L.Get("Inp_OpUnicodeUp"), cancellationToken);
                    }
                    batchesSent++;
                    if (++index < text.Length) await Task.Delay(6, cancellationToken);
                }
            }
            else
            {
                var clipboard = session.Connection.Clipboard;
                if (clipboard is null || !clipboard.IsAvailable)
                    throw new NotSupportedException(L.Get("Clip_PasteNotAvailable"));

                byte[] bytes = Encoding.Unicode.GetBytes(text + "\0");
                var data = new ConsoleClipboardData([new ConsoleClipboardFormat(13, null, bytes)]);
                if (!clipboard.SetClipboard(data))
                    throw new InvalidOperationException(L.Get("Clip_SendFailed"));

                await Task.Delay(65, cancellationToken);
                var pasteEvents = ConsoleKeyMap.PasteShortcutEvents(pasteShortcut);
                await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(pasteEvents), L.Get("Inp_OpPasteShortcut"), cancellationToken);
                batchesSent = 1;
            }
        }

        if (submitEnter)
        {
            // RDP clipboard uses delayed rendering (CB_FORMAT_DATA_REQUEST round-trip + terminal insertion),
            // so wait longer than scancode/unicode typing to prevent Enter from arriving before pasted text.
            int enterDelay = text.Length == 0 ? 0 : (usedMethod == "clipboard" ? 160 : 45);
            if (enterDelay > 0) await Task.Delay(enterDelay, cancellationToken);
            var enterEvents = ConsoleKeyMap.ParseChord("Enter").Events;
            await EnsureAcceptedWithRetryAsync(session, () => input.SendKeys(enterEvents), L.Get("Inp_OpSubmitEnter"), cancellationToken);
        }

        return (usedMethod, batchesSent);
    }

    public static void ExecuteClipboardSet(ManagedConsoleSession session, string text, string? html = null)
    {
        if (text is null) throw new ArgumentException(L.Get("Clip_TextNull"));
        if (text.Length > 262144) throw new ArgumentException(L.Get("Clip_TextTooLong"));
        var clipboard = session.Connection.Clipboard;
        if (clipboard is null || !clipboard.IsAvailable)
            throw new NotSupportedException(L.Get("Clip_NotAvailable"));

        var formats = new List<ConsoleClipboardFormat>
        {
            new(13, null, Encoding.Unicode.GetBytes(text + "\0"))
        };
        if (!string.IsNullOrEmpty(html))
            formats.Add(new(0, "HTML Format", Encoding.UTF8.GetBytes(html + "\0")));

        if (!clipboard.SetClipboard(new ConsoleClipboardData(formats)))
            throw new InvalidOperationException(L.Get("Clip_SendFailed"));
    }

    public async Task<bool> WaitForLiteralTextAsync(
        ManagedConsoleSession session,
        string literalText,
        bool disappear,
        bool ignoreSpaces,
        string? language,
        int timeoutMs,
        int pollIntervalMs,
        CancellationToken cancellationToken)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        long lastCheckedSeq = -1;
        bool hasCheckedFrame = false;
        while (!session.IsDisconnected)
        {
            long curSeq = session.LastFrameSequence;
            if (curSeq != lastCheckedSeq || !hasCheckedFrame)
            {
                var ocr = await session.RecognizeOcrAsync(ocrEngine, null, language, includeWords: false, cancellationToken);
                if (ocr is not null)
                {
                    hasCheckedFrame = true;
                    lastCheckedSeq = ocr.FrameSequence;
                    bool present = ConsoleVisualDetector.ContainsLiteralText(ocr.FullText, literalText, ignoreSpaces);
                    if (disappear ? !present : present) return true;
                }
                else
                {
                    hasCheckedFrame = false;
                    lastCheckedSeq = curSeq;
                }
            }

            long left = deadline - Environment.TickCount64;
            if (left <= 0) return false;
            await session.WaitForFrameAfterAsync(lastCheckedSeq, (int)Math.Min(pollIntervalMs, left), cancellationToken);
        }
        return false;
    }

    public async Task<ConsoleClickTextHit> ExecuteClickTextAsync(
        ManagedConsoleSession session,
        string literalText,
        bool doubleClick,
        ConsolePointerButton button,
        int holdMs,
        bool exact,
        bool ignoreSpaces,
        int occurrence,
        int waitMs,
        int pollIntervalMs,
        string? language,
        ConsoleCropRect? searchCrop,
        IReadOnlyList<string>? modifiers,
        CancellationToken cancellationToken)
    {
        RequireButton(button);
        long deadline = Environment.TickCount64 + waitMs;
        ConsoleOcrResult? lastOcr = null;
        List<ConsoleOcrLine> allSegments = [];
        List<ConsoleOcrLine> matches = [];
        long lastCheckedSeq = -1;

        while (!session.IsDisconnected)
        {
            long curSeq = session.LastFrameSequence;
            if (curSeq != lastCheckedSeq || lastOcr is null)
            {
                lastOcr = await session.RecognizeOcrAsync(ocrEngine, searchCrop, language, includeWords: true, cancellationToken);
                lastCheckedSeq = lastOcr?.FrameSequence ?? curSeq;
                if (lastOcr is not null)
                {
                    allSegments = ConsoleVisualDetector.SplitOcrLineSegments(lastOcr);
                    matches = allSegments
                        .Where(seg => ConsoleVisualDetector.MatchesLiteralText(seg.Text, literalText, exact, ignoreSpaces))
                        .ToList();
                    if (matches.Count > 0) break;
                }
            }

            long left = deadline - Environment.TickCount64;
            if (left <= 0) break;
            await session.WaitForFrameAfterAsync(lastCheckedSeq, (int)Math.Min(pollIntervalMs, left), cancellationToken);
        }

        if (lastOcr is null)
            throw new InvalidOperationException(L.Get("Vis_NoFrameYet"));
        if (matches.Count == 0)
        {
            string langs = lastOcr.AvailableLanguages.Count == 0 ? L.Get("Ocr_NoneWord") : string.Join(", ", lastOcr.AvailableLanguages);
            string? candidates = FormatOcrCandidates(allSegments);
            throw new InvalidOperationException(candidates is null
                ? L.Format("Inp_ClickTextNotFound", literalText, lastOcr.UsedLanguage, langs)
                : L.Format("Inp_ClickTextNotFoundWithCandidates", literalText, lastOcr.UsedLanguage, langs, candidates));
        }

        int index = occurrence < 0 ? matches.Count + occurrence : occurrence;
        if (index < 0 || index >= matches.Count)
            throw new ArgumentException(L.Format("Inp_ClickTextOccurrenceRange", literalText, matches.Count, occurrence));

        var target = matches[index];
        double gx = target.X + target.Width / 2.0;
        double gy = target.Y + target.Height / 2.0;
        var (px, py, _, _) = await ExecuteMouseAsync(
            session, doubleClick ? "double_click" : "click", gx, gy, "guest",
            button, null, null, 10, 0, holdMs, modifiers, cancellationToken);

        return new ConsoleClickTextHit(target, matches.Count, index, px, py);
    }

    public async Task ExecuteBatchStepAsync(
        ManagedConsoleSession session,
        ConsoleBatchStep step,
        string op,
        string defaultCoordinateSpace,
        CancellationToken cancellationToken)
    {
        switch (op)
        {
            case "move":
            case "click":
            case "double_click":
            case "down":
            case "up":
            case "drag":
            case "wheel":
                double xVal;
                double yVal;
                string space;
                if (step.MarkId.HasValue)
                {
                    var mark = session.GetMark(step.MarkId.Value, step.AllowStaleMark ?? false);
                    xVal = mark.X + mark.Width / 2.0;
                    yVal = mark.Y + mark.Height / 2.0;
                    space = "guest";
                }
                else
                {
                    if (!step.X.HasValue || !step.Y.HasValue)
                        throw new ArgumentException(L.Format("Inp_BatchCoordOrMarkRequired", op));
                    xVal = step.X.Value;
                    yVal = step.Y.Value;
                    space = step.CoordinateSpace ?? defaultCoordinateSpace;
                }
                int hold = step.HoldMs ?? 30;
                if (hold is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_HoldMsRange"));
                await ExecuteMouseAsync(
                    session, op, xVal, yVal, space,
                    step.Button ?? ConsolePointerButton.Left,
                    step.ToX, step.ToY, step.Steps ?? 10, step.WheelDelta ?? 0, hold,
                    step.Modifiers, cancellationToken);
                break;

            case "key":
                await ExecuteKeyAsync(session, step.Keys, step.ReleaseAll ?? false, step.IntervalMs ?? 30, cancellationToken);
                break;

            case "type":
                await ExecuteTypeAsync(session, step.Text ?? string.Empty, step.SubmitEnter ?? false, step.Method ?? "auto", step.PasteShortcut, cancellationToken);
                break;

            case "clipboard_set":
                ExecuteClipboardSet(session, step.Text ?? throw new ArgumentException(L.Get("Inp_ClipboardSetRequiresText")));
                break;

            case "wait":
                int ms = step.Ms ?? 200;
                if (ms is < 0 or > 10000) throw new ArgumentException(L.Get("Inp_BatchWaitRange"));
                if (ms > 0) await Task.Delay(ms, cancellationToken);
                break;

            case "wait_idle":
                int idleMs = step.Ms ?? 2000;
                int settle = step.SettleMs ?? 180;
                int minWait = step.MinWaitMs ?? 0;
                int minArea = step.MinChangedArea ?? 0;
                if (idleMs is < 0 or > 15000) throw new ArgumentException(L.Get("Geom_WaitForIdleRange"));
                if (settle is < 40 or > 2000) throw new ArgumentException(L.Get("Geom_SettleRange"));
                if (minWait is < 0 or > 10000) throw new ArgumentException(L.Get("Vis_MinWaitRange"));
                if (minArea < 0) throw new ArgumentException(L.Get("Vis_MinAreaNegative"));
                long stepBaseSeq = session.LastFrameSequence;
                int preChangeWindow = Math.Min(idleMs, Math.Max(450, minWait));
                if (preChangeWindow > 0)
                    await session.WaitForFrameAfterAsync(stepBaseSeq, preChangeWindow, cancellationToken, minArea);
                bool becameIdle = await session.WaitForIdleAsync(stepBaseSeq, idleMs, settle, cancellationToken, requireChange: false, minWaitMs: minWait, minChangedArea: minArea);
                if (!becameIdle)
                    throw new TimeoutException(L.Format("Inp_WaitIdleTimedOut", idleMs, settle));
                break;

            case "wait_change":
                int changeMs = step.Ms ?? 3000;
                int changeMinArea = step.MinChangedArea ?? 0;
                if (changeMs is < 0 or > 30000) throw new ArgumentException(L.Get("Inp_BatchWaitChangeRange"));
                if (changeMinArea < 0) throw new ArgumentException(L.Get("Vis_MinAreaNegative"));
                bool sawChange = await session.WaitForFrameAfterAsync(session.LastFrameSequence, changeMs, cancellationToken, changeMinArea);
                if (!sawChange)
                    throw new TimeoutException(L.Format("Inp_WaitChangeTimedOut", changeMs));
                break;

            case "wait_text":
                if (string.IsNullOrWhiteSpace(step.Text)) throw new ArgumentException(L.Get("Inp_WaitTextRequiresText"));
                int textTimeout = step.Ms ?? 10000;
                int textPoll = step.PollIntervalMs ?? 350;
                if (textTimeout is < 100 or > 30000) throw new ArgumentException(L.Get("Inp_BatchWaitTextRange"));
                if (textPoll is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
                bool foundText = await WaitForLiteralTextAsync(
                    session, step.Text, step.Disappear ?? false, step.IgnoreSpaces ?? true,
                    step.Language, textTimeout, textPoll, cancellationToken);
                if (!foundText)
                {
                    throw new TimeoutException(step.Disappear == true
                        ? L.Format("Inp_WaitTextDisappearTimedOut", step.Text)
                        : L.Format("Inp_WaitTextAppearTimedOut", step.Text));
                }
                break;

            case "click_text":
                if (string.IsNullOrWhiteSpace(step.Text)) throw new ArgumentException(L.Get("Inp_ClickTextRequiresText"));
                int clickTextWait = step.Ms ?? 0;
                int clickTextPoll = step.PollIntervalMs ?? 350;
                int clickTextHold = step.HoldMs ?? 30;
                if (clickTextWait is < 0 or > 30000) throw new ArgumentException(L.Get("Inp_BatchClickTextWaitRange"));
                if (clickTextPoll is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
                if (clickTextHold is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_HoldMsRange"));
                await ExecuteClickTextAsync(
                    session, step.Text, step.DoubleClick ?? false, step.Button ?? ConsolePointerButton.Left,
                    clickTextHold, step.Exact ?? false, step.IgnoreSpaces ?? true, step.Occurrence ?? 0,
                    clickTextWait, clickTextPoll, step.Language, null, step.Modifiers, cancellationToken);
                break;
        }
    }

    public async Task<(EncodedConsoleImage? Image, ConsoleScreenMark[]? Marks)> CaptureAfterActionWithMarksAsync(
        ManagedConsoleSession session,
        long seqBefore,
        int? captureAfterMs,
        int? waitForIdleMs,
        int settleMs,
        int minWaitMs,
        int minChangedArea,
        bool cropToChanged,
        int cropPadding,
        string imageFormat,
        int imageQuality,
        int maxImageWidth,
        bool showGrid,
        bool showMarks,
        bool includeIcons,
        string? ocrLanguage,
        bool showLastClick,
        CancellationToken cancellationToken,
        int firstChangeTimeoutMs = 900)
    {
        if (!waitForIdleMs.HasValue && !captureAfterMs.HasValue) return (null, null);
        if (waitForIdleMs is int idleMs and > 0)
            await session.WaitForIdleAsync(seqBefore, idleMs, settleMs, cancellationToken, requireChange: true, minWaitMs: minWaitMs, minChangedArea: minChangedArea, firstChangeTimeoutMs: firstChangeTimeoutMs);
        else if (captureAfterMs is int delayMs and > 0)
            await Task.Delay(delayMs, cancellationToken);

        var preSnap = session.Snapshot();
        var rawRegion = session.GetChangedRegionSince(seqBefore);
        ConsoleCropRect? crop = cropToChanged ? ConsoleGeometry.BuildChangedCrop(rawRegion, preSnap.GuestWidth, preSnap.GuestHeight, cropPadding) : null;
        return await session.CaptureAtomicWithMarksAsync(
            ocrEngine, imageFormat, imageQuality, maxImageWidth, crop,
            showGrid, showMarks, includeIcons, ocrLanguage, showLastClick, cancellationToken);
    }

    private static async Task SendReliableClickAsync(
        ManagedConsoleSession session,
        IConsoleInput input,
        ushort px,
        ushort py,
        ConsolePointerButton button,
        int holdMs,
        CancellationToken cancellationToken,
        bool skipInitialMove = false)
    {
        if (!skipInitialMove)
        {
            await EnsureAcceptedWithRetryAsync(session, () => input.SendPointer(px, py, ConsolePointerButton.None, false, 0), L.Get("Inp_OpMouseLocate"), cancellationToken);
            if (holdMs > 0) await Task.Delay(15, cancellationToken);
        }

        await EnsureAcceptedWithRetryAsync(session, () => input.SendPointer(px, py, button, true, 0), L.Get("Inp_OpMouseDown"), cancellationToken);
        bool released = false;
        try
        {
            if (holdMs > 0) await Task.Delay(holdMs, cancellationToken);
            await EnsureAcceptedWithRetryAsync(session, () => input.SendPointer(px, py, button, false, 0), L.Get("Inp_OpMouseUp"), cancellationToken);
            released = true;
        }
        finally
        {
            if (!released)
            {
                try { input.SendPointer(px, py, button, false, 0); } catch { }
            }
        }
    }

    private static void RequireButton(ConsolePointerButton button)
    {
        if (button == ConsolePointerButton.None)
            throw new ArgumentException(L.Get("Inp_ButtonRequired"));
    }

    private static void EnsureAccepted(bool accepted, string operation, ManagedConsoleSession? session = null)
    {
        if (accepted) return;
        if (session is { IsDisconnected: true })
        {
            var snap = session.Snapshot();
            throw new InvalidOperationException(L.Format("Inp_RejectedDisconnected", operation, snap.LastDisconnectCode ?? 0, snap.LastDisconnectError ?? L.Get("Vis_ClosedFallback")));
        }
        throw new InvalidOperationException(L.Format("Inp_RejectedNotReady", operation));
    }

    private static string? FormatOcrCandidates(List<ConsoleOcrLine> segments)
    {
        if (segments.Count == 0) return null;
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (var seg in segments)
        {
            string text = seg.Text.Trim();
            if (text.Length == 0 || !seen.Add(text)) continue;
            if (text.Length > 40) text = text[..40];
            if (sb.Length > 0) sb.Append(", ");
            if (sb.Length + text.Length > 280) break;
            sb.Append(text);
            if (++count >= 18) break;
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    private static async Task EnsureAcceptedWithRetryAsync(
        ManagedConsoleSession session,
        Func<bool> submit,
        string operation,
        CancellationToken cancellationToken,
        int maxWaitMs = 2000)
    {
        if (submit()) return;
        long deadline = Environment.TickCount64 + maxWaitMs;
        while (!session.IsDisconnected && Environment.TickCount64 < deadline)
        {
            await Task.Delay(25, cancellationToken);
            if (submit()) return;
        }
        EnsureAccepted(false, operation, session);
    }
}
