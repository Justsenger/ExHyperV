using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ExHyperV.App.Backend.Local;

internal sealed class HyperVSocketEndPoint(Guid vmId, Guid serviceId) : EndPoint
{
    internal const AddressFamily AfHyperV = (AddressFamily)34;
    internal const ProtocolType HvProtocolRaw = (ProtocolType)1;

    public override AddressFamily AddressFamily => AfHyperV;
    public Guid VmId { get; } = vmId;
    public Guid ServiceId { get; } = serviceId;

    public override SocketAddress Serialize()
    {
        // SOCKADDR_HV: 2-byte Family + 2-byte Reserved + 16-byte VmId + 16-byte ServiceId = 36 bytes.
        var address = new SocketAddress(AfHyperV, 36);
        address[2] = 0;
        address[3] = 0;
        byte[] vmBytes = VmId.ToByteArray();
        byte[] serviceBytes = ServiceId.ToByteArray();
        for (int i = 0; i < 16; i++) address[4 + i] = vmBytes[i];
        for (int i = 0; i < 16; i++) address[20 + i] = serviceBytes[i];
        return address;
    }

    public override EndPoint Create(SocketAddress socketAddress)
    {
        byte[] vmBytes = new byte[16];
        byte[] serviceBytes = new byte[16];
        for (int i = 0; i < 16; i++) vmBytes[i] = socketAddress[4 + i];
        for (int i = 0; i < 16; i++) serviceBytes[i] = socketAddress[20 + i];
        return new HyperVSocketEndPoint(new Guid(vmBytes), new Guid(serviceBytes));
    }
}

/// <summary>
/// Pure-C# Hyper-V Socket (AF_HYPERV) client for the built-in Windows guest vmicvmsession service.
/// Speaks the Hyper-V Socket broker handshake and Out-of-Process [MS-PSRP] framing with
/// zero host child processes and zero guest agents.
/// </summary>
internal sealed partial class HvDirectSession : IDisposable
{
    private static readonly Guid BrokerServiceId = new("999e53d4-3d5c-4c3e-8779-bed06ec056e1");
    private static readonly Guid DataServiceId = new("a5201c21-2770-4c11-a68e-f182edb29220");
    // Serialize Broker -> DataSocket -> TokenExchange per VM so concurrent callers never
    // steal each other's one-shot session token on the shared DataServiceId listener.
    private static readonly ConcurrentDictionary<Guid, SemaphoreSlim> HandshakeLocks = new();

    private const int DefaultConnectTimeoutMs = 12_000;
    private const int DefaultCommandTimeoutMs = 30_000;

    private readonly Socket socket;
    private readonly NetworkStream stream;
    private readonly StreamReader reader;
    private readonly StreamWriter writer;
    private readonly Guid runspacePoolId = Guid.NewGuid();
    private readonly Dictionary<long, MemoryStream> reassembly = new();
    private long nextObjectId = 1;
    private int disposed;

    private HvDirectSession(Socket socket)
    {
        this.socket = socket;
        stream = new NetworkStream(socket, ownsSocket: true);
        reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 65536);
        writer = new StreamWriter(stream, new UTF8Encoding(false), bufferSize: 65536) { AutoFlush = true, NewLine = "\r\n" };
    }

    internal static HvDirectSession Connect(
        Guid vmId,
        string? domain,
        string username,
        string password,
        CancellationToken token,
        int timeoutMs = DefaultConnectTimeoutMs)
    {
        token.ThrowIfCancellationRequested();

        Socket dataSocket;
        var handshakeLock = HandshakeLocks.GetOrAdd(vmId, static _ => new SemaphoreSlim(1, 1));
        handshakeLock.Wait(token);
        try
        {
            // Step 1: Authenticate against the guest vmicvmsession broker (999e53d4-...).
            string? authToken;
            bool legacyMode = false;
            using (var broker = CreateSocket(timeoutMs))
            using (var cancelReg = token.Register(static s => ((Socket)s!).Dispose(), broker))
            {
                try
                {
                    broker.Connect(new HyperVSocketEndPoint(vmId, BrokerServiceId));
                    var (ok, tok) = ExchangeCredentials(broker, domain, username, password, backwardsCompatible: false);
                    if (!ok)
                    {
                        legacyMode = true;
                        using var legacyBroker = CreateSocket(timeoutMs);
                        using var legacyCancel = token.Register(static s => ((Socket)s!).Dispose(), legacyBroker);
                        legacyBroker.Connect(new HyperVSocketEndPoint(vmId, BrokerServiceId));
                        var (ok2, tok2) = ExchangeCredentials(legacyBroker, domain, username, password, backwardsCompatible: true);
                        if (!ok2) throw new InvalidOperationException("VM session broker credential exchange failed.");
                        authToken = tok2;
                    }
                    else
                    {
                        authToken = tok;
                    }
                }
                catch (Exception) when (token.IsCancellationRequested)
                {
                    throw new OperationCanceledException(token);
                }
            }

            token.ThrowIfCancellationRequested();

            // Step 2: Connect to the spawned guest session data channel (a5201c21-...) and claim our token.
            dataSocket = ConnectDataSocket(vmId, timeoutMs, token);
            try
            {
                using var cancelReg = token.Register(static s => ((Socket)s!).Dispose(), dataSocket);
                if (!legacyMode)
                {
                    if (string.IsNullOrEmpty(authToken))
                        throw new InvalidOperationException("Missing VM session authentication token.");
                    PerformTokenExchange(dataSocket, authToken);
                }
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                dataSocket.Dispose();
                throw new OperationCanceledException(token);
            }
            catch
            {
                dataSocket.Dispose();
                throw;
            }
        }
        finally
        {
            handshakeLock.Release();
        }

        HvDirectSession? session = null;
        try
        {
            using var cancelReg = token.Register(static s => ((Socket)s!).Dispose(), dataSocket);
            session = new HvDirectSession(dataSocket);
            session.OpenRunspacePool();
            return session;
        }
        catch (Exception) when (token.IsCancellationRequested)
        {
            session?.Dispose();
            if (session == null) dataSocket.Dispose();
            throw new OperationCanceledException(token);
        }
        catch
        {
            session?.Dispose();
            if (session == null) dataSocket.Dispose();
            throw;
        }
    }

    private static Socket CreateSocket(int timeoutMs) =>
        new(HyperVSocketEndPoint.AfHyperV, SocketType.Stream, HyperVSocketEndPoint.HvProtocolRaw)
        {
            ReceiveTimeout = timeoutMs,
            SendTimeout = timeoutMs
        };

    private static Socket ConnectDataSocket(Guid vmId, int timeoutMs, CancellationToken token)
    {
        long deadline = Environment.TickCount64 + timeoutMs;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var candidate = CreateSocket(timeoutMs);
            using var cancelReg = token.Register(static s => ((Socket)s!).Dispose(), candidate);
            try
            {
                candidate.Connect(new HyperVSocketEndPoint(vmId, DataServiceId));
                return candidate;
            }
            catch (Exception) when (token.IsCancellationRequested)
            {
                candidate.Dispose();
                throw new OperationCanceledException(token);
            }
            catch (SocketException) when (Environment.TickCount64 < deadline)
            {
                candidate.Dispose();
                if (token.WaitHandle.WaitOne(25))
                    throw new OperationCanceledException(token);
            }
            catch
            {
                candidate.Dispose();
                throw;
            }
        }
    }

    private static (bool Success, string? Token) ExchangeCredentials(
        Socket sock,
        string? domain,
        string username,
        string password,
        bool backwardsCompatible)
    {
        if (!backwardsCompatible)
        {
            sock.Send("VERSION"u8);
            string? verResp = ReceiveAscii(sock, 32);
            if (verResp == null || !verResp.StartsWith("VERSION_", StringComparison.Ordinal))
            {
                // Close v1 broker state cleanly before reconnecting in backwards-compatible mode.
                SendUtf16(sock, "?<PSDirectVMLegacy>");
                ReceiveAscii(sock, 8);
                sock.Send("EMPTYPW"u8);
                ReceiveAscii(sock, 8);
                sock.Send("FAIL"u8);
                return (false, null);
            }
            sock.Send("VERSION_2"u8);
            ExpectAscii(sock, "PASS", "broker VERSION_2");
        }

        string effectiveDomain = string.IsNullOrWhiteSpace(domain) ? "localhost" : domain;
        SendUtf16(sock, effectiveDomain);
        ExpectAscii(sock, "PASS", "domain");

        SendUtf16(sock, username);
        ExpectAscii(sock, "PASS", "username");

        string? authResp;
        if (string.IsNullOrEmpty(password))
        {
            sock.Send("EMPTYPW"u8);
            authResp = ReceiveAscii(sock, 8);
        }
        else
        {
            sock.Send("NONEMPTYPW"u8);
            ExpectAscii(sock, "PASS", "NONEMPTYPW");
            byte[] pwBytes = Encoding.Unicode.GetBytes(password);
            try { sock.Send(pwBytes); }
            finally { Array.Clear(pwBytes); }
            authResp = ReceiveAscii(sock, 8);
        }

        if (authResp == "FAIL")
        {
            sock.Send("FAIL"u8);
            throw new UnauthorizedAccessException("Guest rejected credentials via VM Session Service.");
        }
        if (authResp == "CONF")
            sock.Send("EMPTYCF"u8);
        else if (authResp == "PASS")
            sock.Send("PASS"u8);
        else
            throw new InvalidOperationException($"Unexpected VM broker auth response: {authResp}");

        if (!backwardsCompatible)
        {
            string? tokenLine = ReceiveAscii(sock, 1024);
            if (tokenLine == null || !tokenLine.StartsWith("TOKEN ", StringComparison.Ordinal))
                throw new InvalidOperationException("VM broker did not return an authentication token.");
            string authToken = tokenLine.Substring(6).Trim();
            if (authToken.Length == 0)
                throw new InvalidOperationException("VM broker returned an empty authentication token.");
            sock.Send("PASS"u8);
            return (true, authToken);
        }

        return (true, null);
    }

    private static void PerformTokenExchange(Socket sock, string authToken)
    {
        sock.Send("VERSION"u8);
        string? verResp = ReceiveAscii(sock, 32);
        if (verResp == null || !verResp.StartsWith("VERSION_", StringComparison.Ordinal))
            throw new InvalidOperationException("VM data channel rejected transport version probe.");

        sock.Send("VERSION_2"u8);
        ExpectAscii(sock, "PASS", "data VERSION_2");

        sock.Send(Encoding.UTF8.GetBytes("TOKEN " + authToken));
        string? tokAck = ReceiveAscii(sock, 256);
        if (tokAck != "PASS")
            throw new IOException($"VM data channel rejected session token ({tokAck ?? "eof"}).");
    }

    private static void SendUtf16(Socket sock, string text) => sock.Send(Encoding.Unicode.GetBytes(text));

    private static string? ReceiveAscii(Socket sock, int maxBytes)
    {
        byte[] buf = new byte[maxBytes];
        int received = sock.Receive(buf);
        return received <= 0 ? null : Encoding.ASCII.GetString(buf, 0, received).TrimEnd('\0');
    }

    private static void ExpectAscii(Socket sock, string expected, string stage)
    {
        string? actual = ReceiveAscii(sock, 32);
        if (actual != expected)
            throw new InvalidOperationException($"HVSocket handshake failed at {stage}.");
    }

    private void AbortImmediate()
    {
        try { socket.Dispose(); } catch { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        foreach (var ms in reassembly.Values) ms.Dispose();
        reassembly.Clear();
        try { writer.WriteLine($"<Close PSGuid='{Guid.Empty}' />"); } catch { }
        try { writer.Dispose(); } catch { }
        try { reader.Dispose(); } catch { }
        try { stream.Dispose(); } catch { }
        try { socket.Dispose(); } catch { }
    }
}
