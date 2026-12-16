using ExHyperV.Mcp.Localization;

namespace ExHyperV.Mcp.Hosting;

// Match complete tasks only. Unknown qualifiers and API identifiers retain literal search.
// The catalog applies the preference only within the authorized, group-filtered entries.
internal static class CapabilityIntent
{
    private static readonly string[] Polite = L.IntentTerms("Polite");
    private static readonly string[] Read = L.IntentTerms("Read");
    private static readonly string[] Write = L.IntentTerms("Write");
    private static readonly string[] All = L.IntentTerms("All");
    private static readonly string[] Vm = L.IntentTerms("Vm");
    private static readonly string[] ListVm = L.IntentTerms("List");
    private static readonly Dictionary<string, (string Read, string? Write)> Subjects = BuildSubjects();

    private static Dictionary<string, (string, string?)> BuildSubjects()
    {
        var result = new Dictionary<string, (string, string?)>(StringComparer.Ordinal);
        void Add(string key, string read, string? write = null)
        {
            foreach (string term in L.IntentTerms(key)) result.Add(term, (read, write));
        }
        Add("Memory", "vm_memory_get", "vm_set_memory");
        Add("Dynamic", "vm_memory_get", "vm_memory_set");
        Add("Cpu", "vm_processor_get", "vm_set_cpu");
        Add("Processor", "vm_processor_get", "vm_processor_set");
        Add("Checkpoint", "vm_checkpoint_list");
        Add("Raw", "vm_checkpoints");
        Add("Host", "host_system_info");
        Add("Network", "vm_network_adapters");
        return result;
    }

    private static bool Consume(ref string text, string[] prefixes)
    {
        foreach (string prefix in prefixes)
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal)) continue;
            if (char.IsAsciiLetter(prefix[^1]) && text.Length > prefix.Length && text[prefix.Length] != ' ') continue;
            text = text[prefix.Length..].TrimStart();
            return true;
        }
        return false;
    }

    internal static string? Preferred(string query)
    {
        if (query.Length == 0 || query.Contains('_')) return null;
        while (query.Length > 0 && char.IsPunctuation(query[^1])) query = query[..^1];
        string text = string.Join(' ', query.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Consume(ref text, Polite);
        bool write = Consume(ref text, Write);
        if (!write) Consume(ref text, Read);
        Consume(ref text, All);
        if (!write && ListVm.Contains(text)) return "vm_inspect";
        Consume(ref text, Vm);
        if (!Subjects.TryGetValue(text, out var target)) return null;
        return write ? target.Write : target.Read;
    }
}
