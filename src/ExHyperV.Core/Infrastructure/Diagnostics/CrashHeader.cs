using System.Buffers.Binary;
using System.Text.Json;

namespace ExHyperV.Tools;

internal sealed record CrashHeader(string Format, uint? Code, ulong[] Parameters, uint? UnixTime = null)
{
    internal static CrashHeader? Read(Stream file)
    {
        Span<byte> head = stackalloc byte[96];
        if (file.ReadAtLeast(head[..8], 8, false) != 8) return null;
        bool x64 = head[..8].SequenceEqual("PAGEDU64"u8);
        bool x86 = head[..8].SequenceEqual("PAGEDUMP"u8);
        bool mini = head[..4].SequenceEqual("MDMP"u8);
        if (!x64 && !x86 && !mini) return null;
        int size = x64 ? 96 : x86 ? 60 : 32;
        if (file.ReadAtLeast(head[8..size], size - 8, false) != size - 8) return null;
        // MINIDUMP_HEADER has no bugcheck. Never follow an RVA or inspect a stream.
        if (mini) return new("MDMP", null, [], BinaryPrimitives.ReadUInt32LittleEndian(head[20..]));
        uint code = BinaryPrimitives.ReadUInt32LittleEndian(head[(x64 ? 56 : 40)..]);
        var args = new ulong[4];
        for (int i = 0; i < 4; i++)
            args[i] = x64 ? BinaryPrimitives.ReadUInt64LittleEndian(head[(64 + i * 8)..])
                : BinaryPrimitives.ReadUInt32LittleEndian(head[(44 + i * 4)..]);
        return new(x64 ? "PAGEDU64" : "PAGEDUMP", code, args);
    }

    internal void Write(Utf8JsonWriter json, bool watchdog, DateTime utc)
    {
        json.WriteStartObject();
        json.WriteString("source", watchdog ? "Watchdog" : "Minidump");
        json.WriteString("format", Format);
        json.WriteString("lastWriteUtc", utc);
        if (UnixTime is uint time) json.WriteString("headerUtc", DateTimeOffset.FromUnixTimeSeconds(time));
        if (Code is uint code) json.WriteNumber("bugCheckCode", code);
        else json.WriteNull("bugCheckCode");
        json.WriteStartArray("parameters");
        foreach (ulong arg in Parameters) json.WriteStringValue($"0x{arg:X16}");
        json.WriteEndArray();
        json.WriteEndObject();
    }

    internal static void Collect(Utf8JsonWriter json, int limit)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        foreach (bool watchdog in new[] { true, false })
        {
            var dir = new DirectoryInfo(Path.Combine(windows, watchdog ? @"LiveKernelReports\WATCHDOG" : "Minidump"));
            json.WriteStartArray(watchdog ? "watchdog" : "minidump");
            int? failure = null;
            try
            {
                if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
                foreach (var file in dir.EnumerateFiles("*.dmp", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
                    .OrderByDescending(x => x.LastWriteTimeUtc).Take(limit))
                {
                    try
                    {
                        // No FileStream read-ahead past the last requested byte.
                        using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
                        Read(stream)?.Write(json, watchdog, file.LastWriteTimeUtc);
                    }
                    catch (Exception e) { failure = e.HResult; }
                }
            }
            catch (Exception e) { failure = e.HResult; }
            json.WriteEndArray();
            if (failure.HasValue) json.WriteNumber(watchdog ? "watchdogHResult" : "minidumpHResult", failure.Value);
        }
    }
}
