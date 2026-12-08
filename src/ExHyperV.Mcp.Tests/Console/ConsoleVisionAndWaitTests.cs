using System.Reflection;
using System.Text.Json;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Models;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Console;

[TestClass]
public sealed class ConsoleVisionAndWaitTests
{
    [TestMethod]
    public async Task ScreenshotSupportsPngCropScaleGridCropToChangedAndWaitForIdle()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(320, 160, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions);

        var connectReply = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = connectReply.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // Explicit lossless PNG crop.
        var cropReply = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, format: "png", maxWidth: 0, cropX: 8, cropY: 4, cropWidth: 16, cropHeight: 8));
        Assert.IsFalse(cropReply.IsError == true);
        var pngBlock = cropReply.Content.OfType<ImageContentBlock>().Single();
        Assert.AreEqual("image/png", pngBlock.MimeType);
        using (var ms = new MemoryStream(pngBlock.DecodedData.ToArray()))
        using (var bmp = new System.Drawing.Bitmap(ms))
        {
            Assert.AreEqual(16, bmp.Width);
            Assert.AreEqual(8, bmp.Height);
            var pixel = bmp.GetPixel(0, 0);
            Assert.AreEqual((byte)((8 * 4) & 0xFF), pixel.R);
            Assert.AreEqual((byte)((4 * 8) & 0xFF), pixel.G);
            Assert.AreEqual(200, pixel.B);
        }

        // Optional grid overlay modifies rendered preview without mutating frame.
        var plainPng = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, format: "png", maxWidth: 0, showGrid: false));
        var gridPng = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, format: "png", maxWidth: 0, showGrid: true));
        Assert.IsTrue(gridPng.StructuredContent!.Value.GetProperty("data").GetProperty("image").GetProperty("gridOverlay").GetBoolean());
        CollectionAssert.AreNotEqual(
            plainPng.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray(),
            gridPng.Content.OfType<ImageContentBlock>().Single().DecodedData.ToArray());

        // waitForIdleMs + cropToChanged auto-crops around merged dirty rects + padding (10px).
        _ = Task.Run(async () =>
        {
            await Task.Delay(30);
            fake.EmitDeltaFrame(320, 160, 2, new ConsoleFrameRegion(40, 20, 60, 40));
            await Task.Delay(30);
            fake.EmitDeltaFrame(320, 160, 3, new ConsoleFrameRegion(80, 40, 80, 40));
        });
        var idleReply = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, format: "png", maxWidth: 0, cropToChanged: true, cropPadding: 10, sinceSequence: 1, waitForIdleMs: 2000, settleMs: 90));
        Assert.IsFalse(idleReply.IsError == true);
        var idleData = idleReply.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(idleData.GetProperty("changed").GetBoolean());
        var img = idleData.GetProperty("image");
        Assert.AreEqual(30, img.GetProperty("cropX").GetInt32());
        Assert.AreEqual(10, img.GetProperty("cropY").GetInt32());
        Assert.AreEqual(140, img.GetProperty("cropWidth").GetInt32());
        Assert.AreEqual(80, img.GetProperty("cropHeight").GetInt32());
        Assert.AreEqual(140, img.GetProperty("imageWidth").GetInt32());
        Assert.AreEqual(0, fake.ActiveFrameLeases);

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task OcrAndWaitSupportRealWindowsWinRtOcrFrameCacheAndConditionPolling()
    {
        // 1. Exercise real host Windows.Media.Ocr via COM vtables on a rendered ConsoleFrame.
        using var bmp = new System.Drawing.Bitmap(400, 120, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(System.Drawing.Color.White);
            using var font = new System.Drawing.Font("Segoe UI", 28, System.Drawing.FontStyle.Bold, System.Drawing.GraphicsUnit.Pixel);
            g.DrawString("ExHyperV 2026", font, System.Drawing.Brushes.Black, new System.Drawing.PointF(24, 34));
        }
        byte[] bgra = new byte[400 * 120 * 4];
        var bits = bmp.LockBits(new(0, 0, 400, 120), System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        try { System.Runtime.InteropServices.Marshal.Copy(bits.Scan0, bgra, 0, bgra.Length); }
        finally { bmp.UnlockBits(bits); }

        using var realFrame = new ConsoleFrame(400, 120, 400 * 4, bgra, 1);
        var winOcr = new WindowsConsoleOcrEngine();
        var realOcr = await winOcr.RecognizeAsync(realFrame);
        Assert.IsTrue(realOcr.AvailableLanguages.Count > 0, "宿主机应返回可用 OCR 语言列表。");
        Assert.IsTrue(realOcr.FullText.Contains("ExHyperV", StringComparison.OrdinalIgnoreCase) || realOcr.FullText.Contains("2026"),
            $"真实 Windows OCR 应识别出渲染文字，实际返回：{realOcr.FullText}");
        Assert.IsTrue(realOcr.Lines.Count > 0);
        Assert.IsTrue(realOcr.Lines[0].CenterX is > 0 and < 1000);

        // 2. Test console_ocr per-frame caching and console_wait condition polling.
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitBlankFrame(320, 160, 1); }
        };
        var fakeOcr = new FakeConsoleOcrEngine { NextText = "Loading..." };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions, fakeOcr);

        var connReply = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), waitForFirstFrameMs: 0, includeScreenshot: false));
        Guid sessionId = connReply.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            fake.EmitPatternFrame(320, 160, 2);
            await Task.Delay(120);
            fakeOcr.NextText = "Setup Complete 100%";
            fake.EmitPatternFrame(320, 160, 3);
        });

        var waitReply = ToolReply.Normalize(await suite.Vision.Wait(sessionId, timeoutMs: 3000, untilNonBlank: true, untilTextContains: "Complete", pollIntervalMs: 100));
        Assert.IsFalse(waitReply.IsError == true);
        var waitData = waitReply.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(waitData.GetProperty("matched").GetBoolean());
        Assert.AreEqual("Setup Complete 100%", waitData.GetProperty("ocrText").GetString());
        Assert.AreEqual(1, waitReply.Content.OfType<ImageContentBlock>().Count());

        int callsBefore = fakeOcr.RecognizeCallCount;
        var ocrReply1 = ToolReply.Normalize(await suite.Vision.Ocr(sessionId));
        var ocrReply2 = ToolReply.Normalize(await suite.Vision.Ocr(sessionId));
        Assert.IsFalse(ocrReply1.IsError == true);
        Assert.IsFalse(ocrReply2.IsError == true);
        Assert.AreEqual("Setup Complete 100%", ocrReply1.StructuredContent!.Value.GetProperty("data").GetProperty("fullText").GetString());
        Assert.IsTrue(fakeOcr.RecognizeCallCount - callsBefore <= 1, "同一帧重复调用 console_ocr 应直接命中缓存。");

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task WaitUntilIdleHandlesStaticScreenHistoryOverflowAndRejectsContinuousAnimation()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(800, 600, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Static screen finishes quickly without burning timeoutMs.
        await Task.Delay(120);
        var waitReply = ToolReply.Normalize(await suite.Vision.Wait(sessionId, timeoutMs: 5000, untilIdle: true, settleMs: 80, includeScreenshot: false));
        Assert.IsFalse(waitReply.IsError == true);
        var waitData = waitReply.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(waitData.GetProperty("matched").GetBoolean());
        Assert.IsTrue(waitData.GetProperty("elapsedMs").GetInt32() < 1500, "已静止画面不应空等满超时。");

        // 2. Overflow frameHistory (>256 frames) since seq 1 -> GetChangedRegionSince(1) returns full 800x600 bounds.
        for (int seq = 2; seq <= 280; seq++)
            fake.EmitDeltaFrame(800, 600, seq, new ConsoleFrameRegion(10, 10, 20, 20));
        var region = sessions.Get(sessionId).GetChangedRegionSince(1);
        Assert.IsNotNull(region);
        Assert.AreEqual(new ConsoleFrameRegion(0, 0, 800, 600), region.Value);

        // 3. Continuous animation MUST return matched=false on timeout (never false-positive true!).
        using var animCts = new CancellationTokenSource();
        long animSeq = 300;
        var animTask = Task.Run(async () =>
        {
            while (!animCts.IsCancellationRequested)
            {
                await Task.Delay(35, animCts.Token);
                fake.EmitPatternFrame(800, 600, Interlocked.Increment(ref animSeq));
            }
        });
        try
        {
            var idleTimeout = ToolReply.Normalize(await suite.Vision.Wait(sessionId, timeoutMs: 260, untilChanged: true, untilIdle: true, settleMs: 180, includeScreenshot: false));
            Assert.IsFalse(idleTimeout.StructuredContent!.Value.GetProperty("data").GetProperty("matched").GetBoolean(), "持续动画未静默超时必须返回 matched=false。");
            Assert.IsTrue(idleTimeout.StructuredContent!.Value.GetProperty("data").GetProperty("timedOut").GetBoolean());
        }
        finally
        {
            animCts.Cancel();
            try { await animTask; } catch { }
        }

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task WordGapSplittingIconDetectionStaleMarkGuardSkipUnchangedAndCroppedMarkSyncWork()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn =>
            {
                conn.EmitConnected();
                byte[] pixels = new byte[1000 * 500 * 4];
                for (int i = 0; i < pixels.Length; i += 4) { pixels[i] = 20; pixels[i + 1] = 20; pixels[i + 2] = 24; pixels[i + 3] = 255; }
                for (int y = 100; y < 136; y++)
                for (int x = 100; x < 136; x++)
                {
                    int off = (y * 1000 + x) * 4;
                    bool border = x == 100 || x == 135 || y == 100 || y == 135 || x == 118 || y == 118;
                    byte v = border ? (byte)245 : (byte)90;
                    pixels[off] = v; pixels[off + 1] = v; pixels[off + 2] = v; pixels[off + 3] = 255;
                }
                conn.EmitRawFrame(1000, 500, 1, pixels);
            }
        };
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines =
            [
                new ConsoleOcrLine(
                    "确定 取消", 200, 350, 560, 28, 200, 700, 560, 56, 480, 728,
                    [
                        new ConsoleOcrWord("确定", 200, 350, 60, 28, 200, 700, 60, 56, 230, 728),
                        new ConsoleOcrWord("取消", 700, 350, 60, 28, 700, 700, 60, 56, 730, 728)
                    ])
            ]
        };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions, fakeOcr);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Hybrid text+icon Set-of-Mark splits "确定 取消" into 2 text marks AND detects the icon candidate!
        var shot = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, showMarks: true, includeIcons: true));
        Assert.IsFalse(shot.IsError == true);
        var markList = shot.StructuredContent!.Value.GetProperty("data").GetProperty("marks").EnumerateArray().ToList();
        Assert.IsTrue(markList.Any(m => m.GetProperty("kind").GetString() == "text" && m.GetProperty("text").GetString() == "确定"));
        Assert.IsTrue(markList.Any(m => m.GetProperty("kind").GetString() == "text" && m.GetProperty("text").GetString() == "取消"));
        Assert.IsTrue(markList.Any(m => m.GetProperty("kind").GetString() == "icon"), "纯 C# 图标检测器应检出高对比度图标框。");

        // 2. skipUnchangedImage skips image block when sinceSequence matches current frame.
        long curSeq = shot.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("lastFrameSequence").GetInt64();
        var skipped = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, sinceSequence: curSeq, skipUnchangedImage: true));
        Assert.IsFalse(skipped.IsError == true);
        Assert.IsTrue(skipped.StructuredContent!.Value.GetProperty("data").GetProperty("skippedUnchanged").GetBoolean());
        Assert.IsFalse(skipped.StructuredContent!.Value.GetProperty("data").GetProperty("hasImage").GetBoolean());
        Assert.AreEqual(0, skipped.Content.OfType<ImageContentBlock>().Count());

        // 3. Stale mark guard rejects clicking overlapped mark unless allowStaleMark=true.
        int firstMarkId = markList[0].GetProperty("markId").GetInt32();
        int mx = markList[0].GetProperty("x").GetInt32();
        int my = markList[0].GetProperty("y").GetInt32();
        fake.EmitDeltaFrame(1000, 500, curSeq + 1, new ConsoleFrameRegion(mx, my, 80, 40));

        Assert.IsTrue(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", markId: firstMarkId)).IsError, "覆盖变更后的旧 markId 默认应拒绝点击。");
        Assert.IsFalse(ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", markId: firstMarkId, allowStaleMark: true)).IsError == true);

        // 3b. In lite profile, stale mark error omits non-existent allowStaleMark hint.
        var liteFake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1000, 500, 1); }
        };
        var liteSuite = new ConsoleToolSuite(
            new ConsoleSessions(new ApiObjects(), (_, _) => liteFake),
            fakeOcr,
            launch: McpLaunchOptions.Parse(["--profile", "lite"]));
        var liteConn = ToolReply.Normalize(await liteSuite.Session.Connect(Guid.NewGuid(), showMarks: true));
        Guid liteSessionId = liteConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();
        long liteSeq = liteConn.StructuredContent!.Value.GetProperty("data").GetProperty("image").GetProperty("frameSequence").GetInt64();
        liteFake.EmitDeltaFrame(1000, 500, liteSeq + 1, new ConsoleFrameRegion(mx, my, 80, 40));
        var liteStale = ToolReply.Normalize(await liteSuite.Input.Mouse(liteSessionId, "click", markId: 1));
        Assert.IsTrue(liteStale.IsError);
        Assert.IsFalse(liteStale.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!.Contains("allowStaleMark", StringComparison.Ordinal));
        await liteSuite.Session.Disconnect(liteSessionId);

        // 4. showMarks=true + cropToChanged=true updates cached marks to newly rendered marks!
        fakeOcr.NextLines = [new ConsoleOcrLine("新确定", 560, 290, 80, 24, 560, 580, 80, 48, 600, 604, null)];
        fake.EmitDeltaFrame(1000, 500, curSeq + 2, new ConsoleFrameRegion(500, 250, 200, 100));
        var cropShot = ToolReply.Normalize(await suite.Vision.Screenshot(sessionId, sinceSequence: curSeq + 1, cropToChanged: true, showMarks: true, includeIcons: false));
        Assert.IsFalse(cropShot.IsError == true);
        Assert.AreEqual("新确定", cropShot.StructuredContent!.Value.GetProperty("data").GetProperty("marks")[0].GetProperty("text").GetString());

        var clickNew = ToolReply.Normalize(await suite.Input.Mouse(sessionId, "click", markId: 1));
        Assert.IsFalse(clickNew.IsError == true);
        Assert.AreEqual(600, clickNew.StructuredContent!.Value.GetProperty("data").GetProperty("guestX").GetInt32());
        Assert.AreEqual(302, clickNew.StructuredContent!.Value.GetProperty("data").GetProperty("guestY").GetInt32());

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task CaptureScrollAndSuffixPrefixDeduplicationWork()
    {
        // 1. Suffix-prefix overlap alignment preserves legitimate duplicate lines ("}") while removing page overlap.
        var acc = new List<string> { "header", "{", "  a", "}", "line5", "line6" };
        ConsoleVisualDetector.MergeScrollLines(acc, ["line5", "line6", "{", "  b", "}"]);
        CollectionAssert.AreEqual(new[] { "header", "{", "  a", "}", "line5", "line6", "{", "  b", "}" }, acc);

        // 1b. Stationary sidebar/taskbar filtering removes fixed UI text on subsequent pages while keeping scrolled items,
        // and wide dialog button detection labels 180x36 isolated UAC-style buttons as kind="button".
        var p1 = new[]
        {
            new ConsoleOcrLine("Sidebar Home", 10, 100, 80, 20, 12, 167, 100, 33, 50, 183, null),
            new ConsoleOcrLine("Row A", 200, 120, 100, 20, 250, 200, 125, 33, 312, 217, null)
        };
        var p2 = new[]
        {
            new ConsoleOcrLine("Sidebar Home", 10, 100, 80, 20, 12, 167, 100, 33, 50, 183, null),
            new ConsoleOcrLine("Row B", 200, 120, 100, 20, 250, 200, 125, 33, 312, 217, null)
        };
        CollectionAssert.AreEqual(new[] { "Row B" }, ConsoleVisualDetector.FilterStationaryScrollLines(p2, p1));

        byte[] dialogPixels = new byte[600 * 300 * 4];
        for (int i = 0; i < dialogPixels.Length; i += 4) { dialogPixels[i] = 32; dialogPixels[i + 1] = 32; dialogPixels[i + 2] = 32; dialogPixels[i + 3] = 255; }
        for (int y = 200; y < 236; y++)
        for (int x = 120; x < 300; x++)
        {
            int off = (y * 600 + x) * 4;
            bool edge = x <= 121 || x >= 298 || y <= 201 || y >= 234 || (x is >= 198 and <= 220 && y is >= 210 and <= 226);
            byte c = edge ? (byte)240 : (byte)80;
            dialogPixels[off] = c; dialogPixels[off + 1] = c; dialogPixels[off + 2] = c; dialogPixels[off + 3] = 255;
        }
        using (var dialogFrame = new ConsoleFrame(600, 300, 600 * 4, dialogPixels, 1))
        {
            var emptyOcr = new ConsoleOcrResult("zh-Hans", ["zh-Hans"], 600, 300, 0, 0, 600, 300, 1, "", []);
            var detectedMarks = ConsoleVisualDetector.BuildMarksFromOcr(emptyOcr, dialogFrame, null, includeIcons: true);
            Assert.IsTrue(detectedMarks.Any(m => m.Kind == "button" && m.GuestCenterX > 150 && m.GuestCenterX < 270),
                "漏检 OCR 文字的独立宽矩形弹窗按钮（如 UAC 是/否）应被识别为 kind=button。");
        }

        // 2. End-to-end console_capture_scroll across 3 pages stopping at reachedEnd=true.
        var objects = new ApiObjects();
        int frameSeq = 1;
        int scrollStep = 0;
        var fakeOcr = new FakeConsoleOcrEngine
        {
            NextLines =
            [
                new ConsoleOcrLine("Item 1", 20, 40, 100, 20, 25, 67, 125, 33, 88, 83, null),
                new ConsoleOcrLine("Item 2", 20, 80, 100, 20, 25, 133, 125, 33, 88, 150, null)
            ]
        };
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(800, 600, frameSeq++); },
            OnPointer = (conn, _, _, _, _, wheel) =>
            {
                if (wheel != 0 && scrollStep < 2)
                {
                    scrollStep++;
                    fakeOcr.NextLines = scrollStep == 1
                        ? [
                            new ConsoleOcrLine("Item 2", 20, 40, 100, 20, 25, 67, 125, 33, 88, 83, null),
                            new ConsoleOcrLine("Item 3", 20, 80, 100, 20, 25, 133, 125, 33, 88, 150, null)
                          ]
                        : [
                            new ConsoleOcrLine("Item 3", 20, 40, 100, 20, 25, 67, 125, 33, 88, 83, null),
                            new ConsoleOcrLine("Item 4", 20, 80, 100, 20, 25, 133, 125, 33, 88, 150, null)
                          ];
                    conn.EmitPatternFrame(800, 600, frameSeq++);
                }
            }
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => fake), fakeOcr);
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var scrollReply = ToolReply.Normalize(await suite.Vision.CaptureScroll(sessionId, scrollCount: 5, wheelDelta: -120, settleDelayMs: 100, includeFinalScreenshot: false));
        Assert.IsFalse(scrollReply.IsError == true);
        var sData = scrollReply.StructuredContent!.Value.GetProperty("data");
        Assert.AreEqual(3, sData.GetProperty("screensCaptured").GetInt32());
        Assert.IsTrue(sData.GetProperty("reachedEnd").GetBoolean());
        Assert.AreEqual("Item 1\nItem 2\nItem 3\nItem 4", sData.GetProperty("combinedText").GetString());

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public async Task WaitUntilTextDisappearsDoesNotFalseMatchWhenNoFrameIsAvailable()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => conn.EmitConnected()
        };
        var fakeOcr = new FakeConsoleOcrEngine { NextText = "Ready" };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions, fakeOcr);

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), waitForFirstFrameMs: 0, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var waitNoFrame = ToolReply.Normalize(await suite.Vision.Wait(
            sessionId, timeoutMs: 220, untilTextDisappears: "Installing", pollIntervalMs: 100, includeScreenshot: false));
        Assert.IsFalse(waitNoFrame.IsError == true);
        var noFrameData = waitNoFrame.StructuredContent!.Value.GetProperty("data");
        Assert.IsFalse(noFrameData.GetProperty("matched").GetBoolean(), "无可用帧时等待文字消失不能误判为 matched=true。");
        Assert.IsTrue(noFrameData.GetProperty("timedOut").GetBoolean());
        Assert.AreEqual(System.Text.Json.JsonValueKind.Null, noFrameData.GetProperty("ocrText").ValueKind);

        var batchNoFrame = ToolReply.Normalize(await suite.Input.Batch(
            sessionId,
            [new ConsoleBatchStep { Op = "wait_text", Text = "Installing", Disappear = true, Ms = 220, PollIntervalMs = 100 }],
            stopOnError: true,
            includeScreenshot: false));
        Assert.IsTrue(batchNoFrame.IsError == true, "无可用帧时批处理 wait_text(disappear=true) 不能误判成功。");

        fake.EmitPatternFrame(320, 160, 1);
        var waitWithFrame = ToolReply.Normalize(await suite.Vision.Wait(
            sessionId, timeoutMs: 500, untilTextDisappears: "Installing", pollIntervalMs: 100, includeScreenshot: false));
        Assert.IsFalse(waitWithFrame.IsError == true);
        Assert.IsTrue(waitWithFrame.StructuredContent!.Value.GetProperty("data").GetProperty("matched").GetBoolean());
        Assert.AreEqual("Ready", waitWithFrame.StructuredContent!.Value.GetProperty("data").GetProperty("ocrText").GetString());

        await suite.Session.Disconnect(sessionId);
    }

    [TestMethod]
    public void FormatHostDiagnosticOutputsNullForUnavailableAndNotApplicableCells()
    {
        static VmQueryValue MakeMissingCell<T>(VmQueryValueState state, T defaultValue) =>
            (VmQueryValue)Activator.CreateInstance(
                typeof(VmQueryValue<T>),
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                [state, defaultValue, DateTimeOffset.UtcNow, null],
                null)!;

        var rowCtor = typeof(VmQueryRow).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            null,
            [typeof(string), typeof(IDictionary<string, VmQueryValue>), typeof(IDictionary<VmQueryCollection, VmQueryCollectionResult>)],
            null)!;
        var row = (VmQueryRow)rowCtor.Invoke([Guid.NewGuid().ToString("D"), new Dictionary<string, VmQueryValue>
        {
            [VmIdentityFields.State.Id] = MakeMissingCell(VmQueryValueState.Unavailable, VmState.Running),
            [VmIdentityFields.Uptime.Id] = MakeMissingCell(VmQueryValueState.NotApplicable, TimeSpan.Zero),
            [VmProcessorFields.UsagePercent.Id] = MakeMissingCell(VmQueryValueState.Unavailable, 0.0)
        }, null]);

        var formatted = JsonSerializer.SerializeToElement(ConsoleVisionTools.FormatHostDiagnostic(row));
        Assert.AreEqual(JsonValueKind.Null, formatted.GetProperty("vmState").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, formatted.GetProperty("uptime").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, formatted.GetProperty("cpuUsagePercent").ValueKind);
    }

    [TestMethod]
    public async Task FakeConsoleOcrEngineValidatesCropFiltersLinesAndHonorsIncludeWords()
    {
        using var frame = new ConsoleFrame(400, 200, 400 * 4, new byte[400 * 200 * 4], 1);
        var engine = new FakeConsoleOcrEngine
        {
            NextLines =
            [
                new ConsoleOcrLine("Inside", 120, 60, 50, 20, 300, 300, 125, 100, 362, 350,
                    [new ConsoleOcrWord("Inside", 120, 60, 50, 20, 300, 300, 125, 100, 362, 350)]),
                new ConsoleOcrLine("Outside", 10, 10, 40, 20, 25, 50, 100, 100, 75, 100,
                    [new ConsoleOcrWord("Outside", 10, 10, 40, 20, 25, 50, 100, 100, 75, 100)])
            ]
        };

        await Assert.ThrowsAsync<ArgumentException>(() => engine.RecognizeAsync(frame, new ConsoleCropRect(350, 0, 100, 50)));
        var cropped = await engine.RecognizeAsync(frame, new ConsoleCropRect(100, 50, 150, 100), includeWords: false);
        Assert.AreEqual((100, 50, 150, 100), (cropped.CropX, cropped.CropY, cropped.CropWidth, cropped.CropHeight));
        Assert.AreEqual(1, cropped.Lines.Count);
        Assert.AreEqual("Inside", cropped.Lines[0].Text);
        Assert.IsNull(cropped.Lines[0].Words);
    }
}
