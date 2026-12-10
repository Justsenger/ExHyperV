using System.Buffers.Binary;
using System.Text;

namespace ExHyperV.Services;

internal sealed record ConsoleFileDescriptor(string Name, bool Directory, long? Size, long? WriteTime)
{
    internal const int DescriptorBytes = 592, MaxFiles = 4096, MaxChunk = 1024 * 1024;
    internal const uint FlagAttributes = 0x00000004u, FlagWriteTime = 0x00000020u, FlagFileSize = 0x00000040u, FlagProgressUi = 0x00004000u;
    private static readonly UnicodeEncoding Utf16 = new(false, false, true);
    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    internal static void ValidateName(string name)
    {
        if (name.Length is 0 or >= 260) throw new InvalidDataException("Invalid clipboard filename length.");
        foreach (var part in name.Split('\\'))
        {
            if (part.Length is 0 or > 255 || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(InvalidChars) >= 0)
                throw new InvalidDataException("Invalid clipboard path component.");
            string stem = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                    && "123456789¹²³".Contains(stem[3]))
                throw new InvalidDataException("Reserved clipboard filename.");
        }
        _ = Utf16.GetByteCount(name);
    }

    private static void ValidateTree(IReadOnlyList<ConsoleFileDescriptor> entries)
    {
        var types = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            ValidateName(entry.Name);
            if (!types.TryAdd(entry.Name, entry.Directory) || entry.Size < 0)
                throw new InvalidDataException("Invalid clipboard descriptor.");
        }
        foreach (var entry in entries)
            for (int i = entry.Name.IndexOf('\\'); i >= 0; i = entry.Name.IndexOf('\\', i + 1))
                if (types.TryGetValue(entry.Name[..i], out bool directory) && !directory)
                    throw new InvalidDataException("A clipboard file cannot be a parent folder.");
    }

    internal static byte[] Encode(IReadOnlyList<ConsoleFileDescriptor> entries)
    {
        if (entries.Count is 0 or > MaxFiles) throw new InvalidDataException("Invalid clipboard file count.");
        ValidateTree(entries);
        var group = new byte[4 + DescriptorBytes * entries.Count];
        BinaryPrimitives.WriteInt32LittleEndian(group, entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            var d = group.AsSpan(4 + i * DescriptorBytes, DescriptorBytes);
            uint flags = FlagAttributes | FlagProgressUi;
            BinaryPrimitives.WriteUInt32LittleEndian(d[36..], e.Directory ? 0x10u : 0x80u);
            if (e.WriteTime is long time)
            {
                flags |= FlagWriteTime;
                BinaryPrimitives.WriteInt64LittleEndian(d[56..], time);
            }
            if (!e.Directory && e.Size is long size)
            {
                flags |= FlagFileSize;
                BinaryPrimitives.WriteUInt32LittleEndian(d[64..], (uint)(size >> 32));
                BinaryPrimitives.WriteUInt32LittleEndian(d[68..], (uint)size);
            }
            BinaryPrimitives.WriteUInt32LittleEndian(d, flags);
            Utf16.GetBytes(e.Name, d[72..]);
        }
        return group;
    }

    internal static ConsoleFileDescriptor[] Decode(ReadOnlySpan<byte> group)
    {
        int count = group.Length >= 4 ? BinaryPrimitives.ReadInt32LittleEndian(group) : 0;
        if (count is <= 0 or > MaxFiles || group.Length != 4 + count * DescriptorBytes)
            throw new InvalidDataException("Malformed clipboard file group.");
        var entries = new ConsoleFileDescriptor[count];
        for (int i = 0; i < count; i++)
        {
            var d = group.Slice(4 + i * DescriptorBytes, DescriptorBytes);
            uint flags = BinaryPrimitives.ReadUInt32LittleEndian(d);
            int end = 72;
            while (end < d.Length && BinaryPrimitives.ReadUInt16LittleEndian(d[end..]) != 0) end += 2;
            if (end == d.Length) throw new InvalidDataException("Unterminated clipboard filename.");
            var name = Utf16.GetString(d[72..end]);
            bool directory = (flags & 4) != 0 && (BinaryPrimitives.ReadUInt32LittleEndian(d[36..]) & 16) != 0;
            long? size = (flags & 0x40) == 0 || directory ? null :
                ((long)BinaryPrimitives.ReadInt32LittleEndian(d[64..]) << 32) | BinaryPrimitives.ReadUInt32LittleEndian(d[68..]);
            long? time = (flags & 0x20) == 0 ? null : BinaryPrimitives.ReadInt64LittleEndian(d[56..]);
            entries[i] = new(name, directory, size, time);
        }
        ValidateTree(entries);
        return entries;
    }
}
