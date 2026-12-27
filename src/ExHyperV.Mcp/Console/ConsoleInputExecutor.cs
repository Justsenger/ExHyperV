using System.Diagnostics;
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
        CancellationToken cancellationToken,
        int horizontalWheel = 0)
    {
        if (horizontalWheel != 0 && (op != "wheel" || wheelDelta != 0 || horizontalWheel is < -12000 or > 12000))
            throw new ArgumentException(L.Get("Inp_WheelDeltaRange"));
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
                    if (horizontalWheel == 0 && (wheelDelta is 0 or < -12000 or > 12000))
                        throw new ArgumentException(L.Get("Inp_WheelDeltaRange"));
                    EnsureAccepted(input.SendPointer(px, py, ConsolePointerButton.None, false, 0), L.Get("Inp_OpWheelMove"), session);
                    await Task.Delay(20, cancellationToken);
                    int remaining = horizontalWheel == 0 ? wheelDelta : horizontalWheel;
                    while (remaining != 0)
                    {
                        short chunk = (short)Math.Clamp(remaining, -120, 120);
                        await EnsureAcceptedWithRetryAsync(session, () => input.SendPointer(px, py, ConsolePointerButton.None, false,
                            horizontalWheel == 0 ? chunk : (short)0, horizontalWheel == 0 ? (short)0 : chunk), L.Get("Inp_OpMouseWheel"), cancellationToken);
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

    internal static string? FindSeparateModifierWarning(string[]? keys)
    {
        if (keys is not { Length: >= 2 }) return null;
        for (int i = 0; i < keys.Length - 1; i++)
        {
            if (!IsStandaloneModifierToken(keys[i])) continue;
            int end = i + 1;
            while (end < keys.Length - 1 && IsStandaloneModifierToken(keys[end]))
                end++;
            if (IsStandaloneModifierToken(keys[end]))
                return null;
            string rawSlice = string.Join(", ", keys.Skip(i).Take(end - i + 1).Select(k => $"\"{k.Trim()}\""));
            string combined = string.Join("+", keys.Skip(i).Take(end - i + 1).Select(k => k.Trim()));
            return L.Format("Key_SeparateModifierWarning", rawSlice, combined);
        }
        return null;
    }

    private static bool IsStandaloneModifierToken(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Contains('+')) return false;
        return key.Trim().ToLowerInvariant() switch
        {
            "ctrl" or "control" or "lctrl" or "rctrl" or
            "shift" or "lshift" or "rshift" or
            "alt" or "lalt" or "ralt" or
            "win" or "lwin" or "rwin" or "windows" or "meta" or "cmd" or "super" => true,
            _ => false
        };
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
        bool isBasic = string.Equals(session.BackendId, ConsoleService.RdpBasicBackendId, StringComparison.Ordinal);
        string usedMethod = "none";
        int batchesSent = 0;

        if (text.Length > 0)
        {
            bool pureAscii = ConsoleKeyMap.IsPureAsciiTypeable(text);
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
                    var batches = ConsoleKeyMap.BuildAsciiBatches(text, ConsoleKeyMap.DefaultTypeBatchEvents);
                    bool needBatchRest = false;
                    foreach (var batch in batches)
                    {
                        bool firstInBatch = true;
                        foreach (var ev in batch)
                        {
                            if (firstInBatch && needBatchRest)
                                await Task.Delay(35, cancellationToken);
                            else if (!firstInBatch)
                                await Task.Delay(22, cancellationToken);
                            var keyEvent = ev;
                            await EnsureAcceptedWithRetryAsync(session, () => input.SendKey(keyEvent.ScanCode, keyEvent.Extended, keyEvent.Down), L.Get("Inp_OpSendScancode"), cancellationToken);
                            firstInBatch = false;
                        }
                        needBatchRest = true;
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
            // and RdpBasic scancode typing needs a short buffer drain so Enter arrives after the final character.
            int enterDelay = text.Length == 0 ? 0 : (usedMethod == "clipboard" ? 160 : (isBasic ? 100 : 45));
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
            formats.Add(new(0xC001, "HTML Format", Encoding.UTF8.GetBytes(html + "\0")));

        if (!clipboard.SetClipboard(new ConsoleClipboardData(formats)))
            throw new InvalidOperationException(L.Get("Clip_SendFailed"));
    }

    public async Task<(bool Matched, string? VisibleCandidates)> WaitForLiteralTextAsync(
        ManagedConsoleSession session,
        string? literalText,
        bool disappear,
        bool ignoreSpaces,
        string? language,
        int timeoutMs,
        int pollIntervalMs,
        CancellationToken cancellationToken,
        string[]? textAnyOf = null)
    {
        string[] targets = ConsoleVisualDetector.ParseTargetCandidates(literalText, textAnyOf);
        long deadline = Environment.TickCount64 + timeoutMs;
        long lastCheckedSeq = -1;
        bool hasCheckedFrame = false;
        ConsoleOcrResult? lastOcr = null;
        while (!session.IsDisconnected)
        {
            long curSeq = session.LastFrameSequence;
            if (curSeq != lastCheckedSeq || !hasCheckedFrame)
            {
                var ocr = await session.RecognizeOcrAsync(ocrEngine, null, language, includeWords: true, cancellationToken);
                if (ocr is not null)
                {
                    lastOcr = ocr;
                    hasCheckedFrame = true;
                    lastCheckedSeq = ocr.FrameSequence;
                    bool present = targets.Length == 0
                        || ConsoleVisualDetector.ContainsAnyLiteralText(ocr.FullText, targets, ignoreSpaces);
                    if (disappear ? !present : present) return (true, null);
                }
                else
                {
                    hasCheckedFrame = false;
                    lastCheckedSeq = curSeq;
                }
            }

            long left = deadline - Environment.TickCount64;
            if (left <= 0) break;
            await session.WaitForFrameAfterAsync(lastCheckedSeq, (int)Math.Min(pollIntervalMs, left), cancellationToken);
        }
        string? visibleCandidates = lastOcr is null
            ? null
            : FormatOcrCandidates(ConsoleVisualDetector.SplitOcrLineSegments(lastOcr));
        return (false, visibleCandidates);
    }

    public async Task<ConsoleClickTextHit> ExecuteClickTextAsync(
        ManagedConsoleSession session,
        string? literalText,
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
        CancellationToken cancellationToken,
        string[]? textAnyOf = null)
    {
        RequireButton(button);
        string[] targets = ConsoleVisualDetector.ParseTargetCandidates(literalText, textAnyOf);
        if (targets.Length == 0)
            throw new ArgumentException(L.Get("Inp_TextRequired"));
        string targetDisplay = string.Join(" || ", targets);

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
                        .Where(seg => ConsoleVisualDetector.MatchesAnyLiteralText(seg.Text, targets, exact, ignoreSpaces))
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
            int missStreak = session.RecordClickTextOutcome(false);
            string langs = lastOcr.AvailableLanguages.Count == 0 ? L.Get("Ocr_NoneWord") : string.Join(", ", lastOcr.AvailableLanguages);
            string? candidates = FormatOcrCandidates(allSegments);
            string message = candidates is null
                ? L.Format("Inp_ClickTextNotFound", targetDisplay, lastOcr.UsedLanguage, langs)
                : L.Format("Inp_ClickTextNotFoundWithCandidates", targetDisplay, lastOcr.UsedLanguage, langs, candidates);
            if (missStreak >= 2)
                message += " " + L.Format("Inp_ClickTextRepeatedMissHint", missStreak);
            throw new InvalidOperationException(message);
        }

        int index = occurrence < 0 ? matches.Count + occurrence : occurrence;
        if (index < 0 || index >= matches.Count)
            throw new ArgumentException(L.Format("Inp_ClickTextOccurrenceRange", targetDisplay, matches.Count, occurrence));

        var target = matches[index];
        double gx = target.X + target.Width / 2.0;
        double gy = target.Y + target.Height / 2.0;
        var (px, py, _, _) = await ExecuteMouseAsync(
            session, doubleClick ? "double_click" : "click", gx, gy, "guest",
            button, null, null, 10, 0, holdMs, modifiers, cancellationToken);

        session.RecordClickTextOutcome(true);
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
                    step.Modifiers, cancellationToken, step.HorizontalWheel ?? 0);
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
                if (idleMs is < 0 or > 15000) throw new ArgumentException(L.Get("Inp_BatchWaitIdleRange"));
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
                string[] waitTargets = ConsoleVisualDetector.ParseTargetCandidates(step.Text, step.TextAnyOf);
                if (waitTargets.Length == 0) throw new ArgumentException(L.Get("Inp_WaitTextRequiresText"));
                string waitDisplay = string.Join(" || ", waitTargets);
                int textTimeout = step.Ms ?? 10000;
                int textPoll = step.PollIntervalMs ?? 350;
                if (textTimeout is < 100 or > 30000) throw new ArgumentException(L.Get("Inp_BatchWaitTextRange"));
                if (textPoll is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
                var (foundText, visibleCandidates) = await WaitForLiteralTextAsync(
                    session, step.Text, step.Disappear ?? false, step.IgnoreSpaces ?? true,
                    step.Language, textTimeout, textPoll, cancellationToken, step.TextAnyOf);
                if (!foundText)
                {
                    throw new TimeoutException(step.Disappear == true
                        ? (visibleCandidates is null ? L.Format("Inp_WaitTextDisappearTimedOut", waitDisplay) : L.Format("Inp_WaitTextDisappearTimedOutWithCandidates", waitDisplay, visibleCandidates))
                        : (visibleCandidates is null ? L.Format("Inp_WaitTextAppearTimedOut", waitDisplay) : L.Format("Inp_WaitTextAppearTimedOutWithCandidates", waitDisplay, visibleCandidates)));
                }
                break;

            case "click_text":
                string[] clickTargets = ConsoleVisualDetector.ParseTargetCandidates(step.Text, step.TextAnyOf);
                if (clickTargets.Length == 0) throw new ArgumentException(L.Get("Inp_ClickTextRequiresText"));
                int clickTextWait = step.Ms ?? 0;
                int clickTextPoll = step.PollIntervalMs ?? 350;
                int clickTextHold = step.HoldMs ?? 30;
                if (clickTextWait is < 0 or > 30000) throw new ArgumentException(L.Get("Inp_BatchClickTextWaitRange"));
                if (clickTextPoll is < 100 or > 5000) throw new ArgumentException(L.Get("Vis_PollIntervalRange"));
                if (clickTextHold is < 0 or > 2000) throw new ArgumentException(L.Get("Inp_HoldMsRange"));
                await ExecuteClickTextAsync(
                    session, step.Text, step.DoubleClick ?? false, step.Button ?? ConsolePointerButton.Left,
                    clickTextHold, step.Exact ?? false, step.IgnoreSpaces ?? true, step.Occurrence ?? 0,
                    clickTextWait, clickTextPoll, step.Language, null, step.Modifiers, cancellationToken, step.TextAnyOf);
                break;

            case "screenshot":
                if (step.ShowMarks ?? true)
                {
                    await session.CaptureMarksOnlyAsync(
                        ocrEngine, null, step.IncludeIcons ?? true, step.Language, cancellationToken);
                }
                session.RecordScreenInspection();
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
        int firstChangeTimeoutMs = 900,
        bool textOnlyVision = false)
    {
        if (!waitForIdleMs.HasValue && !captureAfterMs.HasValue) return (null, null);
        if (waitForIdleMs is int idleMs and > 0)
            await session.WaitForIdleAsync(seqBefore, idleMs, settleMs, cancellationToken, requireChange: true, minWaitMs: minWaitMs, minChangedArea: minChangedArea, firstChangeTimeoutMs: firstChangeTimeoutMs);
        else if (captureAfterMs is int delayMs and > 0)
            await Task.Delay(delayMs, cancellationToken);

        var preSnap = session.Snapshot();
        var rawRegion = session.GetChangedRegionSince(seqBefore);
        ConsoleCropRect? crop = cropToChanged ? ConsoleGeometry.BuildChangedCrop(rawRegion, preSnap.GuestWidth, preSnap.GuestHeight, cropPadding) : null;
        if (textOnlyVision)
        {
            var marks = await session.CaptureMarksOnlyAsync(
                ocrEngine, crop, includeIcons: showMarks || includeIcons, ocrLanguage, cancellationToken);
            return (null, marks);
        }
        return await session.CaptureAtomicWithMarksAsync(
            ocrEngine, imageFormat, imageQuality, maxImageWidth, crop,
            showGrid, showMarks, includeIcons, ocrLanguage, showLastClick, cancellationToken);
    }

    public async Task<string?> CaptureChangedTextSummaryAsync(
        ManagedConsoleSession session,
        long seqBefore,
        bool changed,
        string? ocrLanguage,
        CancellationToken cancellationToken)
    {
        if (!changed || session.IsDisconnected) return null;
        var snap = session.Snapshot();
        var rawRegion = session.GetChangedRegionSince(seqBefore);
        if (rawRegion is not { IsEmpty: false } region) return null;

        long area = (long)region.Width * region.Height;
        long total = (long)Math.Max(1, snap.GuestWidth) * Math.Max(1, snap.GuestHeight);
        ConsoleCropRect? crop = area * 10 >= total * 6
            ? null
            : ConsoleGeometry.BuildChangedCrop(region, snap.GuestWidth, snap.GuestHeight, padding: 24);
        ConsoleOcrResult? ocr;
        try
        {
            ocr = await session.RecognizeOcrAsync(ocrEngine, crop, ocrLanguage, includeWords: false, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            if (ex is not OperationCanceledException) CoreDiagnostics.Report("McpConsoleOcrSummaryFailed", TraceEventType.Verbose, error: ex);
            return null;
        }
        if (ocr is null || ocr.Lines.Count == 0) return null;

        return FormatTextList(ocr.Lines.Select(static line => line.Text), " | ", maxItems: 8, maxItemLen: 60, maxTotalLen: 260);
    }

    public static string? DetectSelectionOnlyHint(
        bool isSingleLeftClick,
        bool changed,
        int guestX,
        int guestY,
        ConsoleFrameRegion? rawRegion,
        int guestWidth,
        int guestHeight,
        bool clickedTextOrMark = false,
        string? changedText = null,
        IEnumerable<string>? preClickTexts = null)
    {
        if (!isSingleLeftClick || !changed || rawRegion is not { IsEmpty: false } region) return null;
        if (guestHeight > 200 && guestY >= guestHeight - 52) return null;

        long area = (long)region.Width * region.Height;
        long maxArea = guestWidth > 0 && guestHeight > 0
            ? Math.Max(22000L, (long)guestWidth * guestHeight / 30)
            : 25600L;
        bool smallDeltaNearClick = region.Width <= 160 && region.Height <= 160 && area <= maxArea
            && guestX >= region.X - 36
            && guestX <= region.X + region.Width + 36
            && guestY >= region.Y - 36
            && guestY <= region.Y + region.Height + 36;
        if (smallDeltaNearClick) return L.Get("Inp_ClickSelectionOnlyHint");

        if (!clickedTextOrMark) return null;

        string[]? baselineTexts = preClickTexts?
            .Where(static t => !string.IsNullOrWhiteSpace(t))
            .ToArray();
        if (baselineTexts is not { Length: > 0 }) return null;

        if (string.IsNullOrWhiteSpace(changedText))
            return L.Get("Inp_ClickSelectionOnlyHint");

        string[] tokens = changedText.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        bool hasNewText = tokens.Any(token =>
            token.Length >= 2
            && !baselineTexts.Any(baseline =>
                ConsoleVisualDetector.ContainsLiteralText(baseline, token, ignoreSpaces: true)
                || ConsoleVisualDetector.ContainsLiteralText(token, baseline, ignoreSpaces: true)));
        return hasNewText ? null : L.Get("Inp_ClickSelectionOnlyHint");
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
        if (button == ConsolePointerButton.None || !Enum.IsDefined(button))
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
        => FormatTextList(segments.Select(static s => s.Text), ", ", maxItems: 18, maxItemLen: 40, maxTotalLen: 280);

    private static string? FormatTextList(
        IEnumerable<string> items,
        string separator,
        int maxItems,
        int maxItemLen,
        int maxTotalLen)
    {
        var sb = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count = 0;
        foreach (string raw in items)
        {
            string text = raw.Trim();
            if (text.Length == 0 || !seen.Add(text)) continue;
            if (text.Length > maxItemLen) text = text[..maxItemLen];
            int sepLen = sb.Length > 0 ? separator.Length : 0;
            if (sb.Length + sepLen + text.Length > maxTotalLen) break;
            if (sb.Length > 0) sb.Append(separator);
            sb.Append(text);
            if (++count >= maxItems) break;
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
