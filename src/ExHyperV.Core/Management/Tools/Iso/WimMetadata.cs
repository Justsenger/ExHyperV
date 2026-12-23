using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using static ExHyperV.Services.OpticalFile;

namespace ExHyperV.Services;

internal sealed record WimImage(int Index, string Name, string Edition, string Type, string Arch, Version Version,
    string[] Languages, bool HasSetupIdentity, bool OffersFoundationServerArm64, bool IsValidationInstall);

internal static class WimMetadata
{
    internal const int MaxXml = 16 << 20;

    internal static bool HasCompleteSplitSet(IReadOnlyDictionary<string, OpticalFile> files, string stem, CancellationToken cancel)
    {
        int parts = files.Keys.Count(name => IsSplitPart(name, stem));
        if (parts is < 2 or > ushort.MaxValue) return false;
        Guid set = default;
        for (int n = 1; n <= parts; n++)
        {
            cancel.ThrowIfCancellationRequested();
            string name = stem + (n == 1 ? "" : n.ToString(CultureInfo.InvariantCulture)) + ".swm";
            if (!files.TryGetValue(name, out var file) || file.Length < 208) return false;
            var header = file.Read(0, 208);
            var id = new Guid(header.AsSpan(24, 16));
            ulong tableSize = U64(header, 48) & 0x00ff_ffff_ffff_ffff, tableOffset = U64(header, 56);
            if (!header.AsSpan(0, 8).SequenceEqual("MSWIM\0\0\0"u8) || U32(header, 8) != 208
                || (U32(header, 16) & 0x48) != 8 || U16(header, 40) != n || U16(header, 42) != parts
                || id == Guid.Empty || n > 1 && id != set || tableSize == 0 || U64(header, 64) == 0
                || tableOffset < 208 || tableOffset > (ulong)file.Length || tableSize > (ulong)file.Length - tableOffset) return false;
            set = id;
        }
        return true;
    }

    internal static IReadOnlyList<WimImage> Read(OpticalFile file, bool boot, CancellationToken cancel,
        string? singleImageLanguage = null, bool split = false)
    {
        var h = file.Read(0, 208);
        Require(h.AsSpan(0, 8).SequenceEqual("MSWIM\0\0\0"u8) && U32(h, 8) == 208);
        Require(U16(h, 40) == 1 && (split ? !boot && U16(h, 42) >= 2 : U16(h, 42) == 1)
            && (U32(h, 16) & 0x48) == (split ? 8u : 0u));
        uint count = U32(h, 44), bootIndex = U32(h, 120);
        Require(count is > 0 and <= 4096 && (!boot || bootIndex > 0 && bootIndex <= count));
        if (boot)
        {
            ulong bootResource = U64(h, 96), bootOffset = U64(h, 104);
            ulong size = bootResource & 0x00ff_ffff_ffff_ffff;
            Require((bootResource >> 56) is 2 or 6 && size > 0 && bootOffset >= 208 &&
                bootOffset <= (ulong)file.Length && size <= (ulong)file.Length - bootOffset && U64(h, 112) > 0);
        }
        ulong packed = U64(h, 72), length = packed & 0x00ff_ffff_ffff_ffff;
        ulong offset = U64(h, 80);
        Require((packed >> 56) is 0 or 2 && length is > 0 and <= MaxXml && length == U64(h, 88)
            && offset >= 208 && offset <= (ulong)file.Length && length <= (ulong)file.Length - offset);
        cancel.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(file.Read((long)offset, (int)length), false);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxXml
        });
        // Bound tree depth and elements before allocating the DOM.
        int elements = 0;
        while (reader.Read())
        {
            if (reader.NodeType != XmlNodeType.Element) continue;
            cancel.ThrowIfCancellationRequested();
            Require(reader.Depth <= 48 && ++elements <= 100000);
        }
        stream.Position = 0;
        using var safe = XmlReader.Create(stream, reader.Settings);
        var root = XDocument.Load(safe).Root;
        Require(root?.Name == "WIM");
        HashSet<int> seen = [];
        List<WimImage> images = [];
        foreach (var image in root!.Elements("IMAGE"))
        {
            cancel.ThrowIfCancellationRequested();
            Require(int.TryParse((string?)image.Attribute("INDEX"), NumberStyles.None, CultureInfo.InvariantCulture, out int index)
                && index > 0 && index <= count && seen.Add(index));
            var win = image.Element("WINDOWS");
            var v = win?.Element("VERSION");
            string? arch = ((string?)win?.Element("ARCH")) switch { "0" => "x86", "9" => "amd64", "12" => "arm64", _ => null };
            if (arch == null || !int.TryParse((string?)v?.Element("MAJOR"), out int major) || major < 6) continue;
            if (!Part("MINOR", out int minor) || !Part("BUILD", out int build) || !Part("SPBUILD", out int revision)) continue;
            string type = ((string?)win?.Element("INSTALLATIONTYPE"))?.Trim() ?? "";
            string edition = ((string?)win?.Element("EDITIONID"))?.Trim() ?? "";
            bool hasSetupIdentity = type.Length != 0 && edition.Length != 0;
            if (!boot && edition.Length == 0)
                edition = ((string?)image.Element("FLAGS"))?.Trim() ?? "";
            bool pe = type.Equals("WindowsPE", StringComparison.OrdinalIgnoreCase) || edition.Equals("WindowsPE", StringComparison.OrdinalIgnoreCase);
            if (pe != boot || boot && index != bootIndex) continue;
            if (!boot && type.Length == 0 && major == 10 && !string.IsNullOrWhiteSpace(UnattendAnswerBuilder.ClientSetupKey(edition)))
                type = "Client";
            var languageInfo = win!.Element("LANGUAGES");
            var languages = languageInfo?.Elements("LANGUAGE").Select(l => l.Value.Trim())
                .Where(l => l.Length is > 0 and <= 85).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() ?? [];
            if (languages.Length == 0 && ((string?)languageInfo?.Element("DEFAULT"))?.Trim() is { Length: > 0 and <= 85 } declaredDefault)
                languages = [declaredDefault];
            // Distribution metadata has no index. Never apply it across a multi-image WIM.
            if (!boot && count == 1 && languages.Length == 0 && singleImageLanguage != null)
                languages = [singleImageLanguage];
            bool offersFoundationServer = !boot && arch == "arm64" && major == 10 && !hasSetupIdentity
                && edition.Equals("Windows Foundation", StringComparison.OrdinalIgnoreCase)
                && DeclaresServerArm64((string?)image.Element("DESCRIPTION"));
            bool validationInstall = !boot && edition.Equals("WinVOS", StringComparison.OrdinalIgnoreCase)
                && string.Equals((string?)image.Element("NAME"), "winvos_install", StringComparison.OrdinalIgnoreCase)
                && string.Equals((string?)image.Element("FLAGS"), "winvos_install", StringComparison.OrdinalIgnoreCase);
            images.Add(new(index, (string?)image.Element("DISPLAYNAME") ?? (string?)image.Element("NAME") ?? edition,
                edition, type, arch, new(major, minor, build, revision), languages, hasSetupIdentity, offersFoundationServer, validationInstall));
            bool Part(string key, out int part) => int.TryParse((string?)v?.Element(key) ?? (key == "SPBUILD" ? "0" : ""),
                NumberStyles.None, CultureInfo.InvariantCulture, out part);
        }
        Require(seen.Count == count);
        return images;
    }

    private static bool DeclaresServerArm64(string? description)
    {
        const string marker = " EDITIONS:";
        int offset = description?.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase) ?? -1;
        return offset >= 0 && description![(offset + marker.Length)..]
            .Split(',', StringSplitOptions.TrimEntries).Contains("SERVERARM64", StringComparer.OrdinalIgnoreCase);
    }
}
