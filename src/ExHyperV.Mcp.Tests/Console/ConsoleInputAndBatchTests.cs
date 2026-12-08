using System.Text;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Console;

[TestClass]
public sealed class ConsoleInputAndBatchTests
{
    [TestMethod]
    public async Task MouseSupportsNormalizedCoordsDoubleClickDragWheelMoveAnd120Notches()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1000, 500, 1); }
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake));

        var connectReply = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = connectReply.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var clickReply = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", 500, 500, coordinateSpace: "normalized", button: ConsolePointerButton.Right, captureAfterMs: 0));
        Assert.IsFalse(clickReply.IsError == true);
        Assert.AreEqual(3, fake.PointerEvents.Count);
        Assert.AreEqual(((ushort)500, (ushort)250, ConsolePointerButton.None, false, (short)0), fake.PointerEvents[0]);
        Assert.AreEqual(((ushort)500, (ushort)250, ConsolePointerButton.Right, true, (short)0), fake.PointerEvents[1]);
        Assert.AreEqual(((ushort)500, (ushort)250, ConsolePointerButton.Right, false, (short)0), fake.PointerEvents[2]);

        fake.PointerEvents.Clear();
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "double_click", 10, 20)).IsError == true);
        Assert.AreEqual(5, fake.PointerEvents.Count);

        fake.PointerEvents.Clear();
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "drag", 100, 100, toX: 250, toY: 160, steps: 3)).IsError == true);
        Assert.AreEqual(6, fake.PointerEvents.Count);
        Assert.AreEqual((100, 100, ConsolePointerButton.Left, true, (short)0), fake.PointerEvents[1]);
        Assert.AreEqual((250, 160, ConsolePointerButton.Left, false, (short)0), fake.PointerEvents[^1]);

        fake.PointerEvents.Clear();
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "wheel", 300, 200, wheelDelta: -300)).IsError == true);
        CollectionAssert.AreEqual(new short[] { 0, -120, -120, -60 }, fake.PointerEvents.Select(e => e.Wheel).ToArray());

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task MouseValidationImageSpaceModifiersAntiStuckAndTraceWork()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1000, 500, 1); }
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake));

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Missing x/y without markId fails with InvalidArgument.
        var missing = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click"));
        Assert.IsTrue(missing.IsError);
        Assert.AreEqual("InvalidArgument", missing.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
        Assert.AreEqual(0, fake.PointerEvents.Count);

        // 2. Scaled screenshot (maxWidth=500 -> 500x250 image of 1000x500 guest), then click with default/explicit image coordinate space + Ctrl modifier!
        var shot = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, format: "jpeg", maxWidth: 500));
        Assert.AreEqual(500, shot.StructuredContent!.Value.GetProperty("data").GetProperty("image").GetProperty("imageWidth").GetInt32());

        fake.PointerEvents.Clear();
        fake.KeyBatches.Clear();
        var imgClick = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 250, y: 125, coordinateSpace: "image", modifiers: ["Ctrl"]));
        Assert.IsFalse(imgClick.IsError == true);
        var clickData = imgClick.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(Math.Abs(clickData.GetProperty("guestX").GetInt32() - 500) <= 2);
        Assert.IsTrue(Math.Abs(clickData.GetProperty("guestY").GetInt32() - 250) <= 2);
        Assert.IsTrue(fake.KeyBatches.Count >= 2);
        Assert.IsTrue(fake.KeyBatches[0].All(k => k.Down));
        Assert.IsTrue(fake.KeyBatches[^1].All(k => !k.Down));

        // 3. Anti-stuck loop sentinel & console_trace.
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 250, y: 125)).IsError == true);
        var third = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 250, y: 125));
        string? warn = third.StructuredContent!.Value.GetProperty("data").GetProperty("warning").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(warn), "连续三次无画面变化点击应触发防卡死警告。");

        var trace = ToolReply.Normalize(await suite.Session.Trace(sessionId, limit: 10));
        Assert.IsFalse(trace.IsError == true);
        Assert.IsTrue(trace.StructuredContent!.Value.GetProperty("data").GetProperty("entries").GetArrayLength() >= 3);

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task KeyAndTypeSupportChordsPacingSyncLocksCustomPasteAndEnhancedClipboard()
    {
        var coalesced = ConsoleKeyMap.BuildAsciiBatches("ABC");
        Assert.AreEqual(1, coalesced.Count);
        Assert.AreEqual(8, coalesced[0].Count);

        var objects = new ApiObjects();
        var basic = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(640, 480, 1); }
        };
        var enhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(640, 480, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, backend) => backend == ConsoleService.RdpEnhancedBackendId ? enhanced : basic);
        Guid cadVmId = Guid.Empty;
        var suite = new ConsoleToolSuite(sessions, sendCad: id => { cadVmId = id; return Task.FromResult(ApiResponse.Ok()); });
        Guid vmId = Guid.NewGuid();

        var basicConn = ToolReply.Normalize(await suite.Session.Connect(vmId, backend: ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid basicId = basicConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Key(basicId, keys: ["Win+R", "Pause", "Ctrl+Alt+Del"], releaseAll: true, intervalMs: 0)).IsError == true);
        Assert.AreEqual(1, basic.ReleasedAllCount);
        Assert.AreEqual(1, basic.PauseCount);
        Assert.AreEqual(vmId, cadVmId);

        basic.KeyBatches.Clear();
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Type(basicId, "Host: OK", submitEnter: true)).IsError == true);
        Assert.IsTrue(basic.KeyBatches.Take(basic.KeyBatches.Count - 1).All(batch => batch.Count == 1));
        Assert.IsTrue(ToolReply.Normalize(await suite.Input.Type(basicId, "你好 ExHyperV")).IsError);
        await suite.Session.Disconnect(basicId);

        var enhConn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid enhId = enhConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Type(enhId, "你好 ExHyperV")).IsError == true);
        Assert.AreEqual("你好 ExHyperV\0", Encoding.Unicode.GetString(enhanced.LastClipboard!.Formats.Single(f => f.Id == 13).Data.Span));

        var syncReply = ToolReply.Normalize(await suite.Input.Key(enhId, syncLocks: ["NumLock"]));
        Assert.IsFalse(syncReply.IsError == true);
        Assert.IsTrue(syncReply.StructuredContent!.Value.GetProperty("data").GetProperty("syncedLocks").GetBoolean());
        Assert.AreEqual(ConsoleKeyboardToggleState.NumLock, enhanced.LastToggleState);

        enhanced.KeyBatches.Clear();
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Type(enhId, "终端测试", pasteShortcut: "Ctrl+Shift+V")).IsError == true);
        Assert.AreEqual(1, enhanced.KeyBatches.Count);
        Assert.AreEqual(6, enhanced.KeyBatches[0].Count);

        enhanced.RejectNextSendKeys = 2;
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Type(enhId, "ok", submitEnter: true)).IsError == true);
        Assert.AreEqual(0, enhanced.RejectNextSendKeys);

        await suite.Session.Disconnect(enhId);
    }

    [TestMethod]
    public async Task NativeUnicodeKeyboardInjectionAndRemoteCursorPerceptionWork()
    {
        var objects = new ApiObjects();
        var enhancedNoClip = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1280, 720, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, _) => enhancedNoClip);
        var suite = new ConsoleToolSuite(sessions);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Auto mode falls back to native Unicode on RdpEnhanced when clipboard is unavailable.
        var autoUnicode = ToolReply.Normalize(await suite.Input.Type(sessionId, "Café你", method: "auto"));
        Assert.IsFalse(autoUnicode.IsError == true);
        Assert.AreEqual("unicode", autoUnicode.StructuredContent!.Value.GetProperty("data").GetProperty("method").GetString());
        Assert.AreEqual(10, enhancedNoClip.UnicodeEvents.Count);
        Assert.AreEqual(((ushort)'é', true), enhancedNoClip.UnicodeEvents[6]);
        Assert.AreEqual(((ushort)'é', false), enhancedNoClip.UnicodeEvents[7]);
        Assert.AreEqual(((ushort)'你', true), enhancedNoClip.UnicodeEvents[8]);

        // 2. Remote cursor shape perception: I-beam, Arrow, and Hidden.
        enhancedNoClip.EmitCursor(SyntheticConsoleFixtures.CreateIBeamCursor());
        Assert.AreEqual("ibeam", sessions.Get(sessionId).CursorInfo.Shape);

        enhancedNoClip.EmitCursor(SyntheticConsoleFixtures.CreateArrowCursor());
        Assert.AreEqual("arrow", sessions.Get(sessionId).CursorInfo.Shape);

        var mouseMove = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "move", x: 100, y: 100, coordinateSpace: "guest"));
        Assert.IsFalse(mouseMove.StructuredContent!.Value.GetProperty("data").GetProperty("cursorChanged").GetBoolean());

        enhancedNoClip.EmitCursor(SyntheticConsoleFixtures.CreateIBeamCursor());
        Assert.AreEqual("ibeam", sessions.Get(sessionId).Snapshot().Cursor.Shape);
        Assert.IsTrue(sessions.Get(sessionId).Snapshot().Cursor.Visible);

        enhancedNoClip.EmitCursor(null);
        Assert.AreEqual("hidden", sessions.Get(sessionId).Snapshot().Cursor.Shape);
        Assert.IsFalse(sessions.Get(sessionId).Snapshot().Cursor.Visible);

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task ShowMarksClickTextAndBatchExecutionWorkAndStopOnErrorOrTimeout()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1000, 500, 1); }
        };
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines =
            [
                new ConsoleOcrLine("系 统", 100, 200, 60, 20, 100, 400, 60, 40, 130, 420, null),
                new ConsoleOcrLine(
                    "确定 取消", 200, 350, 560, 28, 200, 700, 560, 56, 480, 728,
                    [
                        new ConsoleOcrWord("确定", 200, 350, 60, 28, 200, 700, 60, 56, 230, 728),
                        new ConsoleOcrWord("取消", 700, 350, 60, 28, 700, 700, 60, 56, 730, 728)
                    ])
            ]
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake), fakeOcr);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var shot = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, showMarks: true, includeIcons: false));
        Assert.IsFalse(shot.IsError == true);
        Assert.AreEqual(3, shot.StructuredContent!.Value.GetProperty("data").GetProperty("marks").GetArrayLength());

        // console_click_text("取消") clicks word-cluster center x=730 (NOT line midpoint 480!).
        var clickCancel = ToolReply.Normalize(await suite.Input.ClickText(sessionId, "取消"));
        Assert.IsFalse(clickCancel.IsError == true);
        Assert.AreEqual(730, clickCancel.StructuredContent!.Value.GetProperty("data").GetProperty("guestX").GetInt32());

        // Multi-step batch combining wait_text + click_text + markId click + key + type!
        var batch = ToolReply.Normalize(await suite.Input.Batch(sessionId,
        [
            new ConsoleBatchStep { Op = "wait_text", Text = "系统", Ms = 1000 },
            new ConsoleBatchStep { Op = "click_text", Text = "系统" },
            new ConsoleBatchStep { Op = "click", MarkId = 1 },
            new ConsoleBatchStep { Op = "key", Keys = ["Ctrl+A"] },
            new ConsoleBatchStep { Op = "type", Text = "hello", SubmitEnter = true }
        ], includeScreenshot: true));
        Assert.IsFalse(batch.IsError == true);
        Assert.AreEqual(5, batch.StructuredContent!.Value.GetProperty("data").GetProperty("completedSteps").GetInt32());
        Assert.AreEqual(JsonValueKind.Null, batch.StructuredContent!.Value.GetProperty("data").GetProperty("failedStepIndex").ValueKind);
        Assert.AreEqual(1, batch.Content.OfType<ImageContentBlock>().Count());

        // Batch stops on out-of-bounds error and returns diagnostic screenshot.
        var failReply = ToolReply.Normalize(await suite.Input.Batch(sessionId,
        [
            new ConsoleBatchStep { Op = "wait", Ms = 5 },
            new ConsoleBatchStep { Op = "click", X = 5000, Y = 5000, CoordinateSpace = "guest" },
            new ConsoleBatchStep { Op = "key", Keys = ["Enter"] }
        ], stopOnError: true, includeScreenshot: true));
        Assert.IsTrue(failReply.IsError);
        Assert.AreEqual(1, failReply.StructuredContent!.Value.GetProperty("data").GetProperty("completedSteps").GetInt32());
        Assert.AreEqual(1, failReply.StructuredContent!.Value.GetProperty("data").GetProperty("failedStepIndex").GetInt32());

        // Batch wait_change timeout MUST fail the step cleanly.
        var bTimeout = ToolReply.Normalize(await suite.Input.Batch(sessionId, [new ConsoleBatchStep { Op = "wait_change", Ms = 80 }], includeScreenshot: false));
        Assert.IsTrue(bTimeout.IsError, "wait_change 超时必须触发批处理步骤失败。");

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task LiteProfileSupportsNormalizedDefaultAutoScreenshotFastIdleExitAndFlatClickTypeCombo()
    {
        var objects = new ApiObjects();
        int frameSeq = 1;
        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1280, 800, frameSeq++); }
        };
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines = [new ConsoleOcrLine("开始", 60, 740, 80, 30, 47, 925, 62, 38, 78, 944, null)]
        };
        var liteLaunch = McpLaunchOptions.Parse(["--profile", "lite"]);
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake), fakeOcr, launch: liteLaunch);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, showMarks: true));
        Assert.IsFalse(conn.IsError == true);
        var connData = conn.StructuredContent!.Value.GetProperty("data");
        Guid sessionId = connData.GetProperty("session").GetProperty("sessionId").GetGuid();
        Assert.AreEqual(1024, connData.GetProperty("image").GetProperty("imageWidth").GetInt32(), "lite 档位默认应限宽 1024。");
        Assert.IsFalse(connData.GetProperty("session").TryGetProperty("audioInputAvailable", out _), "lite 档位 session 应脱水去除无关字段。");
        Assert.IsFalse(connData.GetProperty("marks")[0].TryGetProperty("width", out _), "lite 档位 marks 应仅保留归一化中心坐标。");

        // 1. Missed click (0 frame change) fast-exits via firstChangeTimeoutMs (~650ms) instead of waiting 2000ms, while still returning auto-screenshot!
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var clickReply = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 500, y: 500));
        sw.Stop();
        Assert.IsFalse(clickReply.IsError == true);
        Assert.IsTrue(sw.ElapsedMilliseconds < 1500, $"无画面变化的点击应快速退出，实际耗时 {sw.ElapsedMilliseconds}ms。");
        var clickData = clickReply.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(Math.Abs(clickData.GetProperty("guestX").GetInt32() - 640) <= 2, "lite 档位默认应按 0..1000 归一化坐标换算。");
        Assert.IsTrue(Math.Abs(clickData.GetProperty("guestY").GetInt32() - 400) <= 2);
        Assert.IsTrue(clickData.GetProperty("hasImage").GetBoolean(), "lite 档位动作后应自动附带最新截图。");

        // 2. Flat Click + Type + Enter combo in a single console_type call!
        fake.PointerEvents.Clear();
        fake.KeyBatches.Clear();
        _ = Task.Run(async () =>
        {
            await Task.Delay(180);
            fake.EmitDeltaFrame(1280, 800, frameSeq++, new ConsoleFrameRegion(200, 200, 300, 80));
        });
        var comboReply = ToolReply.Normalize(await suite.Input.Type(sessionId, text: "ipconfig", submitEnter: true, x: 250, y: 500));
        Assert.IsFalse(comboReply.IsError == true);
        var comboData = comboReply.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(fake.PointerEvents.Any(p => p.Button == ConsolePointerButton.Left && p.Down), "点打一体应先发送左键点击聚焦。");
        Assert.IsTrue(comboData.GetProperty("submittedEnter").GetBoolean());
        Assert.IsTrue(Math.Abs(comboData.GetProperty("guestX").GetInt32() - 320) <= 2);
        Assert.IsTrue(comboData.GetProperty("hasImage").GetBoolean());

        // 3. Passing only x without y fails cleanly with InvalidArgument.
        Assert.IsTrue(ToolReply.Normalize(await suite.Input.Type(sessionId, text: "abc", x: 100)).IsError);

        // 4. Mixed alternating actions with no visual change trigger Con_StuckMixed on the 4th action,
        // and console_click_text misses include visible OCR candidates in the error message.
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 100, y: 100)).IsError == true);
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Type(sessionId, text: "a")).IsError == true);
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Key(sessionId, keys: ["Tab"])).IsError == true);
        var mixedFourth = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 200, y: 200));
        string? mixedWarn = mixedFourth.StructuredContent!.Value.GetProperty("data").GetProperty("warning").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(mixedWarn), "跨动作连续 4 次无变化应触发混合停滞警告。");

        var missReply = ToolReply.Normalize(await suite.Input.ClickText(sessionId, "不存在按钮"));
        Assert.IsTrue(missReply.IsError);
        Assert.Contains("开始", missReply.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task Round2InputGuardsExposeModifierChordFractionalCoordRepeatedClickMissAndBatchWaitTextErrors()
    {
        var objects = new ApiObjects();
        int frameSeq = 1;
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1280, 800, frameSeq++); }
        };
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines = [new ConsoleOcrLine("Confirm", 100, 100, 60, 20, 78, 125, 47, 25, 102, 138, null)]
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake), fakeOcr);
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var splitModReply = ToolReply.Normalize(await suite.Input.Key(sessionId, keys: ["Ctrl", "V"]));
        Assert.IsFalse(splitModReply.IsError == true);
        string? splitWarn = splitModReply.StructuredContent!.Value.GetProperty("data").GetProperty("warning").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(splitWarn));
        Assert.Contains("Ctrl+V", splitWarn!);

        var chordReply = ToolReply.Normalize(await suite.Input.Key(sessionId, keys: ["Ctrl+V"]));
        Assert.IsTrue(chordReply.StructuredContent!.Value.GetProperty("data").GetProperty("warning").ValueKind == System.Text.Json.JsonValueKind.Null);

        var ratioReply = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 0.15, y: 0.8));
        Assert.IsTrue(ratioReply.IsError);
        Assert.Contains("normalized", ratioReply.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);

        var miss1 = ToolReply.Normalize(await suite.Input.ClickText(sessionId, "MissingBtn"));
        string err1 = miss1.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        Assert.IsFalse(err1.Contains("showMarks=true", StringComparison.Ordinal));

        var miss2 = ToolReply.Normalize(await suite.Input.ClickText(sessionId, "MissingBtn"));
        string err2 = miss2.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("showMarks=true", err2);

        var batchTimeout = ToolReply.Normalize(await suite.Input.Batch(
            sessionId,
            [new ConsoleBatchStep { Op = "wait_text", Text = "MissingDialog", Ms = 120, PollIntervalMs = 100 }],
            includeScreenshot: false));
        Assert.IsTrue(batchTimeout.IsError);
        string batchErr = batchTimeout.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("wait_text", batchErr);
        Assert.Contains("Confirm", batchErr);

        // Taskbar OCR showing Chinese Pinyin ("中" + "拼") emits IME warning on RdpBasic ASCII scancodes,
        // whereas English mode ("英" + "拼") produces no false positive warning.
        fakeOcr.NextLines =
        [
            new ConsoleOcrLine("\u4E2D", 1120, 770, 20, 20, 875, 972, 16, 25, 883, 985, null),
            new ConsoleOcrLine("\u62FC", 1148, 770, 20, 20, 897, 972, 16, 25, 905, 985, null)
        ];
        fake.EmitPatternFrame(1280, 800, frameSeq++);
        var imeWarnReply = ToolReply.Normalize(await suite.Input.Type(sessionId, "ExHyperV MCP 2026"));
        Assert.IsFalse(imeWarnReply.IsError == true);
        string? imeWarn = imeWarnReply.StructuredContent!.Value.GetProperty("data").GetProperty("warning").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(imeWarn));
        Assert.Contains("Shift", imeWarn!);

        fakeOcr.NextLines =
        [
            new ConsoleOcrLine("\u82F1", 1120, 770, 20, 20, 875, 972, 16, 25, 883, 985, null),
            new ConsoleOcrLine("\u62FC", 1148, 770, 20, 20, 897, 972, 16, 25, 905, 985, null)
        ];
        _ = Task.Run(async () =>
        {
            await Task.Delay(120);
            fake.EmitPatternFrame(1280, 800, frameSeq++);
        });
        var engReply = ToolReply.Normalize(await suite.Input.Type(sessionId, "ExHyperV MCP 2026"));
        Assert.IsFalse(engReply.IsError == true);
        Assert.IsTrue(engReply.StructuredContent!.Value.GetProperty("data").GetProperty("warning").ValueKind == System.Text.Json.JsonValueKind.Null);

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task Round3CircuitBreakerChangedTextSelectionHintAndBatchResume()
    {
        var objects = new ApiObjects();
        long frameSeq = 1;
        long nextDeltaX = 100;
        long nextDeltaY = 100;
        int nextDeltaW = 80;
        int nextDeltaH = 80;
        bool emitDeltaOnPointer = false;

        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1280, 800, frameSeq++); },
            OnPointer = (conn, _, _, button, down, _) =>
            {
                if (emitDeltaOnPointer && button == ConsolePointerButton.Left && !down)
                {
                    conn.EmitDeltaFrame(1280, 800, frameSeq++, new ConsoleFrameRegion((int)nextDeltaX - 20, (int)nextDeltaY - 20, nextDeltaW, nextDeltaH));
                }
            }
        };
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines =
            [
                new ConsoleOcrLine("Run Dialog", 100, 100, 120, 24, 78, 125, 172, 155, 125, 140, null),
                new ConsoleOcrLine("Confirm", 300, 300, 80, 24, 234, 375, 297, 405, 265, 390, null)
            ]
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake), fakeOcr);
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Passive mouse:move does not advance or trip the circuit breaker; 5th unchanged interactive action trips it cleanly.
        for (int i = 0; i < 6; i++)
        {
            var move = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "move", x: 100 + i, y: 100));
            Assert.IsFalse(move.IsError == true);
        }
        for (int i = 1; i <= 4; i++)
        {
            var noop = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 500, y: 400, coordinateSpace: "guest"));
            Assert.IsFalse(noop.IsError == true, $"Click #{i} should not hard-fail yet.");
        }
        var trip5 = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 500, y: 400, coordinateSpace: "guest"));
        Assert.IsTrue(trip5.IsError == true, "5th consecutive unchanged interactive action should trip the soft circuit breaker.");
        string tripErr = trip5.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        Assert.Contains("5", tripErr);

        // 2. Re-inspecting via console_screenshot(showMarks=true) or console_ocr resets the breaker.
        var inspect = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, showMarks: true));
        Assert.IsFalse(inspect.IsError == true);
        var recovered = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 500, y: 400, coordinateSpace: "guest"));
        Assert.IsFalse(recovered.IsError == true, "showMarks screenshot must reset unchanged interactive streak.");

        // 3. changedText & selection-only hint heuristic on single click vs window open vs double_click.
        emitDeltaOnPointer = true;
        nextDeltaX = 120;
        nextDeltaY = 120;
        nextDeltaW = 88;
        nextDeltaH = 88;
        var smallIconClick = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 120, y: 120, coordinateSpace: "guest"));
        Assert.IsFalse(smallIconClick.IsError == true);
        var smallData = smallIconClick.StructuredContent!.Value.GetProperty("data");
        Assert.Contains("Run Dialog", smallData.GetProperty("changedText").GetString()!);
        Assert.IsFalse(string.IsNullOrWhiteSpace(smallData.GetProperty("hint").GetString()));
        Assert.Contains("double_click", smallData.GetProperty("hint").GetString()!);

        nextDeltaW = 420;
        nextDeltaH = 300;
        var windowOpenClick = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", x: 120, y: 120, coordinateSpace: "guest"));
        Assert.IsTrue(windowOpenClick.StructuredContent!.Value.GetProperty("data").GetProperty("hint").ValueKind == JsonValueKind.Null);

        // Coarse union dirty rect when clicking a markId with zero new OCR text still warns about double_click.
        var markOnlyHintClick = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", markId: 1, allowStaleMark: true));
        Assert.Contains("double_click", markOnlyHintClick.StructuredContent!.Value.GetProperty("data").GetProperty("hint").GetString()!);

        nextDeltaW = 88;
        nextDeltaH = 88;
        var dblIconClick = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "double_click", x: 120, y: 120, coordinateSpace: "guest"));
        Assert.IsTrue(dblIconClick.StructuredContent!.Value.GetProperty("data").GetProperty("hint").ValueKind == JsonValueKind.Null);
        emitDeltaOnPointer = false;

        // 4. Multi-candidate "a||b" & *AnyOf matching in Wait, ClickText, and Batch + batch screenshot step + resume hint.
        var waitPipe = ToolReply.Normalize(await suite.Vision.Wait(sessionId, timeoutMs: 300, untilTextContains: "Missing||Run Dialog", includeScreenshot: false));
        Assert.IsTrue(waitPipe.StructuredContent!.Value.GetProperty("data").GetProperty("matched").GetBoolean());

        var waitArr = ToolReply.Normalize(await suite.Vision.Wait(sessionId, timeoutMs: 300, untilTextAnyOf: ["Missing", "Confirm"], includeScreenshot: false));
        Assert.IsTrue(waitArr.StructuredContent!.Value.GetProperty("data").GetProperty("matched").GetBoolean());

        var clickAny = ToolReply.Normalize(await suite.Input.ClickText(sessionId, textAnyOf: ["Missing", "Confirm"]));
        Assert.IsFalse(clickAny.IsError == true);
        Assert.AreEqual("Confirm", clickAny.StructuredContent!.Value.GetProperty("data").GetProperty("matchedText").GetString());

        var batchShot = ToolReply.Normalize(await suite.Input.Batch(
            sessionId,
            [
                new ConsoleBatchStep { Op = "wait_text", Text = "NoMatch||Run Dialog", Ms = 250, PollIntervalMs = 100 },
                new ConsoleBatchStep { Op = "screenshot", ShowMarks = true },
                new ConsoleBatchStep { Op = "click_text", TextAnyOf = ["NoMatch", "Confirm"] }
            ],
            includeScreenshot: true));
        Assert.IsFalse(batchShot.IsError == true);
        Assert.IsTrue(batchShot.StructuredContent!.Value.GetProperty("data").GetProperty("marks").GetArrayLength() >= 2);

        var batchFailResume = ToolReply.Normalize(await suite.Input.Batch(
            sessionId,
            [
                new ConsoleBatchStep { Op = "key", Keys = ["Enter"] },
                new ConsoleBatchStep { Op = "wait_text", Text = "NeverAppears", Ms = 120, PollIntervalMs = 100 }
            ],
            includeScreenshot: false));
        Assert.IsTrue(batchFailResume.IsError == true);
        var resumeData = batchFailResume.StructuredContent!.Value.GetProperty("data");
        string completedSummary = resumeData.GetProperty("completedStepsSummary").GetString()!;
        Assert.Contains("0:key(Enter)", completedSummary);
        Assert.Contains(completedSummary, resumeData.GetProperty("error").GetString()!);

        await suite.Session.Disconnect(sessionId);
    }
}
