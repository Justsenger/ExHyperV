using System.Text.Json;
using ExHyperV.Server.Api;
using ExHyperV.Server.Localization;

namespace ExHyperV.Server.Hosting;

internal interface ITelemetrySampler : IAsyncDisposable
{
    Task<object?> HostAsync(string metric, CancellationToken token);
    Task<IReadOnlyDictionary<Guid, object?>> VirtualMachinesAsync(string metric, Guid[] ids, CancellationToken token);
}

internal sealed record TelemetryRequest(bool Host, Guid[] VmIds, string[] Metrics, int IntervalMs = 1000)
{
    internal static readonly string[] Supported = ["cpu", "memory", "disk", "network", "gpu", "hostThreads"];
    internal TelemetryRequest Validate(LaunchOptions options)
    {
        if (VmIds == null || VmIds.Length > 256 || VmIds.Contains(Guid.Empty) || !Host && VmIds.Length == 0)
            throw new ArgumentException(L.Get("Telemetry_InvalidTargets"));
        if (Metrics is not { Length: > 0 } || Metrics.Except(Supported).Any()
            || !Host && Metrics.Contains("hostThreads"))
            throw new ArgumentException(L.Get("Telemetry_InvalidMetrics"));
        if (Host && !options.Toolsets.Contains("host")) throw new UnauthorizedAccessException(L.Get("Telemetry_HostToolsetRequired"));
        if (VmIds.Length > 0 && !options.Toolsets.Contains("vm")) throw new UnauthorizedAccessException(L.Get("Telemetry_VmToolsetRequired"));
        return this with { IntervalMs = Math.Clamp(IntervalMs, 500, 10000), VmIds = VmIds.Distinct().ToArray(), Metrics = Metrics.Distinct().ToArray() };
    }
}

internal static class TelemetrySocket
{
    internal static async Task Run(SocketPeer peer, LaunchOptions options, Func<ITelemetrySampler> create)
    {
        SocketWorker? worker = null;
        try
        {
            await peer.Receive(async body =>
            {
                var type = body.GetProperty("type").GetString();
                if (type == "ping") { await peer.Send(new { type = "pong" }); return; }
                if (type is not ("subscribe" or "unsubscribe")) throw new ArgumentException(L.Get("Telemetry_UnknownCommand"));
                var request = type == "subscribe" ? body.Deserialize(ServerSocketJsonContext.Default.TelemetryRequest)!.Validate(options) : null;
                if (worker != null) { await worker.DisposeAsync(); worker = null; }
                if (request == null) { await peer.Send(new { type = "unsubscribed" }); return; }
                await peer.Send(new { type = "subscribed", request.IntervalMs });
                worker = new(peer, async token =>
                {
                    token.ThrowIfCancellationRequested();
                    await using var sampler = create();
                    while (!token.IsCancellationRequested)
                    {
                        var sample = await Sample(sampler, request, token);
                        token.ThrowIfCancellationRequested();
                        await peer.Send(sample);
                        await Task.Delay(request.IntervalMs, token);
                    }
                });
            });
        }
        finally { if (worker != null) await worker.DisposeAsync(); }
    }

    private static async Task<object> Sample(ITelemetrySampler sampler, TelemetryRequest request, CancellationToken token)
    {
        var host = request.Host ? new Dictionary<string, object?>() : null;
        var vms = request.VmIds.ToDictionary(id => id, _ => new Dictionary<string, object?>());
        foreach (var metric in request.Metrics)
        {
            token.ThrowIfCancellationRequested();
            if (host != null)
            {
                try { host[metric] = Reading(await sampler.HostAsync(metric, token), L.Get("Telemetry_NoValidSample")); }
                catch (Exception error) when (!token.IsCancellationRequested) { host[metric] = Issue(error.Message); }
            }
            if (vms.Count == 0 || metric == "hostThreads") continue;
            token.ThrowIfCancellationRequested();
            try
            {
                var readings = await sampler.VirtualMachinesAsync(metric, request.VmIds, token);
                foreach (var (id, values) in vms) values[metric] = Reading(readings.GetValueOrDefault(id), L.Get("Telemetry_VmSampleMissing"));
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            { foreach (var values in vms.Values) values[metric] = Issue(error.Message); }
        }
        return new { type = "telemetry", timestamp = DateTimeOffset.UtcNow, host, vms };
    }

    private static object Reading(object? value, string missing)
    {
        if (value == null) return Issue(missing);
        // Finish each metric's serialization here so a bad counter cannot end the subscription.
        try { return ServerJson.SerializeToElement(value, SocketPeer.Json); }
        catch (Exception error) when (error is JsonException or ArgumentException or NotSupportedException)
        { return Issue(L.Get("Telemetry_MetricJsonError")); }
    }

    internal static object Issue(string message) => new { state = "Unavailable", issue = DisplayText.Clean(message) };
}
