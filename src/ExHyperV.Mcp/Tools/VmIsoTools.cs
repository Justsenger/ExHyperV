using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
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

    [McpServerTool(Name = "vm_iso_list", Title = "List Active Temporary ISO Deliveries", ReadOnly = true, OpenWorld = false)]
    [Description("List active temporary ISO deliveries created in this MCP process, optionally filtered by vmId.")]
    public Task<CallToolResult> ListDeliveries(
        [Description("Optional target virtual machine GUID filter.")] Guid? vmId = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (vmId.HasValue)
        {
            if (vmId.Value == Guid.Empty) throw new ArgumentException(L.Get("Err_InvalidVmGuid"));
            await scopeGuard.DemandVmIdAsync(vmId.Value, cancellationToken);
        }

        var all = deliveries.List();
        if (vmId.HasValue)
        {
            var filtered = all.Where(d => d.VmId == vmId.Value).ToArray();
            return ToolReply.Result(new { total = filtered.Length, deliveries = filtered });
        }

        if (!scopeGuard.IsRestricted)
            return ToolReply.Result(new { total = all.Length, deliveries = all });

        var allowedCache = new Dictionary<Guid, bool>();
        var scoped = new List<TempIsoDeliverySnapshot>(all.Length);
        foreach (var item in all)
        {
            if (!allowedCache.TryGetValue(item.VmId, out bool allowed))
            {
                allowed = scopeGuard.IsVmAllowed(item.VmId, null);
                if (!allowed)
                {
                    try
                    {
                        await scopeGuard.DemandVmIdAsync(item.VmId, cancellationToken);
                        allowed = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        allowed = false;
                    }
                }
                allowedCache[item.VmId] = allowed;
            }
            if (allowed) scoped.Add(item);
        }

        return ToolReply.Result(new { total = scoped.Count, deliveries = scoped.ToArray() });
    });

    [McpServerTool(Name = "vm_iso_eject_files", Title = "Eject and Clean Up Temporary ISO", Destructive = false, OpenWorld = false)]
    [Description("Eject the temporary ISO mounted by vm_iso_mount_files (removing the DVD drive if it was auto-added) and delete the temporary host ISO file.")]
    public Task<CallToolResult> EjectFiles(
        [Description("deliveryId returned by vm_iso_mount_files.")] Guid deliveryId,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        requireAdministrator();
        var existing = deliveries.List().FirstOrDefault(d => d.DeliveryId == deliveryId);
        if (existing is not null)
            await scopeGuard.DemandVmIdAsync(existing.VmId, cancellationToken);
        await deliveries.EjectAsync(deliveryId);
        return ToolReply.Result(new { ejected = true, deliveryId });
    });
}
