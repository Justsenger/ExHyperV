using System.Buffers.Binary;
using System.Reflection;
using System.Text;
using ExHyperV.Infrastructure.Interop;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class CoreInputBoundaryTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void EthernetArpRequiresMatchingSender(bool vlan)
    {
        byte[] arp = Convert.FromHexString("0001080006040002020000000001C0A8010100000000000000000000");
        Assert.IsTrue(ArpPacketParser.TryParse(arp, 7, out string mac, out string ip));
        byte[] frame = new byte[(vlan ? 18 : 14) + arp.Length];
        arp.AsSpan(8, 6).CopyTo(frame.AsSpan(6));
        if (vlan) frame[12] = 0x81;
        int offset = frame.Length - arp.Length;
        frame[offset - 2] = 8;
        frame[offset - 1] = 6;
        arp.CopyTo(frame, offset);
        Assert.IsTrue(ArpPacketParser.TryParse(frame, 1, out string frameMac, out string frameIp));
        Assert.AreEqual(mac, frameMac);
        Assert.AreEqual(ip, frameIp);
        frame[11] ^= 1;
        Assert.IsFalse(ArpPacketParser.TryParse(frame, 1, out _, out _));
    }

    [TestMethod]
    public void FullObservationCacheEvictsLeastRecentlyUpdatedMac()
    {
        using var cache = new ArpSnoopService();
        const string ip = "192.0.2.1";
        for (int i = 0; i < ArpSnoopService.MaxObservations; i++)
            cache.RecordObservation(i.ToString("X12"), ip);
        cache.RecordObservation("000000000000", "192.0.2.2");
        cache.RecordObservation("FFFFFFFFFFFF", ip);
        Assert.IsFalse(cache.TryReadObservation("000000000001", out _, out _));
        Assert.IsTrue(cache.TryReadObservation("000000000000", out string updated, out _));
        Assert.AreEqual("192.0.2.2", updated);
        Assert.IsTrue(cache.TryReadObservation("FFFFFFFFFFFF", out _, out _));
    }

    [TestMethod]
    [DataRow(4, 8193)]
    [DataRow(8, int.MinValue)]
    [DataRow(8, 0)]
    [DataRow(12, 24 << 16 | 2)]
    [DataRow(12, 12 << 16 | 1)]
    [DataRow(16, 1)]
    [DataRow(32, 65537)]
    public void InvalidDibHeadersAreRejected(int offset, int value)
    {
        var dib = OnePixelDib();
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(offset), value);
        Assert.ThrowsExactly<ArgumentException>(() => WindowsImageCodec.PngFromDib(dib));
    }

    [TestMethod]
    public void DibChecksPaddedRowsPaletteAndDecodedSize()
    {
        var dib = OnePixelDib();
        Assert.ThrowsExactly<ArgumentException>(() => WindowsImageCodec.PngFromDib(dib.AsSpan(0, 43)));
        dib[14] = 8;
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(32), 257);
        Assert.ThrowsExactly<ArgumentException>(() => WindowsImageCodec.PngFromDib(dib));
        dib = OnePixelDib();
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(4), 8192);
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), 8192);
        Assert.ThrowsExactly<ArgumentException>(() => WindowsImageCodec.PngFromDib(dib));
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(-1)]
    public void DibPreservesBothRowOrientations(int height)
    {
        var dib = OnePixelDib();
        BinaryPrimitives.WriteInt32LittleEndian(dib.AsSpan(8), height);
        var png = WindowsImageCodec.PngFromDib(dib);
        Assert.IsTrue(png.AsSpan().StartsWith(Convert.FromHexString("89504E470D0A1A0A")));
    }

    private static byte[] OnePixelDib()
    {
        byte[] dib = new byte[44];
        dib[0] = 40;
        dib[4] = dib[8] = dib[12] = 1;
        dib[14] = 24;
        return dib;
    }

    [TestMethod]
    [DataRow(2 * 1024 * 1024 + 1, 0)]
    [DataRow(32, 1)]
    [DataRow(31, 0)]
    [DataRow(64, 1)]
    [DataRow(2 * 1024 * 1024, 0)]
    public async Task MetadataRegionMustFitSizeAndTable(int length, int count)
    {
        const int table = 192 * 1024, region = 256 * 1024;
        byte[] disk = new byte[region + length];
        "vhdxfile"u8.CopyTo(disk);
        "regi"u8.CopyTo(disk.AsSpan(table));
        disk[table + 8] = 1;
        new Guid("8B7CA206-4790-4B9A-B8FE-575F050F886E").TryWriteBytes(disk.AsSpan(table + 16));
        BinaryPrimitives.WriteInt64LittleEndian(disk.AsSpan(table + 32), region);
        BinaryPrimitives.WriteInt32LittleEndian(disk.AsSpan(table + 40), length);
        "metadata"u8.CopyTo(disk.AsSpan(region));
        disk[region + 10] = (byte)count;
        Func<Stream> open = () => new MemoryStream(disk, writable: false);
        var method = typeof(VmImportService).GetMethod("ReadVhdxMetadataAsync", BindingFlags.Static | BindingFlags.NonPublic)!;
        Task ReadMetadata() => (Task)method.Invoke(null, [open, disk.LongLength, CancellationToken.None])!;
        if (length is 64 or 2 * 1024 * 1024)
            await ReadMetadata();
        else
            await Assert.ThrowsExactlyAsync<InvalidDataException>(ReadMetadata);
    }

    [TestMethod]
    public void ParentLocatorSkipsInvalidOffsetsAndReadsValidPath()
    {
        var parse = typeof(VmImportService).GetMethod("ParseVhdxParentLocator", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<ParentLocatorParser>();
        byte[] data = new byte[80];
        data[18] = 2;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), int.MaxValue);
        data[28] = 2;
        data[32] = 44;
        data[36] = 70;
        data[40] = (byte)Encoding.Unicode.GetBytes("relative_path", data.AsSpan(44));
        data[42] = (byte)Encoding.Unicode.GetBytes("p", data.AsSpan(70));
        Assert.AreEqual("p", parse(data));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(36), -1);
        Assert.IsNull(parse(data));
    }

    private delegate string? ParentLocatorParser(ReadOnlySpan<byte> data);
}
