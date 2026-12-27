using NativeBinderDelegate = System.Func<System.Action, (System.Func<(long Adapter, ulong Epoch, long Sequence, ulong SlotDims, Microsoft.Win32.SafeHandles.SafeFileHandle Handle, ulong ReadKey, ulong ReturnKey)?> TakeLatest, System.Func<ulong> RequestCpu, System.Action Dispose)>;
using System.Diagnostics;
using System.Text;
using ExHyperV.Services;
using HvRDP;
using HvRDP.Transport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[TestCategory("OperationResource")]
public sealed class HvRdpTransportTests
{
    [TestMethod]
    [DataRow(true, true)]
    [DataRow(true, false)]
    [DataRow(false, false)]
    public void LoginResizeWaitsForTheNewDesktopAndReplaysOnlyOnce(bool clipboard, bool clipboardFirst)
    {
        var sends = new List<(int, int, uint)>();
        var display = new LoginDisplayRetry((w, h, scale) => { sends.Add((w, h, scale)); return true; }, clipboard);
        Assert.IsTrue(display.Request(1152, 864, 125));
        display.Rejected(21);
        display.FrameReceived();
        display.LoggedIn();
        if (clipboardFirst) display.ClipboardChanged(true);
        Assert.HasCount(1, sends);
        display.FrameReceived();
        if (clipboard && !clipboardFirst)
        {
            Assert.HasCount(1, sends);
            display.ClipboardChanged(true);
        }
        Assert.HasCount(2, sends);
        Assert.AreEqual((1152, 864, 125u), sends[1]);
        display.Rejected(21);
        display.ClipboardChanged(false);
        display.ClipboardChanged(true);
        display.FrameReceived();
        display.LoggedIn();
        display.FrameReceived();
        Assert.HasCount(2, sends);
    }

    [TestMethod]
    public async Task DisabledClipboardDoesNotBlockLateDisplayRejection()
    {
        await using var session = new HvRdpSession(new()
        {
            VmId = Guid.NewGuid(), EnhancedMode = true, RedirectClipboard = false
        });
        Assert.IsNull(session.Clipboard);
        var sends = new List<(int, int, uint)>();
        var display = new LoginDisplayRetry((w, h, scale) =>
        {
            sends.Add((w, h, scale));
            return true;
        }, session.Clipboard is not null);
        Assert.IsTrue(display.Request(1366, 768, 100));
        display.LoggedIn();
        display.FrameReceived();
        Assert.HasCount(1, sends);
        display.Rejected(21);
        display.Rejected(21);
        Assert.HasCount(2, sends);
        Assert.AreEqual(sends[0], sends[1]);

        Assert.IsTrue(display.Request(1600, 900, 125));
        display.Rejected(21);
        display.FrameReceived();
        Assert.HasCount(3, sends);
    }

    [TestMethod]
    public void LoginResizeDiscardsSupersededRequestsAndOtherErrors()
    {
        int sends = 0;
        var display = new LoginDisplayRetry((_, _, _) => { sends++; return true; }, false);
        Assert.IsTrue(display.Request(1152, 864, 125));
        display.Rejected(21);
        display.LoggedIn();
        Assert.IsTrue(display.Request(1600, 900, 100));
        display.FrameReceived();
        Assert.AreEqual(2, sends);
        display.Rejected(87);
        display.LoggedIn();
        display.FrameReceived();
        Assert.AreEqual(2, sends);
    }

    [TestMethod, DoNotParallelize]
    public async Task TwoHundredReconnectsReleaseFramesTimersAndGpuBridges()
    {
        using var process = Process.GetCurrentProcess();
        var samples = new List<int>();
        for (int i = -14; i <= 200; ++i)
        {
            var backend = new ConsoleConnectionChecks.FakeBackend();
            backend.Native.SimulateGpu = true;
            await using (var conn = new HvRdpConsoleConnection(new() { VmId = Guid.NewGuid() }, true, backend))
            {
                var binder = (NativeBinderDelegate)((IServiceProvider)conn).GetService(typeof(NativeBinderDelegate))!;
                var bridge = binder(() => { });
                conn.Start();
                await backend.Native.RunEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                backend.Emit(1, [], 1);
                backend.Emit(3, new byte[64], 4, 4);
                Assert.IsTrue(conn.SetEnhancedQuality(ConsoleEnhancedQuality.Balanced));
                Assert.IsTrue(conn.SendClick(1, 1, ConsolePointerButton.XButton1));
                Assert.IsTrue(conn.SendRelativePointer(0, 0, horizontalWheel: -120));
                backend.Native.AcceptInput = false;
                conn.SendPointer(1, 1, ConsolePointerButton.XButton2, true);
                await conn.DisconnectAsync();
                bridge.Dispose();
            }
            Assert.AreEqual(1, backend.FramesReleased);
            Assert.AreEqual(1, backend.Native.Disposals);
            Assert.AreEqual(1, backend.Native.GpuOpens);
            Assert.AreEqual(1, backend.Native.GpuCloses);
            Assert.IsFalse(backend.Native.SendAfterDisposal);
            if (i % 20 != 0) continue;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            process.Refresh();
            if (i > 0) samples.Add(process.HandleCount);
        }
        string series = string.Join(", ", samples);
        Console.WriteLine(series);
        double slope = samples.Select((n, i) => (i - 4.5) * n).Sum() / (82.5 * 20);
        Assert.IsTrue(samples[^1] - samples[0] <= 4 && slope <= 0.04, series);
    }

    [TestMethod]
    public void OnlyLocalVmmsMayOwnTheConnection()
    {
        Assert.AreEqual("127.0.0.1", HvRdpLimits.LoopbackHost);
        Assert.AreEqual(2179, HvRdpLimits.VmConnectPort);
        Assert.IsFalse(typeof(HvRdpSessionOptions).GetProperties().Any(p => p.Name is "Host" or "Port" or "Endpoint" or "Stream"));
        var id = Guid.NewGuid();
        var pcb = VmConnectTransport.BuildPreconnectionPduV2(id, true);
        Assert.AreEqual($"{id:D};EnhancedMode=1\0", Encoding.Unicode.GetString(pcb.AsSpan(18)));
        Assert.ThrowsExactly<ArgumentException>(() => VmConnectTransport.BuildPreconnectionPduV2(Guid.Empty, false));
        var error = Assert.ThrowsExactly<HvRdpProtocolException>(() =>
            VmmsPeerVerifier.VerifyEstablishedLoopbackPeer(0, (uint)Environment.ProcessId));
        Assert.AreEqual(HvRdpErrorCode.VmmsVerificationFailed, error.ErrorCode);
        Assert.ThrowsExactly<HvRdpProtocolException>(() => VmmsPeerVerifier.VerifyProcessIsSystemVmms((uint)Environment.ProcessId));
    }

    [TestMethod]
    public void SessionErrorsKeepUiFallbackAndTakeoverSemantics()
    {
        static uint Map(HvRdpErrorCode error, uint sub = 0, bool connected = false, bool stopped = false) =>
            HvRdpTransport.MapError(new(error, sub, null, stopped), connected);
        Assert.AreEqual(0u, Map(HvRdpErrorCode.Cancelled, 5, true, true));
        Assert.AreEqual(0xfffffffeu, Map(HvRdpErrorCode.Timeout));
        Assert.AreEqual(0x10005u, Map(HvRdpErrorCode.None, 5, true));
        Assert.AreEqual(0x10019u, Map(HvRdpErrorCode.None, 0x19, false));
        Assert.AreEqual(0x1112fu, Map(HvRdpErrorCode.ProtocolViolation, 0x112f));
        Assert.AreEqual(0x80004005u, Map(HvRdpErrorCode.InternalError, 0x80004005));
        foreach (var error in new[] { HvRdpErrorCode.TlsHandshakeFailed, HvRdpErrorCode.ProtocolViolation,
            HvRdpErrorCode.FbrSharedMemoryFailed, HvRdpErrorCode.VmmsVerificationFailed })
            Assert.AreEqual(0x2000du, Map(error));
        Assert.AreEqual(0x20006u, Map(HvRdpErrorCode.ProtocolViolation, connected: true));
        Assert.AreEqual(0x2000cu, Map(HvRdpErrorCode.CredSspAuthenticationFailed));
        Assert.AreEqual(0x2000cu, Map(HvRdpErrorCode.SecurityLayerFailed));
        Assert.AreEqual(uint.MaxValue, Map(HvRdpErrorCode.InternalError));
    }

    [TestMethod]
    public void DisplayFallbackOnlyAppliesAfterGraphicsFailure()
    {
        static (int Width, int Height) Fit(uint version, int width, int height, bool hevc = false, bool fallback2k = false)
            => HvRDP.Channels.DispChannel.FitDesktop(version, width, height, hevc, fallback2k);

        Assert.AreEqual((2560, 720), Fit(0xa0100, 5120, 1440, fallback2k: true));
        Assert.AreEqual((2560, 1440), Fit(0xa0100, 3840, 2160, fallback2k: true));
        Assert.AreEqual((1364, 769), Fit(0xa0100, 1364, 769));
        foreach (uint version in new uint[] { 0xa0002, 0xa0100, 0xa0200, 0xa0400, 0xa0502, 0xa0600, 0xa0701, 0xb0101, 0xb0200, 0xb0500 })
        {
            Assert.AreEqual((4096, 1152), Fit(version, 5120, 1440));
            Assert.AreEqual((3840, 2160), Fit(version, 3840, 2160));
            Assert.AreEqual((1440, 900), Fit(version, 1440, 900));
        }
        Assert.AreEqual((5120, 1440), Fit(0xb0200, 5120, 1440, hevc: true));
        var square = Fit(0xa0100, 4000, 4000, fallback2k: true);
        Assert.IsTrue(square.Width == square.Height && square.Width * square.Height <= 2560 * 1440);
    }

    [TestMethod]
    public void SixClipboardFormatsKeepAlphaAndIndependentTerminators()
    {
        byte[] png = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0];
        byte[] v5 = new byte[128];
        v5[0] = 124;
        v5[^1] = 127;
        var data = HvRdpTransport.FromSnapshot(new("hello", new byte[] { 40 }, "abc\0\0"u8.ToArray(),
            v5, png, "{\\rtf1 test}"u8.ToArray()));
        Assert.AreEqual(6, data.Formats.Count);
        Assert.IsTrue(ConsolePayload.TryWriteClipboard(data, out var wire));
        Assert.IsTrue(ConsolePayload.TryReadClipboard(wire, out var result));
        var formats = result.Formats;
        Assert.AreEqual("PNG", formats[0].Name);
        CollectionAssert.AreEqual(png, formats.Single(f => f.Name == "PNG").Data.ToArray());
        CollectionAssert.AreEqual(v5, formats.Single(f => f.Id == 17).Data.ToArray());
        CollectionAssert.AreEqual("abc\0"u8.ToArray(), formats.Single(f => f.Name == "HTML Format").Data.ToArray());
        CollectionAssert.AreEqual("{\\rtf1 test}\0"u8.ToArray(), formats.Single(f => f.Name == "Rich Text Format").Data.ToArray());
        Assert.IsFalse(ConsolePayload.TryWriteClipboard(new([.. formats, formats[0]]), out _));
        Assert.IsFalse(ConsolePayload.TryWriteClipboard(new([new(17, "PNG", png)]), out _));
        Assert.IsFalse(ConsolePayload.TryWriteClipboard(new([new(0xbfff, "Rich Text Format", png)]), out _));
    }

    [TestMethod]
    public void IncomingClipboardTerminatesTextAndHtmlExactlyOnce()
    {
        foreach (string html in new[] { "<b>test</b>", "<b>test</b>\0" })
        {
            var data = HvRdpTransport.FromSnapshot(new("文字", HtmlBytes: Encoding.UTF8.GetBytes(html)));
            Assert.AreEqual(2, data.Formats.Count);
            Assert.AreEqual("文字\0", Encoding.Unicode.GetString(data.Formats[0].Data.Span));
            Assert.AreEqual("HTML Format", data.Formats[1].Name);
            Assert.AreEqual("<b>test</b>\0", Encoding.UTF8.GetString(data.Formats[1].Data.Span));
        }
    }

    [TestMethod, DoNotParallelize]
    public void HvRdpDiagnosticObserverPublishesValidV2LinesForAllEventKinds()
    {
        var vmId = Guid.NewGuid();
        var observer = new HvRdpDiagnosticObserver(vmId);
        var structured = new System.Collections.Concurrent.ConcurrentQueue<ExHyperV.Tools.CoreDiagnosticEvent>();
        void Collect(ExHyperV.Tools.CoreDiagnosticEvent e)
        {
            if (e.VmId == vmId) structured.Enqueue(e);
        }
        ExHyperV.Tools.CoreDiagnostics.Structured += Collect;
        try
        {
            foreach (var kind in Enum.GetValues<HvRdpDiagnosticKind>())
            {
                var item = new HvRdpDiagnosticEvent(
                    kind,
                    HvRdpDiagnosticSeverity.Warning,
                    State: 0x000B0300,
                    Value: (0x10DEL << 32) | 0x2684u,
                    HResult: unchecked((int)0x887A0005));
                observer.OnDiagnostic(in item);
            }
        }
        finally
        {
            ExHyperV.Tools.CoreDiagnostics.Structured -= Collect;
        }

        var items = structured.ToArray();
        var kinds = Enum.GetValues<HvRdpDiagnosticKind>();
        Assert.HasCount(kinds.Length, items);
        string sessionHex = new('A', 32);
        foreach (var item in items)
        {
            Assert.IsNull(item.Details);
            Assert.IsNull(item.Stack);
            Assert.AreEqual(vmId, item.VmId);
            Assert.AreEqual(0x000B0300L, item.Metrics.State);
            Assert.AreEqual((0x10DEL << 32) | 0x2684u, item.Metrics.Value);
            Assert.AreEqual(unchecked((int)0x887A0005), item.ErrorCode);
            string line = ExHyperV.Tools.LogRecord.Format(item.Timestamp, item.Level, sessionHex, item.Category, item.EventName, null, item);
            Assert.IsTrue(ExHyperV.Tools.LogRecord.Valid(line), line);
            Assert.IsFalse(line.Contains("=Other", StringComparison.Ordinal), line);
        }
    }
}
