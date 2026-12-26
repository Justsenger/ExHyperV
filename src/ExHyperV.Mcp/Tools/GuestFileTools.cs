using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestFileTools(GuestSessions sessions, VmScopeGuard scope, ApiExecution operations, McpLaunchOptions launch)
{
    [McpServerTool(Name = "vm_guest_file_push", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Push(Guid vmId, string hostPath, string guestPath, bool recursive = false, bool overwrite = false,
        string credentialRef = "admin", Guid? viaVmId = null, string viaCredentialRef = "admin", int timeoutSeconds = 300,
        bool background = true, CancellationToken cancellationToken = default) =>
        Copy(true, new(vmId, credentialRef, viaVmId, viaCredentialRef), hostPath, guestPath, recursive, overwrite,
            timeoutSeconds, background, cancellationToken);

    [McpServerTool(Name = "vm_guest_file_pull", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Pull(Guid vmId, string hostPath, string guestPath, bool recursive = false, bool overwrite = false,
        string credentialRef = "admin", Guid? viaVmId = null, string viaCredentialRef = "admin", int timeoutSeconds = 300,
        bool background = true, CancellationToken cancellationToken = default) =>
        Copy(false, new(vmId, credentialRef, viaVmId, viaCredentialRef), hostPath, guestPath, recursive, overwrite,
            timeoutSeconds, background, cancellationToken);

    private Task<CallToolResult> Copy(bool push, GuestTarget target, string hostPath, string guestPath, bool recursive,
        bool overwrite, int seconds, bool background, CancellationToken token) =>
        ToolReply.Run(async () =>
        {
            await scope.DemandWriteAsync(ToolReply.VmId(target.VmId), token);
            if (target.ViaVmId is Guid via) await scope.DemandWriteAsync(ToolReply.VmId(via), token);
            return await operations.RunToolAsync(push ? "vm_guest_file_push" : "vm_guest_file_pull", background, seconds, token,
                ct => new GuestFiles(sessions, launch.AllowedIsoPaths).CopyAsync(target, push, hostPath, guestPath, recursive, overwrite, ct));
        });
}
