using System.ComponentModel;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ExHyperV.Mcp.Tools;

[McpServerToolType]
public sealed class CompactVmTools(VmTools vm, VmCheckpointCoordinator checkpoints, VmScopeGuard scope, VmQueryService query, InvocationJournal journal, McpLaunchOptions launch)
{
    private readonly bool namedWrites = !launch.ReadOnly &&
        launch.Tools?.Any(t => t is "vm_set_cpu" or "vm_set_memory" or "vm_start" or "vm_create_checkpoint") == true;

    [McpServerTool(Name = "vm_inspect", Title = "Inspect VMs", ReadOnly = true, OpenWorld = false)]
    [Description("List visible VMs or inspect one by exact name including checkpoints.")]
    public Task<CallToolResult> Inspect(string? name = null, CancellationToken cancellationToken = default) =>
        Execute(name, false, null, null, cancellationToken);

    [McpServerTool(Name = "vm_resize", Title = "Resize a stopped VM", Destructive = true, OpenWorld = false)]
    [Description("Change startup memory or CPU count on one powered-off VM by exact name and verify.")]
    public Task<CallToolResult> Resize(string name, long? startupMiB = null, int? cpuCount = null,
        CancellationToken cancellationToken = default) => Execute(name, true, startupMiB, cpuCount, cancellationToken);

    [McpServerTool(Name = "vm_set_memory", Title = "Set startup memory", Destructive = true, OpenWorld = false)]
    [Description("Set and verify startup memory on one stopped VM.")]
    public Task<CallToolResult> SetMemory(string name, long startupMiB, CancellationToken cancellationToken = default) =>
        Execute(name, true, startupMiB, null, cancellationToken);

    [McpServerTool(Name = "vm_set_cpu", Title = "Set CPU count", Destructive = true, OpenWorld = false)]
    [Description("Set and verify CPU count on one stopped VM.")]
    public Task<CallToolResult> SetCpu(string name, int cpuCount, CancellationToken cancellationToken = default) =>
        Execute(name, true, null, cpuCount, cancellationToken);

    [McpServerTool(Name = "vm_start", Title = "Start VM by name", Destructive = true, OpenWorld = false)]
    [Description("Start a stopped VM and verify power state.")]
    public Task<CallToolResult> Start(string name, CancellationToken cancellationToken = default) =>
        Execute(name, true, null, null, cancellationToken, start: true);

    [McpServerTool(Name = "vm_create_checkpoint", Title = "Create checkpoint by name", Destructive = true, OpenWorld = false)]
    [Description("Create and verify a named VM checkpoint.")]
    public Task<CallToolResult> CreateCheckpoint(string name, string checkpointName, CancellationToken cancellationToken = default) =>
        Execute(name, true, null, null, cancellationToken, checkpointName: checkpointName ?? "");

    private async Task<CallToolResult> SaveCheckpoint(Guid id, string checkpointName)
    {
        string label = checkpointName.Trim();
        if (label.Length is 0 or > 100) throw new ArgumentException(L.Get("Cp_NameLengthRange"));
        await scope.DemandWriteAsync(id);
        journal.BindTarget(id, "checkpoint");
        return await VmCheckpointTools.CreateVerifiedAsync(checkpoints, id, label, requireUniqueName: true);
    }

    private Task<CallToolResult> StartAndCheck(Guid id)
    {
        journal.BindTarget(id, "power");
        return vm.Power(id, VmPowerAction.Start);
    }

    private static string? Facts(VmState? state, object? memory, object? cpus) =>
        memory == null || cpus == null || state == null ? null :
            L.Format("Inspect_Facts", state == VmState.PoweredOff ? L.Get("Inspect_Off") : VmTools.FormatVmState(state), memory, cpus);

    private Task<CallToolResult> Execute(string? name, bool write, long? startupMiB, int? cpuCount,
        CancellationToken cancellationToken, bool start = false, string? checkpointName = null) => ToolReply.Run(async () =>
    {
        if (startupMiB is <= 0 || cpuCount is <= 0) throw new ArgumentException(L.Get("Resize_Positive"));
        if (write && !start && checkpointName == null && startupMiB.HasValue == cpuCount.HasValue)
            throw new ArgumentException(L.Get("Resize_One"));
        if ((write || name != null) && (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['*', '?']) >= 0))
            throw new ArgumentException(L.Get("Resize_Unique"));

        ToolReply.RequireAdministrator();
        string[] fields = ["Identity.Name", "Identity.State", "Memory.Startup", "Processor.Count"];
        var result = await query.QueryAsync(new VmQueryRequest(fields.Select(f => VmQueryFields.Find(f)!).ToArray(), null), cancellationToken);
        if (!result.Success || result.Data == null) return ToolReply.From(result);
        var matches = scope.FilterRows(result.Data.VirtualMachines)
            .Where(r => name == null || string.Equals(r.Get(VmIdentityFields.Name)?.Value, name, StringComparison.OrdinalIgnoreCase))
            .Select(r => new
            {
                vmId = Guid.Parse(r.Key),
                name = r.Get(VmIdentityFields.Name)?.Value,
                powerState = r.Get(VmIdentityFields.State) is { HasValue: true } state ? state.Value : (VmState?)null,
                startupMiB = VmTools.ReadQueryCell(r, "Memory.Startup"),
                cpuCount = VmTools.ReadQueryCell(r, "Processor.Count")
            }).ToArray();
        if (name == null && matches.Length != 1) return ToolReply.Result(new
        {
            total = matches.Length, hint = L.Get("Inspect_ListOnly"),
            vms = matches.Select(m => new { facts = Facts(m.powerState, m.startupMiB, m.cpuCount), m.vmId, m.name, powerStatus = VmTools.FormatVmState(m.powerState),
                powerState = m.powerState?.ToString(), m.startupMiB, m.cpuCount })
        });
        if (matches.Length != 1) return ToolReply.Error(L.Get("Resize_Unique"));

        var target = matches[0];
        if (!write) await scope.DemandVmIdAsync(target.vmId, cancellationToken);
        if (write)
        {
            await scope.DemandWriteAsync(target.vmId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (checkpointName != null) return await SaveCheckpoint(target.vmId, checkpointName);
            if (target.powerState != VmState.PoweredOff)
                return ToolReply.Error(L.Get("Resize_Off"));
            if (start) return await StartAndCheck(target.vmId);
            journal.BindTarget(target.vmId, startupMiB.HasValue ? "startupMiB" : "cpuCount");
            cancellationToken.ThrowIfCancellationRequested();
            var resultWrite = startupMiB.HasValue ? await vm.MemorySet(target.vmId, startupMiB) : await vm.ProcessorSet(target.vmId, cpuCount);
            if (resultWrite.IsError == true || resultWrite.StructuredContent is not { } payload ||
                !payload.TryGetProperty("verified", out var flag) || flag.ValueKind != System.Text.Json.JsonValueKind.True)
                return resultWrite;
            var enriched = System.Text.Json.Nodes.JsonNode.Parse(payload.GetRawText())!.AsObject();
            enriched["facts"] = startupMiB.HasValue
                    ? L.Format("Named_ConfirmedMemory", startupMiB.Value) : L.Format("Named_ConfirmedCpu", cpuCount!.Value);
            enriched["next"] = L.Get("Flow_Done");
            return ToolReply.Result(enriched);
        }

        var last = journal.LatestResize(target.vmId);
        var snapshots = await checkpoints.ListAsync(target.vmId);
        var adapters = await VmNetworkService.GetNetworkAdaptersAsync(target.vmId);
        var network = adapters.Success ? adapters.Data : null;
        var connected = network?.Count(a => a.IsConnected);
        var count = snapshots.Success ? snapshots.Data?.SnapshotCount : null;
        var facts = Facts(target.powerState, target.startupMiB, target.cpuCount);
        var labels = snapshots.Success ? snapshots.Data?.Nodes.Where(n => !n.IsLogicalNode).Select(n => n.Name).ToArray() : null;
        var details = new
        {
            facts = count.HasValue ? (facts + " " + L.Format("Inspect_Snapshots", count.Value)).Trim() : facts,
            checkpointNames = labels,
            networkStatus = network == null ? L.Get("Inspect_NetworkUnknown") :
                L.Format("Inspect_Network", network.Count, connected.GetValueOrDefault()) +
                (connected == 0 ? L.Get("Inspect_NetworkNone") : ""),
            adapterCount = network?.Count, connectedCount = connected,
            target.vmId, target.name, powerStatus = VmTools.FormatVmState(target.powerState),
            powerState = target.powerState?.ToString(), target.startupMiB, target.cpuCount,
            latestResize = last == null ? null : new
            {
                receiptId = last.Id, field = last.ResizeField, state = last.State, startedAt = last.StartedAt,
                endedAt = last.EndedAt, retryAllowed = false
            },
            snapshotCount = count,
            checkpointWarning = count.HasValue ? null : L.Get("Cp_NodesQueryFailed"),
            next = namedWrites ? L.Get("Flow_Next") : null
        };
        return name == null ? ToolReply.Result(new { total = 1, vms = new[] { details } }) : ToolReply.Result(details);
    });
}
