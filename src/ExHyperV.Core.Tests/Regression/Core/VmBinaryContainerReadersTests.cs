using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using ExHyperV.Tools;
using ExHyperV.Vmcx;
using ExHyperV.Vmcx.Internal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class VmBinaryContainerReadersTests
{
    private static readonly Guid BiosDeviceType = new("87b88754-8b2d-4c5c-9b22-018a88e7c5a1");
    private static readonly Guid BiosInstanceId = new("11111111-2222-3333-4444-555555555555");
    private static readonly Guid GuestStatePartitionType = new("700f0c12-1515-4e4d-8d32-53f685bf44af");

    [TestMethod]
    public void VmDataStoreReader_MatchesNativeVmDataStoreBitForBit_AcrossTypesSelectorsDuplicatesAndOutOfLine()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "VmDataStore.dll")))
            return;

        string root = Directory.CreateTempSubdirectory("ExHyperV-VmDataStoreParity-").FullName;
        try
        {
            string vmcxPath = Path.Combine(root, "parity.vmcx");
            SeedMinimalVmcx(vmcxPath);

            var doc = VmcxDocument.Read(vmcxPath);
            var edit = doc.BeginEdit();
            var cfg = edit.Find("/configuration").Single();

            // Mixed case, underscore vs uppercase/lowercase (_stricmp ordering), and UTF-8 Chinese keys.
            var mix = edit.AddContainer(cfg, "Ordering_Probe");
            edit.AddValue(mix, "z_last", VmcxValue.Integer(long.MinValue));
            edit.AddValue(mix, "A_upper", VmcxValue.UnsignedInteger(ulong.MaxValue));
            edit.AddValue(mix, "_underscore_first", VmcxValue.Double(Math.PI));
            edit.AddValue(mix, "a_lower", VmcxValue.Boolean(true));
            edit.AddValue(mix, "unicode_text", VmcxValue.String("极致会话配置\n第二行"));
            edit.AddValue(mix, "null_embedded", VmcxValue.String("prefix\0suffix"));

            // Out-of-line String (>= 2048 B) and Out-of-line Raw (>= 2048 B).
            string largeString = new string('中', 3000) + "_END";
            byte[] largeRaw = new byte[5000];
            for (int i = 0; i < largeRaw.Length; i++)
                largeRaw[i] = (byte)((i * 31 + 7) & 0xFF);
            edit.AddValue(mix, "ool_string", VmcxValue.String(largeString));
            edit.AddValue(mix, "ool_raw", VmcxValue.Raw(largeRaw));
            edit.AddValue(mix, "inline_raw", VmcxValue.Raw([0x00, 0x7F, 0xFF]));

            // Duplicate-named sibling containers without selectors (ordered by InsertionSequence).
            var dup1 = edit.AddContainer(cfg, "repeated_box");
            var dup2 = edit.AddContainer(cfg, "repeated_box");
            edit.AddValue(dup1, "slot", VmcxValue.Integer(10));
            edit.AddValue(dup2, "slot", VmcxValue.Integer(20));

            // Selector-qualified sibling containers (Flags & 0x02 XPath attribute).
            var selA = edit.AddContainer(cfg, "tagged_item");
            edit.AddValue(selA, "id", VmcxValue.String("alpha"), isSelector: true);
            edit.AddValue(selA, "payload", VmcxValue.Integer(1));
            var selB = edit.AddContainer(cfg, "tagged_item");
            edit.AddValue(selB, "id", VmcxValue.String("beta"), isSelector: true);
            edit.AddValue(selB, "payload", VmcxValue.Integer(2));

            // Add GPU-PV and DDA devices so VmcxManifest.Capture exercises zero-copy pure C# extraction too.
            Guid gpuId = edit.AddDevice(VmcxDeviceKind.GpuPartition, @"\\?\PCI#VEN_10DE&DEV_2684#TEST");
            Guid ddaId = edit.AddDevice(VmcxDeviceKind.PcieDevice, "PCIROOT(0)#PCI(0100)");
            var commitRes = edit.Commit();
            if (!string.IsNullOrEmpty(commitRes.BackupPath) && File.Exists(commitRes.BackupPath))
                File.Delete(commitRes.BackupPath);

            // 1. Read via native VmDataStore.dll (ground truth).
            Guid owner = Guid.NewGuid();
            List<VmcxEntry> nativeEntries;
            using (var apartment = new VmcxStore.Apartment())
            using (var nativeStore = VmcxStore.Open(vmcxPath))
            using (var nativeLock = nativeStore.BeginWrite())
            {
                nativeEntries = nativeStore.ReadEntries(owner);
            }

            // 2. Read via pure C# zero-copy VmcxDocument.Read while another handle holds write access (simulating running vmms.exe).
            VmcxDocument managedDoc;
            List<VmcxManifest.Slot> manifestSlots;
            using (var simulatedVmmsHandle = new FileStream(vmcxPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            {
                managedDoc = VmcxDocument.Read(vmcxPath);
                manifestSlots = VmcxManifest.Capture(root, "parity.vmcx");
                _ = simulatedVmmsHandle.Length;
            }

            Assert.AreEqual(nativeEntries.Count, managedDoc.Entries.Count, "Entry count must match native VmDataStore.dll.");
            for (int i = 0; i < nativeEntries.Count; i++)
            {
                var exp = nativeEntries[i];
                var act = managedDoc.Entries[i];
                Assert.AreEqual(exp.Id, act.Id, $"Id mismatch at index {i}");
                Assert.AreEqual(exp.ParentId, act.ParentId, $"ParentId mismatch at index {i} ({exp.Path})");
                Assert.AreEqual(exp.Key, act.Key, $"Key mismatch at index {i} ({exp.Path})");
                Assert.AreEqual(exp.Path, act.Path, $"Path mismatch at index {i}");
                Assert.AreEqual(exp.IsContainer, act.IsContainer, $"IsContainer mismatch at index {i} ({exp.Path})");
                Assert.AreEqual(exp.IsSelector, act.IsSelector, $"IsSelector mismatch at index {i} ({exp.Path})");
                Assert.AreEqual(exp.Value?.Type, act.Value?.Type, $"Value.Type mismatch at index {i} ({exp.Path})");
                Assert.AreEqual(exp.Value?.Text, act.Value?.Text, $"Value.Text mismatch at index {i} ({exp.Path})");
            }

            Assert.AreEqual(largeString, managedDoc.Find("/configuration/Ordering_Probe/ool_string").Single().Value!.GetString());
            CollectionAssert.AreEqual(largeRaw, managedDoc.Find("/configuration/Ordering_Probe/ool_raw").Single().Value!.GetRaw());
            Assert.AreEqual("prefix\0suffix", managedDoc.Find("/configuration/Ordering_Probe/null_embedded").Single().Value!.GetString());

            Assert.AreEqual(2, manifestSlots.Count);
            Assert.IsTrue(manifestSlots.Any(s => s.Gpu && s.Instance == gpuId));
            Assert.IsTrue(manifestSlots.Any(s => !s.Gpu && s.Instance == ddaId));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void VmDataStoreReader_HandlesHeaderFailoverWalOverlayAndRejectsCorruption()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "VmDataStore.dll")))
            return;

        string root = Directory.CreateTempSubdirectory("ExHyperV-VmDataStoreFaults-").FullName;
        try
        {
            string vmcxPath = Path.Combine(root, "faults.vmcx");
            SeedMinimalVmcx(vmcxPath);

            // Advance sequence number once so both header slots 0x0000 and 0x1000 are populated with valid headers.
            using (var apartment = new VmcxStore.Apartment())
            using (var store = VmcxStore.Open(vmcxPath))
            using (var writer = store.BeginWrite())
            {
                store.SetValue("/configuration/properties/marker_val", VmcxValue.Integer(12345L));
                writer.Commit();
            }

            byte[] cleanBytes = File.ReadAllBytes(vmcxPath);
            var cleanContainer = VmDataStoreReader.Parse(new MemoryBinarySource(cleanBytes));
            int activeSlot = cleanContainer.ActiveHeaderSlot;
            intactiveOffsetCheck(activeSlot);

            static void intactiveOffsetCheck(int slot) => Assert.IsTrue(slot is 0 or 1);

            // 1. Corrupt active header slot -> automatic failover to standby header slot.
            byte[] singleCorrupt = (byte[])cleanBytes.Clone();
            singleCorrupt[activeSlot * 0x1000 + 8] ^= 0xFF;
            var failoverContainer = VmDataStoreReader.Parse(new MemoryBinarySource(singleCorrupt));
            Assert.AreEqual(1 - activeSlot, failoverContainer.ActiveHeaderSlot);

            // 2. Corrupt both header slots -> throws IOException.
            byte[] bothCorrupt = (byte[])singleCorrupt.Clone();
            bothCorrupt[(1 - activeSlot) * 0x1000 + 4] ^= 0xFF;
            Assert.ThrowsExactly<IOException>(() => VmDataStoreReader.Parse(new MemoryBinarySource(bothCorrupt)));

            // 3. Stage a valid dirty ReplayLog entry (CurrentEntryCount = 1) overlaying a modified KeyTable in memory without touching disk.
            if (cleanContainer.ReplayLog.Present && cleanContainer.ReplayLog.Size >= cleanContainer.ReplayLog.HeaderBytes + 0x1000)
            {
                int untrimmedLen = Math.Max(cleanBytes.Length, checked((int)(cleanContainer.ReplayLog.Offset + cleanContainer.ReplayLog.Size)));
                byte[] walBytes = new byte[untrimmedLen];
                cleanBytes.CopyTo(walBytes, 0);
                // Find the KeyTable containing marker_val (12345L) and craft a CRC-valid modified KeyTable image with marker_val = 99999L.
                var markerNode = cleanContainer.NodesByLowerPath["/configuration/properties/marker_val"];
                // Locate KeyTable offset from ObjectTable entries by scanning for KeyTable header matching TableIndex.
                int ktFileOffset = FindKeyTableOffset(walBytes, markerNode.TableIndex);
                byte[] modifiedKt = walBytes.AsSpan(ktFileOffset, 0x1000).ToArray();
                int entryPos = (int)markerNode.EntryOffset;
                int nameLen = modifiedKt[entryPos + 0x14];
                BinaryPrimitives.WriteInt64LittleEndian(modifiedKt.AsSpan(entryPos + 0x15 + nameLen, 8), 99999L);
                uint newEntryCrc = HyperVCrc32.ComputeWithZeroedField(modifiedKt.AsSpan(entryPos, 0x15 + nameLen + 8), 0x0C, 4);
                BinaryPrimitives.WriteUInt32LittleEndian(modifiedKt.AsSpan(entryPos + 0x0C, 4), newEntryCrc);

                int logOff = checked((int)cleanContainer.ReplayLog.Offset);
                uint logHdrBytes = cleanContainer.ReplayLog.HeaderBytes;
                modifiedKt.CopyTo(walBytes.AsSpan(logOff + (int)logHdrBytes, 0x1000));

                // Write ReplayLogEntry[0] at logOff + 0x22.
                Span<byte> entrySpan = walBytes.AsSpan(logOff + 0x22, 0x1C);
                entrySpan.Clear();
                BinaryPrimitives.WriteUInt64LittleEndian(entrySpan[..8], (ulong)ktFileOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(entrySpan.Slice(8, 4), 0x1000u);
                BinaryPrimitives.WriteUInt64LittleEndian(entrySpan.Slice(12, 8), logHdrBytes);
                BinaryPrimitives.WriteUInt32LittleEndian(entrySpan.Slice(24, 4), HyperVCrc32.Compute(modifiedKt));
                BinaryPrimitives.WriteUInt32LittleEndian(entrySpan.Slice(20, 4), HyperVCrc32.ComputeWithZeroedField(entrySpan, 20, 4));

                // Update ReplayLogHeader CurrentEntryCount = 1 and recompute ReplayLogHeader CRC-32.
                Span<byte> logHdrSpan = walBytes.AsSpan(logOff, 0x22);
                BinaryPrimitives.WriteUInt32LittleEndian(logHdrSpan.Slice(8, 4), 1u);
                BinaryPrimitives.WriteUInt32LittleEndian(logHdrSpan.Slice(4, 4), HyperVCrc32.ComputeWithZeroedField(logHdrSpan, 4, 4));

                var replayedEntries = VmDataStoreReader.ReadEntriesFromBuffer(walBytes, Guid.NewGuid());
                var replayedMarker = replayedEntries.Single(e => e.Path == "/configuration/properties/marker_val");
                Assert.AreEqual(99999L, replayedMarker.Value!.GetInteger(), "In-memory ReplayLog WAL overlay must apply staged KeyTable update.");

                // Corrupting a byte in the ReplayLog payload must fail DataChecksum validation.
                walBytes[logOff + (int)logHdrBytes + 16] ^= 0x55;
                Assert.ThrowsExactly<IOException>(() => VmDataStoreReader.ReadEntriesFromBuffer(walBytes, Guid.NewGuid()));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void VmrsReader_InspectsPlaintextVmCompressAndEncryptedXtsWithVtpmSha256Integrity()
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(Path.Combine(Environment.SystemDirectory, "VmDataStore.dll")))
            return;

        string root = Directory.CreateTempSubdirectory("ExHyperV-VmrsReader-").FullName;
        try
        {
            // 1. Plaintext saved-state .vmrs with VmCompress RamBlock0 (RLE1 + RLEn(254) + RAW4K = 256 pages).
            string plainVmrs = Path.Combine(root, "plain_saved.vmrs");
            byte[] rmb0 = new byte[48];
            BinaryPrimitives.WriteUInt32LittleEndian(rmb0.AsSpan(0, 4), 3u);
            BinaryPrimitives.WriteUInt64LittleEndian(rmb0.AsSpan(8, 8), 524_288UL); // 2048 MiB

            byte[] plainPs = BuildPartitionState(vpCount: 4, encryptedTail: false);
            byte[] compBlock = BuildValidVmCompressBlock();

            using (var apartment = new VmcxStore.Apartment())
            using (var store = VmcxStore.CreateNewForTesting(plainVmrs))
            using (var writer = store.BeginWrite())
            {
                const string xml = """
                    <savedstate>
                      <type type="string">Normal</type>
                      <VmVersion type="integer">3072</VmVersion>
                      <VmwpVersion type="string">10.0.26100.1</VmwpVersion>
                      <savedVM />
                      <configuration>
                        <_736e6aa9-4e1a-485b-a603-08f5d6b7c501_>
                          <VDEVVersion type="integer">769</VDEVVersion>
                        </_736e6aa9-4e1a-485b-a603-08f5d6b7c501_>
                      </configuration>
                    </savedstate>
                    """;
                store.ImportXml(Encoding.Unicode.GetBytes(xml), "");
                store.SetValue("/savedstate/RamMemoryBlock0", VmcxValue.Raw(rmb0));
                store.SetValue("/savedstate/savedVM/partition_state", VmcxValue.Raw(plainPs));
                store.SetValue("/savedstate/RamBlock0", VmcxValue.Raw(compBlock));
                writer.Commit();
            }

            var hdrOnly = VmrsReader.InspectHeaderOnly(plainVmrs);
            Assert.AreEqual(0x400u, hdrOnly.FormatVersion);

            var plainInfo = VmrsReader.Inspect(plainVmrs, verifyCompressedRamBlocks: true);
            Assert.AreEqual("Normal", plainInfo.SavedStateType);
            Assert.AreEqual("10.0.26100.1", plainInfo.VmwpVersion);
            Assert.AreEqual(3072L, plainInfo.VmVersion);
            Assert.AreEqual(1, plainInfo.VdevVersions.Count);
            Assert.AreEqual(3, plainInfo.VdevVersions[0].Major);
            Assert.AreEqual(1, plainInfo.VdevVersions[0].Minor);
            Assert.IsNotNull(plainInfo.PartitionState);
            Assert.AreEqual(4u, plainInfo.PartitionState.Value.VirtualProcessorCount);
            Assert.IsFalse(plainInfo.PartitionState.Value.IsEncrypted);
            Assert.AreEqual(1, plainInfo.RamMemoryBlocks.Count);
            Assert.AreEqual(2048L, plainInfo.RamMemoryBlocks[0].ConfiguredRamMiB);
            Assert.IsNotNull(plainInfo.RamBlocks);
            Assert.IsFalse(plainInfo.RamBlocks.Value.IsEncryptedXts);
            Assert.AreEqual(1, plainInfo.RamBlocks.Value.VerifiedCompressedBlocks);
            Assert.AreEqual(256L, plainInfo.RamBlocks.Value.VerifiedPages);

            // 2. Encrypted vTPM saved-state .vmrs (AES-CBC partition_state tail + 512B-aligned XTS RamBlock0 + SHA-256 vTPM blobs).
            string encVmrs = Path.Combine(root, "tpm_saved.vmrs");
            byte[] nvramBlob = RandomNumberGenerator.GetBytes(4096);
            byte[] nvramHash = SHA256.HashData(nvramBlob);
            byte[] rtBlob = RandomNumberGenerator.GetBytes(3000);
            byte[] rtHash = SHA256.HashData(rtBlob);
            byte[] kpBlob = RandomNumberGenerator.GetBytes(2500);
            byte[] encPs = BuildPartitionState(vpCount: 8, encryptedTail: true);
            byte[] xtsBlock = RandomNumberGenerator.GetBytes(512 * 10); // >= 2048 B -> OOL FileObject, 512B sector aligned

            using (var apartment = new VmcxStore.Apartment())
            using (var store = VmcxStore.CreateNewForTesting(encVmrs))
            using (var writer = store.BeginWrite())
            {
                const string xml = """
                    <configuration>
                      <security>
                        <keys />
                        <vtpm />
                      </security>
                    </configuration>
                    """;
                const string savedXml = """
                    <savedstate>
                      <VmVersion type="integer">3074</VmVersion>
                      <savedVM />
                      <configuration>
                        <_736e6aa9-4e1a-485b-a603-08f5d6b7c501_ />
                      </configuration>
                    </savedstate>
                    """;
                store.ImportXml(Encoding.Unicode.GetBytes(xml), "");
                store.ImportXml(Encoding.Unicode.GetBytes(savedXml), "");
                store.SetValue("/configuration/security/keys/key_protector", VmcxValue.Raw(kpBlob));
                store.SetValue("/configuration/security/vtpm/vtpm_engine_nvram", VmcxValue.Raw(nvramBlob));
                store.SetValue("/configuration/security/vtpm/vtpm_engine_nvram_hash", VmcxValue.Raw(nvramHash));
                store.SetValue("/savedstate/configuration/_736e6aa9-4e1a-485b-a603-08f5d6b7c501_/vtpm_engine_runtime_state", VmcxValue.Raw(rtBlob));
                store.SetValue("/savedstate/configuration/_736e6aa9-4e1a-485b-a603-08f5d6b7c501_/vtpm_engine_runtime_state_hash", VmcxValue.Raw(rtHash));
                store.SetValue("/savedstate/configuration/_736e6aa9-4e1a-485b-a603-08f5d6b7c501_/vtpm_device_saved_state", VmcxValue.Raw(new byte[0xD0]));
                store.SetValue("/savedstate/savedVM/partition_state", VmcxValue.Raw(encPs));
                store.SetValue("/savedstate/RamBlock0", VmcxValue.Raw(xtsBlock));
                writer.Commit();
            }

            var encInfo = VmrsReader.Inspect(encVmrs, verifyCompressedRamBlocks: true);
            Assert.IsNotNull(encInfo.PartitionState);
            Assert.IsTrue(encInfo.PartitionState.Value.IsEncrypted);
            Assert.AreEqual("AES-CBC", encInfo.PartitionState.Value.EncryptionAlgorithm);
            Assert.AreEqual(8u, encInfo.PartitionState.Value.VirtualProcessorCount);
            Assert.IsNotNull(encInfo.RamBlocks);
            Assert.IsTrue(encInfo.RamBlocks.Value.IsEncryptedXts);
            Assert.IsTrue(encInfo.RamBlocks.Value.AllEncryptedBlocksSectorAligned);
            Assert.IsTrue(encInfo.Vtpm.HasKeyProtector);
            Assert.AreEqual(2500, encInfo.Vtpm.KeyProtectorBytes);
            Assert.AreEqual(true, encInfo.Vtpm.NvramSha256Valid);
            Assert.AreEqual(true, encInfo.Vtpm.RuntimeStateSha256Valid);
            Assert.AreEqual(0xD0, encInfo.Vtpm.DeviceSavedStateBytes);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void VmgsReader_ParsesV1SecureBootNvramWithWindowsBackupGptQuirk_AndV3EncryptedBlockStore()
    {
        string root = Directory.CreateTempSubdirectory("ExHyperV-VmgsReader-").FullName;
        try
        {
            // 1. V1 GUESTRTS with Windows FormatBlockStorage Backup GPT CRC quirk and enrolled Secure Boot variables.
            string v1Path = Path.Combine(root, "gen2_sb.vmgs");
            const string v1Json = """
                {
                  "Version": { "Major": 0, "Minor": 0 },
                  "Devices": {
                    "ac6b8dc1-3257-4a70-b1b2-a9c9215659ad": {
                      "Version": { "Major": 6, "Minor": 0 },
                      "Type": "ac6b8dc1-3257-4a70-b1b2-a9c9215659ad",
                      "States": {
                        "Nvram": {
                          "LastUpdateTime": "2026-12-26T06:00:00Z",
                          "Vendors": {
                            "8be4df61-93ca-11d2-aa0d-00e098032b8c": {
                              "Variables": {
                                "PK": { "Attributes": 39, "Timestamp": "2026-12-26T06:00:00Z", "Data": [1, 2, 3, 4] },
                                "KEK": { "Attributes": 39, "Timestamp": "2026-12-26T06:00:00Z", "Data": [5, 6, 7] },
                                "Boot0000": { "Attributes": 7, "Timestamp": "2026-12-26T06:00:00Z", "Data": [9, 10] }
                              }
                            },
                            "d719b2cb-3d3a-4596-a3bc-dad00e67656f": {
                              "Variables": {
                                "db": { "Attributes": 39, "Timestamp": "2026-12-26T06:00:00Z", "Data": [11, 12, 13, 14, 15] },
                                "dbx": { "Attributes": 39, "Timestamp": "2026-12-26T06:00:00Z", "Data": [255] }
                              }
                            }
                          }
                        }
                      }
                    }
                  }
                }
                """;
            File.WriteAllBytes(v1Path, BuildSyntheticVmgsV1(v1Json, useWindowsBackupGptQuirk: true));

            var v1 = VmgsReader.Inspect(v1Path);
            Assert.AreEqual(VmgsFormatVersion.V1PlaintextJson, v1.FormatVersion);
            Assert.IsFalse(v1.Gpt.BackupGptStrictCrc);
            Assert.IsTrue(v1.Gpt.BackupGptWindowsQuirkCrc);
            Assert.AreEqual(1, v1.ActiveHeaderSlot);
            Assert.AreEqual(5u, v1.SequenceNumber);
            Assert.AreEqual("0.0", v1.RuntimeStateVersion);
            Assert.IsNotNull(v1.Nvram);
            Assert.AreEqual(2, v1.Nvram.Value.VendorCount);
            Assert.AreEqual(5, v1.Nvram.Value.VariableCount);
            Assert.IsTrue(v1.Nvram.Value.IsSecureBootEnrolled);
            Assert.IsTrue(v1.Nvram.Value.HasDbx);

            // 2. V3 GUESTRTS (encrypted block store, AES-256-GCM = 1) with strict Backup GPT CRC.
            string v3Path = Path.Combine(root, "v3_encrypted.vmgs");
            File.WriteAllBytes(v3Path, BuildSyntheticVmgsV3(encryptionAlgorithm: 1, useWindowsBackupGptQuirk: false));

            var v3 = VmgsReader.Inspect(v3Path);
            Assert.AreEqual(VmgsFormatVersion.V3BlockStore, v3.FormatVersion);
            Assert.IsTrue(v3.Gpt.BackupGptStrictCrc);
            Assert.IsFalse(v3.Gpt.BackupGptWindowsQuirkCrc);
            Assert.IsTrue(v3.IsEncrypted);
            Assert.AreEqual((ushort)1, v3.EncryptionAlgorithmId);
            Assert.AreEqual(3, v3.V3Files.Count);
            Assert.AreEqual(0, v3.V3Files[0].FileId);
            Assert.AreEqual(12, v3.V3Files[1].FileId);
            Assert.AreEqual(63, v3.V3Files[2].FileId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static void SeedMinimalVmcx(string filePath)
    {
        using var apartment = new VmcxStore.Apartment();
        string xml = $"""
            <configuration>
              <properties>
                <version type="integer">3072</version>
              </properties>
              <manifest>
                <size type="integer">1</size>
                <vdev001>
                  <device type="string">{BiosDeviceType:D}</device>
                  <flags type="integer">0</flags>
                  <instance type="string">{BiosInstanceId:D}</instance>
                  <name type="string">Microsoft:Hyper-V:Bios Loader</name>
                </vdev001>
              </manifest>
              <_{BiosInstanceId:D}_>
                <VDEVVersion type="integer">256</VDEVVersion>
              </_{BiosInstanceId:D}_>
            </configuration>
            """;
        using var store = VmcxStore.CreateNewForTesting(filePath);
        using var writer = store.BeginWrite();
        store.ImportXml(Encoding.Unicode.GetBytes(xml), "");
        writer.Commit();
    }

    private static int FindKeyTableOffset(ReadOnlySpan<byte> fileBytes, ushort targetTableIndex)
    {
        uint entryCount = BinaryPrimitives.ReadUInt32LittleEndian(fileBytes.Slice(0x2004, 4));
        for (uint i = 0; i < entryCount; i++)
        {
            ReadOnlySpan<byte> eb = fileBytes.Slice(0x2008 + (int)(i * 0x12), 0x12);
            if (eb[0] != 2)
                continue;
            int off = checked((int)BinaryPrimitives.ReadUInt64LittleEndian(eb.Slice(5, 8)));
            if (BinaryPrimitives.ReadUInt16LittleEndian(fileBytes.Slice(off + 2, 2)) == targetTableIndex)
                return off;
        }
        throw new InvalidOperationException("Target KeyTable not found.");
    }

    private static byte[] BuildPartitionState(uint vpCount, bool encryptedTail)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write(0x18UL); // HeaderSize
        bw.Write(0UL);    // PlainEnd placeholder
        bw.Write(0UL);    // TotalEnd placeholder

        // ITEM 'Vers' = 0x100
        bw.Write(0x4954454Du);
        bw.Write(0x56657273u);
        bw.Write(0x10u);
        bw.Write(4u);
        bw.Write(0x100u);

        // ITEM 'VpCt' = vpCount
        bw.Write(0x4954454Du);
        bw.Write(0x56704374u);
        bw.Write(0x10u);
        bw.Write(4u);
        bw.Write(vpCount);

        // ITEM 'HvSm' = 32 zero bytes
        bw.Write(0x4954454Du);
        bw.Write(0x4876536Du);
        bw.Write(0x10u);
        bw.Write(32u);
        bw.Write(new byte[32]);

        ulong plainEnd = (ulong)ms.Position;
        if (encryptedTail)
        {
            // VsmmCrypt 32-byte header (Version=1, Alg=0 AES-CBC, TotalSize=2112, IvSize=16, IV[16]) + 2080 ciphertext bytes (>= 2048 B total)
            Span<byte> cryptHdr = stackalloc byte[32];
            cryptHdr[0] = 1;
            cryptHdr[1] = 0;
            BinaryPrimitives.WriteUInt32LittleEndian(cryptHdr.Slice(8, 4), 2112u);
            BinaryPrimitives.WriteUInt32LittleEndian(cryptHdr.Slice(12, 4), 16u);
            bw.Write(cryptHdr);
            bw.Write(RandomNumberGenerator.GetBytes(2080));
        }
        else
        {
            // Plaintext 'HvSt' ITEM (2080 bytes so total blob >= 2048 B -> OOL)
            bw.Write(0x4954454Du);
            bw.Write(0x48765374u);
            bw.Write(0x10u);
            bw.Write(2080u);
            bw.Write(new byte[2080]);
        }

        ulong totalEnd = (ulong)ms.Position;
        byte[] result = ms.ToArray();
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(8, 8), plainEnd);
        BinaryPrimitives.WriteUInt64LittleEndian(result.AsSpan(16, 8), totalEnd);
        return result;
    }

    private static byte[] BuildValidVmCompressBlock()
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        // 1 page via RLE1 (0xFFFFFFFE + 8B constant)
        bw.Write(0xFFFFFFFEu);
        bw.Write(0UL);
        // 254 pages via RLEn (0xFFFFFFFD + 8B constant + u32 count)
        bw.Write(0xFFFFFFFDu);
        bw.Write(0x1122334455667788UL);
        bw.Write(254u);
        // 1 page via RAW4K (0x1000 + 4096B) so total stream size > 2048 B (stored Out-of-Line)
        bw.Write(0x1000u);
        bw.Write(new byte[0x1000]);
        // EOF sentinel
        bw.Write(0xFFFFFFFFu);
        return ms.ToArray();
    }

    private static VmgsInspection InspectVmgs(byte[] image)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.vmgs");
        try
        {
            File.WriteAllBytes(path, image);
            return VmgsReader.Inspect(path);
        }
        finally { File.Delete(path); }
    }

    [TestMethod]
    [DataRow(true, 10)]
    [DataRow(true, 12)]
    [DataRow(false, 10)]
    [DataRow(false, 12)]
    public void VmgsFallsBackToValidSecondHeader(bool v1, int corruptByte)
    {
        var data = v1 ? BuildSyntheticVmgsV1("{}", false) : BuildSyntheticVmgsV3(1, false);
        data[34 * 512 + corruptByte] ^= 2; // Flip V1 <-> V3 or corrupt the stored CRC.
        var result = InspectVmgs(data);
        Assert.AreEqual(1, result.ActiveHeaderSlot);
        Assert.AreEqual(v1 ? VmgsFormatVersion.V1PlaintextJson : VmgsFormatVersion.V3BlockStore, result.FormatVersion);
    }

    [TestMethod]
    [DataRow(512)]
    [DataRow(4096)]
    public void VmgsV3Reads4KnStrideAndWrappedSequence(int sector)
    {
        var data = BuildSyntheticVmgsV3(1, false, sector, 4096, uint.MaxValue, 0);
        Assert.AreEqual(1, InspectVmgs(data).ActiveHeaderSlot);
    }

    [TestMethod]
    public void VmgsRejectsValidHeadersOfDifferentVersionsOrNonadjacentSequences()
    {
        var data = BuildSyntheticVmgsV3(1, false);
        BuildSyntheticVmgsV1("{}", false).AsSpan(34 * 512, 512).CopyTo(data.AsSpan(34 * 512));
        Assert.Throws<IOException>(() => InspectVmgs(data));
        Assert.Throws<IOException>(() => InspectVmgs(BuildSyntheticVmgsV3(1, false, seq1: 10)));
        Assert.Throws<IOException>(() => InspectVmgs(BuildSyntheticVmgsV3(1, false, seq1: 12)));
    }

    private static byte[] BuildSyntheticVmgsEnvelope(bool useWindowsBackupGptQuirk, out int partOffset, out int partLength, int sector = 512)
    {
        const int diskSectors = 256;
        int diskBytes = diskSectors * sector;
        byte[] img = new byte[diskBytes + 512];

        // 1. Protective MBR at LBA 0
        img[0x1BE + 4] = 0xEE;
        BinaryPrimitives.WriteUInt16LittleEndian(img.AsSpan(0x1FE, 2), 0xAA55);

        // 2. Partition array at LBA 2..33 (128 x 128 B = 16 KiB = 32 sectors); Backup array at LBA 223..254
        const ulong firstUsableLba = 34;
        const ulong lastUsableLba = 222;
        partOffset = (int)(firstUsableLba * (ulong)sector);
        partLength = (int)((lastUsableLba - firstUsableLba + 1) * (ulong)sector);

        byte[] partArray = new byte[128 * 128];
        GuestStatePartitionType.TryWriteBytes(partArray.AsSpan(0, 16));
        Guid.NewGuid().TryWriteBytes(partArray.AsSpan(16, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(partArray.AsSpan(32, 8), firstUsableLba);
        BinaryPrimitives.WriteUInt64LittleEndian(partArray.AsSpan(40, 8), lastUsableLba);
        byte[] nameBytes = Encoding.Unicode.GetBytes("Guest Runtime State Partition");
        nameBytes.CopyTo(partArray.AsSpan(56));
        uint partArrayCrc = HyperVCrc32.Compute(partArray);

        partArray.CopyTo(img.AsSpan(2 * sector));
        partArray.CopyTo(img.AsSpan(223 * sector));

        // 3. Primary GPT Header at LBA 1
        Span<byte> pri = img.AsSpan(sector, sector);
        "EFI PART"u8.CopyTo(pri);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(8, 4), 0x00010000u);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(12, 4), 92u);
        BinaryPrimitives.WriteUInt64LittleEndian(pri.Slice(24, 8), 1UL);
        BinaryPrimitives.WriteUInt64LittleEndian(pri.Slice(32, 8), (ulong)(diskSectors - 1));
        BinaryPrimitives.WriteUInt64LittleEndian(pri.Slice(40, 8), firstUsableLba);
        BinaryPrimitives.WriteUInt64LittleEndian(pri.Slice(48, 8), lastUsableLba);
        Guid.NewGuid().TryWriteBytes(pri.Slice(56, 16));
        BinaryPrimitives.WriteUInt64LittleEndian(pri.Slice(72, 8), 2UL);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(80, 4), 128u);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(84, 4), 128u);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(88, 4), partArrayCrc);
        uint priCrc = HyperVCrc32.ComputeWithZeroedField(pri[..92], 16, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(pri.Slice(16, 4), priCrc);

        // 4. Backup GPT Header at LBA (diskSectors - 1)
        Span<byte> bak = img.AsSpan((diskSectors - 1) * sector, sector);
        pri.CopyTo(bak);
        BinaryPrimitives.WriteUInt64LittleEndian(bak.Slice(24, 8), (ulong)(diskSectors - 1));
        BinaryPrimitives.WriteUInt64LittleEndian(bak.Slice(32, 8), 1UL);
        BinaryPrimitives.WriteUInt64LittleEndian(bak.Slice(72, 8), 223UL);
        uint bakCrc = useWindowsBackupGptQuirk
            ? HyperVCrc32.Compute(bak[..92]) // +0x10 still holds priCrc!
            : HyperVCrc32.ComputeWithZeroedField(bak[..92], 16, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bak.Slice(16, 4), bakCrc);

        // 5. Fixed VHD1 Footer at diskBytes..diskBytes+512 (big-endian)
        Span<byte> vhd = img.AsSpan(diskBytes, 512);
        "conectix"u8.CopyTo(vhd);
        BinaryPrimitives.WriteUInt32BigEndian(vhd.Slice(8, 4), 2u);
        BinaryPrimitives.WriteUInt32BigEndian(vhd.Slice(12, 4), 0x00010000u);
        BinaryPrimitives.WriteUInt64BigEndian(vhd.Slice(16, 8), ulong.MaxValue);
        "win "u8.CopyTo(vhd.Slice(28, 4));
        BinaryPrimitives.WriteUInt64BigEndian(vhd.Slice(40, 8), (ulong)diskBytes);
        BinaryPrimitives.WriteUInt64BigEndian(vhd.Slice(48, 8), (ulong)diskBytes);
        BinaryPrimitives.WriteUInt32BigEndian(vhd.Slice(60, 4), 2u); // Fixed
        Guid.NewGuid().TryWriteBytes(vhd.Slice(68, 16));
        uint sum = 0;
        for (int i = 0; i < 512; i++)
            sum += vhd[i];
        BinaryPrimitives.WriteUInt32BigEndian(vhd.Slice(64, 4), ~sum);

        return img;
    }

    private static byte[] BuildSyntheticVmgsV1(string json, bool useWindowsBackupGptQuirk)
    {
        byte[] img = BuildSyntheticVmgsEnvelope(useWindowsBackupGptQuirk, out int partOff, out int partLen);
        ulong totalBlocks = (ulong)(partLen / 512);
        ulong slotBlocks = (totalBlocks - 2) >> 1;
        byte[] utf16Payload = Encoding.Unicode.GetBytes(json + "\0");

        // Slot 1 data at block (2 + slotBlocks)
        utf16Payload.CopyTo(img.AsSpan(partOff + (int)((2 + slotBlocks) * 512)));

        WriteV1Header(img.AsSpan(partOff, 0x60), seq: 4u, activeIdx: 0u, slotBlocks, sz0: 0u, sz1: (uint)utf16Payload.Length);
        WriteV1Header(img.AsSpan(partOff + 512, 0x60), seq: 5u, activeIdx: 1u, slotBlocks, sz0: 0u, sz1: (uint)utf16Payload.Length);
        return img;

        static void WriteV1Header(Span<byte> hdr, uint seq, uint activeIdx, ulong slotBlocks, uint sz0, uint sz1)
        {
            hdr.Clear();
            "GUESTRTS"u8.CopyTo(hdr);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(8, 4), 0x00010000u);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(16, 4), seq);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(20, 4), 0x60u);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(24, 4), 0x20u);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(28, 4), activeIdx);
            BinaryPrimitives.WriteUInt64LittleEndian(hdr.Slice(0x20, 8), 2UL);
            BinaryPrimitives.WriteUInt64LittleEndian(hdr.Slice(0x28, 8), slotBlocks);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(0x30, 4), sz0);
            BinaryPrimitives.WriteUInt64LittleEndian(hdr.Slice(0x40, 8), 2UL + slotBlocks);
            BinaryPrimitives.WriteUInt64LittleEndian(hdr.Slice(0x48, 8), slotBlocks);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(0x50, 4), sz1);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(12, 4), HyperVCrc32.ComputeWithZeroedField(hdr, 12, 4));
        }
    }

    private static byte[] BuildSyntheticVmgsV3(ushort encryptionAlgorithm, bool useWindowsBackupGptQuirk,
        int sector = 512, int stride = 512, uint seq0 = 10, uint seq1 = 9)
    {
        byte[] img = BuildSyntheticVmgsEnvelope(useWindowsBackupGptQuirk, out int partOff, out _, sector);

        // V3 headers at the selected stride, FileTable at 4K block 2
        WriteV3Header(img.AsSpan(partOff, 0xA8), seq: seq0, ftBlockOff: 2u, encryptionAlgorithm);
        WriteV3Header(img.AsSpan(partOff + stride, 0xA8), seq: seq1, ftBlockOff: 2u, encryptionAlgorithm);

        Span<byte> ft = img.AsSpan(partOff + 2 * 0x1000, 0x1000);
        WriteFileEntry(ft, fileId: 0, blockOff: 2u, blockCnt: 1u, validSize: 0x1000UL);
        WriteFileEntry(ft, fileId: 12, blockOff: 4u, blockCnt: 1u, validSize: 0x200UL);
        WriteFileEntry(ft, fileId: 63, blockOff: 3u, blockCnt: 1u, validSize: 0x1000UL);
        return img;

        static void WriteV3Header(Span<byte> hdr, uint seq, uint ftBlockOff, ushort encAlg)
        {
            hdr.Clear();
            "GUESTRTS"u8.CopyTo(hdr);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(8, 4), 0x00030000u);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(16, 4), seq);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(20, 4), 0xA8u);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(24, 4), ftBlockOff);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(28, 4), 1u);
            BinaryPrimitives.WriteUInt16LittleEndian(hdr.Slice(32, 2), encAlg);
            BinaryPrimitives.WriteUInt32LittleEndian(hdr.Slice(12, 4), HyperVCrc32.ComputeWithZeroedField(hdr, 12, 4));
        }

        static void WriteFileEntry(Span<byte> ft, int fileId, uint blockOff, uint blockCnt, ulong validSize)
        {
            Span<byte> slot = ft.Slice(fileId * 0x40, 0x40);
            BinaryPrimitives.WriteUInt32LittleEndian(slot[..4], blockOff);
            BinaryPrimitives.WriteUInt32LittleEndian(slot.Slice(4, 4), blockCnt);
            BinaryPrimitives.WriteUInt64LittleEndian(slot.Slice(8, 8), validSize);
        }
    }
}
