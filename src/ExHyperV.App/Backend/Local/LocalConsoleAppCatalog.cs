using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace ExHyperV.App.Backend.Local;

internal static partial class LocalConsoleAppCatalog
{
    private static readonly TimeSpan SessionIdleTtl = TimeSpan.FromMinutes(5);
    private static readonly long CacheTtlMs = (long)TimeSpan.FromMinutes(5).TotalMilliseconds;
    private static readonly long PrewarmTransientBackoffMs = 15_000;
    private static readonly byte[] SessionHmacKey = RandomNumberGenerator.GetBytes(32);

    private static readonly object poolGate = new();
    private static readonly Dictionary<Guid, PooledSession> sessionPool = new();
    private static readonly Dictionary<Guid, CachedCatalog> catalogCache = new();
    private static readonly Dictionary<Guid, InFlightRead> inFlightReads = new();
    private static readonly Dictionary<Guid, (byte[] Fingerprint, long RetryAfterTick)> prewarmBackoff = new();
    private static readonly HashSet<Guid> configuredVms = [];
    internal static event Action<Guid>? CatalogUpdated;
    internal static event Action<Guid, Exception?>? PrewarmFailed;

    private sealed class PooledSession(byte[] fingerprint, HvDirectSession session, Timer idleTimer)
    {
        public byte[] Fingerprint { get; } = fingerprint;
        public HvDirectSession Session { get; } = session;
        public Timer IdleTimer { get; } = idleTimer;
    }

    private sealed class CachedCatalog(byte[] fingerprint, IReadOnlyList<ConsoleGuestApp> apps, long capturedTick)
    {
        public byte[] Fingerprint { get; } = fingerprint;
        public IReadOnlyList<ConsoleGuestApp> Apps { get; } = apps;
        public long CapturedTick { get; } = capturedTick;
    }

    private sealed class InFlightRead(byte[] fingerprint, Task<IReadOnlyList<ConsoleGuestApp>> task)
    {
        public byte[] Fingerprint { get; } = fingerprint;
        public Task<IReadOnlyList<ConsoleGuestApp>> Task { get; } = task;
        private readonly object listenerGate = new();
        private IReadOnlyList<ConsoleGuestApp>? firstBatch;
        private List<IProgress<IReadOnlyList<ConsoleGuestApp>>>? listeners;

        public void SubscribeNames(IProgress<IReadOnlyList<ConsoleGuestApp>>? progress)
        {
            if (progress == null) return;
            IReadOnlyList<ConsoleGuestApp>? snapshot;
            lock (listenerGate)
            {
                snapshot = firstBatch;
                if (snapshot == null)
                {
                    listeners ??= [];
                    listeners.Add(progress);
                }
            }
            if (snapshot is { Count: > 0 }) progress.Report(snapshot);
        }

        public void PublishNames(IReadOnlyList<ConsoleGuestApp> batch)
        {
            if (batch.Count == 0) return;
            List<IProgress<IReadOnlyList<ConsoleGuestApp>>>? targets;
            lock (listenerGate)
            {
                if (firstBatch != null) return;
                firstBatch = batch;
                targets = listeners;
                listeners = null;
            }
            if (targets == null) return;
            foreach (var target in targets)
            {
                try { target.Report(batch); } catch { }
            }
        }
    }

    internal static bool IsGuestConfigured(Guid vmId)
    {
        lock (poolGate) return configuredVms.Contains(vmId);
    }

    internal static bool TryGetAnyCachedForVm(Guid vmId, out IReadOnlyList<ConsoleGuestApp> apps)
    {
        lock (poolGate)
        {
            if (catalogCache.TryGetValue(vmId, out var entry) && entry.Apps.Count > 0)
            {
                apps = entry.Apps;
                return true;
            }
        }
        apps = [];
        return false;
    }

    internal static bool TryGetCached(Guid vmId, string account, string password, out IReadOnlyList<ConsoleGuestApp> apps)
    {
        byte[] fingerprint = ComputeSessionFingerprint(vmId, account, password);
        long now = Environment.TickCount64;
        lock (poolGate)
        {
            if (catalogCache.TryGetValue(vmId, out var entry) &&
                now - entry.CapturedTick <= CacheTtlMs &&
                CryptographicOperations.FixedTimeEquals(entry.Fingerprint, fingerprint))
            {
                apps = entry.Apps;
                return true;
            }
        }
        apps = [];
        return false;
    }

    internal static void Prewarm(Guid vmId, string account, string password)
    {
        if (string.IsNullOrWhiteSpace(account) || string.IsNullOrEmpty(password)) return;
        byte[] fingerprint = ComputeSessionFingerprint(vmId, account, password);
        long now = Environment.TickCount64;
        lock (poolGate)
        {
            if (catalogCache.TryGetValue(vmId, out var cached) &&
                now - cached.CapturedTick <= CacheTtlMs &&
                CryptographicOperations.FixedTimeEquals(cached.Fingerprint, fingerprint))
                return;
            if (inFlightReads.TryGetValue(vmId, out var active) &&
                !active.Task.IsCompleted &&
                CryptographicOperations.FixedTimeEquals(active.Fingerprint, fingerprint))
                return;
            if (prewarmBackoff.TryGetValue(vmId, out var backoff) &&
                now < backoff.RetryAfterTick &&
                CryptographicOperations.FixedTimeEquals(backoff.Fingerprint, fingerprint))
                return;
        }
        _ = StartOrJoinReadAsync(vmId, account, password, fingerprint, names: null, joinInFlight: true, CancellationToken.None)
            .ContinueWith(task =>
            {
                if (!task.IsFaulted) return;
                Exception? error = task.Exception?.GetBaseException();
                long retryAfter = error is UnauthorizedAccessException
                    ? long.MaxValue
                    : Environment.TickCount64 + PrewarmTransientBackoffMs;
                lock (poolGate) prewarmBackoff[vmId] = (fingerprint, retryAfter);
                try { PrewarmFailed?.Invoke(vmId, error); } catch { }
            }, TaskScheduler.Default);
    }

    internal static Task<IReadOnlyList<ConsoleGuestApp>> ReadAsync(
        Guid vmId,
        string account,
        string password,
        CancellationToken token,
        IProgress<IReadOnlyList<ConsoleGuestApp>>? names = null)
    {
        token.ThrowIfCancellationRequested();
        byte[] fingerprint = ComputeSessionFingerprint(vmId, account, password);
        return StartOrJoinReadAsync(vmId, account, password, fingerprint, names, joinInFlight: true, token);
    }

    private static Task<IReadOnlyList<ConsoleGuestApp>> StartOrJoinReadAsync(
        Guid vmId,
        string account,
        string password,
        byte[] fingerprint,
        IProgress<IReadOnlyList<ConsoleGuestApp>>? names,
        bool joinInFlight,
        CancellationToken token)
    {
        InFlightRead? entry = null;
        lock (poolGate)
        {
            if (joinInFlight &&
                inFlightReads.TryGetValue(vmId, out var existing) &&
                !existing.Task.IsCompleted &&
                CryptographicOperations.FixedTimeEquals(existing.Fingerprint, fingerprint))
            {
                entry = existing;
            }
            else
            {
                InFlightRead? created = null;
                var sharedTask = Task.Run(() =>
                {
                    try
                    {
                        return ReadCore(vmId, account, password, fingerprint, batch => created?.PublishNames(batch));
                    }
                    finally
                    {
                        lock (poolGate)
                        {
                            if (inFlightReads.TryGetValue(vmId, out var current) && ReferenceEquals(current, created))
                                inFlightReads.Remove(vmId);
                        }
                    }
                });
                created = new InFlightRead(fingerprint, sharedTask);
                inFlightReads[vmId] = created;
                entry = created;
            }
        }
        entry.SubscribeNames(names);
        return token.CanBeCanceled ? entry.Task.WaitAsync(token) : entry.Task;
    }

    private static IReadOnlyList<ConsoleGuestApp> ReadCore(
        Guid vmId,
        string account,
        string password,
        byte[] fingerprint,
        Action<IReadOnlyList<ConsoleGuestApp>>? onNames)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;

        SplitAccount(account, out string? domain, out string user);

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
                        lock (poolGate) configuredVms.Add(vmId);
                        firstBatch = ConsoleGuestApp.Parse(line);
                        if (firstBatch.Count != 0) onNames?.Invoke(firstBatch);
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
                lock (poolGate)
                {
                    catalogCache[vmId] = new CachedCatalog(fingerprint, result, Environment.TickCount64);
                    prewarmBackoff.Remove(vmId);
                }
                try { CatalogUpdated?.Invoke(vmId); } catch { }
                return result;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Reading the guest application list timed out.");
            }
            catch (UnauthorizedAccessException)
            {
                lock (poolGate) catalogCache.Remove(vmId);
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

    internal static Task<int> ClearConflictingDesktopSessionsAsync(
        Guid vmId,
        string account,
        string password,
        CancellationToken token)
    {
        if (vmId == Guid.Empty || string.IsNullOrWhiteSpace(account) || string.IsNullOrEmpty(password))
            return Task.FromResult(0);
        return Task.Run(() => ClearConflictingDesktopSessionsCore(vmId, account, password, token), token);
    }

    private static int ClearConflictingDesktopSessionsCore(
        Guid vmId,
        string account,
        string password,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var ct = timeout.Token;

        byte[] fingerprint = ComputeSessionFingerprint(vmId, account, password);
        SplitAccount(account, out string? domain, out string user);
        HvDirectSession? session = TryCheckoutSession(vmId, fingerprint);

        for (int attempt = 0; attempt < 2; attempt++)
        {
            bool keepSession = false;
            try
            {
                session ??= HvDirectSession.Connect(vmId, domain, user, password, ct);
                int cleared = 0;
                session.RunScript(GuestClearConflictingSessionsScript, line =>
                {
                    if (line.StartsWith("CLEARED:", StringComparison.Ordinal) &&
                        int.TryParse(line.AsSpan(8), out int n))
                        cleared = n;
                }, ct);
                keepSession = true;
                ReturnSession(vmId, fingerprint, session);
                return cleared;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException("Clearing conflicting guest desktop sessions timed out.");
            }
            catch (UnauthorizedAccessException)
            {
                return 0;
            }
            catch (Exception ex) when (attempt == 0 &&
                ex is IOException or SocketException or EndOfStreamException or ObjectDisposedException or InvalidOperationException)
            {
                session?.Dispose();
                session = null;
            }
            finally
            {
                if (!keepSession) session?.Dispose();
            }
        }
        return 0;
    }

    internal static void ReleaseSession(Guid vmId)
    {
        PooledSession? removed = null;
        lock (poolGate)
        {
            sessionPool.Remove(vmId, out removed);
            catalogCache.Remove(vmId);
            prewarmBackoff.Remove(vmId);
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
