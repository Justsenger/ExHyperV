using ExHyperV.Services;

namespace ExHyperV.App.UI.Pages.Host;

// A group and its busiest member share one sample, including the VM breakdown.
internal sealed record GpuEngineOption(string Id, string Title, int Node, double? Percent, double VmTotal,
    IReadOnlyList<GpuEngineOption> Children)
{
    internal double? HostPercent => Percent is double total ? Math.Max(0, total - VmTotal) : null;
}

internal sealed class GpuEngineMenu
{
    public List<GpuEngineOption> Groups { get; } = [];
    public List<GpuEngineOption> Slots { get; } = [];
    public string Signature { get; }

    public GpuEngineMenu(IReadOnlyList<HostGpuNodeActivity> nodes,
        Func<int, double?> vmTotal, IReadOnlyList<string>? previous)
    {
        foreach (var group in nodes.GroupBy(n => n.Family, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(g => Priority(g.Key)))
        {
            var members = new List<GpuEngineOption>();
            string label = group.First().Label;
            foreach (var n in group.OrderBy(n => n.Index))
            {
                double? vm = vmTotal(n.Index);
                double? total = n.Percent.HasValue || vm.HasValue
                    ? Math.Clamp(Math.Max(n.Percent ?? 0, vm ?? 0), 0, 100) : null;
                members.Add(new($"n:{n.Index}", $"{label} {members.Count}", n.Index, total, vm ?? 0, []));
            }
            var busiest = members.MaxBy(n => n.Percent ?? -1)!;
            Groups.Add(busiest with { Id = $"g:{group.Key}", Title = label, Children = members.Count > 1 ? members : [] });
        }

        var options = Groups.Concat(Groups.SelectMany(g => g.Children)).ToList();
        Signature = string.Join('|', options.Select(o => o.Id));
        var remaining = options.ToDictionary(o => o.Id);
        var slots = new GpuEngineOption?[Math.Min(4, options.Count)];
        for (int i = 0; i < slots.Length; i++)
            if (previous != null && i < previous.Count && remaining.Remove(previous[i], out var saved))
                slots[i] = saved;
        for (int i = 0; i < slots.Length; i++)
        {
            var item = slots[i] ?? (remaining.GetValueOrDefault(options[i].Id) ?? options.First(o => remaining.ContainsKey(o.Id)));
            remaining.Remove(item.Id);
            Slots.Add(item);
        }
    }

    public bool CanSelect(int slot, string id) => Slots[slot].Id == id || Slots.All(item => item.Id != id);

    private static int Priority(string family) => family switch
    {
        "3D" or "3D Core" => 0,
        "Copy" => 1,
        "VideoEncode" or "Video Encode" => 2,
        "VideoDecode" or "Video Decode" => 3,
        "Compute" => 4,
        "VideoCodec" or "Video Codec" or "Video Codec Engine" or "Video Encode/Decode" => 5,
        "VideoProcessing" or "Video Processor" or "Video Processing Engine" => 6,
        _ => 7
    };
}
