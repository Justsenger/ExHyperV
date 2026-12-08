using System.ComponentModel;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
public sealed class ConsoleSessionTools
{
    private readonly ConsoleSessions sessions;
    private readonly IConsoleOcrEngine ocrEngine;
    private readonly SerialConsoleSessions? serialSessions;
    private readonly TempIsoDeliveries? isoDeliveries;
    private readonly Action requireAdministrator;
    private readonly Func<Guid, string?, Task<(string CheckpointId, string Name)>> createCheckpoint;
    private readonly Func<Guid, string, Task<string>> applyCheckpoint;
    private readonly Func<Guid, string, Task> deleteCheckpoint;
    private readonly Func<Guid, CancellationToken, Task<VmState?>>? queryVmState;
    private readonly VmScopeGuard scopeGuard;
    private readonly bool isLite;
    private readonly bool textOnlyVision;

    public ConsoleSessionTools(
        ConsoleSessions sessions,
        IConsoleOcrEngine ocrEngine,
        VmCheckpointCoordinator checkpoints,
        SerialConsoleSessions serialSessions,
        TempIsoDeliveries isoDeliveries,
        McpLaunchOptions launch,
        VmScopeGuard scopeGuard,
        VmQueryService? vmQuery = null)
        : this(
            sessions,
            ocrEngine,
            ToolReply.RequireAdministrator,
            checkpoints.CreateRequiredAsync,
            checkpoints.ApplyRequiredAsync,
            checkpoints.DeleteOrphanAsync,
            serialSessions,
            isoDeliveries,
            launch,
            vmQuery is null ? null : (vmId, ct) => QueryVmStateCoreAsync(vmQuery, vmId, ct),
            scopeGuard)
    { }

    internal ConsoleSessionTools(
        ConsoleSessions sessions,
        IConsoleOcrEngine ocrEngine,
        Action requireAdministrator,
        Func<Guid, string?, Task<(string CheckpointId, string Name)>>? createCheckpoint = null,
        Func<Guid, string, Task<string>>? applyCheckpoint = null,
        Func<Guid, string, Task>? deleteCheckpoint = null,
        SerialConsoleSessions? serialSessions = null,
        TempIsoDeliveries? isoDeliveries = null,
        McpLaunchOptions? launch = null,
        Func<Guid, CancellationToken, Task<VmState?>>? queryVmState = null,
        VmScopeGuard? scopeGuard = null)
    {
        var defaultCoordinator = createCheckpoint is null || applyCheckpoint is null || deleteCheckpoint is null
            ? new VmCheckpointCoordinator()
            : null;
        this.sessions = sessions;
        this.ocrEngine = ocrEngine;
        this.requireAdministrator = requireAdministrator;
        this.createCheckpoint = createCheckpoint ?? defaultCoordinator!.CreateRequiredAsync;
        this.applyCheckpoint = applyCheckpoint ?? defaultCoordinator!.ApplyRequiredAsync;
        this.deleteCheckpoint = deleteCheckpoint ?? defaultCoordinator!.DeleteOrphanAsync;
        this.serialSessions = serialSessions;
        this.isoDeliveries = isoDeliveries;
        this.queryVmState = queryVmState;
        this.scopeGuard = scopeGuard ?? sessions.ScopeGuard;
        this.isLite = launch?.IsLite == true;
        this.textOnlyVision = launch?.TextOnlyVision == true;
    }

    [McpServerTool(Name = "console_connect", Title = "Connect VM Console", Destructive = false, OpenWorld = false)]
    [Description("Open a VM console session, wait for connection and first non-blank frame (optionally nudging pointer to wake blank screens and enabling remote cursor shape tracking). Defaults to backend=auto (tries RdpEnhanced first, falls back to RdpBasic on handshake timeout or credential lock screen), and can create a baseline checkpoint via checkpointName for console_rollback.")]
    public Task<CallToolResult> Connect(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Console backend: auto (default, prefers RdpEnhanced with automatic fallback), RdpBasic, or RdpEnhanced.")] string backend = "auto",
        [Description("Initial desktop width in pixels for RdpEnhanced (200 to 8192), default 1280.")] int width = 1280,
        [Description("Initial desktop height in pixels for RdpEnhanced (200 to 8192), default 800.")] int height = 800,
        [Description("Initial DPI scale percentage for RdpEnhanced (100 to 500), default 100.")] uint desktopScale = 100,
        [Description("Transport connection timeout in seconds (1 to 120), default 5.")] int connectTimeoutSeconds = 5,
        [Description("Maximum wait time for first video frame in milliseconds (0 to 30000), default 5000.")] int waitForFirstFrameMs = 5000,
        [Description("Whether to attach the initial screenshot on connect, default true.")] bool includeScreenshot = true,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a faint 0 to 1000 coordinate ruler grid on the screenshot, default false.")] bool showGrid = false,
        [Description("Send a 1-pixel pointer nudge to wake blank screens if the first frame is blank, default true.")] bool wakeOnBlank = true,
        [Description("Overlay numbered Set-of-Mark boxes and return mark coordinates, default false.")] bool showMarks = false,
        [Description("Optional BCP-47 OCR language tag used with showMarks.")] string? ocrLanguage = null,
        [Description("Also detect and number unlabeled icons, buttons, and switches when showMarks is true, default true.")] bool includeIcons = true,
        [Description("Optional baseline checkpoint name created before connecting (for console_rollback), omit to skip.")] string? checkpointName = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (vmId == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
        if (connectTimeoutSeconds is < 1 or > 120) throw new ArgumentException(L.Get("Con_ConnectTimeoutRange"));
        if (waitForFirstFrameMs is < 0 or > 30000) throw new ArgumentException(L.Get("Con_WaitFirstFrameRange"));
        ConsoleGeometry.ValidateImageOptions(imageFormat, imageQuality, maxImageWidth);

        if (queryVmState is not null)
        {
            VmState? vmState = await queryVmState(vmId, cancellationToken);
            if (vmState is VmState.PoweredOff or VmState.Saved or VmState.Suspended or VmState.FastSaved or VmState.Hibernated)
                throw new InvalidOperationException(L.Format("Con_ConnectVmNotRunning", FormatVmState(vmState.Value)));
        }

        string? boundCpId = null;
        string? boundCpName = null;
        bool createdCheckpoint = false;
        if (!string.IsNullOrWhiteSpace(checkpointName))
        {
            (boundCpId, boundCpName) = await createCheckpoint(vmId, checkpointName.Trim());
            createdCheckpoint = !string.IsNullOrWhiteSpace(boundCpId);
        }

        var options = new ConsoleConnectionOptions
        {
            VmId = vmId,
            Width = width,
            Height = height,
            DesktopScale = desktopScale,
            ConnectTimeout = TimeSpan.FromSeconds(connectTimeoutSeconds),
            HostCursor = true
        };

        ConsoleConnectOutcome outcome;
        try
        {
            outcome = await sessions.ConnectWithFallbackAsync(options, backend, waitForFirstFrameMs, wakeOnBlank, cancellationToken);
        }
        catch (Exception ex)
        {
            if (createdCheckpoint && boundCpId is not null)
            {
                try { await deleteCheckpoint(vmId, boundCpId); }
                catch
                {
                    throw new InvalidOperationException(L.Format("Con_CleanupOrphanCpWarning", ex.Message, boundCpId), ex);
                }
            }
            throw;
        }

        var session = outcome.Session;
        if (createdCheckpoint && boundCpId is not null) session.BindCheckpoint(boundCpId, boundCpName);

        if (isLite)
        {
            if (imageQuality == 85) imageQuality = 75;
            if (maxImageWidth == 1280) maxImageWidth = 1024;
        }

        bool completed = false;
        try
        {
            using var lease = await sessions.UseAsync(session.SessionId, cancellationToken, scopeGuard);
            var (image, marks) = await CaptureSessionVisualAsync(
                session, includeScreenshot, imageFormat, imageQuality, maxImageWidth,
                showGrid, showMarks, includeIcons, ocrLanguage, cancellationToken, retryBlank: true);

            var connectSnap = session.Snapshot();
            bool isRdpBasic = string.Equals(session.BackendId, ConsoleService.RdpBasicBackendId, StringComparison.Ordinal);
            bool chineseImeActive = isRdpBasic
                && await ConsoleVisualDetector.DetectChineseImeBadgeAsync(session, ocrEngine, connectSnap, cancellationToken);
            object? capabilities = isLite
                ? null
                : new
                {
                    clipboard = session.Connection.Clipboard is not null,
                    unicode = string.Equals(session.BackendId, ConsoleService.RdpEnhancedBackendId, StringComparison.Ordinal),
                    dynamicResize = session.Connection.Video?.SupportsResize == true,
                    audioOut = session.Connection.AudioOutput?.IsAvailable == true,
                    audioIn = session.Connection.AudioInput?.IsAvailable == true,
                    imeMode = chineseImeActive ? "chinese_ime_suspected" : "standard_or_unknown",
                    serialSessionCount = serialSessions is null ? 0 : Enumerable.Count(serialSessions.List()),
                    isoDeliveryCount = isoDeliveries is null ? 0 : Enumerable.Count(isoDeliveries.List()),
                    alternateChannels = new[] { "serial", "kvp", "iso" }
                };
            string? guidance = isRdpBasic
                ? isLite
                    ? (chineseImeActive ? L.Get("Con_ConnectRdpBasicLiteImeGuidance") : null)
                    : L.Format("Con_ConnectRdpBasicGuidance", chineseImeActive ? L.Get("Con_ConnectImeToggleClause") : string.Empty)
                : null;

            var payload = new
            {
                session = ConsoleGeometry.DescribeSession(connectSnap, isLite),
                requestedBackend = outcome.RequestedBackend,
                fallbackUsed = outcome.FallbackUsed,
                fallbackReason = outcome.FallbackReason,
                checkpointId = boundCpId,
                checkpointName = boundCpName,
                textOnlyVision,
                capabilities,
                guidance,
                hasImage = image is not null,
                marks = ConsoleGeometry.DescribeMarks(marks, isLite),
                image = ConsoleGeometry.DescribeImage(image, isLite)
            };
            var result = image is not null
                ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
                : ToolReply.Result(payload);
            completed = true;
            return result;
        }
        catch (Exception ex)
        {
            if (!completed)
            {
                try { await sessions.ReleaseSessionAsync(session); } catch { }
                if (createdCheckpoint && boundCpId is not null)
                {
                    try { await deleteCheckpoint(vmId, boundCpId); }
                    catch
                    {
                        throw new InvalidOperationException(L.Format("Con_CleanupOrphanCpWarning", ex.Message, boundCpId), ex);
                    }
                }
            }
            throw;
        }
    });

    [McpServerTool(Name = "console_reconnect", Title = "Reconnect VM Console In Place", Destructive = false, OpenWorld = false)]
    [Description("Re-establish the console transport while preserving the existing sessionId after VM reboot, display driver transition, or disconnect, optionally switching between auto, RdpBasic, and RdpEnhanced.")]
    public Task<CallToolResult> Reconnect(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Optional new backend: auto, RdpBasic, or RdpEnhanced. Omit to keep previous backend.")] string? backend = null,
        [Description("Optional RdpEnhanced width (200 to 8192), omit to keep previous width.")] int? width = null,
        [Description("Optional RdpEnhanced height (200 to 8192), omit to keep previous height.")] int? height = null,
        [Description("Optional RdpEnhanced DPI scale (100 to 500), omit to keep previous scale.")] uint? desktopScale = null,
        [Description("Optional connect timeout in seconds (1 to 120), omit to keep previous timeout.")] int? connectTimeoutSeconds = null,
        [Description("Maximum wait time for first frame in milliseconds (0 to 30000), default 5000.")] int waitForFirstFrameMs = 5000,
        [Description("Attach the initial screenshot on reconnect, default true.")] bool includeScreenshot = true,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        [Description("Nudge pointer to wake blank screens if first frame is blank, default true.")] bool wakeOnBlank = true,
        [Description("Overlay numbered Set-of-Mark boxes and return mark coordinates, default false.")] bool showMarks = false,
        [Description("Optional BCP-47 OCR language tag used with showMarks.")] string? ocrLanguage = null,
        [Description("Also detect unlabeled icons and buttons when showMarks is true, default true.")] bool includeIcons = true,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (connectTimeoutSeconds is < 1 or > 120) throw new ArgumentException(L.Get("Con_ConnectTimeoutRange"));
        if (waitForFirstFrameMs is < 0 or > 30000) throw new ArgumentException(L.Get("Con_WaitFirstFrameRange"));
        ConsoleGeometry.ValidateImageOptions(imageFormat, imageQuality, maxImageWidth);

        using var lease = await sessions.UseAsync(sessionId, cancellationToken, scopeGuard);
        var session = await sessions.ReconnectAsync((ManagedConsoleSession)lease.Value, backend, width, height, desktopScale, connectTimeoutSeconds, waitForFirstFrameMs, cancellationToken, wakeOnBlank);
        session.RecordScreenInspection();
        var (image, marks) = await CaptureSessionVisualAsync(
            session, includeScreenshot, imageFormat, imageQuality, maxImageWidth,
            showGrid, showMarks, includeIcons, ocrLanguage, cancellationToken, retryBlank: true);

        var payload = new
        {
            session = session.Snapshot(),
            hasImage = image is not null,
            marks,
            image = ConsoleGeometry.DescribeImage(image)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    [McpServerTool(Name = "console_rollback", Title = "Rollback Session Checkpoint and Reconnect", Destructive = true, OpenWorld = false)]
    [Description("Roll the VM back to the baseline checkpoint bound during console_connect (or an explicit checkpointId), then reconnect in place under the same sessionId (defaulting to backend=auto with fallback to RdpBasic on lock screens) and return the restored desktop frame.")]
    public Task<CallToolResult> Rollback(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Optional checkpointId to restore, omit to use the session baseline checkpoint.")] string? checkpointId = null,
        [Description("Maximum wait time for first frame after rollback in milliseconds (0 to 30000), default 8000.")] int waitForFirstFrameMs = 8000,
        [Description("Attach the restored screenshot after reconnect, default true.")] bool includeScreenshot = true,
        [Description("Overlay numbered Set-of-Mark boxes on the screenshot, default false.")] bool showMarks = false,
        [Description("Console backend after rollback: auto (default, prefers RdpEnhanced with automatic fallback to RdpBasic), RdpBasic, or RdpEnhanced.")] string backend = "auto",
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (waitForFirstFrameMs is < 0 or > 30000) throw new ArgumentException(L.Get("Con_WaitFirstFrameRange"));

        using var lease = await sessions.UseAsync(sessionId, cancellationToken, scopeGuard);
        var session = (ManagedConsoleSession)lease.Value;
        Guid vmId = session.VmId;
        using var opGate = await session.AcquireOperationGateAsync(cancellationToken);
        string targetCheckpointId = !string.IsNullOrWhiteSpace(checkpointId)
            ? checkpointId.Trim()
            : session.BoundCheckpointId ?? throw new ArgumentException(L.Get("Con_NoBoundCheckpoint"));

        string appliedName = await applyCheckpoint(vmId, targetCheckpointId);
        var reconnected = await sessions.ReconnectAsync(session, backend, null, null, null, null, waitForFirstFrameMs, cancellationToken, wakeOnBlank: true);
        reconnected.RecordScreenInspection();
        int quality = isLite ? 75 : 85;
        int maxWidth = isLite ? 1024 : 1280;
        var (image, marks) = await CaptureSessionVisualAsync(
            reconnected, includeScreenshot, "jpeg", quality, maxWidth,
            showGrid: false, showMarks, includeIcons: true, ocrLanguage: null, cancellationToken);

        var payload = new
        {
            checkpointId = targetCheckpointId,
            checkpointName = appliedName,
            session = ConsoleGeometry.DescribeSession(reconnected.Snapshot(), isLite),
            hasImage = image is not null,
            marks = ConsoleGeometry.DescribeMarks(marks, isLite),
            image = ConsoleGeometry.DescribeImage(image, isLite)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    [McpServerTool(Name = "console_sessions", Title = "List Active Console and Media Sessions", ReadOnly = true, OpenWorld = false)]
    [Description("List active video console sessions, COM serial console sessions, and temporary ISO deliveries in this MCP process so handles can be recovered after context compaction.")]
    public Task<CallToolResult> ListSessions(CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var video = sessions.List();
        var serial = serialSessions?.List() ?? [];
        var iso = isoDeliveries?.List() ?? [];
        if (scopeGuard.IsRestricted)
        {
            var allowed = await scopeGuard.AllowedVmIdsAsync(
                video.Select(s => s.VmId).Concat(serial.Select(s => s.VmId)).Concat(iso.Select(d => d.VmId)), cancellationToken);
            video = video.Where(s => allowed.Contains(s.VmId)).ToArray();
            serial = serial.Where(s => allowed.Contains(s.VmId)).ToArray();
            iso = iso.Where(d => allowed.Contains(d.VmId)).ToArray();
        }

        return ToolReply.Result(new { sessions = video, serialSessions = serial, isoDeliveries = iso });
    });

    [McpServerTool(Name = "console_trace", Title = "Inspect Console Action Trace", ReadOnly = true, OpenWorld = false)]
    [Description("Read recent in-memory action trace entries for a console session (timestamp, action, coordinates, visual change flag, and frame sequence) without disk writes.")]
    public Task<CallToolResult> Trace(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Maximum recent trace entries to return (1 to 64), default 20.")] int limit = 20,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        using var lease = await sessions.UseAsync(sessionId, cancellationToken, scopeGuard);
        var session = (ManagedConsoleSession)lease.Value;
        return ToolReply.Result(new
        {
            session = session.Snapshot(),
            entries = session.GetTrace(limit)
        });
    });

    [McpServerTool(Name = "console_disconnect", Title = "Disconnect VM Console", Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Release all held keyboard and mouse inputs for the session, close the console connection, and remove the session handle.")]
    public Task<CallToolResult> Disconnect(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        await sessions.DisconnectAsync(sessionId, cancellationToken, scopeGuard);
        return ToolReply.Result(new { disconnected = true, sessionId });
    });

    [McpServerTool(Name = "console_resize", Title = "Resize Enhanced Console Session", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Dynamically resize guest desktop width, height, and DPI scale under RdpEnhanced. RdpBasic does not support dynamic display resize.")]
    public Task<CallToolResult> Resize(
        [Description("sessionId returned by console_connect.")] Guid sessionId,
        [Description("Target desktop width in pixels (200 to 8192).")] int width,
        [Description("Target desktop height in pixels (200 to 8192).")] int height,
        [Description("Target DPI scale percentage (100 to 500), default 100.")] uint desktopScale = 100,
        [Description("Maximum wait time for resized frame in milliseconds (0 to 15000), default 3000.")] int waitForChangeMs = 3000,
        [Description("Attach the latest screenshot after resize, default true.")] bool includeScreenshot = true,
        [Description("Attached screenshot format: jpeg or png, default jpeg.")] string imageFormat = "jpeg",
        [Description("JPEG quality (10 to 100), default 85.")] int imageQuality = 85,
        [Description("Maximum attached screenshot width in pixels (0 keeps native resolution), default 1280.")] int maxImageWidth = 1280,
        [Description("Overlay a 0 to 1000 coordinate grid, default false.")] bool showGrid = false,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        if (width is < 200 or > 8192 || height is < 200 or > 8192)
            throw new ArgumentException(L.Get("Con_ResizeDimRange"));
        if ((long)width * height * 4 > 64L * 1024 * 1024 - 64)
            throw new ArgumentException(L.Get("Con_Resize64MiBLimit"));
        if (desktopScale is < 100 or > 500)
            throw new ArgumentException(L.Get("Con_DesktopScaleRange"));
        if (waitForChangeMs is < 0 or > 15000)
            throw new ArgumentException(L.Get("Con_WaitChange15sRange"));

        using var lease = await sessions.UseAsync(sessionId, cancellationToken, scopeGuard);
        var session = (ManagedConsoleSession)lease.Value;
        using var opLock = await session.AcquireOperationLockAsync(cancellationToken);

        var video = session.Connection.Video ?? throw new InvalidOperationException(L.Get("Con_NoVideoChannel"));
        if (!video.SupportsResize)
            return ToolReply.Error(L.Format("Con_ResizeUnsupportedBackend", session.BackendId), ApiErrorKind.Unsupported);

        bool accepted = video.Resize(width, height, desktopScale);
        if (!accepted)
            return ToolReply.Error(L.Get("Con_ResizeRejected"), ApiErrorKind.InvalidState);

        bool applied = waitForChangeMs > 0
            && await session.WaitForSizeAsync(width, height, waitForChangeMs, cancellationToken)
            && !session.IsDisconnected;

        EncodedConsoleImage? image = includeScreenshot && !textOnlyVision
            ? session.CaptureImage(ConsoleGeometry.BuildImageOptions(imageFormat, imageQuality, maxImageWidth, showGrid: showGrid))
            : null;
        var snapshot = session.Snapshot();
        if (!applied && (snapshot.GuestWidth == width || snapshot.GuestWidth == (width & ~1)) && snapshot.GuestHeight == height)
            applied = true;

        var payload = new
        {
            session = snapshot,
            accepted,
            applied,
            hasImage = image is not null,
            image = ConsoleGeometry.DescribeImage(image)
        };
        return image is not null
            ? ToolReply.ResultWithImage(payload, image.Bytes, image.MimeType)
            : ToolReply.Result(payload);
    });

    private async Task<(EncodedConsoleImage? Image, ConsoleScreenMark[]? Marks)> CaptureSessionVisualAsync(
        ManagedConsoleSession session,
        bool includeScreenshot,
        string imageFormat,
        int imageQuality,
        int maxImageWidth,
        bool showGrid,
        bool showMarks,
        bool includeIcons,
        string? ocrLanguage,
        CancellationToken cancellationToken,
        bool retryBlank = false)
    {
        if (!includeScreenshot) return (null, null);
        long seqAtStart = session.LastFrameSequence;
        if (textOnlyVision)
        {
            bool effectiveIcons = showMarks || includeIcons;
            var marks = await session.CaptureMarksOnlyAsync(
                ocrEngine, null, effectiveIcons, ocrLanguage, cancellationToken);
            if (retryBlank && !session.IsDisconnected && (marks is { Length: 0 } || session.LastFrameSequence != seqAtStart))
            {
                await session.WaitForIdleAsync(session.LastFrameSequence, 450, 120, cancellationToken, requireChange: false);
                marks = await session.CaptureMarksOnlyAsync(
                    ocrEngine, null, effectiveIcons, ocrLanguage, cancellationToken);
            }
            return (null, marks);
        }

        var (image, marksWithImage) = await session.CaptureAtomicWithMarksAsync(
            ocrEngine, imageFormat, imageQuality, maxImageWidth, null,
            showGrid, showMarks, includeIcons, ocrLanguage, showLastClick: false, cancellationToken);
        if (retryBlank && !session.IsDisconnected
            && ((image is { IsBlank: true } && !session.LastFrameIsBlank)
                || (showMarks && marksWithImage is { Length: 0 })
                || (showMarks && session.LastFrameSequence != seqAtStart)))
        {
            await session.WaitForIdleAsync(session.LastFrameSequence, 450, 120, cancellationToken, requireChange: false);
            (image, marksWithImage) = await session.CaptureAtomicWithMarksAsync(
                ocrEngine, imageFormat, imageQuality, maxImageWidth, null,
                showGrid, showMarks, includeIcons, ocrLanguage, showLastClick: false, cancellationToken);
        }
        return (image, marksWithImage);
    }

    private static string FormatVmState(VmState state) => state switch
    {
        VmState.PoweredOff => L.Get("VmState_PoweredOff"),
        VmState.Saved => L.Get("VmState_Saved"),
        VmState.Suspended => L.Get("VmState_Suspended"),
        VmState.FastSaved => L.Get("VmState_FastSaved"),
        VmState.Hibernated => L.Get("VmState_Hibernated"),
        VmState.Running => L.Get("VmState_Running"),
        VmState.Starting => L.Get("VmState_Starting"),
        VmState.Stopping => L.Get("VmState_Stopping"),
        _ => L.Get("VmState_Other")
    };

    private static async Task<VmState?> QueryVmStateCoreAsync(VmQueryService queryService, Guid vmId, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await queryService.QueryAsync(new VmQueryRequest([VmIdentityFields.State], [vmId]), cancellationToken);
            if (!reply.HasData || reply.Data.VirtualMachines.Count == 0) return null;
            var cell = reply.Data.VirtualMachines[0].Get(VmIdentityFields.State);
            return cell is { HasValue: true } ? cell.Value : null;
        }
        catch { return null; }
    }
}
