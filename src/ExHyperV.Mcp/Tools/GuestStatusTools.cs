using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestStatusTools(GuestConditions conditions, VmScopeGuard scope, ApiExecution operations)
{
    [McpServerTool(Name = "vm_guest_status", Destructive = false, OpenWorld = false)]
    public Task<CallToolResult> Status(Guid vmId, string credentialRef = "admin", bool probeGuest = true, int timeoutSeconds = 20,
        bool background = false, CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vm_guest_status", background, timeoutSeconds, cancellationToken, async token =>
        {
            await scope.DemandVmIdAsync(ToolReply.VmId(vmId), token);
            if (probeGuest) await scope.DemandWriteAsync(vmId, token);
            var last = await conditions.ReadAsync(vmId, credentialRef, probeGuest, token);
            return last.ProbeError == "CredentialUnavailable" ? GuestCredentials.Unavailable() : ToolReply.Result(last);
        });

    [McpServerTool(Name = "vm_wait", Destructive = false, OpenWorld = false)]
    public Task<CallToolResult> Wait(Guid vmId, string condition, string credentialRef = "admin", int timeoutSeconds = 120,
        bool background = true, CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vm_wait", background, timeoutSeconds, cancellationToken, async token =>
        {
            await scope.DemandVmIdAsync(ToolReply.VmId(vmId), token);
            if (condition is "exec-ready" or "desktop-ready") await scope.DemandWriteAsync(vmId, token);
            return await GuestConditions.WaitAsync(condition,
                ct => conditions.ReadAsync(vmId, credentialRef, condition is "exec-ready" or "desktop-ready", ct), token);
        });
}
