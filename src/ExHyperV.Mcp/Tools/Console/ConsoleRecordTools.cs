using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Console;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools.Console;

[McpServerToolType]
internal sealed class ConsoleRecordTools(ConsoleSessions sessions, VmScopeGuard scope, ApiExecution operations)
{
    [McpServerTool(Name = "console_record", Destructive = false, OpenWorld = false)]
    public Task<CallToolResult> Record(Guid? sessionId = null, Guid? vmId = null, string backend = "auto",
        int durationSeconds = 10, int imageEvery = 30, int timeoutSeconds = 60, bool background = true,
        CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("console_record", background, timeoutSeconds, cancellationToken, async token =>
        {
            if (sessionId.HasValue == vmId.HasValue || durationSeconds is < 1 or > 3600 || imageEvery < 0)
                return ToolReply.Error(L.Get("Access_InvalidArgs"));
            ManagedConsoleSession? created = null;
            try
            {
                if (vmId is Guid id)
                {
                    ToolReply.RequireAdministrator();
                    await scope.DemandWriteAsync(ToolReply.VmId(id), token);
                    var options = new ConsoleConnectionOptions { VmId = id, HostCursor = true };
                    var result = await sessions.ConnectWithFallbackAsync(options, backend, 5000, false, token);
                    created = result.Session;
                    sessionId = created.SessionId;
                }
                using var lease = await sessions.UseAsync(sessionId!.Value, token, scope);
                var session = (ManagedConsoleSession)lease.Value;
                return await session.RecordAsync(backend, durationSeconds, imageEvery, token);
            }
            finally
            {
                if (created != null) await sessions.DisconnectAsync(created.SessionId);
            }
        });
}
