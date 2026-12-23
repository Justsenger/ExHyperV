using System.Buffers.Binary;
using System.Globalization;

namespace ExHyperV.Services;

// Optical extents describe only recorded bytes. Every physical read is bounded by both
// the logical file and the underlying ISO. WIM payloads can exceed 4 GiB.
internal readonly record struct OpticalExtent(long Offset, long Length);

internal sealed class OpticalFiles() : Dictionary<string, OpticalFile>(StringComparer.OrdinalIgnoreCase)
{
    internal bool StandardPeLayout { get; private set; } = true;

    internal void Observe(string parent, string name, bool directory)
    {
        if (!StandardPeLayout) return;
        if (parent.Equals("sources", StringComparison.OrdinalIgnoreCase))
            StandardPeLayout = !directory && name.Equals("boot.wim", StringComparison.OrdinalIgnoreCase);
        else if (parent.Length == 0)
        {
            if (!directory) StandardPeLayout = name.ToUpperInvariant() is "BOOTMGR" or "BOOTMGR.EFI";
            else if (name.ToUpperInvariant() is not ("BOOT" or "EFI" or "SOURCES"))
            {
                StandardPeLayout = name.Length <= 85 && name.IndexOf('-') is 2 or 3;
                if (StandardPeLayout)
                    try { _ = CultureInfo.GetCultureInfo(name); }
                    catch (CultureNotFoundException) { StandardPeLayout = false; }
            }
        }
    }
}

internal sealed class OpticalFile
{
    internal const int Sector = 2048;
    internal const int MaxExtents = 8192;
    internal const int MaxEntries = 32768;
    internal const int MaxDirectories = 256;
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

    internal static bool Wanted(string name, string parent, bool directory) => parent.ToUpperInvariant() switch
    {
        "" => directory ? name.ToUpperInvariant() is "SOURCES" or "LANGPACKS" or "PRELOAD" or "EFI"
            : name.ToUpperInvariant() is "AUTOUNATTEND.XML" or "VALIDATIONOS.WIM" or "SETUP.EXE",
        "SOURCES" => !directory && (name.ToUpperInvariant() is "BOOT.WIM" or "INSTALL.WIM" or "INSTALL.ESD"
            or "EI.CFG" or "PID.TXT" or "LANG.INI" or "PRODUCT.INI" || IsSplitPart(name, "install")),
        "PRELOAD" => !directory && IsSplitPart(name, "base"),
        "EFI" => directory && name.Equals("BOOT", StringComparison.OrdinalIgnoreCase),
        "EFI/BOOT" => !directory && name.ToUpperInvariant() is "BOOTAA64.EFI" or "BOOTX64.EFI",
        "LANGPACKS" => directory && name.Length is > 0 and <= 85 && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'),
        _ => !directory && name.Equals("lp.cab", StringComparison.OrdinalIgnoreCase)
    };

    internal static string EntryPath(string parent, string name) =>
        parent.Length == 0 || parent.Equals("sources", StringComparison.OrdinalIgnoreCase) ? name : parent + "/" + name;

    internal static bool IsSplitPart(string name, string stem) => name.StartsWith(stem, StringComparison.OrdinalIgnoreCase)
        && name.EndsWith(".swm", StringComparison.OrdinalIgnoreCase);
}
