using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestExecutionTools(GuestSessions sessions, VmScopeGuard scope, ApiExecution operations)
{
    [McpServerTool(Name = "vm_guest_exec", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Execute(Guid vmId, string? script = null, string? command = null, string[]? args = null,
        string credentialRef = "admin", int timeoutSeconds = 60, string? workingDirectory = null,
        Dictionary<string, string>? environment = null, string outputFormat = "text", string session = "service",
        Guid? viaVmId = null, string viaCredentialRef = "admin", bool background = true, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(script) == string.IsNullOrWhiteSpace(command) || script != null && (args != null || command != null)
            || outputFormat is not ("text" or "json") || session is not ("service" or "interactive"))
            return Task.FromResult(ToolReply.Error(L.Get("Access_InvalidArgs")));
        return ToolReply.Run(async () =>
        {
            await scope.DemandWriteAsync(ToolReply.VmId(vmId), cancellationToken);
            if (viaVmId is Guid via) await scope.DemandWriteAsync(ToolReply.VmId(via), cancellationToken);
            return await operations.RunToolAsync("vm_guest_exec", background, timeoutSeconds, cancellationToken, async token =>
            {
                var target = new GuestTarget(vmId, credentialRef, viaVmId, viaCredentialRef);
                return await sessions.ExecuteAsync(target, new { script, command, args, workingDirectory, environment, session, timeoutSeconds },
                    outputFormat, token);
            });
        });
    }
}
