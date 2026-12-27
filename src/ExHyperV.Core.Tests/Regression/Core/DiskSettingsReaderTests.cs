using System.Buffers.Binary;
using System.IO;
using System.Text;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
[TestCategory("OperationQuery")]
public sealed class DiskSettingsReaderTests
{
    private static void Check(bool condition, string scenario) => Assert.IsTrue(condition, scenario);

    [TestMethod]
    [TestCategory("OperationResource")]
    public void DiskMetadata_ServiceOwnershipAndFailureRecovery() =>
        DiskSettingsReaderChecks.CheckOwnershipAndRecovery(Check);

    [TestMethod]
    public void DiskMetadata_MissingFilesSkipQueriesAndRecover() =>
        DiskSettingsReaderChecks.CheckMissingFiles(Check);

    [TestMethod]
    public void DiskMetadata_CacheHitsAndUncertainFileErrors() =>
        DiskSettingsReaderChecks.CheckCacheHitsAndUncertainErrors(Check);

    [TestMethod]
    public void VmStorageFields_ExposesDifferencingChainFields()
    {
        IReadOnlyList<VmQueryField> items = VmStorageFields.Items;
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.ParentPath);
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.DiffDepth);
        CollectionAssert.Contains((System.Collections.ICollection)items, VmStorageFields.BasePath);
    }

    [TestMethod]
    public void VirtualDiskLinkage_ReadsVhdxAndVhdChainsWhileOpenShared()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-DiffTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string basePath = Path.Combine(tempDir, "test.vhdx");
            string snap1Path = Path.Combine(tempDir, "test_11111111-1111-1111-1111-111111111111.avhdx");
            string snap2Path = Path.Combine(tempDir, "test_22222222-2222-2222-2222-222222222222.avhdx");
            string snap3Path = Path.Combine(tempDir, "test_33333333-3333-3333-3333-333333333333.avhdx");

            WriteMinimalVhdx(basePath, 64L << 30, hasParent: false, isFixed: false, relativeParent: null, absoluteParent: null);
            WriteMinimalVhdx(snap1Path, 64L << 30, hasParent: true, isFixed: false, relativeParent: ".\\test.vhdx", absoluteParent: basePath);
            WriteMinimalVhdx(snap2Path, 64L << 30, hasParent: true, isFixed: false, relativeParent: ".\\" + Path.GetFileName(snap1Path), absoluteParent: snap1Path);
            WriteMinimalVhdx(snap3Path, 64L << 30, hasParent: true, isFixed: false, relativeParent: ".\\" + Path.GetFileName(snap2Path), absoluteParent: snap2Path);

            using var activeBase = new FileStream(basePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            using var activeSnap1 = new FileStream(snap1Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            using var activeSnap2 = new FileStream(snap2Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            using var activeSnap3 = new FileStream(snap3Path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            Assert.IsTrue(VirtualDiskLinkage.TryReadBinaryMetadata(snap3Path, out var meta3));
            Assert.AreEqual(".vhdx", meta3.Format);
            Assert.AreEqual("Differencing", meta3.Type);
            Assert.AreEqual(64L << 30, meta3.VirtualCapacityBytes);
            Assert.AreEqual(Path.GetFullPath(snap2Path), meta3.ParentPath);

            Assert.IsTrue(VirtualDiskLinkage.TryReadBinaryMetadata(basePath, out var baseMeta));
            Assert.AreEqual("Dynamic", baseMeta.Type);
            Assert.IsNull(baseMeta.ParentPath);

            string vhdBase = Path.Combine(tempDir, "legacy.vhd");
            string vhdChild = Path.Combine(tempDir, "legacy_44444444-4444-4444-4444-444444444444.avhd");
            WriteMinimalVhd(vhdBase, 16L << 30, diskType: 2, relativeParent: null, absoluteParent: null);
            WriteMinimalVhd(vhdChild, 16L << 30, diskType: 4, relativeParent: ".\\legacy.vhd", absoluteParent: vhdBase);

            using var activeVhdBase = new FileStream(vhdBase, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            using var activeVhdChild = new FileStream(vhdChild, FileMode.Open, FileAccess.ReadWrite, FileShare.Read | FileShare.Delete);
            Assert.IsTrue(VirtualDiskLinkage.TryReadBinaryMetadata(vhdBase, out var vhdBaseMeta));
            Assert.AreEqual(".vhd", vhdBaseMeta.Format);
            Assert.AreEqual("Fixed", vhdBaseMeta.Type);
            Assert.IsTrue(VirtualDiskLinkage.TryReadBinaryMetadata(vhdChild, out var vhdChildMeta));
            Assert.AreEqual(".vhd", vhdChildMeta.Format);
            Assert.AreEqual("Differencing", vhdChildMeta.Type);
            Assert.AreEqual(Path.GetFullPath(vhdBase), vhdChildMeta.ParentPath);
            using (var reader = new VirtualDiskMetadataReader())
            {
                var summary3 = reader.ReadDifferencingChainSummary(snap3Path);
                Assert.AreEqual(Path.GetFullPath(snap2Path), summary3.ParentPath);
                Assert.AreEqual(3, summary3.DiffDepth);
                Assert.AreEqual(Path.GetFullPath(basePath), summary3.BasePath);

                var summary1 = reader.ReadDifferencingChainSummary(snap1Path);
                Assert.AreEqual(Path.GetFullPath(basePath), summary1.ParentPath);
                Assert.AreEqual(1, summary1.DiffDepth);
                Assert.AreEqual(Path.GetFullPath(basePath), summary1.BasePath);

                var summaryBase = reader.ReadDifferencingChainSummary(basePath);
                Assert.IsNull(summaryBase.ParentPath);
                Assert.AreEqual(0, summaryBase.DiffDepth);
                Assert.IsNull(summaryBase.BasePath);

                var summaryVhd = reader.ReadDifferencingChainSummary(vhdChild);
                Assert.AreEqual(Path.GetFullPath(vhdBase), summaryVhd.ParentPath);
                Assert.AreEqual(1, summaryVhd.DiffDepth);
                Assert.AreEqual(Path.GetFullPath(vhdBase), summaryVhd.BasePath);
            }

            activeSnap1.Dispose();
            File.Delete(snap1Path);
            using (var reader = new VirtualDiskMetadataReader())
            {
                var broken = reader.ReadDifferencingChainSummary(snap3Path);
                Assert.AreEqual(Path.GetFullPath(snap2Path), broken.ParentPath);
                Assert.AreEqual(2, broken.DiffDepth);
                Assert.IsNull(broken.BasePath);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void BinaryMetadataRequiresReplayedVhdxLog()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.vhdx");
        try
        {
            WriteMinimalVhdx(path, 1L << 30, false, false, null, null);
            var data = File.ReadAllBytes(path);
            Array.Resize(ref data, 3 << 20);
            var header = data.AsSpan(131072, 4096);
            BinaryPrimitives.WriteUInt64LittleEndian(header[72..], 2 << 20);
            foreach (var log in new[] { Guid.NewGuid(), Guid.Empty })
            {
                log.TryWriteBytes(header[48..]);
                header.Slice(4, 4).Clear();
                BinaryPrimitives.WriteUInt32LittleEndian(header[4..], ComputeCrc32c(header));
                File.WriteAllBytes(path, data);
                Assert.AreEqual(log == Guid.Empty, VirtualDiskLinkage.TryReadBinaryMetadata(path, out _));
            }
        }
        finally { File.Delete(path); }
    }

    internal static void WriteMinimalVhdx(string path, long virtualSize, bool hasParent, bool isFixed,
        string? relativeParent, string? absoluteParent, Guid? dataWriteGuid = null, Guid? parentLinkage = null)
    {
        int metaOffset = 1024 * 1024;
        int metaSize = 65536;
        var data = new byte[metaOffset + metaSize];
        "vhdxfile"u8.CopyTo(data.AsSpan(0));

        WriteVhdxHeader(data.AsSpan(65536, 4096), sequence: 1);
        WriteVhdxHeader(data.AsSpan(131072, 4096), sequence: 2, dataWriteGuid: dataWriteGuid);

        var region = data.AsSpan(192 * 1024, 65536);
        "regi"u8.CopyTo(region);
        BinaryPrimitives.WriteInt32LittleEndian(region[8..], 1);
        new Guid("8b7ca206-4790-4b9a-b8fe-575f050f886e").TryWriteBytes(region[16..]);
        BinaryPrimitives.WriteInt64LittleEndian(region[32..], metaOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(region[40..], (uint)metaSize);
        BinaryPrimitives.WriteUInt32LittleEndian(region[4..], ComputeCrc32c(region));

        var meta = data.AsSpan(metaOffset, metaSize);
        "metadata"u8.CopyTo(meta);
        ushort entryCount = (ushort)(hasParent ? 3 : 2);
        BinaryPrimitives.WriteUInt16LittleEndian(meta[10..], entryCount);

        int nextData = 512;
        static void WriteMetaEntry(Span<byte> metaTable, int idx, Guid id, int dataOff, int length)
        {
            var e = metaTable.Slice(32 + idx * 32, 32);
            id.TryWriteBytes(e);
            BinaryPrimitives.WriteUInt32LittleEndian(e[16..], (uint)dataOff);
            BinaryPrimitives.WriteUInt32LittleEndian(e[20..], (uint)length);
        }

        WriteMetaEntry(meta, 0, new Guid("caa16737-fa36-4d43-b3b6-33f0aa44e76b"), nextData, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(meta[nextData..], 32u * 1024 * 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(meta[(nextData + 4)..], (isFixed ? 1u : 0u) | (hasParent ? 2u : 0u));
        nextData += 16;

        WriteMetaEntry(meta, 1, new Guid("2fa54224-cd1b-4876-b211-5dbed83bf4b8"), nextData, 8);
        BinaryPrimitives.WriteUInt64LittleEndian(meta[nextData..], (ulong)virtualSize);
        nextData += 16;

        if (hasParent)
        {
            var pairs = new List<(string Key, string Val)>();
            if (!string.IsNullOrEmpty(relativeParent)) pairs.Add(("relative_path", relativeParent));
            if (!string.IsNullOrEmpty(absoluteParent)) pairs.Add(("absolute_win32_path", absoluteParent));
            if (parentLinkage is Guid linkage) pairs.Add(("parent_linkage", linkage.ToString("B")));
            int locStart = nextData;
            new Guid("b04aefb7-d19e-4a81-b789-25b8e9445913").TryWriteBytes(meta[locStart..]);
            BinaryPrimitives.WriteUInt16LittleEndian(meta[(locStart + 18)..], (ushort)pairs.Count);
            int strOff = 20 + pairs.Count * 12;
            for (int i = 0; i < pairs.Count; i++)
            {
                byte[] kb = Encoding.Unicode.GetBytes(pairs[i].Key);
                byte[] vb = Encoding.Unicode.GetBytes(pairs[i].Val);
                int eOff = locStart + 20 + i * 12;
                BinaryPrimitives.WriteUInt32LittleEndian(meta[eOff..], (uint)strOff);
                BinaryPrimitives.WriteUInt32LittleEndian(meta[(eOff + 4)..], (uint)(strOff + kb.Length));
                BinaryPrimitives.WriteUInt16LittleEndian(meta[(eOff + 8)..], (ushort)kb.Length);
                BinaryPrimitives.WriteUInt16LittleEndian(meta[(eOff + 10)..], (ushort)vb.Length);
                kb.CopyTo(meta[(locStart + strOff)..]);
                strOff += kb.Length;
                vb.CopyTo(meta[(locStart + strOff)..]);
                strOff += vb.Length;
            }
            WriteMetaEntry(meta, 2, new Guid("a8d35f2d-b30b-454d-abf7-d3d84834ab0c"), nextData, strOff);
        }
        File.WriteAllBytes(path, data);
    }

    private static void WriteVhdxHeader(Span<byte> header, ulong sequence, Guid? dataWriteGuid = null)
    {
        "head"u8.CopyTo(header);
        BinaryPrimitives.WriteUInt64LittleEndian(header[8..], sequence);
        Guid.NewGuid().TryWriteBytes(header[16..]);
        (dataWriteGuid ?? Guid.NewGuid()).TryWriteBytes(header[32..]);
        BinaryPrimitives.WriteUInt16LittleEndian(header[66..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[68..], 1024 * 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(header[4..], ComputeCrc32c(header));
    }

    internal static void WriteMinimalVhd(string path, long virtualSize, uint diskType, string? relativeParent,
        string? absoluteParent, Guid? uniqueId = null, Guid? parentUniqueId = null)
    {
        byte[] relBytes = string.IsNullOrEmpty(relativeParent) ? [] : Encoding.Unicode.GetBytes(relativeParent);
        byte[] absBytes = string.IsNullOrEmpty(absoluteParent) ? [] : Encoding.Unicode.GetBytes(absoluteParent);
        int dynOffset = 512;
        int loc1Offset = dynOffset + 1024;
        int loc2Offset = loc1Offset + Math.Max(512, relBytes.Length);
        int footerOffset = diskType == 4 ? loc2Offset + Math.Max(512, absBytes.Length) : 0;
        var data = new byte[footerOffset + 512];

        var footer = data.AsSpan(footerOffset, 512);
        "conectix"u8.CopyTo(footer);
        BinaryPrimitives.WriteUInt32BigEndian(footer[8..], 2);
        BinaryPrimitives.WriteUInt32BigEndian(footer[12..], 0x00010000);
        BinaryPrimitives.WriteUInt64BigEndian(footer[16..], diskType == 2 ? ulong.MaxValue : (ulong)dynOffset);
        BinaryPrimitives.WriteUInt64BigEndian(footer[40..], (ulong)virtualSize);
        BinaryPrimitives.WriteUInt64BigEndian(footer[48..], (ulong)virtualSize);
        BinaryPrimitives.WriteUInt32BigEndian(footer[60..], diskType);
        if (uniqueId is Guid id) id.TryWriteBytes(footer[68..], bigEndian: true, out _);
        BinaryPrimitives.WriteUInt32BigEndian(footer[64..], ComputeVhdChecksum(footer, 64));

        if (diskType == 4)
        {
            footer.CopyTo(data.AsSpan(0, 512));
            var dyn = data.AsSpan(dynOffset, 1024);
            "cxsparse"u8.CopyTo(dyn);
            BinaryPrimitives.WriteUInt64BigEndian(dyn[8..], ulong.MaxValue);
            BinaryPrimitives.WriteUInt64BigEndian(dyn[16..], 1536);
            BinaryPrimitives.WriteUInt32BigEndian(dyn[24..], 0x00010000);
            if (parentUniqueId is Guid parentId) parentId.TryWriteBytes(dyn[40..], bigEndian: true, out _);
            if (relBytes.Length > 0)
            {
                relBytes.CopyTo(data.AsSpan(loc1Offset));
                BinaryPrimitives.WriteUInt32BigEndian(dyn[576..], 0x57327275u);
                BinaryPrimitives.WriteUInt32BigEndian(dyn[(576 + 8)..], (uint)relBytes.Length);
                BinaryPrimitives.WriteUInt64BigEndian(dyn[(576 + 16)..], (ulong)loc1Offset);
            }
            if (absBytes.Length > 0)
            {
                absBytes.CopyTo(data.AsSpan(loc2Offset));
                BinaryPrimitives.WriteUInt32BigEndian(dyn[600..], 0x57326B75u);
                BinaryPrimitives.WriteUInt32BigEndian(dyn[(600 + 8)..], (uint)absBytes.Length);
                BinaryPrimitives.WriteUInt64BigEndian(dyn[(600 + 16)..], (ulong)loc2Offset);
            }
            BinaryPrimitives.WriteUInt32BigEndian(dyn[36..], ComputeVhdChecksum(dyn, 36));
        }
        File.WriteAllBytes(path, data);
    }

    private static uint ComputeCrc32c(ReadOnlySpan<byte> buffer)
    {
        uint crc = uint.MaxValue;
        for (int i = 0; i < buffer.Length; i++)
        {
            byte value = (i >= 4 && i < 8) ? (byte)0 : buffer[i];
            crc ^= value;
            for (int bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ ((crc & 1) == 0 ? 0u : 0x82F63B78u);
        }
        return ~crc;
    }

    private static uint ComputeVhdChecksum(ReadOnlySpan<byte> sector, int checksumOffset)
    {
        uint sum = 0;
        for (int i = 0; i < sector.Length; i++)
        {
            if (i >= checksumOffset && i < checksumOffset + 4) continue;
            sum += sector[i];
        }
        return ~sum;
    }
}
