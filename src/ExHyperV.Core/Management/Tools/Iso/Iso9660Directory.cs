using System.Text;
using static ExHyperV.Services.OpticalFile;

namespace ExHyperV.Services;

internal static class Iso9660Directory
{
    internal static OpticalFiles Read(Stream source, CancellationToken cancel)
    {
        byte[]? descriptor = null;
        bool joliet = false;
        for (int sector = 16; sector < 144; sector++)
        {
            cancel.ThrowIfCancellationRequested();
            var data = Block(source, sector);
            if (!data.AsSpan(1, 5).SequenceEqual("CD001"u8)) continue;
            if (data[0] == 255) break;
            bool unicode = data[0] == 2 && data[88] == '%' && data[89] == '/' && data[90] is 64 or 67 or 69;
            if (unicode || descriptor == null && data[0] == 1)
            {
                Require(data[6] == 1 && U16(data, 128) == Sector);
                descriptor = data;
                joliet = unicode;
            }
        }
        Require(descriptor != null);
        var files = new OpticalFiles();
        var visited = new HashSet<long>();
        int entries = 0;
        Visit(Extent(descriptor!.AsSpan(156)), "");
        return files;

        void Visit(OpticalExtent directory, string parent)
        {
            Require(visited.Count < MaxDirectories && visited.Add(directory.Offset));
            var data = new OpticalFile(source, [directory], directory.Length).Directory();
            List<OpticalExtent> segments = [];
            string? pending = null;
            for (int offset = 0; offset < data.Length;)
            {
                cancel.ThrowIfCancellationRequested();
                int size = data[offset];
                if (size == 0) { offset += Sector - offset % Sector; continue; }
                Require(++entries <= MaxEntries && size >= 34 && offset <= data.Length - size && size <= Sector - offset % Sector);
                var record = data.AsSpan(offset, size);
                offset += size;
                int nameSize = record[32];
                Require(nameSize > 0 && 33 + nameSize <= size);
                if (nameSize == 1 && record[33] <= 1) { Require(pending == null); continue; }
                Require(!joliet || nameSize % 2 == 0);
                var name = (joliet ? Encoding.BigEndianUnicode : Encoding.ASCII).GetString(record.Slice(33, nameSize));
                name = name.Split(';')[0].TrimEnd('.');
                bool dir = (record[25] & 2) != 0;
                files.Observe(parent, name, dir);
                Require(pending == null || pending.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (!Wanted(name, parent, dir)) continue;
                Require(record[26] == 0 && record[27] == 0);
                var extent = Extent(record);
                string path = EntryPath(parent, name);
                if (dir) { Require((record[25] & 128) == 0); Visit(extent, path); continue; }
                Require(segments.Count < MaxExtents);
                segments.Add(extent);
                if ((record[25] & 128) != 0) { pending = name; continue; }
                var file = new OpticalFile(source, segments, segments.Sum(x => x.Length));
                Require(files.TryAdd(path, file));
                segments.Clear();
                pending = null;
            }
            Require(pending == null);
        }
    }

    private static OpticalExtent Extent(ReadOnlySpan<byte> record) =>
        new(((long)U32(record, 2) + record[1]) * Sector, U32(record, 10));
}
