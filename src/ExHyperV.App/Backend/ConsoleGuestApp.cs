using System.Buffers.Binary;
using System.Text.Json;

namespace ExHyperV.App.Backend;

internal enum ConsoleGuestAppCategory
{
    Installed = 0,
    BuiltIn = 1,
    SystemTool = 2
}

internal sealed record ConsoleGuestApp(string Id, string Name, byte[]? Icon, ConsoleGuestAppCategory Category = ConsoleGuestAppCategory.Installed)
{
    internal const string Program = @"%windir%\explorer.exe";
    internal string Arguments => $"\"shell:AppsFolder\\{Id}\"";

    internal static IReadOnlyList<ConsoleGuestApp> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
        var result = new List<ConsoleGuestApp>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in doc.RootElement.EnumerateArray().Take(1024))
        {
            if (row.ValueKind != JsonValueKind.Object) continue;
            string id = Read(row, "Id"), name = Read(row, "Name").Trim();
            // The server receives one shell namespace item, never a guest-supplied
            // command line, executable, URI or arbitrary filesystem path.
            if (id.Length is 0 or > 512 || name.Length is 0 or > 256 || name.Any(char.IsControl) ||
                id.StartsWith('\\') || id.Contains("..", StringComparison.Ordinal) ||
                id.Any(c => !char.IsLetterOrDigit(c) && !" .-_!{}()\\+".Contains(c)) ||
                !seen.Add(id)) continue;
            var category = ConsoleGuestAppCategory.Installed;
            if (row.TryGetProperty("Category", out var catProp) && catProp.ValueKind == JsonValueKind.Number && catProp.TryGetInt32(out int rawCat) &&
                Enum.IsDefined(typeof(ConsoleGuestAppCategory), rawCat))
            {
                category = (ConsoleGuestAppCategory)rawCat;
            }
            else if (row.TryGetProperty("System", out var sysProp) && sysProp.ValueKind == JsonValueKind.True)
            {
                category = ConsoleGuestAppCategory.BuiltIn;
            }
            result.Add(new(id, name, DecodeIcon(Read(row, "Icon")), category));
        }
        return result.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        static string Read(JsonElement row, string key) =>
            row.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
    }

    private static byte[]? DecodeIcon(string text)
    {
        if (text.Length is < 32 or > 87384) return null;
        byte[] data;
        try { data = Convert.FromBase64String(text); }
        catch (FormatException) { return null; }
        if (data.Length is < 33 or > 65536 ||
            BinaryPrimitives.ReadUInt64BigEndian(data) != 0x89504E470D0A1A0A ||
            !data.AsSpan(12, 4).SequenceEqual("IHDR"u8) ||
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)) is 0 or > 96 ||
            BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20)) is 0 or > 96) return null;
        return data;
    }
}
