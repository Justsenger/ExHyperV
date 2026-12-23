using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;

namespace ExHyperV.Mcp.Console;

public sealed class ConsoleSessions
{
    public const int MaxSessions = 16;

    private readonly ApiObjects objects;
    internal VmScopeGuard ScopeGuard { get; }
    private readonly Func<ConsoleConnectionOptions, string, IConsoleConnection> connectionFactory;
    private readonly object gate = new();
    private readonly HashSet<Guid> closedSessionIds = [];
    private readonly Queue<Guid> closedSessionOrder = new();

    public ConsoleSessions(ApiObjects objects, VmScopeGuard? scopeGuard = null)
        : this(objects, ConsoleService.CreateConnection, scopeGuard)
    { }

    internal ConsoleSessions(ApiObjects objects, Func<ConsoleConnectionOptions, string, IConsoleConnection> connectionFactory, VmScopeGuard? scopeGuard = null)
    {
        this.objects = objects;
        this.connectionFactory = connectionFactory;
        ScopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
    }

    public Task<ManagedConsoleSession> ConnectAsync(
        ConsoleConnectionOptions options,
        string backendId,
        int waitForFirstFrameMs,
        CancellationToken cancellationToken)
        => ConnectCoreAsync(options, backendId, waitForFirstFrameMs, wakeOnBlank: true, requireConnected: waitForFirstFrameMs > 0, cancellationToken);

    public async Task<ConsoleConnectOutcome> ConnectWithFallbackAsync(
        ConsoleConnectionOptions options,
        string backendId,
        int waitForFirstFrameMs,
        bool wakeOnBlank,
        CancellationToken cancellationToken)
    {
        string requested = string.IsNullOrWhiteSpace(backendId) ? "auto" : backendId.Trim();
        if (!string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var direct = await ConnectCoreAsync(options, requested, waitForFirstFrameMs, wakeOnBlank, requireConnected: waitForFirstFrameMs > 0, cancellationToken);
            return new ConsoleConnectOutcome(direct, requested, FallbackUsed: false, FallbackReason: null);
        }

        // Probe timeout must leave enough headroom for native FreeRDP teardown + OnDisconnected to settle before probeFrameMs expires.
        var probeTimeout = TimeSpan.FromSeconds(Math.Min(options.ConnectTimeout.TotalSeconds, 3));
        var probeOptions = options with { ConnectTimeout = probeTimeout };
        int minProbeWait = (int)probeTimeout.TotalMilliseconds + 1500;
        int probeFrameMs = waitForFirstFrameMs > 0 ? Math.Max(minProbeWait, Math.Min(waitForFirstFrameMs, 6000)) : minProbeWait;

        ManagedConsoleSession? enhanced = null;
        try
        {
            enhanced = await StartSessionAsync(probeOptions, ConsoleService.RdpEnhancedBackendId, probeFrameMs, wakeOnBlank, requireConnected: true, cancellationToken);
            // Smart lockscreen fallback: if Enhanced connected to an RDP credential prompt without completing logon or clipboard,
            // fall back cleanly to RdpBasic so an already-logged-in physical desktop remains immediately controllable.
            var snap = enhanced.Snapshot();
            if (!snap.LoginCompleted && !snap.ClipboardAvailable)
            {
                await enhanced.WaitForLoginOrClipboardAsync(600, cancellationToken);
                snap = enhanced.Snapshot();
                if (!snap.LoginCompleted && !snap.ClipboardAvailable)
                {
                    await enhanced.DisposeAsync();
                    enhanced = null;
                    throw new InvalidOperationException(L.Get("Con_LockScreenFallback"));
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (enhanced is not null)
            {
                try { await enhanced.DisposeAsync(); } catch { }
                enhanced = null;
            }
            var basic = await ConnectCoreAsync(options, ConsoleService.RdpBasicBackendId, waitForFirstFrameMs, wakeOnBlank, requireConnected: waitForFirstFrameMs > 0, cancellationToken);
            return new ConsoleConnectOutcome(basic, "auto", FallbackUsed: true, FallbackReason: ex.Message);
        }
        catch
        {
            if (enhanced is not null)
            {
                try { await enhanced.DisposeAsync(); } catch { }
            }
            throw;
        }

        try
        {
            return new ConsoleConnectOutcome(PublishSession(enhanced), "auto", FallbackUsed: false, FallbackReason: null);
        }
        catch
        {
            try { await enhanced.DisposeAsync(); } catch { }
            throw;
        }
    }

    private async Task EvictDisconnectedSessionsIfFullAsync()
    {
        List<Guid> deadIds = [];
        lock (gate)
        {
            if (objects.CountOf<ManagedConsoleSession>() < MaxSessions) return;
            foreach (var existing in objects.ValuesOf<ManagedConsoleSession>())
            {
                if (existing.IsDisconnected) deadIds.Add(existing.SessionId);
            }
        }
        foreach (Guid id in deadIds)
        {
            try { await objects.ReleaseAsync(id); } catch { }
        }
    }

    private async Task<ManagedConsoleSession> ConnectCoreAsync(
        ConsoleConnectionOptions options,
        string backendId,
        int waitForFirstFrameMs,
        bool wakeOnBlank,
        bool requireConnected,
        CancellationToken cancellationToken)
    {
        var session = await StartSessionAsync(options, backendId, waitForFirstFrameMs, wakeOnBlank, requireConnected, cancellationToken);
        try
        {
            return PublishSession(session);
        }
        catch
        {
            try { await session.DisposeAsync(); } catch { }
            throw;
        }
    }

    private async Task<ManagedConsoleSession> StartSessionAsync(
        ConsoleConnectionOptions options,
        string backendId,
        int waitForFirstFrameMs,
        bool wakeOnBlank,
        bool requireConnected,
        CancellationToken cancellationToken)
    {
        await EvictDisconnectedSessionsIfFullAsync();
        lock (gate)
        {
            objects.RequireCapacity();
            if (objects.CountOf<ManagedConsoleSession>() >= MaxSessions)
                throw new InvalidOperationException(L.Format("Con_MaxSessions", MaxSessions));
        }

        // Start and verify connection BEFORE publishing into ApiObjects so failed starts or cancellations never leak handles.
        var effectiveOptions = options with { HostCursor = true };
        var connection = connectionFactory(effectiveOptions, backendId);
        var session = new ManagedConsoleSession(effectiveOptions.VmId, effectiveOptions, connection);
        try
        {
            session.Connection.Start();
            if (waitForFirstFrameMs > 0)
                await session.WaitForFirstFrameAsync(waitForFirstFrameMs, wakeOnBlank, cancellationToken);

            var snapshot = session.Snapshot();
            if (session.IsDisconnected)
            {
                string detail = string.IsNullOrWhiteSpace(snapshot.LastDisconnectError)
                    ? L.Format("Con_ErrorCodeHex", snapshot.LastDisconnectCode ?? 0)
                    : $"{snapshot.LastDisconnectError} (0x{snapshot.LastDisconnectCode ?? 0:X8})";
                throw new InvalidOperationException(L.Format("Con_DisconnectedWithDetail", detail));
            }
            if (requireConnected && !snapshot.Connected)
                throw new TimeoutException(L.Format("Con_ConnectTimedOut", waitForFirstFrameMs, backendId));

            return session;
        }
        catch
        {
            try { await session.DisposeAsync(); } catch { }
            throw;
        }
    }

    private ManagedConsoleSession PublishSession(ManagedConsoleSession session)
    {
        lock (gate)
        {
            objects.RequireCapacity();
            if (objects.CountOf<ManagedConsoleSession>() >= MaxSessions)
                throw new InvalidOperationException(L.Format("Con_MaxSessions", MaxSessions));
            session.SessionId = objects.Add(session);
        }
        return session;
    }

    public async Task<ManagedConsoleSession> ReconnectAsync(
        Guid sessionId,
        string? backendId,
        int? width,
        int? height,
        uint? desktopScale,
        int? connectTimeoutSeconds,
        int waitForFirstFrameMs,
        CancellationToken cancellationToken,
        bool wakeOnBlank = true)
    {
        using var lease = await UseAsync(sessionId, cancellationToken);
        return await ReconnectAsync((ManagedConsoleSession)lease.Value, backendId, width, height, desktopScale,
            connectTimeoutSeconds, waitForFirstFrameMs, cancellationToken, wakeOnBlank);
    }

    internal async Task<ManagedConsoleSession> ReconnectAsync(
        ManagedConsoleSession session,
        string? backendId,
        int? width,
        int? height,
        uint? desktopScale,
        int? connectTimeoutSeconds,
        int waitForFirstFrameMs,
        CancellationToken cancellationToken,
        bool wakeOnBlank)
    {
        var prev = session.LastOptions;
        var nextOptions = prev with
        {
            Width = width ?? prev.Width,
            Height = height ?? prev.Height,
            DesktopScale = desktopScale ?? prev.DesktopScale,
            ConnectTimeout = connectTimeoutSeconds.HasValue ? TimeSpan.FromSeconds(connectTimeoutSeconds.Value) : prev.ConnectTimeout,
            HostCursor = true
        };
        string requested = string.IsNullOrWhiteSpace(backendId) ? session.BackendId : backendId.Trim();

        if (string.Equals(requested, "auto", StringComparison.OrdinalIgnoreCase))
        {
            var probeTimeout = TimeSpan.FromSeconds(Math.Min(nextOptions.ConnectTimeout.TotalSeconds, 3));
            var probeOptions = nextOptions with { ConnectTimeout = probeTimeout };
            int probeWait = Math.Max((int)probeTimeout.TotalMilliseconds + 1500, Math.Min(waitForFirstFrameMs, 6000));
            try
            {
                await ReconnectSingleAsync(session, probeOptions, ConsoleService.RdpEnhancedBackendId, probeWait, wakeOnBlank, cancellationToken);
                var snap = session.Snapshot();
                if (!snap.LoginCompleted && !snap.ClipboardAvailable)
                {
                    await session.WaitForLoginOrClipboardAsync(600, cancellationToken);
                    snap = session.Snapshot();
                    if (!snap.LoginCompleted && !snap.ClipboardAvailable)
                        throw new InvalidOperationException(L.Get("Con_ReconnectLockScreenFallback"));
                }
                return session;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                await ReconnectSingleAsync(session, nextOptions, ConsoleService.RdpBasicBackendId, waitForFirstFrameMs, wakeOnBlank, cancellationToken);
                return session;
            }
        }

        await ReconnectSingleAsync(session, nextOptions, requested, waitForFirstFrameMs, wakeOnBlank, cancellationToken);
        return session;
    }

    private async Task ReconnectSingleAsync(
        ManagedConsoleSession session,
        ConsoleConnectionOptions nextOptions,
        string nextBackend,
        int waitForFirstFrameMs,
        bool wakeOnBlank,
        CancellationToken cancellationToken)
    {
        await session.ReconnectAsync(
            nextOptions,
            () => connectionFactory(nextOptions, nextBackend),
            waitForFirstFrameMs,
            wakeOnBlank,
            cancellationToken);

        var snapshot = session.Snapshot();
        if (session.IsDisconnected)
        {
            string detail = string.IsNullOrWhiteSpace(snapshot.LastDisconnectError)
                ? L.Format("Con_ErrorCodeHex", snapshot.LastDisconnectCode ?? 0)
                : $"{snapshot.LastDisconnectError} (0x{snapshot.LastDisconnectCode ?? 0:X8})";
            throw new InvalidOperationException(L.Format("Con_ReconnectFailed", detail));
        }
        if (waitForFirstFrameMs > 0 && !snapshot.Connected)
            throw new TimeoutException(L.Format("Con_ReconnectTimedOut", waitForFirstFrameMs, nextBackend));
    }

    public ManagedConsoleSession Get(Guid sessionId)
    {
        try
        {
            return objects.Get(sessionId) as ManagedConsoleSession
                ?? throw new ArgumentException(L.Get("Con_InvalidSessionId"));
        }
        catch (ArgumentException) when (WasClosed(sessionId))
        {
            throw new ArgumentException(L.Format("Con_SessionAlreadyClosed", sessionId));
        }
    }

    public ApiObjects.Lease Use(Guid sessionId)
    {
        ApiObjects.Lease lease;
        try
        {
            lease = objects.Use(sessionId);
        }
        catch (ArgumentException) when (WasClosed(sessionId))
        {
            throw new ArgumentException(L.Format("Con_SessionAlreadyClosed", sessionId));
        }
        if (lease.Value is not ManagedConsoleSession)
        {
            lease.Dispose();
            throw new ArgumentException(L.Get("Con_InvalidSessionId"));
        }
        return lease;
    }

    public ConsoleSessionSnapshot[] List() =>
        objects.ValuesOf<ManagedConsoleSession>().Select(session => session.Snapshot()).OrderBy(item => item.CreatedAt).ToArray();

    internal async Task<ApiObjects.Lease> UseAsync(Guid sessionId, CancellationToken cancellationToken, VmScopeGuard? scopeGuard = null)
    {
        var lease = Use(sessionId);
        try
        {
            await (scopeGuard ?? ScopeGuard).DemandWriteAsync(((ManagedConsoleSession)lease.Value).VmId, cancellationToken);
            return lease;
        }
        catch
        {
            lease.Dispose();
            throw;
        }
    }

    public async Task<bool> DisconnectAsync(Guid sessionId, CancellationToken cancellationToken = default, VmScopeGuard? scopeGuard = null)
    {
        var session = Get(sessionId);
        await (scopeGuard ?? ScopeGuard).DemandWriteAsync(session.VmId, cancellationToken);
        await ReleaseSessionAsync(session);
        return true;
    }

    internal async Task ReleaseSessionAsync(ManagedConsoleSession session)
    {
        await objects.ReleaseAsync(session.SessionId);
        MarkClosed(session.SessionId);
    }

    private bool WasClosed(Guid sessionId)
    {
        lock (gate) return closedSessionIds.Contains(sessionId);
    }

    private void MarkClosed(Guid sessionId)
    {
        lock (gate)
        {
            if (!closedSessionIds.Add(sessionId)) return;
            closedSessionOrder.Enqueue(sessionId);
            while (closedSessionOrder.Count > 1024)
                closedSessionIds.Remove(closedSessionOrder.Dequeue());
        }
    }
}
