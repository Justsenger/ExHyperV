using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace ExHyperV.Tools;

internal static class DiagnosticBundle
{
    // Reconstruct from typed values. Unknown elements, text, comments, attributes,
    // nested markup and future credential fields never enter the archive.
    private static XElement ReadConfig(string path)
    {
        var safe = new XElement("Config");
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1024 * 1024
            });
            var root = XDocument.Load(reader).Root;
            if (root?.Name != "Config") return new XElement("Config", new XAttribute("status", "invalid"));
            if (root.Element("MmioCeilingMb") is { HasElements: false } mmio &&
                ulong.TryParse(mmio.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var ceiling))
                safe.Add(new XElement("MmioCeilingMb", ceiling));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            safe.SetAttributeValue("status", "missing");
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            safe.SetAttributeValue("status", "unavailable");
        }
        return safe;
    }

    internal enum Section { Host, Binaries, Devices, Topology, Events, Crashes }
    internal delegate void Collector(Section section, Utf8JsonWriter json, PackageIds ids, bool detailed);

    internal static void Collect(Section section, Utf8JsonWriter json, PackageIds ids, bool detailed)
    {
        switch (section)
        {
            case Section.Host: HostBaseline.Collect(json, ids); break;
            case Section.Binaries: HostBaseline.Binaries(json); break;
            case Section.Devices: PnpInventory.Collect(json, ids); break;
            case Section.Topology: VmTopology.Collect(json, ids); break;
            case Section.Events: WindowsEvents.Collect(json, ids, detailed); break;
            case Section.Crashes: CrashHeader.Collect(json, detailed ? 32 : 8); break;
        }
    }

    private static void Document(ZipArchive archive, string name, Action<Utf8JsonWriter> write)
    {
        // Discard a partial document on collector failure. Only a complete schema or a numeric failure is committed.
        using var bytes = new MemoryStream();
        try
        {
            using var json = new Utf8JsonWriter(bytes);
            json.WriteStartObject();
            json.WriteNumber("schema", 2);
            write(json);
            json.WriteEndObject();
        }
        catch (Exception ex)
        {
            bytes.SetLength(0);
            using var json = new Utf8JsonWriter(bytes);
            json.WriteStartObject();
            json.WriteNumber("schema", 2);
            json.WriteNumber("unavailableHResult", ex.HResult);
            json.WriteEndObject();
        }
        using var entry = archive.CreateEntry(name).Open();
        bytes.WriteTo(entry);
    }

    internal static void Export(RollingLog logs, string configPath, string destination, Collector collect, FlightRecorder? flight = null)
    {
        if (!string.Equals(Path.GetExtension(destination), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected a .zip destination.", nameof(destination));
        var mode = logs.Mode;
        if (mode == DiagnosticMode.Off)
            throw new InvalidOperationException("Diagnostics export is disabled when logging mode is Off.");
        bool detailed = mode == DiagnosticMode.Detailed;
        var ids = logs.Ids ?? new PackageIds();
        var config = ReadConfig(configPath);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(file, ZipArchiveMode.Create))
            {
                int? error;
                foreach (var (name, bytes) in logs.Snapshot(out error))
                {
                    using var entry = archive.CreateEntry("Logs/" + name).Open();
                    entry.Write(bytes);
                }
                Document(archive, "manifest.json", json =>
                {
                    json.WriteString("capturedUtc", DateTimeOffset.UtcNow);
                    json.WriteString("mode", mode.ToString());
                    json.WriteNumber("quotaBytes", logs.Quota);
                    json.WriteNumber("dropped", logs.Dropped);
                    if (error.HasValue) json.WriteNumber("lastLogWriteHResult", error.Value);
                });
                using (var xml = archive.CreateEntry("Config.xml").Open()) config.Save(xml);
                if (detailed && flight != null) Document(archive, "Kernel/Flight.json", flight.Write);
                foreach (var section in Enum.GetValues<Section>())
                    Document(archive, $"Snapshot/{section}.json", json => collect(section, json, ids, detailed));
            }
            File.Move(temporary, destination, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
