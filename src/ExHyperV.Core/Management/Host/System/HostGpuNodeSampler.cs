using System.Diagnostics;
using ExHyperV.Tools;

namespace ExHyperV.Services;

/// <summary>Join the adapter's WDDM inventory to process counters without collapsing distinct nodes.</summary>
internal sealed class HostGpuNodeSampler
{
    private IReadOnlyList<HostGpuEngineName> inventory = [];
    private long? refreshed;
    private readonly Dictionary<(uint High, uint Low, uint Node), (long Timestamp, long Running)> baselines = new();

    internal void Append(Dictionary<string, HostGpuActivity> activities,
        List<(string Device, int Engine, int Kind, double? Percent)> readings,
        Dictionary<(string Device, int Engine), string> counterNames)
    {
        long now = Stopwatch.GetTimestamp();
        if (refreshed == null || Stopwatch.GetElapsedTime(refreshed.Value, now) >= TimeSpan.FromSeconds(5))
        {
            inventory = GpuEngineNames.Read();
            refreshed = now;
            var active = inventory.Select(n => (n.LuidHigh, n.LuidLow, n.NodeIndex)).ToHashSet();
            foreach (var key in baselines.Keys.Where(k => !active.Contains(k)).ToArray()) baselines.Remove(key);
        }

        var devices = new Dictionary<string, Dictionary<int, (string Raw, double? Percent)>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<int, (string Raw, double? Percent)> ForDevice(string id)
        {
            if (!devices.TryGetValue(id, out var nodes)) devices[id] = nodes = new();
            return nodes;
        }

        foreach (var sample in readings)
        {
            var nodes = ForDevice(sample.Device);
            var id = sample.Engine;
            if (!nodes.TryGetValue(id, out var current))
                current = (counterNames.GetValueOrDefault((sample.Device, id)) ?? "", 0);
            nodes[id] = (current.Raw, current.Percent + sample.Percent);
        }

        foreach (var n in inventory)
        {
            if (string.IsNullOrWhiteSpace(n.DeviceInstanceId)) continue;
            var nodes = ForDevice(n.DeviceInstanceId);
            var index = (int)n.NodeIndex;
            var key = (n.LuidHigh, n.LuidLow, n.NodeIndex);
            if (nodes.TryGetValue(index, out var counter))
            {
                if (n.RawName.Length != 0) nodes[index] = (n.RawName, counter.Percent);
                baselines.Remove(key);
                continue;
            }

            // A driver can expose nodes with no PDH process instances. Measure their
            // actual running time; a first sample or failed query is not an idle reading.
            double? percent = null;
            if (D3dkmtTelemetryReader.TryQueryNodeRunningTime(n.LuidHigh, n.LuidLow, n.NodeIndex, out long running))
            {
                if (baselines.TryGetValue(key, out var prev) && running >= prev.Running && now > prev.Timestamp)
                    percent = (running - prev.Running) * 100d / Stopwatch.GetElapsedTime(prev.Timestamp, now).Ticks;
                baselines[key] = (now, running);
            }
            else baselines.Remove(key);
            nodes[index] = (n.RawName, percent);
        }

        foreach (var (device, samples) in devices)
        {
            var nodes = new List<HostGpuNodeActivity>(samples.Count);
            foreach (var (index, sample) in samples.OrderBy(x => x.Key))
            {
                var (family, label) = GpuEngineNames.GetFamily(device, sample.Raw, index);
                nodes.Add(new(index, sample.Raw, family, label, sample.Percent is double p ? Math.Clamp(p, 0, 100) : null));
            }
            var current = activities.GetValueOrDefault(device) ?? new HostGpuActivity(null, null, null, null);
            activities[device] = current with { Nodes = nodes };
        }
    }
}
