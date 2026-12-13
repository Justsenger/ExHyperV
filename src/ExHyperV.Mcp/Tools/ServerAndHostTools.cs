using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class ServerAndHostTools(McpLaunchOptions launch, InvocationJournal journal, PersistentTaskStore tasks, VmScopeGuard? scopeGuard = null)
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web) { TypeInfoResolver = McpJson.ModelResolver };
    private readonly VmScopeGuard scopeGuard = scopeGuard ?? VmScopeGuard.Unrestricted;

    internal static bool IsCurrentProcessAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [McpServerTool(Name = "server_info", Title = "Inspect MCP Runtime Info", ReadOnly = true, OpenWorld = false)]
    [Description("Return MCP and Core assembly versions, active language, Windows architecture, elevation state, and process ID.")]
    public CallToolResult Info()
    {
        return ToolReply.Result(new
        {
            transport = launch.Transport,
            authentication = launch.Authentication,
            language = L.CurrentLanguageCode,
            endpoint = launch.Transport == "http" ? "/mcp" : null,
            stateScope = "process",
            processId = Environment.ProcessId,
            responseContract = 2,
            readOnly = launch.ReadOnly,
            profile = launch.Profile,
            loading = launch.Loading,
            access = launch.Access,
            capabilityCount = launch.Definitions.Count,
            availableTools = ToolRegistry.Create(launch).Select(tool => tool.ProtocolTool.Name).ToArray(),
            vmScopeRestricted = launch.HasVmAllowlist,
            toolsets = launch.Toolsets,
            version = typeof(ServerAndHostTools).Assembly.GetName().Version?.ToString(),
            coreVersion = typeof(VmQueryService).Assembly.GetName().Version?.ToString(),
            coreModuleId = typeof(VmQueryService).Module.ModuleVersionId,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            isAdministrator = IsCurrentProcessAdministrator()
        });
    }

    [McpServerTool(Name = "server_requests", Title = "List Request Receipts", ReadOnly = true, OpenWorld = false)]
    [Description("List durable mutation request receipts for the current Windows user. Cross-process receipts are for state reconciliation only, handles belong to the originating process.")]
    public Task<CallToolResult> Requests(int offset = 0, int limit = 50, CancellationToken cancellationToken = default,
        [Description("Find a receipt by its original requestKey after reconnecting.")] string? lookupKey = null) => ToolReply.Run(async () =>
    {
        if (!scopeGuard.IsRestricted)
            return ToolReply.Result(journal.List(offset, limit, lookupKey));

        if (offset < 0 || limit is < 1 or > 100)
            throw new ArgumentException(L.Get("Api_OffsetLimit100"));

        var allowedCache = new Dictionary<Guid, bool>();
        var allowedEntries = new List<JsonElement>();
        int pageOffset = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            JsonElement page = McpJson.Element(journal.List(pageOffset, 100, lookupKey), WebJson);
            int total = page.TryGetProperty("total", out var totalProp) ? totalProp.GetInt32() : 0;
            if (!page.TryGetProperty("entries", out var entriesProp) || entriesProp.ValueKind != JsonValueKind.Array)
                break;

            int countInPage = 0;
            foreach (JsonElement entry in entriesProp.EnumerateArray())
            {
                countInPage++;
                if (await IsReceiptAllowedAsync(entry, allowedCache, cancellationToken))
                    allowedEntries.Add(entry.Clone());
            }

            pageOffset += countInPage;
            if (countInPage < 100 || pageOffset >= total)
                break;
        }

        return ToolReply.Result(new
        {
            total = allowedEntries.Count,
            offset,
            entries = allowedEntries.Skip(offset).Take(limit).ToArray()
        });
    });

    private async Task<bool> IsReceiptAllowedAsync(JsonElement entry, Dictionary<Guid, bool> allowedCache, CancellationToken cancellationToken)
    {
        if (!entry.TryGetProperty("resourceIds", out var resourceIds) || resourceIds.ValueKind != JsonValueKind.Object)
            return true;

        foreach (JsonProperty prop in resourceIds.EnumerateObject())
        {
            if (!prop.Name.Equals("vmId", StringComparison.OrdinalIgnoreCase))
                continue;

            string? raw = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : prop.Value.ToString();
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            if (!Guid.TryParse(raw, out Guid vmId) || vmId == Guid.Empty)
                return false;

            if (!allowedCache.TryGetValue(vmId, out bool allowed))
            {
                allowed = scopeGuard.IsVmAllowed(vmId, null);
                if (!allowed)
                {
                    try
                    {
                        await scopeGuard.DemandVmIdAsync(vmId, cancellationToken);
                        allowed = true;
                    }
                    catch (UnauthorizedAccessException)
                    {
                        allowed = false;
                    }
                    catch (ArgumentException)
                    {
                        allowed = false;
                    }
                }
                allowedCache[vmId] = allowed;
            }
            if (!allowed)
                return false;
        }
        return true;
    }

    [McpServerTool(Name = "server_request_release", Title = "Release Finished Request Receipt", Destructive = false, OpenWorld = false)]
    [Description("Delete a completed request receipt so its requestKey can be reused. Running, accepted, or unverified receipts require verified=true after checking actual resource state.")]
    public CallToolResult ReleaseRequest(string id, [Description("Confirm that actual resource state has been verified so an interrupted receipt can be removed.")] bool verified = false)
    {
        journal.Forget(id, verified);
        return ToolReply.Result(new { released = true, id });
    }

    [McpServerTool(Name = "server_task_release", Title = "Release Finished Protocol Task", Destructive = false, OpenWorld = false)]
    [Description("Remove a finished MCP Tasks record after reading its result. Cross-process interrupted tasks require verified=true after checking actual resource state. Underlying Core operations and handles remain managed via core_operation_status and core_object_release.")]
    public CallToolResult ReleaseTask(string taskId, [Description("Confirm that actual resource state has been verified so an interrupted cross-process task record can be removed.")] bool verified = false)
    {
        tasks.Release(taskId, verified, readOnlyMode: launch.ReadOnly);
        return ToolReply.Result(new { released = true, taskId });
    }

    [CoreBinding(typeof(HyperVHostService), nameof(HyperVHostService.GetHyperVDiagnosticsAsync))]
    [McpServerTool(Name = "host_hyperv_status", Title = "Check Hyper-V Status", ReadOnly = true, OpenWorld = false)]
    [Description("Check hypervisor, VMMS service, and WMI readiness in order, returning staged Core diagnostics, first issue, and raw errors.")]
    public static Task<CallToolResult> HyperVStatus() => ToolReply.Run(async () =>
    {
        var status = await HyperVHostService.GetHyperVDiagnosticsAsync();
        return ToolReply.Result(new
        {
            status.IsReady,
            status.IsInstalled,
            status.StatusText,
            isAdministrator = IsCurrentProcessAdministrator(),
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            architectureMismatch = RuntimeInformation.OSArchitecture != RuntimeInformation.ProcessArchitecture,
            diagnostics = status
        });
    });

    [CoreBinding(typeof(HostSystemInfoService), nameof(HostSystemInfoService.GetSystemInfoAsync))]
    [McpServerTool(Name = "host_system_info", Title = "Get Host System Info", ReadOnly = true, OpenWorld = false)]
    [Description("Read host OS, CPU model, and physical memory summary cached in-process by Core.")]
    public static Task<CallToolResult> SystemInfo() => ToolReply.Run(async () =>
        ToolReply.Result(await HostSystemInfoService.GetSystemInfoAsync()));

    [CoreBinding(typeof(HostDiskService), nameof(HostDiskService.GetHostDisksAsync))]
    [McpServerTool(Name = "host_disks", Title = "List Host Disks", ReadOnly = true, OpenWorld = false)]
    [Description("List physical host disks, identities, and operational status.")]
    public Task<CallToolResult> Disks(CancellationToken cancellationToken = default) => ToolReply.Management(async () =>
    {
        var response = await HostDiskService.GetHostDisksAsync();
        if (!response.Success || response.Data is null || scopeGuard is not { IsRestricted: true })
            return ToolReply.From(response);
        var scoped = await RedactAssignedDiskStatusesAsync(response.Data, scopeGuard, cancellationToken);
        return ToolReply.From(ApiResponse<List<HostDiskInfo>>.Ok(scoped));
    });

    internal static async Task<List<HostDiskInfo>> RedactAssignedDiskStatusesAsync(
        IReadOnlyList<HostDiskInfo> disks,
        VmScopeGuard guard,
        CancellationToken cancellationToken = default)
    {
        if (!guard.IsRestricted || disks.Count == 0)
            return disks as List<HostDiskInfo> ?? [.. disks];

        string systemStatus = ExHyperV.Properties.Resources.Storage_DiskStatus_System;
        string assignedTemplate = ExHyperV.Properties.Resources.Storage_DiskStatus_Assigned;
        int placeholderIndex = assignedTemplate.IndexOf("{0}", StringComparison.Ordinal);
        string prefix = placeholderIndex >= 0 ? assignedTemplate[..placeholderIndex] : string.Empty;
        string suffix = placeholderIndex >= 0 ? assignedTemplate[(placeholderIndex + 3)..] : string.Empty;
        string redactedStatus = string.Format(assignedTemplate, L.Get("Scope_RestrictedVmName"));

        var result = new List<HostDiskInfo>(disks.Count);
        foreach (var disk in disks)
        {
            if (disk.CanPassthrough || string.Equals(disk.Status, systemStatus, StringComparison.Ordinal))
            {
                result.Add(disk);
                continue;
            }

            bool allowed = false;
            if (placeholderIndex >= 0
                && disk.Status.Length >= prefix.Length + suffix.Length
                && disk.Status.StartsWith(prefix, StringComparison.Ordinal)
                && disk.Status.EndsWith(suffix, StringComparison.Ordinal))
            {
                string vmName = disk.Status.Substring(prefix.Length, disk.Status.Length - prefix.Length - suffix.Length);
                allowed = await guard.IsVmNameAllowedAsync(vmName, cancellationToken).ConfigureAwait(false);
            }

            result.Add(allowed
                ? disk
                : new HostDiskInfo
                {
                    Number = disk.Number,
                    FriendlyName = disk.FriendlyName,
                    SizeGiB = disk.SizeGiB,
                    SizeBytes = disk.SizeBytes,
                    UniqueId = disk.UniqueId,
                    SerialNumber = disk.SerialNumber,
                    Status = redactedStatus,
                    IsOffline = disk.IsOffline,
                    UsedBytes = disk.UsedBytes,
                    VolumePaths = disk.VolumePaths,
                    CanPassthrough = disk.CanPassthrough
                });
        }
        return result;
    }

    [CoreBinding(typeof(HostDiskService), nameof(HostDiskService.GetHostOpticalDrivesAsync))]
    [McpServerTool(Name = "host_optical_drives", Title = "List Host Optical Drives", ReadOnly = true, OpenWorld = false)]
    [Description("List physical optical/DVD drives on the host.")]
    public static Task<CallToolResult> OpticalDrives() => ToolReply.Management(async () => ToolReply.From(await HostDiskService.GetHostOpticalDrivesAsync()));

    [CoreBinding(typeof(HostGpuService), nameof(HostGpuService.GetHostGpusAsync))]
    [McpServerTool(Name = "host_gpus", Title = "List Host GPUs", ReadOnly = true, OpenWorld = false)]
    [Description("Read host GPU InstanceId, driver version, and IsPartitionable capability used by GPU-PV deployment.")]
    public static Task<CallToolResult> Gpus() => ToolReply.Management(async () => ToolReply.From(await HostGpuService.GetHostGpusAsync()));

    [CoreBinding(typeof(VmNetworkService), nameof(VmNetworkService.GetAvailableSwitchesAsync))]
    [McpServerTool(Name = "host_switches", Title = "List Virtual Switches", ReadOnly = true, OpenWorld = false)]
    [Description("Read available Hyper-V virtual switches mapped from GUID to display name. Use switch GUIDs when creating or connecting adapters.")]
    public static Task<CallToolResult> Switches() => ToolReply.Management(async () => ToolReply.From(await VmNetworkService.GetAvailableSwitchesAsync()));
}
