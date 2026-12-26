using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Hosting;

internal sealed record LoginRequest(string? Password, string? Token, string? ClientName);
internal sealed record SessionInfo(Guid SessionId, DateTimeOffset ExpiresAt, string ClientName);
internal sealed record LoginReply(Guid SessionId, string Token, DateTimeOffset ExpiresAt, string ClientName);
internal sealed record TicketReply(string Ticket, DateTimeOffset ExpiresAt);
internal sealed class LoginLimitedException : Exception;
internal sealed class InvalidCredentialException : Exception;

internal sealed class Authentication
{
    private readonly object gate = new();
    private readonly PasswordStore store;
    private readonly TimeProvider clock;
    private readonly byte[]? root;
    private PasswordHash? password;
    private readonly Func<PasswordHash, string, bool> verifyPassword;
    private sealed record Session(byte[] Hash, SessionInfo Info);
    private readonly Dictionary<ActiveSocket, SocketAuthorization> active = [];
    private long version = 1;
    private sealed record Ticket(SocketAuthorization Grant, DateTimeOffset ExpiresAt);
    private sealed class Attempts
    {
        internal int Count, InFlight;
        internal DateTimeOffset Until;
    }
    private readonly Dictionary<Guid, Session> sessions = [];
    private readonly Dictionary<string, Ticket> tickets = [];
    private readonly Dictionary<string, Attempts> attempts = [];
    private readonly SemaphoreSlim loginSlots = new(4);

    private Authentication(PasswordStore store, TimeProvider clock, Func<PasswordHash, string, bool>? verifyPassword)
    {
        this.store = store;
        this.clock = clock;
        this.verifyPassword = verifyPassword ?? ((hash, value) => hash.Verify(value));
    }

    internal Authentication(LaunchOptions options, string? rootToken, TimeProvider clock,
        Func<PasswordHash, string, bool>? verifyPassword = null)
        : this(new PasswordStore(options.StateDirectory), clock, verifyPassword)
    {
        bool isAdmin;
        using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
            isAdmin = identity.IsSystem || new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        if (options.Service || isAdmin || !options.StateDirectory.Equals(LaunchOptions.DefaultDirectory, StringComparison.OrdinalIgnoreCase) || Directory.Exists(options.StateDirectory))
            store.EnsureDirectory();
        if (!string.IsNullOrEmpty(rootToken))
        {
            if (!ValidToken(rootToken)) throw new ArgumentException(L.Get("Auth_InvalidTokenFormat"));
            root = Digest(rootToken);
        }
        password = store.Load();
        if (options.Service && !Required)
            throw new ArgumentException(L.Get("Auth_ServiceRequiresCredential"));
        if (!options.LoopbackOnly && !Required)
            throw new ArgumentException(L.Get("Auth_NonLoopbackRequiresCredential"));
    }

    internal string Mode { get { lock (gate) return (root != null, password != null) switch
        { (true, true) => "token+password", (true, false) => "token", (false, true) => "password", _ => "loopback" }; } }
    internal bool Required { get { lock (gate) return root != null || password != null; } }
    internal static bool ValidToken(string? text) => text is { Length: >= 32 and <= 512 }
        && text.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c));
    private static byte[] Digest(string text) => SHA256.HashData(Encoding.UTF8.GetBytes(text));
    private static string Secret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    private static bool Matches(byte[]? expected, byte[] actual) => expected != null && CryptographicOperations.FixedTimeEquals(expected, actual);

    internal bool Authenticate(string? bearer, out Guid? sessionId)
    {
        sessionId = null;
        if (!ValidToken(bearer)) return false;
        var hash = Digest(bearer!);
        if (Matches(root, hash)) return true;
        lock (gate)
        {
            Prune();
            foreach (var session in sessions.Values)
                if (Matches(session.Hash, hash)) { sessionId = session.Info.SessionId; return true; }
            return false;
        }
    }

    private static string NormalizeClientKey(string remote)
    {
        if (!IPAddress.TryParse(remote, out var addr)) return remote;
        if (addr.IsIPv4MappedToIPv6) return addr.MapToIPv4().ToString();
        if (addr.AddressFamily == AddressFamily.InterNetwork) return addr.ToString();
        if (addr.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (IPAddress.IsLoopback(addr)) return "::1";
            Span<byte> bytes = stackalloc byte[16];
            addr.TryWriteBytes(bytes, out _);
            return Convert.ToHexString(bytes[..8]) + "/64";
        }
        return remote;
    }

    internal void CheckLoginLimit(string remote)
    {
        lock (gate)
        {
            if (attempts.TryGetValue(NormalizeClientKey(remote), out var entry))
                CheckBudget(entry, clock.GetUtcNow());
        }
    }

    private static void CheckBudget(Attempts entry, DateTimeOffset now)
    {
        if (entry.Until <= now) entry.Count = 0;
        if (entry.Count + entry.InFlight >= 5) throw new LoginLimitedException();
    }

    private PasswordHash? BeginAttempt(string key)
    {
        lock (gate)
        {
            Prune();
            if (!attempts.TryGetValue(key, out var entry))
            {
                if (attempts.Count >= 1024)
                {
                    var oldest = attempts.Where(pair => pair.Value.InFlight == 0 && pair.Value.Count < 5)
                        .MinBy(pair => pair.Value.Until);
                    if (oldest.Key == null) throw new LoginLimitedException();
                    attempts.Remove(oldest.Key);
                }
                attempts.Add(key, entry = new());
            }
            CheckBudget(entry, clock.GetUtcNow());
            entry.InFlight++;
            return password;
        }
    }

    // The caller holds gate so the credential version and resulting session stay consistent.
    private void FinishAttempt(string key, bool valid)
    {
        var entry = attempts[key];
        entry.InFlight--;
        if (valid)
        {
            entry.Count = 0;
            if (entry.InFlight == 0) attempts.Remove(key);
            return;
        }
        var now = clock.GetUtcNow();
        if (entry.Until <= now) entry.Count = 0;
        entry.Until = now.AddMinutes(1);
        if (++entry.Count >= 5) throw new LoginLimitedException();
        throw new InvalidCredentialException();
    }

    private bool Verify(string key, string? supplied, string? token, out PasswordHash? snapshot)
    {
        snapshot = BeginAttempt(key);
        try
        {
            return supplied != null ? snapshot != null && verifyPassword(snapshot, supplied) : ValidToken(token) && Matches(root, Digest(token!));
        }
        catch
        {
            lock (gate) attempts[key].InFlight--;
            throw;
        }
    }

    internal LoginReply Login(LoginRequest request, string remote)
    {
        if ((request.Password == null) == (request.Token == null) || request.ClientName is { Length: > 128 })
            throw new ArgumentException(L.Get("Auth_LoginInputInvalid"));
        string clientKey = NormalizeClientKey(remote);
        if (!loginSlots.Wait(0)) throw new LoginLimitedException();
        try
        {
            bool valid = Verify(clientKey, request.Password, request.Token, out var snapshot);
            lock (gate)
            {
                var now = clock.GetUtcNow();
                FinishAttempt(clientKey, valid && snapshot == password);
                if (sessions.Count >= 256) throw new InvalidOperationException(L.Get("Auth_MaxSessions"));
                string token = Secret();
                var info = new SessionInfo(Guid.NewGuid(), now.AddHours(24), request.ClientName?.Trim() ?? "");
                sessions.Add(info.SessionId, new(Digest(token), info));
                return new(info.SessionId, token, info.ExpiresAt, info.ClientName);
            }
        }
        finally { loginSlots.Release(); }
    }

    internal SessionInfo[] List() { lock (gate) { Prune(); return sessions.Values.Select(s => s.Info).ToArray(); } }

    internal async Task<bool> RevokeAsync(Guid id)
    {
        ActiveSocket[] sockets;
        lock (gate)
        {
            foreach (string key in tickets.Where(t => t.Value.Grant.SessionId == id).Select(t => t.Key).ToArray()) tickets.Remove(key);
            if (!sessions.Remove(id)) return false;
            sockets = active.Where(pair => pair.Value.SessionId == id).Select(pair => pair.Key).ToArray();
        }
        await Task.WhenAll(sockets.Select(socket => socket.Revoke()));
        return true;
    }

    // Offline setup must work before listener credentials exist, even when replacing a corrupt file.
    internal static Task SetPasswordAsync(string directory, string value) =>
        new Authentication(new PasswordStore(directory), TimeProvider.System, null).SetPasswordAsync(value);

    internal async Task SetPasswordAsync(string value)
    {
        var hash = PasswordHash.Create(value);
        ActiveSocket[] sockets;
        lock (gate) sockets = SavePassword(hash);
        await Task.WhenAll(sockets.Select(socket => socket.Revoke()));
    }

    // The caller holds gate across validation and rotation.
    private ActiveSocket[] SavePassword(PasswordHash hash)
    {
        store.Save(hash);
        password = hash;
        sessions.Clear();
        tickets.Clear();
        version++;
        return active.Keys.ToArray();
    }

    internal async Task ChangePasswordAsync(SocketAuthorization caller, PasswordRequest request, string remote)
    {
        if (caller.Subject == "loopback")
            throw new UnauthorizedAccessException(L.Get("Auth_LoopbackPasswordChangeDenied"));
        string clientKey = NormalizeClientKey(remote);
        if (!await loginSlots.WaitAsync(0)) throw new LoginLimitedException();
        ActiveSocket[] sockets;
        try
        {
            PasswordHash? snapshot = null;
            if (caller.Subject != "root")
            {
                bool verified = Verify(clientKey, request.CurrentPassword, request.Token, out snapshot);
                lock (gate) FinishAttempt(clientKey, verified);
            }
            var hash = PasswordHash.Create(request.Password);
            lock (gate)
            {
                Prune();
                if (version != caller.Version || caller.Subject != "root" &&
                    (caller.SessionId is not Guid id || !sessions.ContainsKey(id) || snapshot != password))
                    throw new UnauthorizedAccessException(L.Get("Http_InvalidCredential"));
                sockets = SavePassword(hash);
            }
        }
        finally { loginSlots.Release(); }
        await Task.WhenAll(sockets.Select(socket => socket.Revoke()));
    }

    internal SocketAuthorization Principal(Guid? sessionId, bool anonymous = false)
    {
        lock (gate)
        {
            Prune();
            if (anonymous && Required) throw new InvalidCredentialException();
            Session? session = null;
            if (sessionId.HasValue && !sessions.TryGetValue(sessionId.Value, out session)) throw new InvalidCredentialException();
            return new(sessionId, sessionId?.ToString("N") ?? (Required ? "root" : "loopback"), null, null, null, ConsoleRights.All, version, null, session?.Info.ExpiresAt);
        }
    }

    internal TicketReply IssueTicket(Guid? sessionId) => IssueGrant(Principal(sessionId));

    internal TicketReply IssueGrant(SocketAuthorization grant)
    {
        lock (gate)
        {
            Prune();
            Validate(grant);
            if (tickets.Count >= 1024) throw new InvalidOperationException(L.Get("Auth_MaxTickets"));
            string ticket = Secret();
            DateTimeOffset expires = clock.GetUtcNow().AddSeconds(30);
            tickets.Add(Convert.ToHexString(Digest(ticket)), new(grant, expires));
            return new(ticket, expires);
        }
    }

    internal SocketAuthorization? ConsumeTicket(string value)
    {
        lock (gate)
        {
            Prune();
            return ValidToken(value) && tickets.Remove(Convert.ToHexString(Digest(value)), out var ticket)
                && (ticket.Grant.SessionId == null || sessions.ContainsKey(ticket.Grant.SessionId.Value)) ? ticket.Grant : null;
        }
    }

    private void Validate(SocketAuthorization grant)
    {
        if (grant.Version != version || grant.SessionId is Guid id && !sessions.ContainsKey(id))
            throw new InvalidCredentialException();
    }

    internal void Register(SocketAuthorization grant, ActiveSocket socket)
    {
        lock (gate) { Prune(); Validate(grant); active.Add(socket, grant); }
    }

    internal ValueTask Deliver(SocketAuthorization grant, CancellationToken token, Func<ValueTask> write)
    {
        lock (gate)
        {
            Prune();
            Validate(grant);
            token.ThrowIfCancellationRequested();
            return write();
        }
    }

    internal void Unregister(ActiveSocket socket)
    {
        socket.Dispose();
        lock (gate) active.Remove(socket);
    }

    internal TimeSpan Remaining(DateTimeOffset expiry) => expiry - clock.GetUtcNow();

    internal ActiveSocket[] Subscribers(Guid sessionId)
    {
        lock (gate) return active.Where(pair => pair.Value.SessionId == sessionId).Select(pair => pair.Key).ToArray();
    }

    private void Prune()
    {
        var now = clock.GetUtcNow();
        foreach (Guid id in sessions.Where(s => s.Value.Info.ExpiresAt <= now).Select(s => s.Key).ToArray()) sessions.Remove(id);
        foreach (string key in tickets.Where(t => t.Value.ExpiresAt <= now).Select(t => t.Key).ToArray()) tickets.Remove(key);
        foreach (string key in attempts.Where(a => a.Value.InFlight == 0 && a.Value.Until <= now).Select(a => a.Key).ToArray()) attempts.Remove(key);
    }
}
