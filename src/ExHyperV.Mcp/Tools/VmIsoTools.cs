using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class VmIsoTools
{
    private readonly TempIsoDeliveries deliveries;
    private readonly Action requireAdministrator;
    private readonly VmScopeGuard scopeGuard;

    public VmIsoTools(TempIsoDeliveries deliveries, VmScopeGuard scopeGuard)
        : this(deliveries, ToolReply.RequireAdministrator, scopeGuard)
    { }

    internal VmIsoTools(TempIsoDeliveries deliveries, Action requireAdministrator, VmScopeGuard? scopeGuard = null)
    {
        this.deliveries = deliveries;
        this.requireAdministrator = requireAdministrator;
        this.scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;
    }

    [McpServerTool(Name = "vm_iso_mount_files", Title = "Deliver Files via Temporary Read-Only ISO", Destructive = true, OpenWorld = false)]
    [Description("Package host files or directories into a temporary read-only UDF/ISO image and attach it to the VM DVD drive (reusing an empty drive or adding one). Call vm_iso_eject_files when done.")]
    public Task<CallToolResult> MountFiles(
        [Description("Target virtual machine GUID.")] Guid vmId,
        [Description("Host file or directory paths to package into the disc root (1 to 64 paths, up to 2 GiB total).")] string[] paths,
        [Description("Optional disc volume label (up to 32 alphanumeric, underscore, or hyphen chars), default EXHYPERV_AI.")] string volumeLabel = "EXHYPERV_AI",
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
        var snapshot = await deliveries.MountFilesAsync(vmId, paths, volumeLabel, cancellationToken);
        return ToolReply.Result(snapshot);
    });

    [McpServerTool(Name = "vm_iso_eject_files", Title = "Eject and Clean Up Temporary ISO", Destructive = false, OpenWorld = false)]
    [Description("Eject the temporary ISO mounted by vm_iso_mount_files (removing the DVD drive if it was auto-added) and delete the temporary host ISO file.")]
    public Task<CallToolResult> EjectFiles(
        [Description("deliveryId returned by vm_iso_mount_files.")] Guid deliveryId) => ToolReply.Run(async () =>
        ToolReply.Result(new { success = await deliveries.EjectAsync(deliveryId), deliveryId }));
}
