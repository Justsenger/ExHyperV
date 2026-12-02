using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Principal;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Services;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class ServerAndHostTools(McpLaunchOptions launch, InvocationJournal journal, PersistentTaskStore tasks)
{
    [McpServerTool(Name = "server_info", Title = "Inspect MCP Runtime Info", ReadOnly = true, OpenWorld = false)]
    [Description("Return MCP and Core assembly versions, active language, Windows architecture, elevation state, and process ID.")]
    public CallToolResult Info()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return ToolReply.Result(new
        {
            success = true,
            transport = launch.Transport,
            authentication = launch.Authentication,
            language = L.CurrentLanguageCode,
            endpoint = launch.Transport == "http" ? "/mcp" : null,
            stateScope = "process",
            processId = Environment.ProcessId,
            responseContract = 2,
            readOnly = launch.ReadOnly,
            profile = launch.Profile,
            vmScopeRestricted = launch.HasVmAllowlist,
            toolsets = launch.Toolsets,
            version = typeof(ServerAndHostTools).Assembly.GetName().Version?.ToString(),
            coreVersion = typeof(VmQueryService).Assembly.GetName().Version?.ToString(),
            coreModuleId = typeof(VmQueryService).Module.ModuleVersionId,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            isAdministrator = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)
        });
    }

    [McpServerTool(Name = "server_requests", Title = "List Request Receipts", ReadOnly = true, OpenWorld = false)]
    [Description("List durable mutation request receipts for the current Windows user. Cross-process receipts are for state reconciliation only, handles belong to the originating process.")]
    public CallToolResult Requests(int offset = 0, int limit = 50) => ToolReply.Result(journal.List(offset, limit));

    [McpServerTool(Name = "server_request_release", Title = "Release Finished Request Receipt", Destructive = false, OpenWorld = false)]
    [Description("Delete a completed request receipt so its requestKey can be reused. Running, accepted, or unverified receipts require verified=true after checking actual resource state.")]
    public CallToolResult ReleaseRequest(string id, [Description("Confirm that actual resource state has been verified so an interrupted receipt can be removed.")] bool verified = false)
    {
        journal.Forget(id, verified);
        return ToolReply.Result(new { success = true });
    }

    [McpServerTool(Name = "server_task_release", Title = "Release Finished Protocol Task", Destructive = false, OpenWorld = false)]
    [Description("Remove a finished MCP Tasks record after reading its result. Cross-process interrupted tasks require verified=true after checking actual resource state. Underlying Core operations and handles remain managed via core_operation_status and core_object_release.")]
    public CallToolResult ReleaseTask(string taskId, [Description("Confirm that actual resource state has been verified so an interrupted cross-process task record can be removed.")] bool verified = false)
    {
        tasks.Release(taskId, verified);
        return ToolReply.Result(new { success = true });
    }

    [McpServerTool(Name = "host_hyperv_status", Title = "Check Hyper-V Status", ReadOnly = true, OpenWorld = false)]
    [Description("Check hypervisor, VMMS service, and WMI readiness in order, returning staged Core diagnostics, first issue, and raw errors.")]
    public static Task<CallToolResult> HyperVStatus() => ToolReply.Run(async () =>
    {
        var status = await HyperVHostService.GetHyperVDiagnosticsAsync();
        return ToolReply.Result(new { success = true, status.IsReady, status.IsInstalled, status.StatusText, diagnostics = status });
    });

    [McpServerTool(Name = "host_system_info", Title = "Get Host System Info", ReadOnly = true, OpenWorld = false)]
    [Description("Read host OS, CPU model, and physical memory summary cached in-process by Core.")]
    public static Task<CallToolResult> SystemInfo() => ToolReply.Run(async () =>
        ToolReply.Result(new { success = true, data = await HostSystemInfoService.GetSystemInfoAsync() }));

    [McpServerTool(Name = "host_disks", Title = "List Host Disks", ReadOnly = true, OpenWorld = false)]
    [Description("List physical host disks, identities, and operational status.")]
    public static Task<CallToolResult> Disks() => ToolReply.Management(async () => ToolReply.From(await HostDiskService.GetHostDisksAsync()));

    [McpServerTool(Name = "host_optical_drives", Title = "List Host Optical Drives", ReadOnly = true, OpenWorld = false)]
    [Description("List physical optical/DVD drives on the host.")]
    public static Task<CallToolResult> OpticalDrives() => ToolReply.Management(async () => ToolReply.From(await HostDiskService.GetHostOpticalDrivesAsync()));

    [McpServerTool(Name = "host_gpus", Title = "List Host GPUs", ReadOnly = true, OpenWorld = false)]
    [Description("Read host GPU InstanceId, driver version, and IsPartitionable capability used by GPU-PV deployment.")]
    public static Task<CallToolResult> Gpus() => ToolReply.Management(async () => ToolReply.From(await HostGpuService.GetHostGpusAsync()));

    [McpServerTool(Name = "host_switches", Title = "List Virtual Switches", ReadOnly = true, OpenWorld = false)]
    [Description("Read available Hyper-V virtual switches mapped from GUID to display name. Use switch GUIDs when creating or connecting adapters.")]
    public static Task<CallToolResult> Switches() => ToolReply.Management(async () => ToolReply.From(await VmNetworkService.GetAvailableSwitchesAsync()));

    [McpServerTool(Name = "vm_creation_options", Title = "Get VM Creation Options", ReadOnly = true, OpenWorld = false)]
    [Description("Read host default VM/VHD paths, supported configuration versions, isolation modes, and virtual switches before calling vm_create.")]
    public static Task<CallToolResult> CreationOptions() => ToolReply.Management(async () => ToolReply.From(await VmCreateService.GetCreationOptionsAsync()));
}
