using System.Buffers.Binary;
using System.Text;
using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools.Console;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Tests.Console;

[TestClass]
public sealed class ConsoleMediaAndSerialTests
{
    [TestMethod]
    [DataRow("text", "🚀")]
    [DataRow("text", "𠀀")]
    [DataRow("html", "🚀")]
    [DataRow("html", "𠀀")]
    public async Task ClipboardLimitsPreserveSurrogatePairs(string format, string symbol)
    {
        var connection = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(640, 480, 1); }
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(new ApiObjects(), (_, _) => connection));
        var connected = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(),
            backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid id = connected.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();
        try
        {
            string prefix = new(symbol == "🚀" ? 'A' : '中', 255);
            string value = prefix + symbol + "B";
            connection.EmitClipboardRich(format == "text" ? value : "A", format == "html" ? value : "B", SyntheticConsoleFixtures.CreateTinyDib());
            foreach (int limit in new[] { 256, 257, 258 })
            {
                var reply = ToolReply.Normalize(await suite.Media.ClipboardGet(id, format: format, maxLength: limit));
                var data = reply.StructuredContent!.Value.GetProperty("data");
                Assert.AreEqual(258, data.GetProperty("totalLength").GetInt32());
                Assert.AreEqual(limit < 258, data.GetProperty("truncated").GetBoolean());
                Assert.AreEqual(limit == 256 ? prefix : value[..limit], data.GetProperty(format).GetString());
            }
        }
        finally { await suite.Session.Disconnect(id); }
    }

    [TestMethod]
    public async Task ClipboardAndBidirectionalAudioWorkInEnhanced()
    {
        var objects = new ApiObjects();
        var enhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true, audioAvailable: true, audioInputAvailable: true)
        {
            OnStart = conn => { conn.EmitConnected(); conn.EmitPatternFrame(640, 480, 1); }
        };
        var sessions = new ConsoleSessions(objects, (_, _) => enhanced);
        var suite = new ConsoleToolSuite(sessions);

        var enhConn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid enhId = enhConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        // 1. Clipboard set & get wait.
        Assert.IsFalse(ToolReply.Normalize(await suite.Media.ClipboardSet(enhId, "写入测试文本")).IsError == true);
        _ = Task.Run(async () => { await Task.Delay(30); enhanced.EmitClipboardText("来自虚拟机的报错日志"); });
        var getReply = ToolReply.Normalize(await suite.Media.ClipboardGet(enhId, waitForUpdateMs: 1500));
        Assert.AreEqual("来自虚拟机的报错日志", getReply.StructuredContent!.Value.GetProperty("data").GetProperty("text").GetString());

        // 2. Rich clipboard: truncation, HTML Format, BI_RGB DIB -> PNG, and BI_BITFIELDS pure-image clearing stale text!
        enhanced.EmitClipboardRich(new string('A', 600), "<b>Hello</b>", SyntheticConsoleFixtures.CreateTinyDib());
        var truncText = ToolReply.Normalize(await suite.Media.ClipboardGet(enhId, format: "text", maxLength: 256));
        var tData = truncText.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(tData.GetProperty("truncated").GetBoolean());
        Assert.AreEqual(600, tData.GetProperty("totalLength").GetInt32());
        Assert.AreEqual(256, tData.GetProperty("text").GetString()!.Length);

        var htmlReply = ToolReply.Normalize(await suite.Media.ClipboardGet(enhId, format: "html"));
        Assert.AreEqual("<b>Hello</b>", htmlReply.StructuredContent!.Value.GetProperty("data").GetProperty("html").GetString());

        var imgReply = ToolReply.Normalize(await suite.Media.ClipboardGet(enhId, format: "image"));
        var pngBlock = imgReply.Content.OfType<ImageContentBlock>().Single();
        Assert.AreEqual("image/png", pngBlock.MimeType);
        byte[] pngHeader = pngBlock.DecodedData.ToArray();
        Assert.AreEqual(0x89, pngHeader[0]);
        Assert.AreEqual((byte)'P', pngHeader[1]);

        enhanced.EmitClipboardDibOnly(SyntheticConsoleFixtures.CreateTinyBitfieldsDib());
        Assert.IsNull(sessions.Get(enhId).ClipboardSnapshot().Text, "纯图片剪贴板更新后不得残留上一次文本。");
        var bfPng = ToolReply.Normalize(await suite.Media.ClipboardGet(enhId, format: "image"));
        Assert.AreEqual("image/png", bfPng.Content.OfType<ImageContentBlock>().Single().MimeType);

        // 3. Audio capture (48kHz stereo -> 16kHz mono WAV) and audio send (PCM16 tone -> microphone).
        _ = Task.Run(async () =>
        {
            await Task.Delay(40);
            var format = new ConsoleAudioFormat(48000, 2, ConsoleAudioSampleFormat.Signed16LittleEndian);
            byte[] pcm = new byte[4800 * 4];
            for (int i = 0; i < 4800; i++)
            {
                short sample = (short)(Math.Sin(2 * Math.PI * 440.0 * i / 48000.0) * 16000);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4, 2), sample);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i * 4 + 2, 2), sample);
            }
            enhanced.EmitAudio(new ConsoleAudioPacket(format, pcm, 1, TimeSpan.FromMilliseconds(40)));
        });

        var capReply = ToolReply.Normalize(await suite.Media.AudioCapture(enhId, durationMs: 250, downsample: true, includeAudio: true));
        Assert.IsFalse(capReply.IsError == true);
        Assert.IsTrue(capReply.StructuredContent!.Value.GetProperty("data").GetProperty("hasSound").GetBoolean());
        var audioBlock = capReply.Content.OfType<AudioContentBlock>().Single();
        Assert.AreEqual("audio/wav", audioBlock.MimeType);
        Assert.AreEqual("RIFF", Encoding.ASCII.GetString(audioBlock.DecodedData.ToArray(), 0, 4));

        var audioSend = ToolReply.Normalize(await suite.Media.AudioSend(enhId, toneFrequencyHz: 440, toneDurationMs: 120));
        Assert.IsFalse(audioSend.IsError == true);
        Assert.IsTrue(enhanced.SentAudioPackets >= 5);
        Assert.IsTrue(enhanced.SentAudioBytes > 0);

        await suite.Session.Disconnect(enhId);
    }

    [TestMethod]
    public async Task SerialConsoleConnectSendWaitReadAnsiStripAndDisconnectWork()
    {
        var objects = new ApiObjects();
        var (clientStream, vmStream) = LoopbackDuplexStream.CreatePair();
        Guid vmId = Guid.NewGuid();
        var serialSessions = new SerialConsoleSessions(
            objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\.\pipe\test-vm-com1" }])),
            (_, _, _) => Task.FromResult<Stream>(clientStream));
        var serialTools = new ConsoleSerialTools(serialSessions, static () => { });

        using var vmCts = new CancellationTokenSource();
        var vmEcho = Task.Run(async () =>
        {
            byte[] buf = new byte[512];
            while (!vmCts.IsCancellationRequested)
            {
                int n = await vmStream.ReadAsync(buf, vmCts.Token);
                if (n <= 0) break;
                string cmd = Encoding.UTF8.GetString(buf, 0, n).Trim();
                byte[] reply = Encoding.UTF8.GetBytes($"\x1b[32mran:{cmd}\x1b[0m\nubuntu@vm:~$ ");
                await vmStream.WriteAsync(reply, vmCts.Token);
            }
        });

        var connect = ToolReply.Normalize(await serialTools.Connect(vmId, portNumber: 1));
        Assert.IsFalse(connect.IsError == true);
        Guid serialId = connect.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("serialSessionId").GetGuid();

        var sent = ToolReply.Normalize(await serialTools.Send(serialId, "uname -a", waitForText: "ubuntu@vm:~$ ", waitMs: 2000));
        Assert.IsFalse(sent.IsError == true);
        var sendData = sent.StructuredContent!.Value.GetProperty("data");
        Assert.IsTrue(sendData.GetProperty("matched").GetBoolean());
        Assert.AreEqual("ran:uname -a\nubuntu@vm:~$ ", sendData.GetProperty("output").GetString());

        var read = ToolReply.Normalize(await serialTools.Read(serialId, clear: true));
        Assert.IsTrue(read.StructuredContent!.Value.GetProperty("data").GetProperty("text").GetString()!.Contains("ran:uname -a"));

        _ = Task.Run(async () =>
        {
            await Task.Delay(60);
            await vmStream.WriteAsync(Encoding.UTF8.GetBytes("CLOUD_INIT_DONE\n"));
        });
        var waited = ToolReply.Normalize(await serialTools.Wait(serialId, "CLOUD_INIT_DONE", timeoutMs: 2000));
        Assert.IsTrue(waited.StructuredContent!.Value.GetProperty("data").GetProperty("matched").GetBoolean());

        Assert.IsFalse(ToolReply.Normalize(await serialTools.Disconnect(serialId)).IsError == true);
        Assert.AreEqual(0, objects.Count);
        vmCts.Cancel();
        await vmStream.DisposeAsync();
        try { await vmEcho; } catch { }
    }

    [TestMethod]
    public async Task SerialConsoleSupportsSpecialKeysForceReplaceAndSessionListing()
    {
        var objects = new ApiObjects();
        var (client1, vm1) = LoopbackDuplexStream.CreatePair();
        var (client2, vm2) = LoopbackDuplexStream.CreatePair();
        int openCount = 0;
        Guid vmId = Guid.NewGuid();
        var serialSessions = new SerialConsoleSessions(
            objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\.\pipe\test-com1" }])),
            (_, _, _) => Task.FromResult<Stream>(Interlocked.Increment(ref openCount) == 1 ? client1 : client2));
        var serialTools = new ConsoleSerialTools(serialSessions, static () => { });

        var sConn = ToolReply.Normalize(await serialTools.Connect(vmId, portNumber: 1));
        Guid sId1 = sConn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("serialSessionId").GetGuid();

        var receivedBytes = new List<byte>();
        var readTask = Task.Run(async () =>
        {
            byte[] buf = new byte[16];
            int n = await vm1.ReadAsync(buf);
            if (n > 0) receivedBytes.AddRange(buf[..n]);
        });
        Assert.IsFalse(ToolReply.Normalize(await serialTools.Send(sId1, specialKey: "Ctrl+C", waitMs: 20)).IsError == true);
        await readTask.WaitAsync(TimeSpan.FromSeconds(2));
        CollectionAssert.AreEqual(new byte[] { 0x03 }, receivedBytes);

        // Second connect without forceReplace rejects with existing serialSessionId; with forceReplace=true succeeds!
        var conflict = ToolReply.Normalize(await serialTools.Connect(vmId, portNumber: 1, forceReplace: false));
        Assert.IsTrue(conflict.IsError);
        Assert.Contains(sId1.ToString(), conflict.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!);

        var replaced = ToolReply.Normalize(await serialTools.Connect(vmId, portNumber: 1, forceReplace: true));
        Assert.IsFalse(replaced.IsError == true);
        Guid sId2 = replaced.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("serialSessionId").GetGuid();

        // console_sessions exposes serialSessions too!
        var consoleSessions = new ConsoleSessions(objects, (_, _) => new FakeConsoleConnection(ConsoleService.RdpBasicBackendId, false, false));
        var suite = new ConsoleToolSuite(consoleSessions, serialSessions: serialSessions);
        var listed = ToolReply.Normalize(await suite.Session.ListSessions());
        Assert.AreEqual(1, listed.StructuredContent!.Value.GetProperty("data").GetProperty("serialSessions").GetArrayLength());

        await serialTools.Disconnect(sId2);
        await vm1.DisposeAsync();
        await vm2.DisposeAsync();
    }

    [TestMethod]
    public async Task SerialConsoleRejectsUnboundPipePathRemoteSmbServerAndOversizedAudioBase64()
    {
        var objects = new ApiObjects();
        Guid vmId = Guid.NewGuid();
        bool openedArbitraryPipe = false;
        var serialSessions = new SerialConsoleSessions(
            objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\.\pipe\test-com1" }])),
            (_, _, _) =>
            {
                openedArbitraryPipe = true;
                var (c, _) = LoopbackDuplexStream.CreatePair();
                return Task.FromResult<Stream>(c);
            });
        var serialTools = new ConsoleSerialTools(serialSessions, static () => { });

        var hijackAttempt = ToolReply.Normalize(await serialTools.Connect(vmId, portNumber: 1, pipePath: @"\\.\pipe\docker_engine"));
        Assert.IsTrue(hijackAttempt.IsError, "严禁绕过虚拟机串口配置连接到宿主机任意命名管道。");
        Assert.IsFalse(openedArbitraryPipe, "未匹配的命名管道不得触发底层连接。");

        var realPipeSessions = new SerialConsoleSessions(
            objects,
            _ => Task.FromResult(ApiResponse<List<VmSerialPort>>.Ok([new VmSerialPort { PortNumber = 1, Name = "COM 1", PipePath = @"\\attacker.invalid\pipe\relay" }])),
            SerialConsoleSessions.OpenNamedPipeAsync);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            realPipeSessions.ConnectAsync(vmId, 1, null, 500, CancellationToken.None));

        var consoleSessions = new ConsoleSessions(objects, (_, _) => new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, true, true));
        var suite = new ConsoleToolSuite(consoleSessions);
        string hugeInvalidBase64 = new('!', 6_000_000);
        var audioReply = ToolReply.Normalize(await suite.Media.AudioSend(Guid.NewGuid(), wavBase64: hugeInvalidBase64));
        Assert.IsTrue(audioReply.IsError);
        string errMsg = audioReply.StructuredContent!.Value.GetProperty("error").GetProperty("message").GetString()!;
        Assert.IsFalse(errMsg.Contains("Base-64", StringComparison.OrdinalIgnoreCase), errMsg);
    }

    [TestMethod]
    public async Task ClipboardSetValidatesNullAndOversizedTextOrHtmlWithoutMentioningMaxLength()
    {
        var objects = new ApiObjects();
        var enhanced = new FakeConsoleConnection(ConsoleService.RdpEnhancedBackendId, supportsResize: true, clipboardAvailable: true)
        {
            OnStart = c => { c.EmitConnected(); c.EmitPatternFrame(640, 480, 1); }
        };
        var suite = new ConsoleToolSuite(new ConsoleSessions(objects, (_, _) => enhanced));
        var conn = ToolReply.Normalize(await suite.Session.Connect(Guid.NewGuid(), backend: ConsoleService.RdpEnhancedBackendId, includeScreenshot: false));
        Guid sessionId = conn.StructuredContent!.Value.GetProperty("data").GetProperty("session").GetProperty("sessionId").GetGuid();

        foreach (var reply in new[]
        {
            ToolReply.Normalize(await suite.Media.ClipboardSet(sessionId, null!)),
            ToolReply.Normalize(await suite.Media.ClipboardSet(sessionId, new string('a', 262145))),
            ToolReply.Normalize(await suite.Media.ClipboardSet(sessionId, "ok", html: new string('b', 262145)))
        })
        {
            Assert.IsTrue(reply.IsError == true);
            var err = reply.StructuredContent!.Value.GetProperty("error");
            Assert.AreEqual("InvalidArgument", err.GetProperty("kind").GetString());
            string msg = err.GetProperty("message").GetString()!;
            Assert.IsFalse(msg.Contains("maxLength", StringComparison.OrdinalIgnoreCase), $"ClipboardSet error must not mention maxLength: {msg}");
        }

        await suite.Session.Disconnect(sessionId);
    }
}
