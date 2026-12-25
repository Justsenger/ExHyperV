using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ExHyperV.Properties;

internal static class WowSyncExport
{
    private static readonly string[] ResourcePaths =
    [
        "ExHyperV.App/Localization/Strings",
        "ExHyperV.Core/Properties/RuntimeStrings",
        "ExHyperV.Server/Localization/Strings"
    ];

    // Resource names for WoW labels assembled at runtime outside the schema renderer.
    private static readonly string[][] DynamicResourceNames =
    [
        ["Console_Title", "Common_WithParen", "Common_LabeledValue", "Common_ListSeparator", "Common_Completed",
            "DevicePage_UsbReturn", "Net_Legacy", "Net_Teaming", "Net_MirrorSourceSummary",
            "Net_MirrorDestinationSummary", "Net_MirrorSource", "Net_MirrorDestination", "Common_CommaSeparator"],
        [nameof(SR.Label_IpAddress), nameof(SR.Label_Ipsec), nameof(SR.Btn_Refresh), nameof(SR.Label_Gpu),
            nameof(SR.VmImport_GenerationFormat), nameof(SR.QueryCategory_BasicInfo),
            // These shared translations are consumed only by WoW, via their Chinese labels.
            nameof(SR.Common_Empty), nameof(SR.Default_VhdName), nameof(SR.Status_Restarting),
            nameof(SR.Task_Gpu_MountIso), nameof(SR.VmImport_SourceFolder), nameof(SR.VmPcie_Enabled)],
        []
    ];

    private static readonly Regex Placeholder = new(@"\{\d+\}");
    private static readonly Regex Forbidden = new("[\u003b\uff1b\u00b7]");

    internal static void Sync(string coreRoot, bool write)
    {
        string src = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(coreRoot))!;
        string contracts = Path.Combine(coreRoot, "Contracts");
        string wow = Path.Combine(src, "ExHyperV.WoW");
        byte[] schemaBytes = File.ReadAllBytes(Path.Combine(contracts, "UiSchema.json"));
        if (schemaBytes.AsSpan().StartsWith("\uFEFF"u8) || schemaBytes.Contains((byte)'\r'))
            throw new InvalidDataException("UiSchema.json must use UTF-8 without BOM and LF line endings.");

        using var schema = JsonDocument.Parse(schemaBytes);
        using var tokens = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(contracts, "Tokens.json")));
        using var fixtures = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(contracts, "Fixtures", "workspace-fixtures.json")));
        using var overrideDoc = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(contracts, "i18n-wow-overrides.json")));

        var staticKeys = WowTranslationKeys.Scan(wow);
        var selectedKeys = new HashSet<string>(staticKeys, StringComparer.Ordinal);
        var resources = new Dictionary<string, string>(StringComparer.Ordinal);
        string autonym = "";
        for (int i = 0; i < ResourcePaths.Length; i++)
        {
            string resourcePath = Path.Combine(src, ResourcePaths[i]);
            var chinese = ReadResources(resourcePath + ".zh-CN.resx");
            var english = ReadResources(resourcePath + ".resx");
            foreach (var (name, key) in chinese)
                if (key.Length != 0 && english.TryGetValue(name, out string? value) && value.Length != 0)
                    resources.TryAdd(key, value);

            foreach (string name in DynamicResourceNames[i])
            {
                if (!english.TryGetValue(name, out string? value) || string.IsNullOrWhiteSpace(value))
                    throw new InvalidDataException($"Missing English resource {ResourcePaths[i]}#{name}.");
                selectedKeys.Add(chinese[name]);
            }

            if (i == 0)
            {
                const string languageName = "Settings_Language_ZhCn";
                autonym = chinese[languageName];
                if (autonym != english[languageName] || !WowTranslationKeys.HasCjk(autonym) || Forbidden.IsMatch(autonym))
                    throw new InvalidDataException("The Chinese language picker label must use its native name.");
                AddSchemaLabels(schema.RootElement.GetProperty("navigation"), chinese, selectedKeys);
                foreach (var section in schema.RootElement.GetProperty("sections").EnumerateArray())
                    if (section.GetProperty("renderMode").GetString() == "schema")
                        AddSchemaLabels(section, chinese, selectedKeys);
            }
        }

        var dictionary = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string key in selectedKeys)
            if (key != autonym && resources.TryGetValue(key, out string? value))
                dictionary.Add(key, value);

        var overrides = overrideDoc.RootElement.GetProperty("overrides").EnumerateObject()
            .ToDictionary(entry => entry.Name, entry => entry.Value.GetString()!, StringComparer.Ordinal);
        foreach (var (key, value) in overrides)
            dictionary[key] = value;

        foreach (var (key, value) in dictionary)
            ValidateEnglishEntry(key, value);

        var wowOnly = ReadWowOnlyKeys(Path.Combine(wow, "scripts", "i18n-en.js"));
        var redundant = wowOnly.Where(key => resources.ContainsKey(key) || overrides.ContainsKey(key))
            .Order(StringComparer.Ordinal).Select(Quote).ToArray();
        if (redundant.Length > 0)
            throw new InvalidDataException("Shared keys in WOW_ONLY_EN_DICT: " + string.Join(", ", redundant));
        var missing = staticKeys.Where(key => key != autonym && !dictionary.ContainsKey(key) && !wowOnly.Contains(key))
            .Order(StringComparer.Ordinal).Select(Quote).ToArray();
        if (missing.Length > 0)
            throw new InvalidDataException("Missing WoW translations: " + string.Join(", ", missing));

        string schemaHash = Convert.ToHexStringLower(SHA256.HashData(schemaBytes));
        var metadata = new
        {
            schemaVersion = schema.RootElement.GetProperty("schemaVersion").GetInt32(),
            uiSchemaSha256 = schemaHash,
            tokenGlyphCount = tokens.RootElement.GetProperty("glyphs").EnumerateObject().Count(),
            resxEntryCount = resources.Count,
            overrideEntryCount = overrides.Count,
            coreDictCount = dictionary.Count
        };
        var output = new StringBuilder("// Generated by ExHyperV.Core Contracts Generator\n")
            .Append("export const WOW_ZH_LANGUAGE_AUTONYM = ").Append(Quote(autonym)).Append(";\n\n")
            .Append("export const WOW_CORE_METADATA = Object.freeze(")
            .Append(JsonSerializer.Serialize(metadata, new JsonSerializerOptions { WriteIndented = true, NewLine = "\n" }))
            .Append(");\n\nexport const CORE_EN_DICT = Object.freeze({\n");
        foreach (var (key, value) in dictionary)
            output.Append("  ").Append(JsonSerializer.Serialize(key)).Append(": ").Append(Quote(value)).Append(",\n");
        output.Append("});\n");

        var stale = new List<string>();
        SyncFile("scripts/i18n-core.g.js", Encoding.UTF8.GetBytes(output.ToString()));
        SyncFile("scripts/ui-schema.json", schemaBytes);
        SyncFile("data/ui-schema.js", RenderDataModule(schema.RootElement));
        SyncFile("data/workspace-fixtures.js", RenderDataModule(fixtures.RootElement));
        if (stale.Count > 0)
            throw new InvalidDataException("Run Generator --write to update WoW artifacts:\n" + string.Join("\n", stale));

        void SyncFile(string relative, byte[] expected)
        {
            string path = Path.Combine(wow, relative);
            if (File.Exists(path) && File.ReadAllBytes(path).AsSpan().SequenceEqual(expected))
                return;
            if (write)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, expected);
            }
            else
                stale.Add(relative);
        }
    }

    private static Dictionary<string, string> ReadResources(string path) => XDocument.Load(path, LoadOptions.PreserveWhitespace)
        .Root!.Elements("data").ToDictionary(entry => entry.Attribute("name")!.Value,
            entry => entry.Element("value")!.Value, StringComparer.Ordinal);

    private static void AddSchemaLabels(JsonElement node, Dictionary<string, string> chinese, HashSet<string> keys)
    {
        if (node.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray())
                AddSchemaLabels(child, chinese, keys);
        }
        else if (node.ValueKind == JsonValueKind.Object)
        {
            AddLabel("zhTitle", "titleResxKey");
            AddLabel("zhHelp", "helpResxKey");
            foreach (var property in node.EnumerateObject())
                AddSchemaLabels(property.Value, chinese, keys);
        }

        void AddLabel(string textProperty, string resourceProperty)
        {
            if (node.TryGetProperty(textProperty, out var text) && text.GetString() is { } key
                && WowTranslationKeys.HasCjk(key)
                && node.TryGetProperty(resourceProperty, out var resource) && resource.GetString() is { } name
                && chinese[name] == key)
                keys.Add(key);
        }
    }

    private static HashSet<string> ReadWowOnlyKeys(string path)
    {
        string source = File.ReadAllText(path);
        var body = Regex.Match(source, @"(?ms)^export const WOW_ONLY_EN_DICT = Object\.freeze\(\{\r?\n(.*?)^\}\);");
        if (!body.Success)
            throw new InvalidDataException("Missing WOW_ONLY_EN_DICT declaration.");
        var keys = new HashSet<string>(StringComparer.Ordinal);
        using var lines = new StringReader(body.Groups[1].Value);
        while (lines.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            using var entry = JsonDocument.Parse("{" + line.TrimEnd(',') + "}");
            var property = entry.RootElement.EnumerateObject().Single();
            if (!keys.Add(property.Name))
                throw new InvalidDataException($"Duplicate WOW_ONLY_EN_DICT key {Quote(property.Name)}.");
            ValidateEnglishEntry(property.Name, property.Value.GetString());
        }
        return keys;
    }

    private static HashSet<string> Placeholders(string text) =>
        Placeholder.Matches(text).Select(match => match.Value).ToHashSet(StringComparer.Ordinal);

    private static void ValidateEnglishEntry(string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || WowTranslationKeys.HasCjk(value)
            || Forbidden.IsMatch(key) || Forbidden.IsMatch(value)
            || !Placeholders(key).SetEquals(Placeholders(value)))
            throw new InvalidDataException($"Invalid WoW translation for {Quote(key)}.");
    }

    private static byte[] RenderDataModule(JsonElement data) => Encoding.UTF8.GetBytes(
        "// Generated by website/scripts/sync-wow-data.mjs\nexport default JSON.parse("
        + Quote(CompactJson(data)) + ");\n");

    // Match JSON.stringify used by the website sync for object ordering, numbers and string escapes.
    private static string CompactJson(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", value.EnumerateObject().OrderBy(p => ArrayIndex(p.Name))
            .Select(p => Quote(p.Name) + ":" + CompactJson(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", value.EnumerateArray().Select(CompactJson)) + "]",
        JsonValueKind.String => Quote(value.GetString()!),
        JsonValueKind.Number => FormatNumber(value.GetDouble()),
        _ => value.GetRawText()
    };

    private static uint ArrayIndex(string key) =>
        uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out uint index)
        && index.ToString(CultureInfo.InvariantCulture) == key ? index : uint.MaxValue;

    private static string FormatNumber(double value)
    {
        if (!double.IsFinite(value))
            return "null";
        if (value == 0)
            return "0";
        string number = value.ToString("R", CultureInfo.InvariantCulture);
        int exponentAt = number.IndexOf('E');
        if (exponentAt < 0)
            return number;
        int exponent = int.Parse(number.AsSpan(exponentAt + 1), CultureInfo.InvariantCulture);
        string mantissa = number[..exponentAt];
        if (exponent is < -6 or >= 21)
            return mantissa + "e" + (exponent >= 0 ? "+" : "") + exponent.ToString(CultureInfo.InvariantCulture);

        string sign = value < 0 ? "-" : "";
        string digits = mantissa.TrimStart('-').Replace(".", "", StringComparison.Ordinal);
        int decimalAt = exponent + 1;
        if (decimalAt <= 0)
            return sign + "0." + new string('0', -decimalAt) + digits;
        return sign + (decimalAt >= digits.Length ? digits.PadRight(decimalAt, '0') : digits.Insert(decimalAt, "."));
    }

    private static string Quote(string value)
    {
        var result = new StringBuilder(value.Length + 2).Append('"');
        foreach (char ch in value)
        {
            result.Append(ch switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => "\\u" + ((int)ch).ToString("x4", CultureInfo.InvariantCulture),
                _ => ch.ToString()
            });
        }
        return result.Append('"').ToString();
    }
}
