using System.Buffers.Binary;
using HvRDP;
using HvRDP.Protocol;
using HvRDP.Security;
using HvRDP.Transport;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("WindowsIntegration")]
[TestCategory("OperationResource")]
public sealed class HvRdpVmConnectNegotiationTests
{
    [TestInitialize]
    public void RequireWindowsIntegration()
    {
        if (Environment.GetEnvironmentVariable("EXHYPERV_TEST_WINDOWS") != "1")
            Assert.Inconclusive("Run Test-Core.ps1 -Suite Windows to enable offline integration tests.");
    }

    [TestMethod]
    [DataRow(2, false)]
    [DataRow(1, false)]
    [DataRow(0, false)]
    [DataRow(0, true)]
    public async Task InnerNegotiation_ParsesGuestSelection(int protocol, bool legacy)
    {
        byte[] confirm = legacy ? [3, 0, 0, 11, 6, 0xd0, 0, 0, 0, 0, 0]
            : [3, 0, 0, 19, 14, 0xd0, 0, 0, 0, 0, 0, 2, 0, 8, 0, (byte)protocol, 0, 0, 0];
        using var inbound = new MemoryStream(confirm);
        using var outbound = new MemoryStream();
        await using var transport = new VmConnectTransport(inbound, outbound);
        await transport.WriteAsync(X224Negotiation.BuildConnectionRequest(), CancellationToken.None);
        Assert.AreEqual(3u, BinaryPrimitives.ReadUInt32LittleEndian(outbound.ToArray().AsSpan(15)));
        var buffer = new HvRdpSession.TransportReadBuffer();
        var frame = await buffer.ReadNextPduAsync(transport, true, CancellationToken.None);
        Assert.IsTrue(X224Negotiation.TryParseConnectionConfirm(frame.Span, out var result));
        Assert.IsTrue(result.IsSuccess);
        Assert.AreEqual((uint)protocol, result.SelectedProtocol);
        if (protocol == 1)
        {
            buffer.EnsureNoUnreadBytesBeforeTlsUpgrade();
            // A memory stream has no authenticated VMMS peer. It must not authorize nested TLS.
            await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => transport.UpgradeInnerTlsAsync(CancellationToken.None));
        }
        if (protocol == 0) RoundTripStandardSecurity();
    }

    private static void RoundTripStandardSecurity()
    {
        var clientRandom = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var serverRandom = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        var client = new StandardRdpSecurity(2, 3, clientRandom, serverRandom);
        var server = new StandardRdpSecurity(2, 3, clientRandom, serverRandom, isServerSide: true);
        ReadOnlySpan<byte> packet = client.WrapSlowPathPayload(0, "console"u8);
        Assert.IsTrue(server.TryUnwrapSlowPathPayload(ref packet, true, out _));
        Assert.IsTrue(packet.SequenceEqual("console"u8));
    }

    [TestMethod]
    public async Task MalformedConfirmAndUnreadBytesAreRejected()
    {
        byte[] valid = [3, 0, 0, 19, 14, 0xd0, 0, 0, 0, 0, 0, 2, 0, 8, 0, 1, 0, 0, 0];
        foreach (int index in new[] { 0, 3, 4, 5, 11, 13, 15 })
        {
            var bad = valid.ToArray();
            bad[index] = 0xff;
            Assert.IsFalse(X224Negotiation.TryParseConnectionConfirm(bad, out _));
        }
        using var input = new MemoryStream([.. valid, 1]);
        await using var transport = new VmConnectTransport(input, Stream.Null);
        var buffer = new HvRdpSession.TransportReadBuffer();
        await buffer.ReadNextPduAsync(transport, true, CancellationToken.None);
        var error = Assert.ThrowsExactly<HvRdpProtocolException>(buffer.EnsureNoUnreadBytesBeforeTlsUpgrade);
        Assert.AreEqual(HvRdpErrorCode.ProtocolViolation, error.ErrorCode);
    }
}
