using System.Text;
using static ExHyperV.Services.OpticalFile;

namespace ExHyperV.Services;

// ECMA-167 parts 3 and 4, with physical and UDF metadata partition maps.
// Only installation metadata and declared distribution language packs are traversed.
internal sealed class UdfDirectory(Stream source, CancellationToken cancel)
{
    private readonly record struct Address(uint Block, ushort Partition);
    private readonly Dictionary<ushort, (uint Start, uint Length)> partitions = [];
    private readonly List<ushort> maps = [];
    private readonly Dictionary<ushort, OpticalFile> metadata = [];
    private readonly HashSet<Address> directories = [];
    private readonly OpticalFiles files = new();
    private int entries;

    internal static OpticalFiles? TryRead(Stream source, CancellationToken cancel)
    {
        long sectors = source.Length / Sector;
        bool recognized = false;
        // N is the last logical sector, not the number of sectors.
        foreach (long n in new[] { 256L, sectors - 257, sectors - 1 }.Distinct().Where(i => i >= 0 && i < sectors))
        {
            cancel.ThrowIfCancellationRequested();
            var anchor = Block(source, n);
            if (U16(anchor, 0) != 2 || U16(anchor, 2) is not (2 or 3) || U32(anchor, 12) != n) continue;
            recognized = true;
            foreach (int extent in new[] { 16, 24 })
            {
                try
                {
                    CheckTag(anchor, 2, n);
                    var volume = new UdfDirectory(source, cancel);
                    volume.ReadVolume(U32(anchor, extent + 4), U32(anchor, extent));
                    return volume.files;
                }
                catch (InvalidDataException) { } // Try the reserve sequence, then backup anchors.
            }
        }
        Require(!recognized);
        return null;
    }

    private void ReadVolume(uint block, uint bytes)
    {
        Require(bytes >= Sector && bytes % Sector == 0 && bytes / Sector <= 1024);
        byte[]? logical = null;
        for (int i = 0; i < bytes / Sector; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var d = Block(source, (long)block + i);
            int id = U16(d, 0);
            CheckTag(d, id, (long)block + i);
            if (id == 8) break;
            if (id == 5) partitions[U16(d, 22)] = (U32(d, 188), U32(d, 192));
            if (id == 6) logical = d;
        }
        Require(logical != null && U32(logical, 212) == Sector);
        uint mapCount = U32(logical!, 268), mapBytes = U32(logical!, 264);
        Require(mapCount is > 0 and <= 64 && mapBytes <= Sector - 440);
        var metadataLocations = new List<(ushort Index, uint Main, uint Mirror)>();
        for (int i = 440; i < 440 + mapBytes;)
        {
            Require(i + 2 <= 440 + mapBytes && maps.Count < mapCount);
            int size = logical![i + 1];
            Require(i + size <= 440 + mapBytes);
            if (logical[i] == 1)
            {
                Require(size == 6 && U16(logical, i + 2) == 1);
                maps.Add(U16(logical, i + 4));
            }
            else
            {
                Require(logical[i] == 2 && size == 64 && U16(logical, i + 36) == 1 &&
                    logical.AsSpan(i + 5, 23).SequenceEqual("*UDF Metadata Partition"u8));
                metadataLocations.Add(((ushort)maps.Count, U32(logical, i + 40), U32(logical, i + 44)));
                maps.Add(U16(logical, i + 38));
            }
            i += size;
        }
        Require(maps.Count == mapCount);
        foreach (var m in metadataLocations)
        {
            int physical = Enumerable.Range(0, maps.Count).FirstOrDefault(i => maps[i] == maps[m.Index] &&
                !metadataLocations.Any(other => other.Index == i), -1);
            Require(physical >= 0);
            try { metadata[m.Index] = Open(new(m.Main, (ushort)physical), 250); }
            catch (InvalidDataException) { metadata[m.Index] = Open(new(m.Mirror, (ushort)physical), 251); }
        }
        var fs = LongAddress(logical!, 248);
        var fsd = Block(source, PhysicalBlock(fs));
        CheckTag(fsd, 256, fs.Block);
        Visit(LongAddress(fsd, 400), "");
    }

    private static Address LongAddress(byte[] d, int p) => new(U32(d, p + 4), U16(d, p + 8));

    private IEnumerable<OpticalExtent> Resolve(Address address, long bytes)
    {
        Require(address.Partition < maps.Count);
        if (metadata.TryGetValue(address.Partition, out var file)) return file.Slice((long)address.Block * Sector, bytes);
        Require(partitions.TryGetValue(maps[address.Partition], out var part));
        Require((long)part.Start + part.Length <= source.Length / Sector && address.Block < part.Length &&
            bytes <= ((long)part.Length - address.Block) * Sector);
        return [new(((long)part.Start + address.Block) * Sector, bytes)];
    }

    private long PhysicalBlock(Address address)
    {
        var block = Resolve(address, Sector).First();
        Require(block.Length == Sector && block.Offset % Sector == 0);
        return block.Offset / Sector;
    }

    private void Visit(Address address, string parent)
    {
        Require(directories.Count < MaxDirectories && directories.Add(address));
        var data = Open(address, 4).Directory();
        for (int p = 0; p < data.Length;)
        {
            cancel.ThrowIfCancellationRequested();
            Require(++entries <= MaxEntries && p <= data.Length - 38);
            int flags = data[p + 18], nameLength = data[p + 19], start = 38 + U16(data, p + 36);
            int size = (start + nameLength + 3) & ~3;
            Require(size <= data.Length - p);
            CheckTag(data.AsSpan(p, size), 257, null);
            if ((flags & 12) == 0 && nameLength > 1)
            {
                int s = p + start;
                string name = data[s] switch
                {
                    8 => Encoding.Latin1.GetString(data, s + 1, nameLength - 1),
                    16 when nameLength % 2 == 1 => Encoding.BigEndianUnicode.GetString(data, s + 1, nameLength - 1),
                    _ => throw new InvalidDataException()
                };
                bool dir = (flags & 2) != 0;
                files.Observe(parent, name, dir);
                if (Wanted(name, parent, dir))
                {
                    var child = LongAddress(data, p + 20);
                    string path = EntryPath(parent, name);
                    if (dir) Visit(child, path);
                    else Require(files.TryAdd(path, Open(child, 5)));
                }
            }
            p += size;
        }
    }

    private OpticalFile Open(Address entry, int fileType)
    {
        long physical = PhysicalBlock(entry);
        var d = Block(source, physical);
        int tag = U16(d, 0);
        Require(tag is 261 or 266);
        CheckTag(d, tag, entry.Block);
        Require(d[27] == fileType);
        int format = U16(d, 34) & 7;
        ulong length = U64(d, 56);
        Require(length <= (ulong)source.Length);
        int fields = tag == 261 ? 168 : 208;
        uint attributes = U32(d, fields), descriptors = U32(d, fields + 4);
        Require(attributes <= Sector && descriptors <= Sector && fields + 8L + attributes + descriptors <= Sector);
        int start = fields + 8 + (int)attributes;
        if (format == 3)
        {
            Require(length <= descriptors);
            return new(source, [new(physical * Sector + start, (long)length)], (long)length);
        }
        Require(format is 0 or 1);
        int stride = format == 0 ? 8 : 16;
        List<OpticalExtent> ranges = [];
        var chain = new HashSet<Address> { entry };
        int end = start + (int)descriptors;
        ushort partition = entry.Partition;
        for (int p = start; p < end;)
        {
            cancel.ThrowIfCancellationRequested();
            Require(p <= end - stride && ranges.Count + chain.Count < MaxExtents);
            uint packed = U32(d, p);
            uint bytes = packed & 0x3fffffff;
            var next = new Address(U32(d, p + 4), format == 0 ? partition : U16(d, p + 8));
            p += stride;
            if (bytes == 0) { Require(p == end); break; }
            if ((packed >> 30) == 3)
            {
                Require(p == end && chain.Add(next) && bytes <= Sector);
                d = Block(source, PhysicalBlock(next));
                CheckTag(d, 258, next.Block);
                uint count = U32(d, 20);
                Require(bytes >= 24 && count <= bytes - 24 && count <= Sector - 24);
                partition = next.Partition;
                p = 24;
                end = p + (int)count;
            }
            else
            {
                Require((packed >> 30) == 0);
                foreach (var part in Resolve(next, bytes))
                {
                    Require(ranges.Count < MaxExtents);
                    ranges.Add(part);
                }
            }
        }
        return new(source, ranges, (long)length);
    }

    internal static void CheckTag(ReadOnlySpan<byte> d, int id, long? location)
    {
        Require(d.Length >= 16 && U16(d, 0) == id && U16(d, 2) is 2 or 3
            && (location == null || U32(d, 12) == location));
        int sum = 0;
        for (int i = 0; i < 16; i++) if (i != 4) sum += d[i];
        int length = U16(d, 10);
        Require((byte)sum == d[4] && length <= d.Length - 16);
        ushort crc = 0;
        foreach (byte value in d.Slice(16, length))
        {
            crc ^= (ushort)(value << 8);
            for (int bit = 0; bit < 8; bit++)
                crc = (ushort)((crc & 0x8000) == 0 ? crc << 1 : (crc << 1) ^ 0x1021);
        }
        Require(crc == U16(d, 8));
    }
}
