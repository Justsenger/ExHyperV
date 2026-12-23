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
}
