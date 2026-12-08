using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class VmTools(VmQueryService query, McpLaunchOptions? launch = null, VmScopeGuard? scopeGuard = null)
{
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private readonly VmScopeGuard scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;

    private async Task<Guid> RequireScopedVmIdAsync(Guid vmId, CancellationToken cancellationToken = default)
    {
        Guid valid = ToolReply.VmId(vmId);
        await scopeGuard.DemandVmIdAsync(valid, cancellationToken);
        return valid;
    }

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
    [Description("Query VMs by GUID, name filter, or selected field IDs. Omitting fields returns Name, State, and Generation. Omitting both vmIds and names queries all VMs.")]
    public Task<CallToolResult> Query(
        [Description("Array of field IDs returned by vm_query_fields.")] string[]? fields = null,
        [Description("Array of VM GUIDs, omit for all VMs, empty array for none.")] Guid[]? vmIds = null,
        [Description("Optional exact VM names or wildcard patterns (case-insensitive, such as *Win11*).")] string[]? names = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        bool isLite = launch?.IsLite == true;
        string[] namePatterns = names?.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToArray() ?? [];
        if (isLite && vmIds is { Length: 0 } && namePatterns.Length == 0)
            return ToolReply.Result(new { total = 0, vms = Array.Empty<object>(), warning = L.Get("Vm_LiteEmptyVmIdsHint") });

        Guid[]? effectiveVmIds = (vmIds is { Length: 0 } && namePatterns.Length > 0) ? null : vmIds;
        string[] requestedIds = fields ?? ["Identity.Name", "Identity.State", "Identity.Generation"];
        bool needNameField = namePatterns.Length > 0 || scopeGuard.IsRestricted;
        string[] queryIds = needNameField && !requestedIds.Contains("Identity.Name", StringComparer.OrdinalIgnoreCase)
            ? [.. requestedIds, "Identity.Name"]
            : requestedIds;
        var selected = queryIds
            .Select(id => VmQueryFields.Find(id) ?? throw new ArgumentException(L.Format("Vm_InvalidQueryField", id))).ToArray();
        if (effectiveVmIds is null || effectiveVmIds.Length > 0) ToolReply.RequireAdministrator();
        if (scopeGuard.IsRestricted && effectiveVmIds is { Length: > 0 })
        {
            var allowedIds = new List<Guid>(effectiveVmIds.Length);
            foreach (Guid id in effectiveVmIds.Distinct())
            {
                if (id == Guid.Empty) continue;
                try
                {
                    await scopeGuard.DemandVmIdAsync(id, cancellationToken);
                    allowedIds.Add(id);
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            effectiveVmIds = allowedIds.ToArray();
        }
        var request = new VmQueryRequest(selected, effectiveVmIds);
        await queryGate.WaitAsync(cancellationToken);
        ApiResponse<VmQueryResult> response;
        try { response = await query.QueryAsync(request, cancellationToken); }
        finally { queryGate.Release(); }

        if (!response.Success || response.Data is null) return ToolReply.From(response);
        var scopedRows = scopeGuard.FilterRows(response.Data.VirtualMachines);
        var filteredRows = FilterRowsByName(scopedRows, namePatterns);
        if (isLite)
            return ToolReply.Result(ProjectLiteResult(filteredRows));
        if (namePatterns.Length == 0 && !scopeGuard.IsRestricted)
            return ToolReply.From(response);
        return ToolReply.From(ApiResponse<VmQueryResult>.Ok(new VmQueryResult(
            filteredRows,
            scopeGuard.IsRestricted ? [] : response.Data.MissingVmIds,
            response.Data.StartedAtUtc,
            response.Data.CompletedAtUtc,
            response.Data.Timings)));
    });

    internal static IReadOnlyList<VmQueryRow> FilterRowsByName(IReadOnlyList<VmQueryRow> rows, string[] namePatterns)
    {
        if (namePatterns.Length == 0) return rows;
        foreach (string pattern in namePatterns)
        {
            if (pattern.Contains('*') || pattern.Contains('?'))
                VmScopeGuard.ValidateWildcardPattern(pattern);
        }
        return rows.Where(row =>
        {
            string? vmName = ReadQueryCell(row, "Identity.Name")?.ToString();
            if (string.IsNullOrEmpty(vmName)) return false;
            foreach (string pattern in namePatterns)
            {
                if (VmScopeGuard.MatchesWildcard(vmName, pattern))
                    return true;
            }
            return false;
        }).ToArray();
    }

    internal static object ProjectLiteResult(IReadOnlyList<VmQueryRow> rows)
    {
        var vms = rows.Select(row => new
        {
            vmId = row.Key,
            name = ReadQueryCell(row, "Identity.Name"),
            state = ReadQueryCell(row, "Identity.State"),
            generation = ReadQueryCell(row, "Identity.Generation")
        }).ToArray();
        return new { total = vms.Length, vms };
    }

    private static object? ReadQueryCell(VmQueryRow row, string fieldId) =>
        row.Values.TryGetValue(fieldId, out var cell) && cell.HasValue ? cell.UntypedValue : null;

    [McpServerTool(Name = "vm_memory_get", Title = "Get VM Memory Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM memory configuration and host editability conditions. Startup, Minimum, and Maximum are in MiB.")]
    public Task<CallToolResult> MemoryGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmMemoryService.GetVmMemorySettingsAsync(await RequireScopedVmIdAsync(vmId))));

    [McpServerTool(Name = "vm_memory_set", Title = "Update VM Memory Settings", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Update only the specified memory fields while preserving unspecified ones. Sizes are in MiB and validated by Core.")]
    public Task<CallToolResult> MemorySet(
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
        return ToolReply.From(await VmMemoryService.SetVmMemorySettingsAsync(await RequireScopedVmIdAsync(vmId), settings, changedProperties: changed));
    });

    [McpServerTool(Name = "vm_processor_get", Title = "Get VM Processor Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read virtual processor configuration. Reservation and Limit use 0.001% units where 100000 equals 100%.")]
    public Task<CallToolResult> ProcessorGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmProcessorService.GetVmProcessorAsync(await RequireScopedVmIdAsync(vmId))));

    [McpServerTool(Name = "vm_processor_set", Title = "Update VM Processor Settings", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Update only the specified processor fields. Ratios use 0.001% units where 100000 equals 100%.")]
    public Task<CallToolResult> ProcessorSet(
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
        return ToolReply.From(await VmProcessorService.SetVmProcessorAsync(await RequireScopedVmIdAsync(vmId), settings, changed));
    });

    [McpServerTool(Name = "vm_power", Title = "Control VM Power State", Destructive = true, OpenWorld = false)]
    [Description("Execute an explicit power transition: Start, Stop (graceful shutdown), Restart, Save, Suspend, or TurnOff (hard power off).")]
    public Task<CallToolResult> Power(Guid vmId, VmPowerAction action) => ToolReply.Run(async () =>
        ToolReply.From(await VmPowerService.ExecuteControlActionAsync(await RequireScopedVmIdAsync(vmId), action)));

    [McpServerTool(Name = "vm_rename", Title = "Rename Virtual Machine", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Locate a virtual machine by its stable GUID and rename it.")]
    public Task<CallToolResult> Rename(Guid vmId, string newName) => ToolReply.Run(async () =>
    {
        Guid valid = await RequireScopedVmIdAsync(vmId);
        scopeGuard.DemandVmName(newName);
        return ToolReply.From(await VmEditService.RenameVmAsync(valid, newName));
    });

    [McpServerTool(Name = "vm_creation_options", Title = "Get VM Creation Options", ReadOnly = true, OpenWorld = false)]
    [Description("Read host default VM/VHD paths, supported configuration versions, isolation modes, and virtual switches before calling vm_create.")]
    public static Task<CallToolResult> CreationOptions() => ToolReply.Management(async () => ToolReply.From(await VmCreateService.GetCreationOptionsAsync()));

    [McpServerTool(Name = "vm_create", Title = "Create Virtual Machine", Destructive = true, OpenWorld = false)]
    [Description("Create a virtual machine after checking vm_creation_options. Path is the configuration root, MemoryMiB is in MiB, DiskSizeGiB is in GiB, DiskMode is 0 (new), 1 (existing), or 2 (attach later). SwitchId takes a switch GUID or null for disconnected.")]
    public Task<CallToolResult> Create(
        [Description("Core VM creation parameters populated according to user requirements and host capabilities.")] VmCreationParameters parameters) => ToolReply.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ToolReply.RequireAdministrator();
        scopeGuard.DemandVmName(parameters.Name);
        if (scopeGuard.IsRestricted && !string.IsNullOrWhiteSpace(parameters.Name))
        {
            string trimmedName = parameters.Name.Trim();
            bool renamedAllowed = true;
            try { scopeGuard.DemandVmName($"{trimmedName} (2)"); }
            catch (UnauthorizedAccessException) { renamedAllowed = false; }

            if (!renamedAllowed)
            {
                await queryGate.WaitAsync();
                ApiResponse<VmQueryResult> existing;
                try { existing = await query.QueryAsync(new VmQueryRequest([VmIdentityFields.Name], null)); }
                finally { queryGate.Release(); }

                if (existing.Success && existing.Data is not null
                    && existing.Data.VirtualMachines.Any(row =>
                        string.Equals(ReadQueryCell(row, "Identity.Name")?.ToString(), trimmedName, StringComparison.OrdinalIgnoreCase)))
                {
                    throw new UnauthorizedAccessException(L.Format("Vm_CreateNameConflictAllowlist", trimmedName));
                }
            }
        }
        parameters = (VmCreationParameters)LocalFilePaths.NormalizeModel(parameters, launch?.AllowedIsoPaths)!;
        var result = await VmCreateService.CreateVirtualMachineAsync(parameters);
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_delete_preview", Title = "Preview VM File Purge", ReadOnly = true, OpenWorld = false)]
    [Description("Preview configuration files, virtual disks, and retained shared paths that vm_purge would remove or preserve.")]
    public Task<CallToolResult> DeletePreview(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmDeleteService.PreviewPurgeAsync(await RequireScopedVmIdAsync(vmId))));

    [McpServerTool(Name = "vm_unregister", Title = "Unregister VM (Keep Disks)", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM identified by vmId while keeping its virtual disk files.")]
    public Task<CallToolResult> Unregister(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        var result = await VmDeleteService.DeleteVmAsync(displayName, await RequireScopedVmIdAsync(vmId));
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_purge", Title = "Purge VM and Owned Files", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM and delete configuration and disk files exclusively owned by it. Inspect vm_delete_preview and confirm scope with the user first.")]
    public Task<CallToolResult> Purge(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        var result = await VmDeleteService.PurgeVmAsync(displayName, await RequireScopedVmIdAsync(vmId));
        return ToolReply.Result(result, !result.Success);
    });

    [McpServerTool(Name = "vm_network_adapters", Title = "Get VM Network Adapters", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM network adapter identities, switch connections, and IP configuration.")]
    public Task<CallToolResult> Network(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmNetworkService.GetNetworkAdaptersAsync(await RequireScopedVmIdAsync(vmId))));

    [McpServerTool(Name = "vm_checkpoints", Title = "Get Raw VM Snapshot Nodes", ReadOnly = true, OpenWorld = false)]
    [Description("Read raw Core snapshot nodes (prefer vm_checkpoint_list and its create/apply/delete tools for routine checkpoint workflows).")]
    public Task<CallToolResult> Checkpoints(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmCheckpointService.GetCheckpointNodesAsync(await RequireScopedVmIdAsync(vmId))));
}
