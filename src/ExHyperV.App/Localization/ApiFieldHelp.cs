using System.Reflection;
using System.Text.Json;

namespace ExHyperV.App.Localization;

internal static class ApiFieldHelp
{
    private static readonly IReadOnlyDictionary<string, string> Descriptions = Load();

    internal static string? For(PropertyInfo property)
    {
        if (!L10n.IsChinese) return null;
        string id = $"P:{property.DeclaringType!.FullName}.{property.Name}";
#if DEBUG
        RecordDebugField(id);
#endif
        return Descriptions.GetValueOrDefault(id);
    }

#if DEBUG
    private static readonly object DebugSync = new();
    private static HashSet<string>? debugTargetFields;

    private static void RecordDebugField(string id)
    {
        if (debugTargetFields == null) return;
        lock (DebugSync)
        {
            debugTargetFields?.Add(id);
        }
    }

    internal static void BeginDebugCapture()
    {
        lock (DebugSync)
        {
            debugTargetFields = new HashSet<string>(StringComparer.Ordinal);
        }
    }

    internal static IReadOnlyList<(string Key, string Value)> EndDebugCapture()
    {
        string[] keys;
        lock (DebugSync)
        {
            keys = debugTargetFields?.OrderBy(k => k, StringComparer.Ordinal).ToArray() ?? [];
            debugTargetFields = null;
        }
        return keys
            .Select(k => (k, Descriptions.GetValueOrDefault(k) ?? string.Empty))
            .Where(x => !string.IsNullOrWhiteSpace(x.Item2))
            .ToArray();
    }

    internal static IReadOnlyDictionary<string, string> DumpAllForDebug() => Descriptions;
#endif

    private static IReadOnlyDictionary<string, string> Load()
    {
        using var resource = typeof(ApiFieldHelp).Assembly.GetManifestResourceStream("ExHyperV.ApiFieldHelp.json.br")
            ?? throw new InvalidOperationException(L10n.Get("ApiFieldHelp_Missing"));
        using var stream = new System.IO.Compression.BrotliStream(resource, System.IO.Compression.CompressionMode.Decompress);
        return JsonSerializer.Deserialize(stream, DesktopJson.Default.DictionaryStringString)
            ?? throw new InvalidOperationException(L10n.Get("ApiFieldHelp_Empty"));
    }
}
