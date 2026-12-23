using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
internal sealed class GuestDiskTools(GuestDisks disks, VmScopeGuard scope, ApiExecution operations)
{
    [McpServerTool(Name = "vhd_create_differencing", Destructive = false, OpenWorld = false)]
    public Task<CallToolResult> Create(string childPath, string parentPath, int timeoutSeconds = 60,
        bool background = false, CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vhd_create_differencing", background, timeoutSeconds, cancellationToken,
            token => disks.ChangeAsync(() => disks.CreateAsync(childPath, parentPath, token), token));

    [McpServerTool(Name = "vhd_inspect", ReadOnly = true, OpenWorld = false)]
    public Task<CallToolResult> Inspect(string path, int timeoutSeconds = 30, bool background = false,
        CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vhd_inspect", background, timeoutSeconds, cancellationToken,
            token => disks.InspectAsync(path, token));

    [McpServerTool(Name = "vhd_delete", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Delete(string path, int timeoutSeconds = 60, bool background = false,
        CancellationToken cancellationToken = default) =>
        operations.RunToolAsync("vhd_delete", background, timeoutSeconds, cancellationToken,
            token => disks.ChangeAsync(() => disks.DeleteAsync(path, token), token));

    [McpServerTool(Name = "vm_disk_attach", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Attach(Guid vmId, int location, string? path = null, int? physicalDiskNumber = null,
        int controllerNumber = 0, int timeoutSeconds = 60, bool background = false, CancellationToken cancellationToken = default) =>
        Change(true, vmId, location, path, physicalDiskNumber, controllerNumber, timeoutSeconds, background, cancellationToken);

    [McpServerTool(Name = "vm_disk_detach", Destructive = true, OpenWorld = false)]
    public Task<CallToolResult> Detach(Guid vmId, int location, string? path = null, int? physicalDiskNumber = null,
        int controllerNumber = 0, int timeoutSeconds = 60, bool background = false, CancellationToken cancellationToken = default) =>
        Change(false, vmId, location, path, physicalDiskNumber, controllerNumber, timeoutSeconds, background, cancellationToken);

    private Task<CallToolResult> Change(bool attach, Guid vmId, int location, string? path, int? number,
        int controller, int seconds, bool background, CancellationToken cancellationToken) =>
        operations.RunToolAsync(attach ? "vm_disk_attach" : "vm_disk_detach", background, seconds, cancellationToken,
            token => disks.ChangeAsync(async () =>
            {
                await scope.DemandWriteAsync(ToolReply.VmId(vmId), token);
                if ((path == null) == (number == null) || number < 0 || controller is < 0 or > 3 || location is < 0 or > 63)
                    return ToolReply.Error(L.Get("Disk_Target"));
                string? file = path == null ? null : disks.PathForWrite(path);
                if (attach)
                {
                    var request = new VmStorageAddRequest { PathOrNumber = file, ControllerNumber = controller, Location = location };
                    if (number != null)
                    {
                        var host = await HostDiskService.GetHostDisksAsync().WaitAsync(token);
                        if (!host.HasData) return ToolReply.From(host);
                        var disk = host.Data.SingleOrDefault(d => d.Number == number && d.CanPassthrough && d.IsOffline == true);
                        if (disk == null) return ToolReply.Error(L.Get("Disk_Target"));
                        request = request with { IsPhysical = true, PhysicalDisk = disk, PathOrNumber = number.ToString() };
                    }
                    token.ThrowIfCancellationRequested();
                    return ToolReply.From(await VmStorageService.AddDriveAsync(vmId, request));
                }
                var drives = await VmStorageService.GetVmStorageItemsAsync(vmId).WaitAsync(token);
                if (!drives.HasData) return ToolReply.From(drives);
                var selected = drives.Data.SingleOrDefault(d => d.ControllerType == "SCSI" && d.ControllerNumber == controller
                    && d.ControllerLocation == location && d.DriveType == "HardDisk" &&
                    (number != null ? d.DiskType == "Physical" && d.PathOrDiskNumber == $"PhysicalDisk{number}"
                        : d.DiskType == "Virtual" && string.Equals(d.PathOrDiskNumber, file, StringComparison.OrdinalIgnoreCase)));
                if (selected == null) return ToolReply.Error(L.Get("Disk_Target"));
                token.ThrowIfCancellationRequested();
                return ToolReply.From(await VmStorageService.RemoveDriveAsync(vmId, selected));
            }, token));
}
