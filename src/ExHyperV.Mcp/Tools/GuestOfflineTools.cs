using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestOfflineTools(GuestDisks disks, ApiExecution operations)
{
    [McpServerTool(Name = "vhd_mount_offline", Destructive = false, OpenWorld = false)]
    public Task<CallToolResult> Inspect(string path, int timeoutSeconds = 60, bool background = true,
        CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vhd_mount_offline", background, timeoutSeconds, cancellationToken,
            token => disks.ChangeAsync(() => OfflineWindows.RunAsync(disks, path, null, token), token));

    [McpServerTool(Name = "vhd_enable_features", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Enable(string path, string[] features, int timeoutSeconds = 600, bool background = true,
        CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vhd_enable_features", background, timeoutSeconds, cancellationToken,
            token => disks.ChangeAsync(() => OfflineWindows.RunAsync(disks, path, features ?? [], token), token));
}
