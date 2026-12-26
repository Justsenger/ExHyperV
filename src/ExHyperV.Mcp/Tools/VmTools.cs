using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Vm;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class VmTools(VmQueryService query, McpLaunchOptions? launch = null, VmScopeGuard? scopeGuard = null, GuestConditions? conditions = null)
{
    private readonly SemaphoreSlim queryGate = new(1, 1);
    private readonly VmScopeGuard scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;

    private static readonly Dictionary<string, string> QueryAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Name"] = "Identity.Name", ["State"] = "Identity.State", ["Generation"] = "Identity.Generation",
        ["ProcessorCount"] = "Processor.Count", ["CpuCount"] = "Processor.Count", ["vCPU"] = "Processor.Count",
        ["StartupMiB"] = "Memory.Startup", ["MemoryMiB"] = "Memory.Startup"
    };

    internal static string ResolveField(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException(L.Format("Vm_InvalidQueryField", id));
        string key = id.Trim();
        string canonical = QueryAliases.GetValueOrDefault(key, key);
        return VmQueryFields.All.FirstOrDefault(field => field.Id.Equals(canonical, StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new ArgumentException(L.Format("Vm_InvalidQueryField", id));
    }

    private async Task<Guid> RequireScopedVmIdAsync(Guid vmId, CancellationToken cancellationToken = default, bool write = false)
    {
        Guid valid = ToolReply.VmId(vmId);
        if (write) await scopeGuard.DemandWriteAsync(valid, cancellationToken);
        else await scopeGuard.DemandVmIdAsync(valid, cancellationToken);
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
        search = search?.Trim();
        string? preferred = string.Equals(search, "CPU", StringComparison.OrdinalIgnoreCase)
            ? "Processor.Count" : QueryAliases.GetValueOrDefault(search ?? "");
        var fields = VmQueryFields.All.Where(field => field.Id == preferred || string.IsNullOrWhiteSpace(search)
            || $"{field.Id} {field.Name} {field.Category}".Contains(search, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(field => field.Id == preferred).ToArray();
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

    [CoreBinding(typeof(VmQueryService), nameof(VmQueryService.QueryAsync), typeof(VmQueryRequest), typeof(CancellationToken))]
    [McpServerTool(Name = "vm_query", Title = "Query Virtual Machines", ReadOnly = true, OpenWorld = false)]
    [Description("Query VMs by GUID, name filter, or selected field IDs. Omitting fields returns name, power state, generation, startup memory and processor count. Omitting both vmIds and names queries all VMs.")]
    public Task<CallToolResult> Query(
        [Description("Array of field IDs returned by vm_query_fields.")] string[]? fields = null,
        [Description("Array of VM GUIDs, omit for all VMs, empty array for none.")] Guid[]? vmIds = null,
        [Description("Optional exact VM names or wildcard patterns (case-insensitive, such as *Win11*).")] string[]? names = null,
        long? previewStartupMiB = null,
        int? previewCpuCount = null,
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        bool preview = previewStartupMiB.HasValue || previewCpuCount.HasValue;
        if (preview && (previewStartupMiB is <= 0 || previewCpuCount is <= 0 || fields != null ||
            !((vmIds is { Length: 1 } && names == null) || (vmIds == null && names is { Length: 1 }
              && !string.IsNullOrWhiteSpace(names[0]) && names[0].IndexOfAny(['*', '?']) < 0))))
            throw new ArgumentException(L.Get("Vm_PreviewSingle"));
        string[] namePatterns = names?.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).ToArray() ?? [];

        Guid[]? effectiveVmIds = (vmIds is { Length: 0 } && namePatterns.Length > 0) ? null : vmIds;
        string[] requestedIds = fields?.Select(ResolveField).Distinct().ToArray()
            ?? ["Identity.Name", "Identity.State", "Identity.Generation", "Memory.Startup", "Processor.Count"];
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
        if (preview && filteredRows.Count != 1)
            throw new ArgumentException(L.Get("Vm_PreviewSingle"));
        string? warning = scopeGuard.IsRestricted ? L.Get("Vm_RestrictedQuery") : null;
        return ToolReply.Result(new
        {
            scopeRestricted = scopeGuard.IsRestricted,
            warning,
            virtualMachines = filteredRows.Select(row => new
            {
                vmId = row.Key,
                name = ReadQueryCell(row, "Identity.Name"),
                powerState = ReadQueryCell(row, "Identity.State"),
                generation = ReadQueryCell(row, "Identity.Generation"),
                startupMiB = ReadQueryCell(row, "Memory.Startup"),
                cpuCount = ReadQueryCell(row, "Processor.Count"),
                changePreview = preview ? new
                {
                    applied = false,
                    current = new { startupMiB = ReadQueryCell(row, "Memory.Startup"), cpuCount = ReadQueryCell(row, "Processor.Count") },
                    proposed = new { startupMiB = (object?)previewStartupMiB ?? ReadQueryCell(row, "Memory.Startup"),
                        cpuCount = (object?)previewCpuCount ?? ReadQueryCell(row, "Processor.Count") },
                    impact = L.Get("Vm_PreviewImpact")
                } : null,
                row.Key, row.Values, row.Collections
            }),
            missingVmIds = scopeGuard.IsRestricted ? [] : response.Data.MissingVmIds,
            response.Data.StartedAtUtc, response.Data.CompletedAtUtc, response.Data.Timings
        });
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

    internal static string FormatVmState(VmState? state) => state switch
    {
        VmState.PoweredOff => L.Get("VmState_PoweredOff"),
        VmState.Saved => L.Get("VmState_Saved"),
        VmState.Suspended => L.Get("VmState_Suspended"),
        VmState.FastSaved => L.Get("VmState_FastSaved"),
        VmState.Hibernated => L.Get("VmState_Hibernated"),
        VmState.Running => L.Get("VmState_Running"),
        VmState.Starting => L.Get("VmState_Starting"),
        VmState.Stopping => L.Get("VmState_Stopping"),
        _ => L.Get("VmState_Other")
    };

    internal static object? ReadQueryCell(VmQueryRow row, string fieldId) =>
        row.Values.TryGetValue(fieldId, out var cell) && cell.HasValue ? cell.UntypedValue : null;

    [CoreBinding(typeof(VmMemoryService), nameof(VmMemoryService.GetVmMemorySettingsAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_memory_get", Title = "Get VM Memory Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM memory configuration and host editability conditions. Startup, Minimum, and Maximum are in MiB.")]
    public Task<CallToolResult> MemoryGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmMemoryService.GetVmMemorySettingsAsync(await RequireScopedVmIdAsync(vmId))));

    [CoreBinding(typeof(VmMemoryService), nameof(VmMemoryService.SetVmMemorySettingsAsync), typeof(Guid), typeof(VmMemorySettings), typeof(IReadOnlyCollection<string>))]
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
        var write = await VmMemoryService.SetVmMemorySettingsAsync(await RequireScopedVmIdAsync(vmId, write: true), settings, changedProperties: changed);
        if (!write.Success) return ToolReply.From(write);
        return await VerifySettings(vmId, write, async () =>
        {
            var snapshot = await VmMemoryService.GetVmMemorySettingsAsync(await RequireScopedVmIdAsync(vmId));
            if (!snapshot.HasData) return (null, false);
            var actual = snapshot.Data.Values;
            return (new { startupMiB = actual.Startup, actual.DynamicMemoryEnabled, minimumMiB = actual.Minimum,
                maximumMiB = actual.Maximum, bufferPercent = actual.Buffer, actual.Weight },
                (!startupMiB.HasValue || actual.Startup == settings.Startup) &&
                (!dynamicMemory.HasValue || actual.DynamicMemoryEnabled == settings.DynamicMemoryEnabled) &&
                (!minimumMiB.HasValue || actual.Minimum == settings.Minimum) &&
                (!maximumMiB.HasValue || actual.Maximum == settings.Maximum) &&
                (!bufferPercent.HasValue || actual.Buffer == settings.Buffer) &&
                (!weight.HasValue || actual.Weight == settings.Weight));
        });
    });

    internal static async Task<CallToolResult> VerifySettings(Guid vmId, ApiResponse write,
        Func<Task<(object? Values, bool Matches)>> read)
    {
        (object? Values, bool Matches) result;
        try { result = await read(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The setter already succeeded. Do not turn a failed read into a retryable write.
            result = (null, false);
        }
        return ToolReply.Result(new { vmId, writeApplied = true, verified = result.Matches, readback = result.Values,
            warning = result.Matches ? null : L.Get("Vm_VerifySettings"), write.RequiresRestart, write.RestartReasons, write.Steps });
    }

    [CoreBinding(typeof(VmProcessorService), nameof(VmProcessorService.GetVmProcessorAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_processor_get", Title = "Get VM Processor Settings", ReadOnly = true, OpenWorld = false)]
    [Description("Read virtual processor configuration. Reservation and Limit use 0.001% units where 100000 equals 100%.")]
    public Task<CallToolResult> ProcessorGet(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmProcessorService.GetVmProcessorAsync(await RequireScopedVmIdAsync(vmId))));

    [CoreBinding(typeof(VmProcessorService), nameof(VmProcessorService.SetVmProcessorAsync), typeof(Guid), typeof(VmProcessorSettings), typeof(IReadOnlyCollection<string>))]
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
        var write = await VmProcessorService.SetVmProcessorAsync(await RequireScopedVmIdAsync(vmId, write: true), settings, changed);
        if (!write.Success) return ToolReply.From(write);
        return await VerifySettings(vmId, write, async () =>
        {
            var snapshot = await VmProcessorService.GetVmProcessorAsync(await RequireScopedVmIdAsync(vmId));
            if (!snapshot.HasData) return (null, false);
            var actual = snapshot.Data.Values;
            return (new { actual.Count, actual.Reservation, actual.Limit, actual.RelativeWeight,
                actual.ExposeVirtualizationExtensions, actual.CompatibilityForMigrationEnabled },
                (!count.HasValue || actual.Count == settings.Count) &&
                (!reservation.HasValue || actual.Reservation == settings.Reservation) &&
                (!limit.HasValue || actual.Limit == settings.Limit) &&
                (!relativeWeight.HasValue || actual.RelativeWeight == settings.RelativeWeight) &&
                (!exposeVirtualizationExtensions.HasValue || actual.ExposeVirtualizationExtensions == settings.ExposeVirtualizationExtensions) &&
                (!compatibilityForMigrationEnabled.HasValue || actual.CompatibilityForMigrationEnabled == settings.CompatibilityForMigrationEnabled));
        });
    });

    [CoreBinding(typeof(VmPowerService), nameof(VmPowerService.ExecuteControlActionAsync), typeof(Guid), typeof(VmPowerAction))]
    [McpServerTool(Name = "vm_power", Title = "Control VM Power State", Destructive = true, OpenWorld = false)]
    [Description("Execute an explicit power transition: Start, Stop (graceful shutdown), Restart, Save, Suspend, or TurnOff (hard power off).")]
    public Task<CallToolResult> Power(Guid vmId, VmPowerAction action, int timeoutSeconds = 60, string credentialRef = "admin",
        CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (timeoutSeconds is < 1 or > 3600) throw new ArgumentException(L.Get("Access_InvalidArgs"));
        await RequireScopedVmIdAsync(vmId, cancellationToken, write: true);
        if (action == VmPowerAction.Stop && conditions != null)
            return await conditions.ShutdownAsync(vmId, credentialRef, timeoutSeconds, cancellationToken);
        var result = await VmPowerService.ExecuteControlActionAsync(vmId, action);
        if (!result.Success) return ToolReply.From(result);
        return await ReadBackPowerAsync(vmId, action, async token =>
        {
            await scopeGuard.DemandVmIdAsync(vmId, token);
            await queryGate.WaitAsync(token);
            try
            {
                var current = await query.QueryAsync(new VmQueryRequest([VmIdentityFields.State], [vmId]), token);
                if (!current.Success) return null;
                var row = current.Data?.VirtualMachines.FirstOrDefault(r => Guid.TryParse(r.Key, out var id) && id == vmId);
                var cell = row?.Get(VmIdentityFields.State);
                return cell is { HasValue: true } ? cell.Value : null;
            }
            finally { queryGate.Release(); }
        }, result);
    });

    internal static async Task<CallToolResult> ReadBackPowerAsync(Guid vmId, VmPowerAction action,
        Func<CancellationToken, Task<VmState?>> read, ApiResponse result, int intervalMs = 400)
    {
        VmState? observed = null;
        bool verified = false, restarting = false;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                if (attempt > 0) await Task.Delay(intervalMs, timeout.Token);
                observed = await read(timeout.Token);
                // A running guest alone cannot prove a restart.
                restarting |= observed is VmState.ForceRestarting or VmState.PoweredOff or VmState.Starting;
                verified = action switch
                {
                    VmPowerAction.Start => observed == VmState.Running,
                    VmPowerAction.Restart => restarting && observed == VmState.Running,
                    VmPowerAction.Stop or VmPowerAction.TurnOff => observed == VmState.PoweredOff,
                    VmPowerAction.Save => observed is VmState.Saved or VmState.FastSaved,
                    VmPowerAction.Suspend => observed == VmState.Suspended,
                    _ => false
                };
                if (verified) break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { observed = null; }
        return ToolReply.Result(new
        {
            vmId, action = action.ToString(), writeApplied = true, verified,
            powerState = observed?.ToString(), powerStatus = FormatVmState(observed),
            facts = verified && action == VmPowerAction.Start ? L.Get("Flow_Startup") : null,
            next = verified ? L.Get("Flow_Done") : L.Get("Named_Verify"),
            result.RequiresRestart, result.RestartReasons, result.Steps
        });
    }

    [CoreBinding(typeof(VmEditService), nameof(VmEditService.RenameVmAsync), typeof(Guid), typeof(string))]
    [McpServerTool(Name = "vm_rename", Title = "Rename Virtual Machine", Destructive = true, Idempotent = true, OpenWorld = false)]
    [Description("Locate a virtual machine by its stable GUID and rename it.")]
    public Task<CallToolResult> Rename(Guid vmId, string newName) => ToolReply.Run(async () =>
    {
        Guid valid = await RequireScopedVmIdAsync(vmId, write: true);
        scopeGuard.DemandWriteName(newName);
        return ToolReply.From(await VmEditService.RenameVmAsync(valid, newName));
    });

    [CoreBinding(typeof(VmCreateService), nameof(VmCreateService.GetCreationOptionsAsync))]
    [McpServerTool(Name = "vm_creation_options", Title = "Get VM Creation Options", ReadOnly = true, OpenWorld = false)]
    [Description("Read host default VM/VHD paths, supported configuration versions, isolation modes, and virtual switches before calling vm_create.")]
    public static Task<CallToolResult> CreationOptions() => ToolReply.Management(async () => ToolReply.From(await VmCreateService.GetCreationOptionsAsync()));

    [CoreBinding(typeof(VmCreateService), nameof(VmCreateService.CreateVirtualMachineAsync), typeof(VmCreationParameters), typeof(IProgress<VmCreationProgress>))]
    [McpServerTool(Name = "vm_create", Title = "Create Virtual Machine", Destructive = true, OpenWorld = false)]
    [Description("Create a virtual machine after checking vm_creation_options. Path is the configuration root, MemoryMiB is in MiB, DiskSizeGiB is in GiB, DiskMode is 0 (new), 1 (existing), or 2 (attach later). SwitchId takes a switch GUID or null for disconnected.")]
    public Task<CallToolResult> Create(
        [Description("Core VM creation parameters populated according to user requirements and host capabilities.")] VmCreationParameters parameters) => ToolReply.Run(async () =>
    {
        ArgumentNullException.ThrowIfNull(parameters);
        ToolReply.RequireAdministrator();
        scopeGuard.DemandWriteName(parameters.Name);
        if (scopeGuard.IsWriteRestricted && !string.IsNullOrWhiteSpace(parameters.Name))
        {
            string trimmedName = parameters.Name.Trim();
            bool renamedAllowed = true;
            try { scopeGuard.DemandWriteName($"{trimmedName} (2)"); }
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
        if (launch?.AllowedVhdPaths is { } roots && (parameters.DiskMode == 0 || parameters.DiskMode == 1 && parameters.CreateDifferencingDisk))
        {
            string root = parameters.StoreNewDisksWithVm ? parameters.Path :
                parameters.DiskMode == 0 ? parameters.VhdPath : parameters.DifferencingDiskRoot;
            LocalFilePaths.ValidateIsoSource(string.IsNullOrWhiteSpace(root) ? parameters.Path : root, roots);
            LocalFilePaths.ValidateIsoSource(parameters.GetDiskPath(parameters.Name)!, roots);
        }
        var result = await VmCreateService.CreateVirtualMachineAsync(parameters);
        return ToolReply.Result(result, !result.Success);
    });

    [CoreBinding(typeof(VmDeleteService), nameof(VmDeleteService.PreviewPurgeAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_delete_preview", Title = "Preview VM File Purge", ReadOnly = true, OpenWorld = false)]
    [Description("Preview configuration files, virtual disks, and retained shared paths that vm_purge would remove or preserve.")]
    public Task<CallToolResult> DeletePreview(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmDeleteService.PreviewPurgeAsync(await RequireScopedVmIdAsync(vmId))));

    [CoreBinding(typeof(VmDeleteService), nameof(VmDeleteService.DeleteVmAsync), typeof(string), typeof(Guid))]
    [McpServerTool(Name = "vm_unregister", Title = "Unregister VM (Keep Disks)", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM identified by vmId while keeping its virtual disk files.")]
    public Task<CallToolResult> Unregister(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        var result = await VmDeleteService.DeleteVmAsync(displayName, await RequireScopedVmIdAsync(vmId, write: true));
        return ToolReply.Result(result, !result.Success);
    });

    [CoreBinding(typeof(VmDeleteService), nameof(VmDeleteService.PurgeVmAsync), typeof(string), typeof(Guid))]
    [McpServerTool(Name = "vm_purge", Title = "Purge VM and Owned Files", Destructive = true, OpenWorld = false)]
    [Description("Unregister the VM and delete configuration and disk files exclusively owned by it. Inspect vm_delete_preview and confirm scope with the user first.")]
    public Task<CallToolResult> Purge(Guid vmId, string displayName) => ToolReply.Run(async () =>
    {
        if (launch?.AllowedVhdPaths != null) throw new UnauthorizedAccessException(L.Get("Scope_VhdRoots"));
        var result = await VmDeleteService.PurgeVmAsync(displayName, await RequireScopedVmIdAsync(vmId, write: true));
        return ToolReply.Result(result, !result.Success);
    });

    [CoreBinding(typeof(VmNetworkService), nameof(VmNetworkService.GetNetworkAdaptersAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_network_adapters", Title = "Get VM Network Adapters", ReadOnly = true, OpenWorld = false)]
    [Description("Read VM network adapter identities, switch connections, and IP configuration.")]
    public Task<CallToolResult> Network(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmNetworkService.GetNetworkAdaptersAsync(await RequireScopedVmIdAsync(vmId))));

    [CoreBinding(typeof(VmNetworkService), nameof(VmNetworkService.GetNetworkAdaptersAsync), typeof(Guid))]
    [McpServerTool(Name = "vm_network_adapters", Destructive = true, Idempotent = true, OpenWorld = false)]
    public Task<CallToolResult> NetworkSettings(Guid vmId, Guid? adapterId = null, bool? macSpoofingAllowed = null,
        int timeoutSeconds = 30, CancellationToken cancellationToken = default) => ToolReply.Run(async () =>
    {
        if (adapterId.HasValue != macSpoofingAllowed.HasValue || adapterId == Guid.Empty || timeoutSeconds is < 1 or > 3600)
            return ToolReply.Error(L.Get("Access_InvalidArgs"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        if (adapterId == null) return await Network(vmId).WaitAsync(deadline.Token);
        if (launch?.ReadOnly != false) throw new UnauthorizedAccessException(L.Get("Policy_ReadOnlyBlocked"));
        await RequireScopedVmIdAsync(vmId, deadline.Token, write: true);
        var before = await VmNetworkService.GetNetworkAdaptersAsync(vmId).WaitAsync(deadline.Token);
        if (!before.HasData) return ToolReply.From(before);
        var adapter = before.Data.SingleOrDefault(a => a.DeviceId == adapterId);
        if (adapter == null) return ToolReply.Error(L.Get("Access_InvalidArgs"));
        adapter.MacSpoofingAllowed = macSpoofingAllowed!.Value;
        deadline.Token.ThrowIfCancellationRequested();
        var write = await VmNetworkService.ApplySecuritySettingsAsync(vmId, adapter, [nameof(adapter.MacSpoofingAllowed)]);
        if (!write.Success) return ToolReply.From(write);
        var current = await VmNetworkService.GetNetworkAdaptersAsync(vmId).WaitAsync(deadline.Token);
        var actual = current.Data?.SingleOrDefault(a => a.DeviceId == adapterId);
        bool verified = actual?.MacSpoofingAllowed == macSpoofingAllowed;
        return ToolReply.Result(new { vmId, adapterId, writeApplied = true, verified, actual = actual?.MacSpoofingAllowed }, !verified);
    });

    [McpServerTool(Name = "vm_checkpoints", Title = "Get Raw VM Snapshot Nodes", ReadOnly = true, OpenWorld = false)]
    [Description("Read raw Core snapshot nodes (prefer vm_checkpoint_list and its create/apply/delete tools for routine checkpoint workflows).")]
    public Task<CallToolResult> Checkpoints(Guid vmId) => ToolReply.Run(async () =>
        ToolReply.From(await VmCheckpointService.GetCheckpointNodesAsync(await RequireScopedVmIdAsync(vmId))));
}
