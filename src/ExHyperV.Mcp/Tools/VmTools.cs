using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class VmTools(VmQueryService query)
{
    private readonly SemaphoreSlim queryGate = new(1, 1);

    [McpServerTool(Name = "vm_query_fields", Title = "Search VM Query Fields", ReadOnly = true, OpenWorld = false)]
    [Description("Search the Core VM query field catalog, returning field IDs, names, collections, and value types to pass to vm_query.")]
    public static CallToolResult QueryFields(
        [Description("Filter by field ID, name, or category, omit to list all.")] string? search = null,
        [Description("Zero-based pagination offset.")] int offset = 0,
        [Description("Items per page, 1 to 200.")] int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 200) return ToolReply.Error(L.Get("Vm_OffsetLimit200"));
        var fields = VmQueryFields.All.Where(field => string.IsNullOrWhiteSpace(search)
            || $"{field.Id} {field.Name} {field.Category}".Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        return ToolReply.Result(new
        {
            success = true,
            total = fields.Length,
            offset,
            limit,
            fields = fields.Skip(offset).Take(limit).Select(field => new
            {
                field.Id,
                field.Name,
                field.Category,
                field.Collection,
                valueType = field.ValueType.ToString()
            })
        });
    }

    [McpServerTool(Name = "vm_query", Title = "Query Virtual Machines", ReadOnly = true, OpenWorld = false)]
    [Description("Query VMs by GUID and selected field IDs. Omitting fields returns Name, State, and Generation. Omitting vmIds queries all VMs, passing an empty array returns zero VMs.")]
    public Task<CallToolResult> Query(
        [Description("Array of field IDs returned by vm_query_fields.")] string[]? fields = null,
        [Description("Array of VM GUIDs, omit for all VMs, empty array for none.")] Guid[]? vmIds = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        var selected = (fields ?? ["Identity.Name", "Identity.State", "Identity.Generation"])
            .Select(id => VmQueryFields.Find(id) ?? throw new ArgumentException(L.Format("Vm_InvalidQueryField", id))).ToArray();
        var request = new VmQueryRequest(selected, vmIds);
        if (request.VmIds?.Count != 0) ToolReply.RequireAdministrator();
        await queryGate.WaitAsync(cancellationToken);
        try { return ToolReply.From(await query.QueryAsync(request, cancellationToken)); }
        finally { queryGate.Release(); }
    });

    [McpServerTool(Name = "vm_memory_get", Title = "Get VM Memory Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM memory configuration and host editability conditions. Startup, Minimum, and Maximum are in MiB.")]
    public static Task<CallToolResult> MemoryGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmMemoryService.GetVmMemorySettingsAsync(ToolReply.VmId(vmId))));

    [McpServerTool(Name = "vm_memory_set", Title = "Update VM Memory Settings", Destructive = true, OpenWorld = false)]
    [Description("Update only the specified memory fields while preserving unspecified ones. Sizes are in MiB and validated by Core.")]
    public static Task<CallToolResult> MemorySet(
        Guid vmId,
        [Description("Startup memory in MiB.")] long? startupMiB = null,
        [Description("Enable or disable dynamic memory.")] bool? dynamicMemory = null,
        [Description("Dynamic memory minimum in MiB.")] long? minimumMiB = null,
        [Description("Dynamic memory maximum in MiB.")] long? maximumMiB = null,
        [Description("Dynamic memory buffer percentage.")] int? bufferPercent = null,
        [Description("Hyper-V memory priority weight.")] uint? weight = null) => ToolReply.Run(async () =>
    {
        var settings = new VmMemorySettings();
        var changed = new List<string>();
        if (startupMiB.HasValue) { settings.Startup = startupMiB.Value; changed.Add(nameof(settings.Startup)); }
        if (dynamicMemory.HasValue) { settings.DynamicMemoryEnabled = dynamicMemory.Value; changed.Add(nameof(settings.DynamicMemoryEnabled)); }
        if (minimumMiB.HasValue) { settings.Minimum = minimumMiB.Value; changed.Add(nameof(settings.Minimum)); }
        if (maximumMiB.HasValue) { settings.Maximum = maximumMiB.Value; changed.Add(nameof(settings.Maximum)); }
        if (bufferPercent.HasValue) { settings.Buffer = bufferPercent.Value; changed.Add(nameof(settings.Buffer)); }
        if (weight.HasValue) { settings.Weight = weight.Value; changed.Add(nameof(settings.Weight)); }
        if (changed.Count == 0) return ToolReply.Error(L.Get("Vm_SelectMemoryField"));
        return ToolReply.From(await VmMemoryService.SetVmMemorySettingsAsync(ToolReply.VmId(vmId), settings, changedProperties: changed));
    });

    [McpServerTool(Name = "vm_processor_get", Title = "Get VM Processor Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read virtual processor configuration. Reservation and Limit use 0.001% units where 100000 equals 100%.")]
    public static Task<CallToolResult> ProcessorGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmProcessorService.GetVmProcessorAsync(ToolReply.VmId(vmId))));

    [McpServerTool(Name = "vm_processor_set", Title = "Update VM Processor Settings", Destructive = true, OpenWorld = false)]
    [Description("Update only the specified processor fields. Ratios use 0.001% units where 100000 equals 100%.")]
    public static Task<CallToolResult> ProcessorSet(
        Guid vmId,
        [Description("Number of virtual processors.")] int? count = null,
        [Description("CPU reservation in 0.001% units.")] ulong? reservation = null,
        [Description("CPU limit in 0.001% units.")] ulong? limit = null,
        [Description("Relative CPU scheduling weight.")] int? relativeWeight = null,
        [Description("Expose nested virtualization extensions to the guest.")] bool? exposeVirtualizationExtensions = null,
        [Description("Enable processor compatibility mode for live migration.")] bool? compatibilityForMigrationEnabled = null) => ToolReply.Run(async () =>
    {
        var settings = new VmProcessorSettings();
        var changed = new List<string>();
        if (count.HasValue) { settings.Count = count.Value; changed.Add(nameof(settings.Count)); }
        if (reservation.HasValue) { settings.Reservation = reservation.Value; changed.Add(nameof(settings.Reservation)); }
        if (limit.HasValue) { settings.Limit = limit.Value; changed.Add(nameof(settings.Limit)); }
        if (relativeWeight.HasValue) { settings.RelativeWeight = relativeWeight.Value; changed.Add(nameof(settings.RelativeWeight)); }
        if (exposeVirtualizationExtensions.HasValue) { settings.ExposeVirtualizationExtensions = exposeVirtualizationExtensions; changed.Add(nameof(settings.ExposeVirtualizationExtensions)); }
        if (compatibilityForMigrationEnabled.HasValue) { settings.CompatibilityForMigrationEnabled = compatibilityForMigrationEnabled; changed.Add(nameof(settings.CompatibilityForMigrationEnabled)); }
        if (changed.Count == 0) return ToolReply.Error(L.Get("Vm_SelectProcessorField"));
        return ToolReply.From(await VmProcessorService.SetVmProcessorAsync(ToolReply.VmId(vmId), settings, changed));
    });

    [McpServerTool(Name = "vm_power", Title = "Control VM Power State", Destructive = true, OpenWorld = false)]
    [Description("Execute an explicit power transition: Start, Stop (graceful shutdown), Restart, Save, Suspend, or TurnOff (hard power off).")]
    public static Task<CallToolResult> Power(Guid vmId, VmPowerAction action) => ToolReply.Run(async () =>
        ToolReply.From(await VmPowerService.ExecuteControlActionAsync(ToolReply.VmId(vmId), action)));

    [McpServerTool(Name = "vm_rename", Title = "Rename Virtual Machine", Destructive = true, OpenWorld = false)]
    [Description("Locate a virtual machine by its stable GUID and rename it.")]
    public static Task<CallToolResult> Rename(Guid vmId, string newName) => ToolReply.Run(async () =>
        ToolReply.From(await VmEditService.RenameVmAsync(ToolReply.VmId(vmId), newName)));

    [McpServerTool(Name = "vm_create", Title = "Create Virtual Machine", Destructive = true, OpenWorld = false)]
    [Description("Create a virtual machine after checking vm_creation_options. Path is the configuration root, MemoryMiB is in MiB, DiskSizeGiB is in GiB, DiskMode is 0 (new), 1 (existing), or 2 (attach later). SwitchId takes a switch GUID or null for disconnected.")]
    public static Task<CallToolResult> Create(
        [Description("Core VM creation parameters populated according to user requirements and host capabilities.")] VmCreationParameters parameters) => ToolReply.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ToolReply.RequireAdministrator();
        var result = await VmCreateService.CreateVirtualMachineAsync(parameters);
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_delete_preview", Title = "Preview VM File Purge", ReadOnly = true, OpenWorld = false)]
    [Description("Preview configuration files, virtual disks, and retained shared paths that vm_purge would remove or preserve.")]
    public static Task<CallToolResult> DeletePreview(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmDeleteService.PreviewPurgeAsync(ToolReply.VmId(vmId))));

    [McpServerTool(Name = "vm_unregister", Title = "Unregister VM (Keep Disks)", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM identified by vmId while keeping its virtual disk files.")]
    public static Task<CallToolResult> Unregister(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        var result = await VmDeleteService.DeleteVmAsync(displayName, ToolReply.VmId(vmId));
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_purge", Title = "Purge VM and Owned Files", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM and delete configuration and disk files exclusively owned by it. Inspect vm_delete_preview and confirm scope with the user first.")]
    public static Task<CallToolResult> Purge(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        var result = await VmDeleteService.PurgeVmAsync(displayName, ToolReply.VmId(vmId));
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_network_adapters", Title = "Get VM Network Adapters", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM network adapter identities, switch connections, and IP configuration.")]
    public static Task<CallToolResult> Network(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmNetworkService.GetNetworkAdaptersAsync(ToolReply.VmId(vmId))));

    [McpServerTool(Name = "vm_checkpoints", Title = "Get Raw VM Snapshot Nodes", ReadOnly = true, OpenWorld = false)]
    [Description("Read raw Core snapshot nodes (prefer vm_checkpoint_list and its create/apply/delete tools for routine checkpoint workflows).")]
    public static Task<CallToolResult> Checkpoints(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmCheckpointService.GetCheckpointNodesAsync(ToolReply.VmId(vmId))));
}
