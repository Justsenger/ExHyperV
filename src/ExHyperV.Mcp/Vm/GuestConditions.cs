using System.Diagnostics;
using System.Text.Json;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Localization;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using ModelContextProtocol.Protocol;

namespace ExHyperV.Mcp.Vm;

internal sealed record GuestState(Guid VmId, VmState PowerState, bool? Heartbeat = null, bool? Merging = null,
    int? MergePercent = null, string? OsVersion = null, string[]? IpAddresses = null,
    bool? ExecReady = null, JsonElement? Guest = null, string? ProbeError = null)
{
    internal bool Matches(string condition) => condition switch
    {
        "off" => PowerState == VmState.PoweredOff,
        "running" => PowerState == VmState.Running,
        "heartbeat" => PowerState == VmState.Running && Heartbeat == true,
        "merge-done" => Merging == false && PowerState != VmState.Unknown,
        "exec-ready" => ExecReady == true,
        "desktop-ready" => ExecReady == true && Guest?.GetProperty("desktopReady").GetBoolean() == true,
        _ => throw new ArgumentException(L.Get("Access_InvalidArgs"))
    };
}

public sealed class GuestConditions
{
    private readonly GuestSessions sessions;
    private readonly IHyperVKvpBridge kvp;
    private readonly VmScopeGuard scope;

    internal GuestConditions(GuestSessions sessions, IHyperVKvpBridge kvp, VmScopeGuard scope) =>
        (this.sessions, this.kvp, this.scope) = (sessions, kvp, scope);

    private async Task<GuestState> HostAsync(Guid vm, CancellationToken token)
    {
        await scope.DemandVmIdAsync(ToolReply.VmId(vm), token);
        var state = await WmiApi.QueryFirstAsync($"SELECT EnabledState,OperationalStatus FROM Msvm_ComputerSystem WHERE Name='{vm:D}'",
            row => (Power: VmMapper.MapState(Convert.ToUInt16(row["EnabledState"])),
                Merging: (row["OperationalStatus"] as ushort[])?.Contains((ushort)32772) == true)).WaitAsync(token);
        if (!state.HasData) return new(vm, VmState.Unknown);
        bool merging = state.Data.Merging || state.Data.Power == VmState.MergingDisks;
        int? progress = null;
        if (merging)
        {
            var job = await WmiApi.QueryFirstAsync($"ASSOCIATORS OF {{Msvm_ComputerSystem.Name='{vm:D}'}} WHERE AssocClass=Msvm_AffectedJobElement ResultClass=Msvm_ConcreteJob",
                row => Convert.ToInt32(row["PercentComplete"])).WaitAsync(token);
            if (job.HasData && job.Data is >= 0 and <= 100) progress = job.Data;
        }
        var hb = await WmiApi.QueryFirstAsync($"SELECT OperationalStatus FROM Msvm_HeartbeatComponent WHERE SystemName='{vm:D}'",
            row => (row["OperationalStatus"] as ushort[])?.FirstOrDefault() == 2).WaitAsync(token);
        Dictionary<string, string>? data = null;
        if (state.Data.Power == VmState.Running)
        {
            try { data = (await kvp.ReadAsync(vm, token).WaitAsync(token)).Intrinsic; }
            catch (Exception e) when (e is not OperationCanceledException) { CoreDiagnostics.Report("McpGuestKvpProbeFailed", TraceEventType.Verbose, error: e); }
        }
        string? Get(string key) => data?.GetValueOrDefault(key);
        string[]? addresses = null;
        if (state.Data.Power == VmState.Running)
        {
            var raw = new[] { Get("NetworkAddressIPv4"), Get("NetworkAddressIPv6") };
            addresses = raw.OfType<string>().SelectMany(v => v.Split([';', ',', ' ']))
                .Where(v => System.Net.IPAddress.TryParse(v, out _)).Distinct().ToArray();
            if (addresses.Length == 0)
            {
                var adapters = await VmNetworkService.GetNetworkAdaptersAsync(vm).WaitAsync(token);
                addresses = adapters.Data?.SelectMany(a => a.IpAddresses).Distinct().ToArray();
            }
        }
        return new(vm, state.Data.Power, hb.HasData ? hb.Data : null, merging, progress,
            Get("OSVersion") ?? Get("OSName"), addresses);
    }

    internal async Task<GuestState> ReadAsync(Guid vm, string credential, bool probe, CancellationToken token)
    {
        var host = await HostAsync(vm, token);
        if (!probe || host.PowerState != VmState.Running) return host;
        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
        attempt.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            var guest = await sessions.InvokeAsync(new(vm, credential), GuestCommands.Status, new { probe = true }, attempt.Token);
            return host with { ExecReady = true, Guest = guest };
        }
        catch (CredentialUnavailableException) { return host with { ProbeError = "CredentialUnavailable" }; }
        catch (InvalidOperationException) { return host with { ExecReady = false, ProbeError = "Unreachable" }; }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return host with { ExecReady = false, ProbeError = "ProbeTimeout" }; }
    }

    internal static async Task<CallToolResult> WaitAsync(string condition, Func<CancellationToken, Task<GuestState>> read,
        CancellationToken token, int interval = 1200, GuestState? initial = null)
    {
        GuestState? last = initial;
        try
        {
            while (true)
            {
                last = await read(token);
                if (last.ProbeError == "CredentialUnavailable") return GuestCredentials.Unavailable();
                if (last.Matches(condition)) return ToolReply.Result(new { satisfied = true, condition, last });
                await Task.Delay(interval, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return Timeout(last, condition);
        }
    }

    private static CallToolResult Timeout(GuestState? last, string condition) => ToolReply.Result(new
    {
        errorKind = "Timeout", error = L.Get("Guest_Timeout"), timedOut = true, satisfied = false, condition, last
    }, true);

    internal async Task<CallToolResult> ShutdownAsync(Guid vm, string credential, int seconds, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
        GuestState? last = null;
        try
        {
            var request = VmPowerService.ExecuteControlActionAsync(vm, VmPowerAction.Stop);
            while (true)
            {
                var sample = await ReadAsync(vm, credential, last?.Guest == null && seconds > 3, deadline.Token);
                last = sample with { Guest = sample.Guest ?? last?.Guest, ProbeError = sample.ProbeError ?? last?.ProbeError };
                if (request.IsCompleted)
                {
                    var reply = await request;
                    if (!reply.Success) return ToolReply.From(reply);
                    if (last.Matches("off")) return ToolReply.Result(new { vmId = vm, action = "Stop", writeApplied = true,
                        verified = true, powerState = last.PowerState, reply.RequiresRestart, reply.RestartReasons, reply.Steps });
                }
                await Task.Delay(500, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return ToolReply.Result(new { vmId = vm, action = "Stop", verified = false, timedOut = true,
                errorKind = "Timeout", error = L.Get("Guest_Timeout"), last, blockers = last?.Guest, forced = false }, true);
        }
    }
}
