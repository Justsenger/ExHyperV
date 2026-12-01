using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Tests.Console;

[TestClass]
public sealed class ConsoleSessionAndLifecycleTests
{
    [TestMethod]
    public async Task ConnectSkipsInitialBlankFrameReturnsImageAndDisconnectReleasesEverything()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true, audioAvailable: true)
        {
            OnStart = conn => _ = Task.Run(async () =>
            {
                await Task.Delay(20);
                conn.EmitConnected();
                conn.EmitBlankFrame(16, 8, 1); // Initial pure-black placeholder
                await Task.Delay(40);
                conn.EmitPatternFrame(16, 8, 2); // Real painted frame
            })
        };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        var suite = new ConsoleToolSuite(sessions);

        var connected = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, waitForFirstFrameMs: 2000));
        Assert.IsFalse(connected.IsError == true);
        var data = connected.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(data.GetProperty("hasImage").GetBoolean());
        Guid sessionId = data.GetProperty("session").GetProperty("sessionId").GetGuid();
        Assert.IsFalse(data.GetProperty("image").GetProperty("isBlank").GetBoolean(), "应跳过纯黑首帧等到真实画面。");
        Assert.AreEqual(2, data.GetProperty("image").GetProperty("frameSequence").GetInt64());
        Assert.AreEqual(0, fake.ActiveFrameLeases, "帧租约在编码后应立即释放。");

        var listed = ToolReply.Normalize(suite.Session.ListSessions());
        var sessionList = listed.StructuredContent!.Value.GetProperty("data").GetProperty("sessions");
        Assert.AreEqual(1, sessionList.GetArrayLength());
        Assert.AreEqual(sessionId, sessionList[0].GetProperty("sessionId").GetGuid());

        var disconnected = ToolReply.Normalize(await suite.Session.Disconnect(sessionId));
        Assert.IsFalse(disconnected.IsError == true);
        Assert.IsTrue(fake.ReleasedAllCount >= 1);
        Assert.AreEqual(1, fake.DisconnectCount);
        Assert.AreEqual(1, fake.DisposeCount);
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod]
    public async Task ConnectFailureCleansUpSessionHandleAndOrphanCheckpoint()
    {
        var objects = new ApiObjects();
        var fake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => conn.EmitDisconnected(0x80004005, "Simulated failure")
        };
        var sessions = new ConsoleSessions(objects, (_, _) => fake);
        string? deletedOrphanId = null;
        var suite = new ConsoleToolSuite(
            sessions,
            createCheckpoint: (_, name) => Task.FromResult(("cp-orphan-99", name ?? "tmp")),
            deleteCheckpoint: (_, id) => { deletedOrphanId = id; return Task.CompletedTask; });

        var result = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpBasicBackendId, checkpointName: "PreOp", waitForFirstFrameMs: 1000));
        Assert.IsTrue(result.IsError);
        Assert.Contains("Simulated failure", result.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);
        Assert.AreEqual("cp-orphan-99", deletedOrphanId, "连接失败后必须自动清理刚创建的孤儿检查点。");
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod]
    public async Task ReconnectPreservesSessionIdAndSwitchesBackend()
    {
        var objects = new ApiObjects();
        var basic = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(640, 480, 1); }
        };
        var enhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true, audioAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1280, 800, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, backend) => backend == ConsoleService.RdpEnhancedBackendId ? enhanced : basic);
        var suite = new ConsoleToolSuite(sessions);

        var connectReply = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid sessionId = connectReply.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        var reconnectReply = ToolReply.Normalize(await suite.Session.Reconnect(sessionId, backend: ConsoleService.RdpEnhancedBackendId, width: 1280, height: 800));
        Assert.IsFalse(reconnectReply.IsError == true);
        var session = reconnectReply.StructuredContent!.Value.GetProperty("data").GetProperty("session");
        Assert.AreEqual(sessionId, session.GetProperty("sessionId").GetGuid());
        Assert.AreEqual(ConsoleService.RdpEnhancedBackendId, session.GetProperty("backend").GetString());
        Assert.AreEqual(1280, session.GetProperty("guestWidth").GetInt32());
        Assert.AreEqual(1, basic.DisconnectCount);
        Assert.AreEqual(1, basic.DisposeCount);

        await suite.Session.Disconnect(sessionId);
        Assert.AreEqual(0, objects.Count);
    }

    [TestMethod]
    public async Task ResizeChecksBackendSupportAndWaitsForUpdatedFrameSize()
    {
        var objects = new ApiObjects();
        var basic = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(800, 600, 1); }
        };
        var enhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(1024, 768, 1); },
            OnResize = (conn, w, h, scale) => _ = Task.Run(async () =>
            {
                await Task.Delay(25);
                conn.EmitPatternFrame(w, h, 2);
            })
        };
        var sessions = new ConsoleSessions(objects, (_, backend) => backend == ConsoleService.RdpEnhancedBackendId ? enhanced : basic);
        var suite = new ConsoleToolSuite(sessions);

        var basicConn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpBasicBackendId, includeScreenshot: false));
        Guid basicId = basicConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();
        Assert.IsTrue(ToolReply.Normalize(await suite.Session.Resize(basicId, 1280, 800)).IsError);
        await suite.Session.Disconnect(basicId);

        var enhConn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid enhId = enhConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();
        var enhResize = ToolReply.Normalize(await suite.Session.Resize(enhId, 1600, 900, desktopScale: 125, waitForChangeMs: 2000, includeScreenshot: true));
        Assert.IsFalse(enhResize.IsError == true);
        var data = enhResize.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(data.GetProperty("accepted").GetBoolean());
        Assert.IsTrue(data.GetProperty("applied").GetBoolean());
        Assert.AreEqual((1600, 900, 125u), enhanced.LastResizeRequest);
        await suite.Session.Disconnect(enhId);
    }

    [TestMethod]
    public async Task BlankFrameToleratesCursorAndAutoConnectFallsBackOnDisconnectOrLockscreen()
    {
        // 1. A black 1920x1080 frame with a tiny 16x16 white mouse cursor at (0,0) must still be detected as blank.
        byte[] pixels = new byte[1920 * 1080 * 4];
        for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
        {
            int off = (y * 1920 + x) * 4;
            pixels[off] = pixels[off + 1] = pixels[off + 2] = 255;
            pixels[off + 3] = 255;
        }
        using (var cursorBlackFrame = new ConsoleFrame(1920, 1080, 1920 * 4, pixels, 1))
            Assert.IsTrue(ConsoleImageEncoder.IsBlankFrame(cursorBlackFrame));

        // 2. backend="auto": Enhanced disconnects -> falls back to Basic + wakes blank frame via pointer nudge!
        var objects1 = new ApiObjects();
        var enhancedFail = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => conn.EmitDisconnected(0x10002, "Enhanced unavailable")
        };
        var basicWake = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitBlankFrame(640, 360, 1); },
            OnPointer = (conn, _, _, _, _, _) => conn.EmitPatternFrame(640, 360, 2)
        };
        var suite1 = new ConsoleToolSuite(new ConsoleSessions(objects1, (_, b) => b == ConsoleService.RdpEnhancedBackendId ? enhancedFail : basicWake));

        var reply = ToolReply.Normalize(await suite1.Session.Connect(Guid.NewGuid(), backend: "auto", waitForFirstFrameMs: 2500, wakeOnBlank: true, includeScreenshot: true));
        Assert.IsFalse(reply.IsError == true);
        var data = reply.StructuredContent!.Value.GetProperty("data");
        Assert.AreEqual("auto", data.GetProperty("requestedBackend").GetString());
        Assert.IsTrue(data.GetProperty("fallbackUsed").GetBoolean());
        Assert.AreEqual(ConsoleService.RdpBasicBackendId, data.GetProperty("session").GetProperty("backend").GetString());
        Assert.IsFalse(data.GetProperty("image").GetProperty("isBlank").GetBoolean());
        Assert.IsTrue(basicWake.PointerEvents.Count >= 1);
        await suite1.Session.Disconnect(data.GetProperty("session").GetProperty("sessionId").GetGuid());

        // 3. Smart lockscreen fallback: Enhanced connects without LoginCompleted & without Clipboard -> falls back to RdpBasic!
        var objects2 = new ApiObjects();
        var lockscreenEnhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: false)
        {
            EmitLoginOnConnect = false,
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1280, 800, 1); }
        };
        var basicFallback = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1024, 768, 1); }
        };
        var suite2 = new ConsoleToolSuite(new ConsoleSessions(objects2, (_, b) => b == ConsoleService.RdpEnhancedBackendId ? lockscreenEnhanced : basicFallback));
        var autoLock = ToolReply.Normalize(await suite2.Session.Connect(Guid.NewGuid(), backend: "auto", includeScreenshot: false));
        Assert.IsFalse(autoLock.IsError == true);
        var autoData = autoLock.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(autoData.GetProperty("fallbackUsed").GetBoolean(), "增强会话停留在凭据锁屏时应自动回落至 RdpBasic。");
        Assert.AreEqual(ConsoleService.RdpBasicBackendId, autoData.GetProperty("session").GetProperty("backend").GetString());
        await suite2.Session.Disconnect(autoData.GetProperty("session").GetProperty("sessionId").GetGuid());
    }

    [TestMethod]
    public async Task ConnectCheckpointBindingAndRollbackReconnectInPlace()
    {
        var objects = new ApiObjects();
        int frameSeq = 1;
        FakeConsoleConnection? activeConn = null;
        string? rolledBackId = null;

        FakeConsoleConnection CreateConn()
        {
            var c = new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
            {
                OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(800, 600, frameSeq++); }
            };
            activeConn = c;
            return c;
        }

        var sessions = new ConsoleSessions(objects, (_, _) => CreateConn());
        var suite = new ConsoleToolSuite(
            sessions,
            createCheckpoint: (_, name) => Task.FromResult(("cp-base-1", name ?? "Auto")),
            applyCheckpoint: (_, id) => { rolledBackId = id; return Task.FromResult("BeforeEdit"); });

        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), checkpointName: "BeforeEdit", includeScreenshot: false));
        Assert.IsFalse(conn.IsError == true);
        var sessionObj = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session");
        Guid sessionId = sessionObj.GetProperty("sessionId").GetGuid();
        Assert.AreEqual("cp-base-1", sessionObj.GetProperty("boundCheckpointId").GetString());

        var prevConn = activeConn;
        var rb = ToolReply.Normalize(await suite.Session.Rollback(sessionId, includeScreenshot: false));
        Assert.IsFalse(rb.IsError == true);
        Assert.AreEqual("cp-base-1", rolledBackId);
        Assert.AreEqual(sessionId, rb.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid());
        Assert.AreNotSame(prevConn, activeConn);

        await suite.Session.Disconnect(sessionId);

        // Rolling back from RdpEnhanced to a pre-login lock-screen checkpoint automatically falls back to RdpBasic via backend="auto"!
        var objects2 = new ApiObjects();
        bool afterRollback = false;
        var sessions2 = new ConsoleSessions(objects2, (_, backend) =>
        {
            if (backend == ConsoleService.RdpEnhancedBackendId)
            {
                return new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: !afterRollback)
                {
                    EmitLoginOnConnect = !afterRollback,
                    OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1280, 800, frameSeq++); }
                };
            }
            return new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, supportsResize: false, clipboardAvailable: false)
            {
                OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(1024, 768, frameSeq++); }
            };
        });
        var suite2 = new ConsoleToolSuite(
            sessions2,
            createCheckpoint: (_, name) => Task.FromResult(("cp-lock-1", name ?? "LockBase")),
            applyCheckpoint: (_, _) => { afterRollback = true; return Task.FromResult("LockBase"); });

        var enhConn = ToolReply.Normalize(await suite2.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, checkpointName: "LockBase", includeScreenshot: false));
        Guid enhSessionId = enhConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();
        var rbLock = ToolReply.Normalize(await suite2.Session.Rollback(enhSessionId, includeScreenshot: false));
        Assert.IsFalse(rbLock.IsError == true);
        Assert.AreEqual(ConsoleService.RdpBasicBackendId, rbLock.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("backend").GetString(),
            "回滚到锁屏状态时 console_rollback 默认应通过 auto 自动回落至 RdpBasic。");
        await suite2.Session.Disconnect(enhSessionId);

        // Connect fails fast with actionable vm_power hint when VM is PoweredOff without creating checkpoint.
        bool cpCreated = false;
        var offSuite = new ConsoleToolSuite(
            new ConsoleSessions(new ApiObjects(), (_, _) => CreateConn()),
            createCheckpoint: (_, name) => { cpCreated = true; return Task.FromResult(("cp-x", name ?? "x")); },
            queryVmState: (_, _) => Task.FromResult<ExHyperV.Models.VmState?>(ExHyperV.Models.VmState.PoweredOff));
        var offReply = ToolReply.Normalize(await offSuite.Session.Connect(Guid.NewGuid(), checkpointName: "ShouldNotCreate"));
        Assert.IsTrue(offReply.IsError);
        Assert.IsFalse(cpCreated, "关机状态应在创建检查点前快速失败。");
        Assert.Contains("vm_power", offReply.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);
    }
}
