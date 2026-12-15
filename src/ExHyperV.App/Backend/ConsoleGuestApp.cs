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

    private static readonly string[] SystemKnownFolderPrefixes =
    [
        "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\\", // FOLDERID_System (System32)
        "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}\\", // FOLDERID_SystemX86 (SysWOW64)
        "{F38BF404-1D43-42F2-9305-67DE0B28FC23}\\", // FOLDERID_Windows
    ];

    // Locale-independent exclusions for guest apps that either fail in RAIL (no Explorer desktop shell),
    // cover the host screen with desktop-bound overlays, or target physical host/guest hardware only.
    private static readonly HashSet<string> ExcludedExactIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Windows.Shell.RunDialog",
    };

    private static readonly HashSet<string> ExcludedUwpPackageNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.XboxGamingOverlay",
        "Microsoft.ScreenSketch",
    };

    private static readonly HashSet<string> ExcludedSystemExecutables = new(StringComparer.OrdinalIgnoreCase)
    {
        "magnify.exe",
        "narrator.exe",
        "livecaptions.exe",
        "voiceaccess.exe",
        "osk.exe",
        "psr.exe",
        "recoverydrive.exe",
        "snippingtool.exe",
    };

    internal static bool IsUnsupportedInAppSession(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return true;
        if (ExcludedExactIds.Contains(id)) return true;

        int bang = id.IndexOf('!');
        if (bang > 0)
        {
            string family = id[..bang];
            int underscore = family.IndexOf('_');
            string packageName = underscore > 0 ? family[..underscore] : family;
            if (ExcludedUwpPackageNames.Contains(packageName))
                return true;
            if (string.Equals(packageName, "MicrosoftWindows.Client.CoreAI", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(id[(bang + 1)..], "ClickToDoApp", StringComparison.OrdinalIgnoreCase))
                return true;
            return false;
        }

        foreach (string prefix in SystemKnownFolderPrefixes)
        {
            if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string tail = id[prefix.Length..];
                return ExcludedSystemExecutables.Contains(tail);
            }
        }

        return false;
    }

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
                IsUnsupportedInAppSession(id) ||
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
