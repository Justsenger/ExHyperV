using System.Globalization;

namespace ExHyperV.Tools;

// PDH can return several raw GPU Engine items with the same unsuffixed instance name.
internal sealed class GpuEngineOccurrences
{
    private readonly Dictionary<string, (ulong Generation, int Count)> occurrences = new(StringComparer.OrdinalIgnoreCase);

    internal ReadOnlySpan<char> Key(ReadOnlySpan<char> name, ulong generation, Span<char> buffer)
    {
        var lookup = occurrences.GetAlternateLookup<ReadOnlySpan<char>>();
        int count = lookup.TryGetValue(name, out var previous) && previous.Generation == generation ? previous.Count + 1 : 0;
        lookup[name] = (generation, count);
        if (count == 0) return name;
        if (name.Length < buffer.Length && count.TryFormat(buffer[(name.Length + 1)..], out int digits, provider: CultureInfo.InvariantCulture))
        {
            name.CopyTo(buffer);
            buffer[name.Length] = '#';
            return buffer[..(name.Length + 1 + digits)];
        }
        return string.Create(CultureInfo.InvariantCulture, $"{name}#{count}");
    }

    internal void Prune(ulong generation)
    {
        foreach (var pair in occurrences)
            if (pair.Value.Generation != generation) occurrences.Remove(pair.Key);
    }

    internal void Clear() => occurrences.Clear();
}
