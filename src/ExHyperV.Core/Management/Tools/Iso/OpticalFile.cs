using System.Buffers.Binary;

namespace ExHyperV.Services;

// Optical extents describe only recorded bytes. Every physical read is bounded by both
// the logical file and the underlying ISO. WIM payloads can exceed 4 GiB.
internal readonly record struct OpticalExtent(long Offset, long Length);

internal sealed class OpticalFile
{
    internal const int Sector = 2048;
    internal const int MaxExtents = 8192;
    internal const int MaxEntries = 32768;
    internal const int MaxDirectoryBytes = 8 << 20;
    private readonly Stream source;
    private readonly OpticalExtent[] extents;
    internal long Length { get; }

    internal OpticalFile(Stream source, IEnumerable<OpticalExtent> ranges, long length)
    {
        this.source = source;
        extents = ranges.ToArray();
        Require(extents.Length <= MaxExtents);
        foreach (var e in extents)
            Require(e.Offset >= 0 && e.Length >= 0 && e.Offset <= source.Length - e.Length);
        long last = 0;
        foreach (var e in extents.Where(e => e.Length > 0).OrderBy(e => e.Offset))
        {
            Require(e.Offset >= last);
            last = e.Offset + e.Length;
        }
        Require(length >= 0 && length <= extents.Sum(e => e.Length));
        Length = length;
    }

    internal IEnumerable<OpticalExtent> Slice(long offset, long count)
    {
        Require(count >= 0 && offset >= 0 && offset <= Length - count);
        foreach (var extent in extents)
        {
            if (count == 0) yield break;
            if (offset >= extent.Length) { offset -= extent.Length; continue; }
            long take = Math.Min(count, extent.Length - offset);
            yield return new(extent.Offset + offset, take);
            count -= take;
            offset = 0;
        }
    }

    internal byte[] Read(long offset, int count)
    {
        Require(count >= 0 && offset >= 0 && offset <= Length - count);
        var bytes = new byte[count];
        int written = 0;
        foreach (var part in Slice(offset, count))
        {
            int take = checked((int)part.Length);
            source.Position = part.Offset;
            source.ReadExactly(bytes.AsSpan(written, take));
            written += take;
        }
        return bytes;
    }

    internal byte[] Directory()
    {
        Require(Length <= MaxDirectoryBytes);
        return Read(0, (int)Length);
    }

    internal static byte[] Block(Stream source, long block)
    {
        Require(block >= 0 && block < source.Length / Sector);
        source.Position = block * Sector;
        var bytes = new byte[Sector];
        source.ReadExactly(bytes);
        return bytes;
    }

    internal static ushort U16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(offset, 2));
    internal static uint U32(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(offset, 4));
    internal static ulong U64(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(offset, 8));
    internal static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("Invalid optical image structure.");
    }

    internal static bool Wanted(string name, bool root, bool directory) => directory
        ? root && name.Equals("sources", StringComparison.OrdinalIgnoreCase)
        : root ? name.Equals("autounattend.xml", StringComparison.OrdinalIgnoreCase)
        : name.ToUpperInvariant() is "BOOT.WIM" or "INSTALL.WIM" or "INSTALL.ESD" or "INSTALL.SWM" or "EI.CFG" or "PID.TXT" or "LANG.INI";
}
