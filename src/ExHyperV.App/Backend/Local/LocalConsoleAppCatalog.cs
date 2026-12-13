using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ExHyperV.App.Backend.Local;

internal static partial class LocalConsoleAppCatalog
{
    private static readonly TimeSpan SessionIdleTtl = TimeSpan.FromMinutes(5);
    private static readonly byte[] SessionHmacKey = RandomNumberGenerator.GetBytes(32);

    private static readonly object poolGate = new();
    private static readonly Dictionary<Guid, PooledSession> sessionPool = new();

    private sealed class PooledSession(byte[] fingerprint, HvDirectSession session, Timer idleTimer)
    {
        public byte[] Fingerprint { get; } = fingerprint;
        public HvDirectSession Session { get; } = session;
        public Timer IdleTimer { get; } = idleTimer;
    }

    internal static Task<IReadOnlyList<ConsoleGuestApp>> ReadAsync(
        Guid vmId,
        string account,
        string password,
        CancellationToken token,
        IProgress<IReadOnlyList<ConsoleGuestApp>> names)
    {
        token.ThrowIfCancellationRequested();
        return Task.Run(() => ReadCore(vmId, account, password, token, names), token);
    }

    private static IReadOnlyList<ConsoleGuestApp> ReadCore(
        Guid vmId,
        string account,
        string password,
        CancellationToken token,
        IProgress<IReadOnlyList<ConsoleGuestApp>> names)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;

        SplitAccount(account, out string? domain, out string user);
        byte[] fingerprint = ComputeSessionFingerprint(vmId, account, password);

        HvDirectSession? session = TryCheckoutSession(vmId, fingerprint);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool keepSession = false;
            try
            {
                session ??= HvDirectSession.Connect(vmId, domain, user, password, ct);

                IReadOnlyList<ConsoleGuestApp>? firstBatch = null;
                string? iconsJson = null;
                int lineIndex = 0;

                session.RunScript(GuestCatalogScript, line =>
                {
                    if (ct.IsCancellationRequested) return;
                    lineIndex++;
                    if (lineIndex == 1)
                    {
                        firstBatch = ConsoleGuestApp.Parse(line);
                        if (firstBatch.Count != 0) names.Report(firstBatch);
                    }
                    else if (lineIndex == 2)
                    {
                        iconsJson = line;
                    }
                }, ct);

                ct.ThrowIfCancellationRequested();
                if (firstBatch == null)
                    throw new InvalidDataException("Missing guest app list.");

                IReadOnlyList<ConsoleGuestApp> result = iconsJson == null
                    ? firstBatch
                    : MergeIcons(firstBatch, iconsJson);

                keepSession = true;
                ReturnSession(vmId, fingerprint, session);
                return result;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (UnauthorizedAccessException)
            {
                throw;
            }
            catch (Exception ex) when (attempt == 0 &&
                ex is IOException or SocketException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
            {
                // Reused guest runspace ended or transient HVSocket drop. Reconnect once cleanly.
                session?.Dispose();
                session = null;
            }
            finally
            {
                if (!keepSession) session?.Dispose();
            }
        }

        throw new InvalidOperationException("Could not read the guest application list.");
    }

    internal static void ReleaseSession(Guid vmId)
    {
        PooledSession? removed = null;
        lock (poolGate)
        {
            sessionPool.Remove(vmId, out removed);
        }
        DisposePooled(removed);
    }

    internal static async Task<IReadOnlyList<ConsoleGuestApp>> ReadOutputAsync(TextReader reader,
        IProgress<IReadOnlyList<ConsoleGuestApp>> names, CancellationToken token)
    {
        string? first = await reader.ReadLineAsync(token).ConfigureAwait(false);
        if (first == null) throw new InvalidDataException("Missing guest app list.");
        var apps = ConsoleGuestApp.Parse(first);
        token.ThrowIfCancellationRequested();
        if (apps.Count != 0) names.Report(apps);

        string? icons = await reader.ReadLineAsync(token).ConfigureAwait(false);
        if (icons == null) return apps;
        return MergeIcons(apps, icons);
    }

    internal static IReadOnlyList<ConsoleGuestApp> MergeIcons(IReadOnlyList<ConsoleGuestApp> apps, string iconsJson)
    {
        // A later icon response must never change a launch target.
        var byId = ConsoleGuestApp.Parse(iconsJson).ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        return apps.Select(app => byId.TryGetValue(app.Id, out var match)
            ? app with { Icon = match.Icon, Category = match.Category } : app).ToArray();
    }

    private static void SplitAccount(string account, out string? domain, out string user)
    {
        string trimmed = account.Trim();
        int slash = trimmed.IndexOf('\\');
        if (slash > 0 && slash < trimmed.Length - 1)
        {
            string rawDomain = trimmed[..slash];
            user = trimmed[(slash + 1)..];
            domain = rawDomain == "." || string.Equals(rawDomain, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                ? null
                : rawDomain;
        }
        else
        {
            domain = null;
            user = trimmed;
        }
    }

    private static byte[] ComputeSessionFingerprint(Guid vmId, string account, string password)
    {
        byte[] data = Encoding.UTF8.GetBytes($"{vmId:D}\0{account.Trim().ToUpperInvariant()}\0{password}");
        try
        {
            return HMACSHA256.HashData(SessionHmacKey, data);
        }
        finally
        {
            Array.Clear(data);
        }
    }

    private static HvDirectSession? TryCheckoutSession(Guid vmId, byte[] fingerprint)
    {
        PooledSession? existing = null;
        lock (poolGate)
        {
            sessionPool.Remove(vmId, out existing);
        }
        if (existing == null) return null;
        existing.IdleTimer.Dispose();
        if (CryptographicOperations.FixedTimeEquals(existing.Fingerprint, fingerprint))
            return existing.Session;

        existing.Session.Dispose();
        return null;
    }

    private static void ReturnSession(Guid vmId, byte[] fingerprint, HvDirectSession session)
    {
        PooledSession? replaced = null;
        Timer timer = new(static state => ReleaseSession((Guid)state!), vmId, SessionIdleTtl, Timeout.InfiniteTimeSpan);
        var entry = new PooledSession(fingerprint, session, timer);
        lock (poolGate)
        {
            sessionPool.TryGetValue(vmId, out replaced);
            sessionPool[vmId] = entry;
        }
        DisposePooled(replaced);
    }

    private static void DisposePooled(PooledSession? entry)
    {
        if (entry == null) return;
        try { entry.IdleTimer.Dispose(); } catch { }
        try { entry.Session.Dispose(); } catch { }
    }
}
