using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

/// <summary>
/// Deterministic loopback protocol fixture driving the packaged libfreerdp3.dll through
/// Hyper-V VmConnect outer NLA and post-NLA second X.224 negotiation (PROTOCOL_RDP,
/// legacy X.224 CC without rdpNegData, PROTOCOL_SSL, and non-VmConnect rejection control).
/// </summary>
[TestClass]
[TestCategory("WindowsIntegration")]
public sealed partial class FreeRdpVmConnectNegotiationTests
{
    private const uint ProtocolRdp = 0x00000000;
    private const uint ProtocolSsl = 0x00000001;
    private const uint ProtocolHybrid = 0x00000002;
    private const uint DefaultEncryptionMethods = 0x00000001 | 0x00000002 | 0x00000008 | 0x00000010; // 40|128|56|FIPS
    private const uint ErrConnectSecurityNegoFailed = 0x0002000C;

    private enum GuestPostNlaReply
    {
        ProtocolRdp,
        LegacyConfirmWithoutNegData,
        ProtocolSsl
    }

    [TestInitialize]
    public void RequireExplicitOptIn()
    {
        if (Environment.GetEnvironmentVariable("EXHYPERV_TEST_WINDOWS") != "1")
            Assert.Inconclusive("Run src/ExHyperV.Core.Tests/Scripts/Test-Core.ps1 -Suite Windows to enable offline native integration tests.");
    }

    [TestMethod]
    [TestCategory("OperationResource")]
    public async Task VmConnectPostNla_AcceptsProtocolRdpAndEnablesStandardRdpSecurity()
    {
        var result = await RunVmConnectFixtureAsync(GuestPostNlaReply.ProtocolRdp);

        Assert.IsTrue(result.OuterNlaCompleted, "Expected outer VMMS NLA/CredSSP handshake to complete.");
        Assert.AreEqual(ProtocolHybrid | ProtocolSsl, result.PostNlaRequestedProtocols,
            "Post-NLA second X.224 CR should advertise HYBRID|SSL.");
        Assert.IsTrue(result.ReceivedMcsConnectInitial,
            $"Patched FreeRDP must accept post-NLA PROTOCOL_RDP and emit MCS Connect-Initial (lastError=0x{result.LastError:X8}).");
        Assert.AreNotEqual(ErrConnectSecurityNegoFailed, result.LastError);
        Assert.AreEqual(ProtocolRdp, result.SelectedProtocol);
        Assert.IsTrue(result.UseRdpSecurityLayer, "PROTOCOL_RDP fallback must enable FreeRDP_UseRdpSecurityLayer.");
        Assert.AreEqual(DefaultEncryptionMethods, result.EncryptionMethods,
            "PROTOCOL_RDP fallback must populate default RDP encryption methods.");
        Assert.AreEqual(DefaultEncryptionMethods, result.WireCsSecurityEncryptionMethods,
            "MCS Connect-Initial CS_SECURITY block must advertise non-zero RDP encryption methods.");
    }

    [TestMethod]
    [TestCategory("OperationResource")]
    public async Task VmConnectPostNla_AcceptsLegacyConfirmWithoutNegDataAndResetsSelectedProtocol()
    {
        var result = await RunVmConnectFixtureAsync(GuestPostNlaReply.LegacyConfirmWithoutNegData);

        Assert.IsTrue(result.OuterNlaCompleted, "Expected outer VMMS NLA/CredSSP handshake to complete.");
        Assert.AreEqual(ProtocolHybrid | ProtocolSsl, result.PostNlaRequestedProtocols);
        Assert.IsTrue(result.ReceivedMcsConnectInitial,
            $"Legacy 6-byte X.224 CC omitting rdpNegData must fall back to PROTOCOL_RDP and emit MCS Connect-Initial (lastError=0x{result.LastError:X8}).");
        Assert.AreNotEqual(ErrConnectSecurityNegoFailed, result.LastError);
        Assert.AreEqual(ProtocolRdp, result.SelectedProtocol,
            "SelectedProtocol must be reset to PROTOCOL_RDP rather than retaining outer PROTOCOL_HYBRID.");
        Assert.IsTrue(result.UseRdpSecurityLayer);
        Assert.AreEqual(DefaultEncryptionMethods, result.EncryptionMethods);
        Assert.AreEqual(DefaultEncryptionMethods, result.WireCsSecurityEncryptionMethods);
    }

    [TestMethod]
    [TestCategory("OperationResource")]
    public async Task VmConnectPostNla_AcceptsProtocolSslWithoutRdpSecurityLayer()
    {
        var result = await RunVmConnectFixtureAsync(GuestPostNlaReply.ProtocolSsl);

        Assert.IsTrue(result.OuterNlaCompleted, "Expected outer VMMS NLA/CredSSP handshake to complete.");
        Assert.AreEqual(ProtocolHybrid | ProtocolSsl, result.PostNlaRequestedProtocols);
        Assert.IsTrue(result.ReceivedMcsConnectInitial,
            $"Patched FreeRDP must accept post-NLA PROTOCOL_SSL over VMMS outer TLS and emit MCS Connect-Initial (lastError=0x{result.LastError:X8}).");
        Assert.AreNotEqual(ErrConnectSecurityNegoFailed, result.LastError);
        Assert.AreEqual(ProtocolSsl, result.SelectedProtocol);
        Assert.IsFalse(result.UseRdpSecurityLayer, "PROTOCOL_SSL must not enable standard RDP security layer.");
    }

    [TestMethod]
    [TestCategory("OperationResource")]
    public async Task NonVmConnectNlaOnly_StillRejectsProtocolRdp()
    {
        Assert.AreEqual(0u, FreeRdpNative.RunSelfTest());
        var api = NativeFreeRdp.ResolveLoaded();

        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        bool sawOuterCr = false;
        bool sawPostRejectTraffic = false;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task serverTask = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(cts.Token);
            listener.Stop();
            using var stream = client.GetStream();
            var cr = await ReadTpktAsync(stream, cts.Token);
            sawOuterCr = cr.Length >= 11 && cr[5] == 0xE0;
            // Reply with PROTOCOL_RDP even though client only enabled NLA (non-VmConnect).
            await WriteX224ConfirmAsync(stream, ProtocolRdp, includeNegRsp: true, cts.Token);
            byte[] probe = new byte[1];
            try
            {
                int read = await stream.ReadAsync(probe, cts.Token);
                sawPostRejectTraffic = read > 0;
            }
            catch (IOException) { }
        }, cts.Token);

        var outcome = await Task.Run(() => RunClient(api, port, vmConnect: false), cts.Token);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.IsTrue(sawOuterCr, "Client should send outer X.224 Connection Request.");
        Assert.IsFalse(outcome.Connected, "Non-VmConnect NLA-only connection must reject PROTOCOL_RDP.");
        Assert.AreEqual(ErrConnectSecurityNegoFailed, outcome.LastError,
            "Non-VmConnect NLA-only rejection must still report ERRCONNECT_SECURITY_NEGO_CONNECT_FAILED (0x0002000C).");
        Assert.IsFalse(sawPostRejectTraffic, "Client must close without sending TLS or MCS after rejecting PROTOCOL_RDP.");
    }

    private sealed record FixtureOutcome(
        bool OuterNlaCompleted,
        uint PostNlaRequestedProtocols,
        bool ReceivedMcsConnectInitial,
        uint WireCsSecurityEncryptionMethods,
        uint SelectedProtocol,
        bool UseRdpSecurityLayer,
        uint EncryptionMethods,
        uint LastError);

    private sealed record ClientOutcome(
        bool Connected,
        uint SelectedProtocol,
        bool UseRdpSecurityLayer,
        uint EncryptionMethods,
        uint LastError);

    private static async Task<FixtureOutcome> RunVmConnectFixtureAsync(GuestPostNlaReply reply)
    {
        Assert.AreEqual(0u, FreeRdpNative.RunSelfTest());
        var api = NativeFreeRdp.ResolveLoaded();

        using var cert = CreateEphemeralServerCertificate();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        bool outerNlaCompleted = false;
        uint postNlaRequested = 0;
        bool receivedMcs = false;
        uint wireEncryptionMethods = 0;
        string? serverError = null;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task serverTask = Task.Run(async () =>
        {
            try
            {
                using var tcp = await listener.AcceptTcpClientAsync(cts.Token);
                listener.Stop();
                tcp.NoDelay = true;
                using var raw = tcp.GetStream();

                // 1) Preconnection PDU V2 (SendPreconnectionPdu = TRUE)
                await ReadPreconnectionPduAsync(raw, cts.Token);

                // 2) Outer TLS handshake (NegotiateSecurityLayer = FALSE skips outer X.224, matching VMMS/console.c)
                using var tls = new SslStream(raw, leaveInnerStreamOpen: false);
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = cert,
                    ClientCertificateRequired = false,
                    EnabledSslProtocols = SslProtocols.Tls12,
                    CertificateRevocationCheckMode = X509RevocationMode.NoCheck
                }, cts.Token);

                // 4) Outer CredSSP (NTLM) exchange
                await RunDeterministicCredSspServerAsync(tls, cert.GetPublicKey(), "fixture", cts.Token);
                outerNlaCompleted = true;

                // 5) Post-NLA second X.224 Connection Request from VmConnect client
                byte[] postCr = await ReadTpktAsync(tls, cts.Token);
                if (postCr.Length < 11 || postCr[5] != 0xE0)
                    throw new InvalidDataException("Expected post-NLA X.224 Connection Request.");
                postNlaRequested = ParseRdpNegReqProtocols(postCr);

                // 6) Guest post-NLA Connection Confirm
                switch (reply)
                {
                    case GuestPostNlaReply.ProtocolRdp:
                        await WriteX224ConfirmAsync(tls, ProtocolRdp, includeNegRsp: true, cts.Token);
                        break;
                    case GuestPostNlaReply.LegacyConfirmWithoutNegData:
                        await WriteX224ConfirmAsync(tls, ProtocolRdp, includeNegRsp: false, cts.Token);
                        break;
                    case GuestPostNlaReply.ProtocolSsl:
                        await WriteX224ConfirmAsync(tls, ProtocolSsl, includeNegRsp: true, cts.Token);
                        break;
                }

                // 7) Expect MCS Connect-Initial (TPKT 03 00 + X.224 Data 02 F0 80 + BER 7F 65)
                byte[] nextPdu = await ReadTpktAsync(tls, cts.Token);
                if (nextPdu.Length >= 9 && nextPdu[4] == 0x02 && nextPdu[5] == 0xF0 && nextPdu[6] == 0x80
                    && nextPdu[7] == 0x7F && nextPdu[8] == 0x65)
                {
                    receivedMcs = true;
                    wireEncryptionMethods = ParseCsSecurityEncryptionMethods(nextPdu);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                serverError = ex.ToString();
            }
        }, cts.Token);

        var client = await Task.Run(() => RunClient(api, port, vmConnect: true), cts.Token);
        await serverTask.WaitAsync(TimeSpan.FromSeconds(15));
        Assert.IsNull(serverError, $"Fixture server encountered an error: {serverError}");

        return new FixtureOutcome(
            outerNlaCompleted,
            postNlaRequested,
            receivedMcs,
            wireEncryptionMethods,
            client.SelectedProtocol,
            client.UseRdpSecurityLayer,
            client.EncryptionMethods,
            client.LastError);
    }

    private static unsafe ClientOutcome RunClient(NativeFreeRdp api, int port, bool vmConnect)
    {
        nint instance = api.New();
        Assert.AreNotEqual(0, instance, "freerdp_new failed.");
        try
        {
            Assert.IsTrue(api.ContextNew(instance) != 0, "freerdp_context_new failed.");
            try
            {
                nint context = *(nint*)instance;
                Assert.AreNotEqual(0, context);
                // rdpContext.settings sits at offset 0x140 in FreeRDP 3.x (64-bit ALIGN64 layout);
                // verify via default ServerPort == 3389 before mutating anything.
                nint settings = *(nint*)(context + 0x140);
                Assert.AreNotEqual(0, settings);
                uint defaultPort = api.GetUInt32(settings, "ServerPort");
                Assert.AreEqual(3389u, defaultPort, "Unexpected rdpContext.settings layout.");

                Assert.IsTrue(api.SetString(settings, "ServerHostname", "127.0.0.1"));
                Assert.IsTrue(api.SetUInt32(settings, "ServerPort", (uint)port));
                Assert.IsTrue(api.SetUInt32(settings, "ProxyType", 1u)); // PROXY_TYPE_IGNORE
                Assert.IsTrue(api.SetUInt32(settings, "TcpConnectTimeout", 5000u));
                Assert.IsTrue(api.SetBool(settings, "VmConnectMode", vmConnect));
                Assert.IsTrue(api.SetBool(settings, "SendPreconnectionPdu", vmConnect));
                if (vmConnect)
                    Assert.IsTrue(api.SetString(settings, "PreconnectionBlob", "12345678-1234-1234-1234-123456789abc;EnhancedMode=1"));
                Assert.IsTrue(api.SetBool(settings, "NegotiateSecurityLayer", !vmConnect));
                Assert.IsTrue(api.SetBool(settings, "NlaSecurity", true));
                Assert.IsTrue(api.SetBool(settings, "TlsSecurity", false));
                Assert.IsTrue(api.SetBool(settings, "RdpSecurity", false));
                Assert.IsTrue(api.SetBool(settings, "ExtSecurity", false));
                Assert.IsTrue(api.SetBool(settings, "AutoReconnectionEnabled", false));
                Assert.IsTrue(api.SetBool(settings, "IgnoreCertificate", true));
                Assert.IsTrue(api.SetBool(settings, "UseCommonStdioCallbacks", false));
                Assert.IsTrue(api.SetString(settings, "Username", "FIXTURE"));
                Assert.IsTrue(api.SetString(settings, "Domain", "FIXTURE"));
                Assert.IsTrue(api.SetString(settings, "Password", "fixture"));

                bool connected = api.Connect(instance) != 0;
                uint selectedProtocol = api.GetUInt32(settings, "SelectedProtocol");
                bool useRdpSec = api.GetBool(settings, "UseRdpSecurityLayer");
                uint encMethods = api.GetUInt32(settings, "EncryptionMethods");
                uint lastError = api.GetLastError(context);
                if (connected) api.Disconnect(instance);
                return new ClientOutcome(connected, selectedProtocol, useRdpSec, encMethods, lastError);
            }
            finally
            {
                api.ContextFree(instance);
            }
        }
        finally
        {
            api.Free(instance);
        }
    }

    private static X509Certificate2 CreateEphemeralServerCertificate()
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=ExHyperV-VmConnect-Fixture", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var created = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        // Round-trip through PFX so Windows SChannel SslStream can access the ephemeral private key cleanly.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }

    private static async Task ReadPreconnectionPduAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[16];
        await stream.ReadExactlyAsync(header, ct);
        uint cbSize = BinaryPrimitives.ReadUInt32LittleEndian(header);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
        if (cbSize < 16 || cbSize > 1024 || version is not (1u or 2u))
            throw new InvalidDataException($"Invalid Preconnection PDU header (cbSize={cbSize}, version={version}).");
        int remaining = checked((int)cbSize - 16);
        if (remaining > 0)
        {
            byte[] rest = new byte[remaining];
            await stream.ReadExactlyAsync(rest, ct);
        }
    }

    private static async Task<byte[]> ReadTpktAsync(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        if (header[0] != 0x03 || header[1] != 0x00)
            throw new InvalidDataException($"Unexpected TPKT prefix: {header[0]:X2} {header[1]:X2}");
        int totalLength = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        if (totalLength < 4)
            throw new InvalidDataException($"Invalid TPKT length: {totalLength}");
        byte[] pdu = new byte[totalLength];
        header.CopyTo(pdu, 0);
        if (totalLength > 4)
            await stream.ReadExactlyAsync(pdu.AsMemory(4, totalLength - 4), ct);
        return pdu;
    }

    private static Task WriteX224ConfirmAsync(Stream stream, uint selectedProtocol, bool includeNegRsp, CancellationToken ct)
    {
        byte[] packet = includeNegRsp
            ? [0x03, 0x00, 0x00, 0x13, 0x0E, 0xD0, 0x00, 0x00, 0x12, 0x34, 0x00, 0x02, 0x00, 0x08, 0x00, 0, 0, 0, 0]
            : [0x03, 0x00, 0x00, 0x0B, 0x06, 0xD0, 0x00, 0x00, 0x12, 0x34, 0x00];
        if (includeNegRsp)
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(15, 4), selectedProtocol);
        return stream.WriteAsync(packet, ct).AsTask();
    }

    private static uint ParseRdpNegReqProtocols(byte[] cr)
    {
        // RDP_NEG_REQ is the trailing 8 bytes of X.224 CR: type=0x01, flags, length=0x0008, requestedProtocols(LE32)
        if (cr.Length >= 8 && cr[^8] == 0x01 && BinaryPrimitives.ReadUInt16LittleEndian(cr.AsSpan(cr.Length - 6, 2)) == 8)
            return BinaryPrimitives.ReadUInt32LittleEndian(cr.AsSpan(cr.Length - 4, 4));
        return ProtocolRdp;
    }

    private static uint ParseCsSecurityEncryptionMethods(byte[] mcsPdu)
    {
        // Locate GCC Client Security Data header (CS_SECURITY = 0xC002, length = 12).
        for (int i = 9; i + 12 <= mcsPdu.Length; i++)
        {
            if (mcsPdu[i] == 0x02 && mcsPdu[i + 1] == 0xC0
                && BinaryPrimitives.ReadUInt16LittleEndian(mcsPdu.AsSpan(i + 2, 2)) == 12)
            {
                return BinaryPrimitives.ReadUInt32LittleEndian(mcsPdu.AsSpan(i + 4, 4));
            }
        }
        return 0;
    }

    private static async Task RunDeterministicCredSspServerAsync(Stream tls, byte[] serverPublicKey, string password, CancellationToken ct)
    {
        // Message 1: Client TSRequest with NTLM NEGOTIATE_MESSAGE (and optional clientNonce for CredSSP v5+)
        var req1 = ParseTsRequest(await ReadAsn1SequenceAsync(tls, ct));
        if (req1.NegoToken is null || req1.NegoToken.Length < 16 || Encoding.ASCII.GetString(req1.NegoToken, 0, 8) != "NTLMSSP\0")
            throw new InvalidDataException("Expected NTLM NEGOTIATE_MESSAGE in first TSRequest.");
        int negotiatedVersion = Math.Min(req1.Version, 6);

        // Message 2: Server TSRequest with NTLM CHALLENGE_MESSAGE
        byte[] serverChallenge = [0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88];
        byte[] challengeMsg = BuildNtlmChallenge(serverChallenge, "FIXTURE");
        await tls.WriteAsync(BuildTsRequest(negotiatedVersion, negoToken: challengeMsg), ct);

        // Message 3: Client TSRequest with NTLM AUTHENTICATE_MESSAGE + pubKeyAuth
        var req3 = ParseTsRequest(await ReadAsn1SequenceAsync(tls, ct));
        if (req3.NegoToken is null || req3.PubKeyAuth is null)
            throw new InvalidDataException("Expected NTLM AUTHENTICATE_MESSAGE and pubKeyAuth in third TSRequest.");
        byte[]? clientNonce = req3.ClientNonce ?? req1.ClientNonce;

        var keys = DeriveNtlmV2SessionKeys(req3.NegoToken, serverChallenge, password);
        byte[] expectedClientPlain = negotiatedVersion >= 5 && clientNonce is not null
            ? ComputeCredSspBindingHash("CredSSP Client-To-Server Binding Hash\0", clientNonce, serverPublicKey)
            : serverPublicKey;
        byte[] decryptedClientPubKey = NtlmUnseal(keys.ClientSignKey, keys.ClientSealKey, seqNum: 0, req3.PubKeyAuth);
        if (!decryptedClientPubKey.AsSpan().SequenceEqual(expectedClientPlain))
            throw new InvalidDataException("CredSSP client pubKeyAuth verification failed.");

        // Message 4: Server TSRequest with server pubKeyAuth
        byte[] serverPlain;
        if (negotiatedVersion >= 5 && clientNonce is not null)
        {
            serverPlain = ComputeCredSspBindingHash("CredSSP Server-To-Client Binding Hash\0", clientNonce, serverPublicKey);
        }
        else
        {
            serverPlain = (byte[])serverPublicKey.Clone();
            serverPlain[0] = (byte)(serverPlain[0] + 1);
        }
        byte[] serverPubKeyAuth = NtlmSeal(keys.ServerSignKey, keys.ServerSealKey, seqNum: 0, serverPlain);
        await tls.WriteAsync(BuildTsRequest(negotiatedVersion, pubKeyAuth: serverPubKeyAuth), ct);

        // Message 5: Client TSRequest with authInfo (TSCredentials)
        var req5 = ParseTsRequest(await ReadAsn1SequenceAsync(tls, ct));
        if (req5.AuthInfo is null || req5.AuthInfo.Length == 0)
            throw new InvalidDataException("Expected CredSSP authInfo in fifth TSRequest.");
    }

    private static byte[] ComputeCredSspBindingHash(string label, byte[] clientNonce, byte[] serverPublicKey)
    {
        byte[] labelBytes = Encoding.ASCII.GetBytes(label);
        byte[] buffer = new byte[labelBytes.Length + clientNonce.Length + serverPublicKey.Length];
        labelBytes.CopyTo(buffer, 0);
        clientNonce.CopyTo(buffer, labelBytes.Length);
        serverPublicKey.CopyTo(buffer, labelBytes.Length + clientNonce.Length);
        return SHA256.HashData(buffer);
    }

    private sealed record TsRequest(int Version, byte[]? NegoToken, byte[]? AuthInfo, byte[]? PubKeyAuth, byte[]? ClientNonce);

    private static async Task<byte[]> ReadAsn1SequenceAsync(Stream stream, CancellationToken ct)
    {
        byte[] prefix = new byte[2];
        await stream.ReadExactlyAsync(prefix, ct);
        if (prefix[0] != 0x30) throw new InvalidDataException($"Expected ASN.1 SEQUENCE (0x30), got 0x{prefix[0]:X2}.");
        int contentLength;
        byte[] header;
        if ((prefix[1] & 0x80) == 0)
        {
            contentLength = prefix[1];
            header = prefix;
        }
        else
        {
            int lenBytes = prefix[1] & 0x7F;
            if (lenBytes is < 1 or > 4) throw new InvalidDataException($"Unsupported ASN.1 length-of-length: {lenBytes}.");
            byte[] lenBuf = new byte[lenBytes];
            await stream.ReadExactlyAsync(lenBuf, ct);
            contentLength = 0;
            foreach (byte b in lenBuf) contentLength = (contentLength << 8) | b;
            header = [.. prefix, .. lenBuf];
        }
        byte[] total = new byte[header.Length + contentLength];
        header.CopyTo(total, 0);
        await stream.ReadExactlyAsync(total.AsMemory(header.Length, contentLength), ct);
        return total;
    }

    private static TsRequest ParseTsRequest(byte[] der)
    {
        var reader = new AsnReader(der, AsnEncodingRules.DER);
        var seq = reader.ReadSequence();
        int version = 0;
        byte[]? negoToken = null, authInfo = null, pubKeyAuth = null, clientNonce = null;
        while (seq.HasData)
        {
            var tag = seq.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific) throw new InvalidDataException("Unexpected TSRequest field.");
            var field = seq.ReadSequence(tag);
            switch (tag.TagValue)
            {
                case 0: version = (int)field.ReadInteger(); break;
                case 1:
                    var list = field.ReadSequence();
                    var item = list.ReadSequence();
                    var tokenWrapper = item.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true));
                    negoToken = tokenWrapper.ReadOctetString();
                    break;
                case 2: authInfo = field.ReadOctetString(); break;
                case 3: pubKeyAuth = field.ReadOctetString(); break;
                case 5: clientNonce = field.ReadOctetString(); break;
                default: break;
            }
        }
        return new TsRequest(version, negoToken, authInfo, pubKeyAuth, clientNonce);
    }

    private static byte[] BuildTsRequest(int version, byte[]? negoToken = null, byte[]? pubKeyAuth = null)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                writer.WriteInteger(version);
            if (negoToken is not null)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, true)))
                using (writer.PushSequence())
                using (writer.PushSequence())
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0, true)))
                    writer.WriteOctetString(negoToken);
            }
            if (pubKeyAuth is not null)
            {
                using (writer.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 3, true)))
                    writer.WriteOctetString(pubKeyAuth);
            }
        }
        return writer.Encode();
    }

    private static byte[] BuildNtlmChallenge(byte[] serverChallenge, string targetName)
    {
        byte[] targetBytes = Encoding.Unicode.GetBytes(targetName);
        using var av = new MemoryStream();
        void WriteAv(ushort id, byte[] value)
        {
            Span<byte> hdr = stackalloc byte[4];
            BinaryPrimitives.WriteUInt16LittleEndian(hdr, id);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr[2..], (ushort)value.Length);
            av.Write(hdr);
            av.Write(value);
        }
        WriteAv(2, targetBytes); // MsvAvNbDomainName
        WriteAv(1, targetBytes); // MsvAvNbComputerName
        byte[] ts = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(ts, DateTime.UtcNow.ToFileTimeUtc());
        WriteAv(7, ts); // MsvAvTimestamp
        WriteAv(0, []); // MsvAvEOL
        byte[] targetInfo = av.ToArray();

        const uint flags =
            0x00000001u | // NTLMSSP_NEGOTIATE_UNICODE
            0x00000004u | // NTLMSSP_REQUEST_TARGET
            0x00000010u | // NTLMSSP_NEGOTIATE_SIGN
            0x00000020u | // NTLMSSP_NEGOTIATE_SEAL
            0x00000200u | // NTLMSSP_NEGOTIATE_NTLM
            0x00008000u | // NTLMSSP_NEGOTIATE_ALWAYS_SIGN
            0x00010000u | // NTLMSSP_TARGET_TYPE_DOMAIN
            0x00080000u | // NTLMSSP_NEGOTIATE_EXTENDED_SESSIONSECURITY
            0x00800000u | // NTLMSSP_NEGOTIATE_TARGET_INFO
            0x20000000u | // NTLMSSP_NEGOTIATE_128
            0x40000000u | // NTLMSSP_NEGOTIATE_KEY_EXCH
            0x80000000u;  // NTLMSSP_NEGOTIATE_56

        const int headerSize = 56;
        int targetOffset = headerSize;
        int infoOffset = targetOffset + targetBytes.Length;
        byte[] msg = new byte[infoOffset + targetInfo.Length];
        Encoding.ASCII.GetBytes("NTLMSSP\0").CopyTo(msg, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(8), 2u); // Type 2
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(12), (ushort)targetBytes.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(14), (ushort)targetBytes.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(16), (uint)targetOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(20), flags);
        serverChallenge.CopyTo(msg, 24);
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(40), (ushort)targetInfo.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(msg.AsSpan(42), (ushort)targetInfo.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(msg.AsSpan(44), (uint)infoOffset);
        targetBytes.CopyTo(msg, targetOffset);
        targetInfo.CopyTo(msg, infoOffset);
        return msg;
    }

    private sealed record NtlmSessionKeys(byte[] ClientSignKey, byte[] ClientSealKey, byte[] ServerSignKey, byte[] ServerSealKey);

    private static NtlmSessionKeys DeriveNtlmV2SessionKeys(byte[] authMsg, byte[] serverChallenge, string password)
    {
        if (authMsg.Length < 64 || Encoding.ASCII.GetString(authMsg, 0, 8) != "NTLMSSP\0"
            || BinaryPrimitives.ReadUInt32LittleEndian(authMsg.AsSpan(8)) != 3u)
            throw new InvalidDataException("Invalid NTLM AUTHENTICATE_MESSAGE.");

        byte[] ReadField(int offset)
        {
            int len = BinaryPrimitives.ReadUInt16LittleEndian(authMsg.AsSpan(offset));
            int ptr = BinaryPrimitives.ReadInt32LittleEndian(authMsg.AsSpan(offset + 4));
            return len == 0 ? [] : authMsg.AsSpan(ptr, len).ToArray();
        }

        byte[] ntResponse = ReadField(20);
        byte[] domainBytes = ReadField(28);
        byte[] userBytes = ReadField(36);
        byte[] encryptedSessionKey = ReadField(52);
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(authMsg.AsSpan(60));
        bool unicode = (flags & 0x00000001u) != 0;

        string user = (unicode ? Encoding.Unicode : Encoding.ASCII).GetString(userBytes);
        string domain = (unicode ? Encoding.Unicode : Encoding.ASCII).GetString(domainBytes);

        byte[] ntHash = ComputeMd4(Encoding.Unicode.GetBytes(password));
        byte[] responseKeyNt = HMACMD5.HashData(ntHash, Encoding.Unicode.GetBytes(user.ToUpperInvariant() + domain));
        byte[] ntProofStr = ntResponse.AsSpan(0, 16).ToArray();
        byte[] verifyInput = new byte[serverChallenge.Length + (ntResponse.Length - 16)];
        serverChallenge.CopyTo(verifyInput, 0);
        ntResponse.AsSpan(16).CopyTo(verifyInput.AsSpan(serverChallenge.Length));
        byte[] expectedProof = HMACMD5.HashData(responseKeyNt, verifyInput);
        if (!expectedProof.AsSpan().SequenceEqual(ntProofStr))
            throw new InvalidDataException("NTLMv2 NTProofStr mismatch.");

        byte[] sessionBaseKey = HMACMD5.HashData(responseKeyNt, ntProofStr);
        byte[] exportedSessionKey = (flags & 0x40000000u) != 0 && encryptedSessionKey.Length > 0
            ? Rc4Transform(sessionBaseKey, encryptedSessionKey)
            : sessionBaseKey;

        static byte[] DeriveKey(byte[] baseKey, string magic)
        {
            byte[] magicBytes = Encoding.ASCII.GetBytes(magic);
            byte[] combined = new byte[baseKey.Length + magicBytes.Length];
            baseKey.CopyTo(combined, 0);
            magicBytes.CopyTo(combined, baseKey.Length);
            return MD5.HashData(combined);
        }

        return new NtlmSessionKeys(
            DeriveKey(exportedSessionKey, "session key to client-to-server signing key magic constant\0"),
            DeriveKey(exportedSessionKey, "session key to client-to-server sealing key magic constant\0"),
            DeriveKey(exportedSessionKey, "session key to server-to-client signing key magic constant\0"),
            DeriveKey(exportedSessionKey, "session key to server-to-client sealing key magic constant\0"));
    }

    private static byte[] NtlmUnseal(byte[] signKey, byte[] sealKey, uint seqNum, byte[] sealedBlob)
    {
        if (sealedBlob.Length < 16) throw new InvalidDataException("NTLM sealed buffer too short.");
        var rc4 = new Rc4State(sealKey);
        byte[] ciphertext = sealedBlob[16..];
        byte[] plaintext = rc4.Transform(ciphertext);

        byte[] macInput = new byte[4 + plaintext.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(macInput, seqNum);
        plaintext.CopyTo(macInput, 4);
        byte[] expectedChecksum = rc4.Transform(HMACMD5.HashData(signKey, macInput)[..8]);
        if (!sealedBlob.AsSpan(4, 8).SequenceEqual(expectedChecksum))
            throw new InvalidDataException("NTLM sealed signature mismatch.");
        return plaintext;
    }

    private static byte[] NtlmSeal(byte[] signKey, byte[] sealKey, uint seqNum, byte[] plaintext)
    {
        var rc4 = new Rc4State(sealKey);
        byte[] ciphertext = rc4.Transform(plaintext);
        byte[] macInput = new byte[4 + plaintext.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(macInput, seqNum);
        plaintext.CopyTo(macInput, 4);
        byte[] checksum = rc4.Transform(HMACMD5.HashData(signKey, macInput)[..8]);

        byte[] output = new byte[16 + ciphertext.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(0, 4), 1u);
        checksum.CopyTo(output, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(12, 4), seqNum);
        ciphertext.CopyTo(output, 16);
        return output;
    }

    private static byte[] Rc4Transform(byte[] key, byte[] input) => new Rc4State(key).Transform(input);

    private sealed class Rc4State
    {
        private readonly byte[] s = new byte[256];
        private int i, j;

        internal Rc4State(byte[] key)
        {
            for (int k = 0; k < 256; k++) s[k] = (byte)k;
            int jj = 0;
            for (int k = 0; k < 256; k++)
            {
                jj = (jj + s[k] + key[k % key.Length]) & 255;
                (s[k], s[jj]) = (s[jj], s[k]);
            }
        }

        internal byte[] Transform(ReadOnlySpan<byte> data)
        {
            byte[] output = new byte[data.Length];
            for (int k = 0; k < data.Length; k++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
                output[k] = (byte)(data[k] ^ s[(s[i] + s[j]) & 255]);
            }
            return output;
        }
    }

    private static byte[] ComputeMd4(ReadOnlySpan<byte> input)
    {
        int paddedLen = ((input.Length + 8) / 64 + 1) * 64;
        byte[] msg = new byte[paddedLen];
        input.CopyTo(msg);
        msg[input.Length] = 0x80;
        BinaryPrimitives.WriteUInt64LittleEndian(msg.AsSpan(paddedLen - 8, 8), (ulong)input.Length * 8UL);

        uint a = 0x67452301u, b = 0xEFCDAB89u, c = 0x98BADCFEu, d = 0x10325476u;
        uint[] x = new uint[16];
        static uint RotL(uint v, int s) => (v << s) | (v >> (32 - s));

        for (int offset = 0; offset < paddedLen; offset += 64)
        {
            for (int k = 0; k < 16; k++)
                x[k] = BinaryPrimitives.ReadUInt32LittleEndian(msg.AsSpan(offset + k * 4, 4));
            uint aa = a, bb = b, cc = c, dd = d;

            void R1(ref uint r, uint s1, uint s2, uint s3, int k, int sh) => r = RotL(r + ((s1 & s2) | (~s1 & s3)) + x[k], sh);
            void R2(ref uint r, uint s1, uint s2, uint s3, int k, int sh) => r = RotL(r + ((s1 & s2) | (s1 & s3) | (s2 & s3)) + x[k] + 0x5A827999u, sh);
            void R3(ref uint r, uint s1, uint s2, uint s3, int k, int sh) => r = RotL(r + (s1 ^ s2 ^ s3) + x[k] + 0x6ED9EBA1u, sh);

            R1(ref a, b, c, d, 0, 3); R1(ref d, a, b, c, 1, 7); R1(ref c, d, a, b, 2, 11); R1(ref b, c, d, a, 3, 19);
            R1(ref a, b, c, d, 4, 3); R1(ref d, a, b, c, 5, 7); R1(ref c, d, a, b, 6, 11); R1(ref b, c, d, a, 7, 19);
            R1(ref a, b, c, d, 8, 3); R1(ref d, a, b, c, 9, 7); R1(ref c, d, a, b, 10, 11); R1(ref b, c, d, a, 11, 19);
            R1(ref a, b, c, d, 12, 3); R1(ref d, a, b, c, 13, 7); R1(ref c, d, a, b, 14, 11); R1(ref b, c, d, a, 15, 19);

            R2(ref a, b, c, d, 0, 3); R2(ref d, a, b, c, 4, 5); R2(ref c, d, a, b, 8, 9); R2(ref b, c, d, a, 12, 13);
            R2(ref a, b, c, d, 1, 3); R2(ref d, a, b, c, 5, 5); R2(ref c, d, a, b, 9, 9); R2(ref b, c, d, a, 13, 13);
            R2(ref a, b, c, d, 2, 3); R2(ref d, a, b, c, 6, 5); R2(ref c, d, a, b, 10, 9); R2(ref b, c, d, a, 14, 13);
            R2(ref a, b, c, d, 3, 3); R2(ref d, a, b, c, 7, 5); R2(ref c, d, a, b, 11, 9); R2(ref b, c, d, a, 15, 13);

            R3(ref a, b, c, d, 0, 3); R3(ref d, a, b, c, 8, 9); R3(ref c, d, a, b, 4, 11); R3(ref b, c, d, a, 12, 15);
            R3(ref a, b, c, d, 2, 3); R3(ref d, a, b, c, 10, 9); R3(ref c, d, a, b, 6, 11); R3(ref b, c, d, a, 14, 15);
            R3(ref a, b, c, d, 1, 3); R3(ref d, a, b, c, 9, 9); R3(ref c, d, a, b, 5, 11); R3(ref b, c, d, a, 13, 15);
            R3(ref a, b, c, d, 3, 3); R3(ref d, a, b, c, 11, 9); R3(ref c, d, a, b, 7, 11); R3(ref b, c, d, a, 15, 15);

            a += aa; b += bb; c += cc; d += dd;
        }

        byte[] digest = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(0, 4), a);
        BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(4, 4), b);
        BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(8, 4), c);
        BinaryPrimitives.WriteUInt32LittleEndian(digest.AsSpan(12, 4), d);
        return digest;
    }

    private sealed partial class NativeFreeRdp
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate nint NewDelegate();
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate void VoidPtrDelegate(nint ptr);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate int BoolPtrDelegate(nint ptr);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] internal delegate uint LastErrorDelegate(nint context);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate nint KeyForNameDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string name);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int GetBoolDelegate(nint settings, nint key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetBoolDelegate(nint settings, nint key, int value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate uint GetUInt32Delegate(nint settings, nint key);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetUInt32Delegate(nint settings, nint key, uint value);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate int SetStringDelegate(nint settings, nint key, [MarshalAs(UnmanagedType.LPUTF8Str)] string value);

        internal readonly NewDelegate New;
        internal readonly VoidPtrDelegate Free;
        internal readonly BoolPtrDelegate ContextNew;
        internal readonly VoidPtrDelegate ContextFree;
        internal readonly BoolPtrDelegate Connect;
        internal readonly BoolPtrDelegate Disconnect;
        internal readonly LastErrorDelegate GetLastError;
        private readonly KeyForNameDelegate keyForName;
        private readonly GetBoolDelegate getBool;
        private readonly SetBoolDelegate setBool;
        private readonly GetUInt32Delegate getUInt32;
        private readonly SetUInt32Delegate setUInt32;
        private readonly SetStringDelegate setString;

        private NativeFreeRdp(nint module)
        {
            New = Export<NewDelegate>(module, "freerdp_new");
            Free = Export<VoidPtrDelegate>(module, "freerdp_free");
            ContextNew = Export<BoolPtrDelegate>(module, "freerdp_context_new");
            ContextFree = Export<VoidPtrDelegate>(module, "freerdp_context_free");
            Connect = Export<BoolPtrDelegate>(module, "freerdp_connect");
            Disconnect = Export<BoolPtrDelegate>(module, "freerdp_disconnect");
            GetLastError = Export<LastErrorDelegate>(module, "freerdp_get_last_error");
            keyForName = Export<KeyForNameDelegate>(module, "freerdp_settings_get_key_for_name");
            getBool = Export<GetBoolDelegate>(module, "freerdp_settings_get_bool");
            setBool = Export<SetBoolDelegate>(module, "freerdp_settings_set_bool");
            getUInt32 = Export<GetUInt32Delegate>(module, "freerdp_settings_get_uint32");
            setUInt32 = Export<SetUInt32Delegate>(module, "freerdp_settings_set_uint32");
            setString = Export<SetStringDelegate>(module, "freerdp_settings_set_string");
        }

        internal static NativeFreeRdp ResolveLoaded()
        {
            nint module = GetModuleHandleW("libfreerdp3.dll");
            Assert.AreNotEqual(0, module, "libfreerdp3.dll must be loaded after FreeRdpNative.RunSelfTest().");
            return new NativeFreeRdp(module);
        }

        private nint Key(string name)
        {
            nint id = keyForName("FreeRDP_" + name);
            if (id < 0) id = keyForName(name);
            Assert.IsGreaterThanOrEqualTo(0, id, $"Unknown FreeRDP settings key: {name}");
            return id;
        }

        internal bool GetBool(nint settings, string name) => getBool(settings, Key(name)) != 0;
        internal bool SetBool(nint settings, string name, bool value) => setBool(settings, Key(name), value ? 1 : 0) != 0;
        internal uint GetUInt32(nint settings, string name) => getUInt32(settings, Key(name));
        internal bool SetUInt32(nint settings, string name, uint value) => setUInt32(settings, Key(name), value) != 0;
        internal bool SetString(nint settings, string name, string value) => setString(settings, Key(name), value) != 0;

        private static T Export<T>(nint module, string name) where T : Delegate
            => Marshal.GetDelegateForFunctionPointer<T>(NativeLibrary.GetExport(module, name));

        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
        private static partial nint GetModuleHandleW(string moduleName);
    }
}
