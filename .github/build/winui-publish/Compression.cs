using System.IO.Compression;
using System.Text.Encodings.Web;
using System.Text.Json;

internal static class Compression
{
    internal static void Resource(string kind, string input, string destination)
    {
        if (kind == "json")
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(input));
            // The resource is JSON, never HTML. Encode Chinese text directly as UTF-8.
            Write(JsonSerializer.SerializeToUtf8Bytes(json.RootElement,
                new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), destination);
            return;
        }
        if (kind == "raw")
        {
            Write(File.ReadAllBytes(input), destination);
            return;
        }
        throw new ArgumentException("Unknown resource format.", nameof(kind));
    }

    internal static void Write(ReadOnlySpan<byte> data, string destination)
    {
        var encoded = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (!BrotliEncoder.TryCompress(data, encoded, out var length, quality: 11, window: 24))
            throw new InvalidDataException("Brotli compression failed.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        var temp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var output = File.Create(temp)) output.Write(encoded.AsSpan(0, length));
            File.Move(temp, destination, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
