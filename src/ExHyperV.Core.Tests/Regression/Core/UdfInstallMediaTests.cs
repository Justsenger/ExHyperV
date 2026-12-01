using System.Text;
using ExHyperV.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using static ExHyperV.Core.Tests.InstallMediaTests;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class UdfInstallMediaTests
{
    private const int Partition = 300, Sectors = 640;

    // Independent ECMA-167 descriptor emitter. Store the directory inline, use an EFE
    // with short ads for boot.wim and split install.esd across long ads and an AED.
    private static byte[] Udf(int anchor, bool cycle, bool metadata = false)
    {
        var iso = new byte[Sectors * Sector];
        void Place(int sector, byte[] d) => d.CopyTo(iso, sector * Sector);
        byte[] Desc(int id, int location, Action<byte[]> fill)
        {
            var b = new byte[Sector]; fill(b); Tag(b, id, location); return b;
        }
        static void Tag(byte[] b, int id, int location)
        {
            W16(b, 0, id); W16(b, 2, 3); W16(b, 6, 1); W16(b, 10, b.Length - 16); W32(b, 12, location);
            int crc = 0;
            for (int i = 16; i < b.Length; i++)
            {
                crc ^= b[i] << 8;
                for (int n = 0; n < 8; n++) crc = ((crc << 1) ^ ((crc & 0x8000) != 0 ? 0x1021 : 0)) & 65535;
            }
            W16(b, 8, crc); b[4] = (byte)b.Take(16).Sum(v => v);
        }
        byte[] Fid(string name, int block, bool dir, bool unicode, int location)
        {
            byte[] encoded = unicode ? Encoding.BigEndianUnicode.GetBytes(name) : Encoding.Latin1.GetBytes(name);
            byte[] b = new byte[(39 + encoded.Length + 3) & ~3];
            b[18] = (byte)(dir ? 2 : 0); b[19] = (byte)(encoded.Length + 1); W32(b, 20, Sector); W32(b, 24, block);
            W16(b, 28, metadata ? 1 : 0);
            b[38] = unicode ? (byte)16 : (byte)8; encoded.CopyTo(b, 39); Tag(b, 257, location); return b;
        }
        Place(anchor, Desc(2, anchor, d => { W32(d, 16, 3 * Sector); W32(d, 20, 260); }));
        Place(260, Desc(5, 260, d => { W16(d, 22, 7); W32(d, 188, Partition); W32(d, 192, 80); }));
        Place(261, Desc(6, 261, d => {
            W32(d, 212, Sector); W32(d, 248, Sector); W32(d, 252, 1); W32(d, 264, 6); W32(d, 268, 1);
            d[440] = 1; d[441] = 6; W16(d, 442, 1); W16(d, 444, 7);
            if (metadata)
            {
                W16(d, 256, 1); W32(d, 264, 70); W32(d, 268, 2);
                d[446] = 2; d[447] = 64; "*UDF Metadata Partition"u8.CopyTo(d.AsSpan(451));
                W16(d, 482, 1); W16(d, 484, 7); W32(d, 486, 19); W32(d, 490, 20);
            }
        }));
        Place(262, Desc(8, 262, _ => { }));
        int table = Partition;
        if (metadata)
        {
            table += 30;
            Place(Partition + 20, Desc(266, 20, d =>
            {
                d[27] = 251; W64(d, 56, 16 * Sector); W32(d, 212, 8); W32(d, 216, 16 * Sector); W32(d, 220, 30);
            }));
        }
        Place(table + 1, Desc(256, 1, d => { W32(d, 400, Sector); W32(d, 404, 2); W16(d, 408, metadata ? 1 : 0); }));
        void Inline(int block, byte[] data) => Place(table + block, Desc(261, block, d =>
        {
            d[27] = 4; W16(d, 34, 3); W64(d, 56, (ulong)data.Length); W32(d, 172, data.Length); data.CopyTo(d, 176);
        }));
        Inline(2, Fid("sources", 3, true, true, 2));
        Inline(3, Fid("boot.wim", 4, false, false, 3).Concat(Fid("install.esd", 5, false, true, 3)).ToArray());
        byte[] boot = Wim(true), install = Wim();
        Place(table + 10, boot);
        Place(table + 4, Desc(266, 4, d =>
        {
            d[27] = 5; W64(d, 56, (ulong)boot.Length); W32(d, 212, 8); W32(d, 216, boot.Length); W32(d, 220, 10);
        }));
        Place(Partition + 12, install[..100]);
        Place(Partition + 14, install[100..]);
        Place(table + 5, Desc(261, 5, d =>
        {
            d[27] = 5; W16(d, 34, 1); W64(d, 56, (ulong)install.Length); W32(d, 172, 32);
            W32(d, 176, 100); W32(d, 180, 12); W32(d, 192, 0xc0000000u | Sector); W32(d, 196, 7);
        }));
        Place(Partition + 7, Desc(258, 7, d =>
        {
            W32(d, 20, 16); W32(d, 24, cycle ? 0xc0000000u | Sector : install.Length - 100);
            W32(d, 28, cycle ? 7 : 14);
        }));
        return iso;
    }

    [TestMethod]
    [DataRow(256)]
    [DataRow(Sectors - 257)]
    [DataRow(Sectors - 1)]
    public void MainAndBackupAnchorsReadInlineShortLongAndContinuation(int anchor)
    {
        var probe = Probe(Udf(anchor, false));
        Assert.IsTrue(probe.IsSupported, probe.UnsupportedReason);
        Assert.AreEqual(2, probe.Editions[0].Index);
    }

    [TestMethod]
    public void MetadataPartitionUsesMirrorAndTranslatesLogicalBlocks()
    {
        var result = Probe(Udf(256, false, true));
        Assert.IsTrue(result.IsSupported, result.UnsupportedReason);
    }

    [TestMethod]
    public void CyclicAllocationChainOrDamagedDescriptorIsRejected()
    {
        Assert.IsFalse(Probe(Udf(256, true)).IsSupported);
        var bytes = Udf(256, false);
        bytes[(Partition + 7) * Sector + 8] ^= 1;
        Assert.IsFalse(Probe(bytes).IsSupported);
    }
}
