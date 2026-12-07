using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class LinuxGpuPvTests
{
    private static byte[] MakeElf64(ushort type, ushort machine, byte[]? extra = null)
    {
        byte[] data = new byte[Math.Max(64, 64 + (extra?.Length ?? 0))];
        data[0] = 0x7F;
        data[1] = (byte)'E';
        data[2] = (byte)'L';
        data[3] = (byte)'F';
        data[4] = 2; // ELFCLASS64
        data[5] = 1; // ELFDATA2LSB
        data[16] = (byte)(type & 0xFF);
        data[17] = (byte)(type >> 8);
        data[18] = (byte)(machine & 0xFF);
        data[19] = (byte)(machine >> 8);
        if (extra is { Length: > 0 })
            Buffer.BlockCopy(extra, 0, data, 64, extra.Length);
        return data;
    }

    internal static string BuildBundleZip(
        string outputZipPath,
        string arch = "x86_64",
        string version = "v0.3.0",
        int schemaVersion = 2,
        bool corruptProbeChecksum = false,
        bool corruptModulesChecksum = false,
        bool badXzHeader = false,
        ushort? overrideLibMachine = null,
        string? extraForbiddenEntry = null,
        string? extraTraversalEntry = null)
    {
        ushort machine = overrideLibMachine ?? (arch == "aarch64" ? (ushort)183 : (ushort)62);
        byte[] dxcore = MakeElf64(3, machine, "dxcore"u8.ToArray());
        byte[] d3d12 = MakeElf64(3, machine, "d3d12"u8.ToArray());
        byte[] d3d12core = MakeElf64(3, machine, "d3d12core"u8.ToArray());
        byte[] probe = MakeElf64(2, machine, "probe"u8.ToArray());
        byte[] ko = MakeElf64(1, machine, "dxgkrnl"u8.ToArray());
        byte[] xzBlob = badXzHeader
            ? "NOT_XZ_STREAM"u8.ToArray()
            : [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00, 1, 2, 3, 4, 5, 6];

        string Hash(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

        var kernels = new[]
        {
            new
            {
                release = "6.8.0-45-generic",
                arch,
                name = "dxgkrnl",
                vermagic = "6.8.0-45-generic SMP preempt mod_unload ",
                sha256 = Hash(ko),
                srcversion = "ABC123",
                targets = new[] { "ubuntu-24.04" }
            }
        };

        object manifest = schemaVersion == 2
            ? new
            {
                schemaVersion = 2,
                arch,
                version,
                libraries = new Dictionary<string, string>
                {
                    ["libdxcore.so"] = Hash(dxcore),
                    ["libd3d12.so"] = Hash(d3d12),
                    ["libd3d12core.so"] = Hash(d3d12core)
                },
                probeSha256 = corruptProbeChecksum ? new string('0', 64) : Hash(probe),
                modulesArchive = "prebuilt/modules.tar.xz",
                modulesSha256 = corruptModulesChecksum ? new string('f', 64) : Hash(xzBlob),
                kernels
            }
            : new
            {
                schemaVersion = 1,
                arch,
                version,
                libraries = new Dictionary<string, string>
                {
                    ["libdxcore.so"] = Hash(dxcore),
                    ["libd3d12.so"] = Hash(d3d12),
                    ["libd3d12core.so"] = Hash(d3d12core)
                },
                probeSha256 = corruptProbeChecksum ? new string('0', 64) : Hash(probe),
                kernels
            };

        using (var archive = ZipFile.Open(outputZipPath, ZipArchiveMode.Create))
        {
            void WriteBytes(string name, byte[] bytes)
            {
                var e = archive.CreateEntry(name);
                using var s = e.Open();
                s.Write(bytes, 0, bytes.Length);
            }

            WriteBytes("guest/setup", "#!/bin/sh\necho ok\n"u8.ToArray());
            WriteBytes("kernel/install-module.sh", "#!/bin/sh\n"u8.ToArray());
            WriteBytes("lib/libdxcore.so", dxcore);
            WriteBytes("lib/libd3d12.so", d3d12);
            WriteBytes("lib/libd3d12core.so", d3d12core);
            WriteBytes("guest/d3d12-compute", probe);
            if (schemaVersion == 2)
                WriteBytes("prebuilt/modules.tar.xz", xzBlob);
            else
                WriteBytes($"prebuilt/{arch}/6.8.0-45-generic/dxgkrnl.ko", ko);
            WriteBytes("prebuilt/index.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(kernels)));
            WriteBytes("manifest.json", Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest)));

            if (extraForbiddenEntry != null)
                WriteBytes(extraForbiddenEntry, "x"u8.ToArray());
            if (extraTraversalEntry != null)
                WriteBytes(extraTraversalEntry, "x"u8.ToArray());
        }

        return outputZipPath;
    }

    [TestMethod]
    public async Task BundleValidator_AcceptsValidArchitectureAndRejectsCorruptOrMismatchedArchives()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-LinuxBundleTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string expectedArch = LinuxGpuPvBundleService.GetTargetArchitecture();
            string wrongArch = expectedArch == "x86_64" ? "aarch64" : "x86_64";

            string validV2Zip = BuildBundleZip(Path.Combine(tempDir, "valid-v2.zip"), arch: expectedArch, version: "v0.3.0", schemaVersion: 2);
            var infoV2 = await LinuxGpuPvBundleService.InspectAsync(validV2Zip, expectedArch);
            Assert.AreEqual("v0.3.0", infoV2.Version);
            Assert.AreEqual(expectedArch, infoV2.Architecture);
            Assert.AreEqual(1, infoV2.KernelCount);

            string extractedV2Dir = Path.Combine(tempDir, "extracted-v2");
            await LinuxGpuPvBundleService.ExtractAndVerifyAsync(validV2Zip, extractedV2Dir, expectedArch);
            Assert.IsTrue(File.Exists(Path.Combine(extractedV2Dir, "prebuilt", "modules.tar.xz")));

            string validZip = BuildBundleZip(Path.Combine(tempDir, "valid.zip"), arch: expectedArch, version: "v0.1.1", schemaVersion: 1);
            var info = await LinuxGpuPvBundleService.InspectAsync(validZip, expectedArch);
            Assert.AreEqual("v0.1.1", info.Version);
            Assert.AreEqual(expectedArch, info.Architecture);
            Assert.AreEqual(1, info.KernelCount);

            string badXzShaZip = BuildBundleZip(Path.Combine(tempDir, "bad-xz-sha.zip"), arch: expectedArch, schemaVersion: 2, corruptModulesChecksum: true);
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(badXzShaZip, expectedArch));

            string badXzMagicZip = BuildBundleZip(Path.Combine(tempDir, "bad-xz-magic.zip"), arch: expectedArch, schemaVersion: 2, badXzHeader: true);
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(badXzMagicZip, expectedArch));

            string wrongArchZip = BuildBundleZip(Path.Combine(tempDir, "wrong-arch.zip"), arch: wrongArch);
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(wrongArchZip, expectedArch));

            string badShaZip = BuildBundleZip(Path.Combine(tempDir, "bad-sha.zip"), arch: expectedArch, corruptProbeChecksum: true);
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(badShaZip, expectedArch));

            string badElfZip = BuildBundleZip(Path.Combine(tempDir, "bad-elf.zip"), arch: expectedArch, overrideLibMachine: 3);
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(badElfZip, expectedArch));

            string forbiddenZip = BuildBundleZip(Path.Combine(tempDir, "forbidden.zip"), arch: expectedArch, extraForbiddenEntry: "drivers/nv/test.so");
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(forbiddenZip, expectedArch));

            string traversalZip = BuildBundleZip(Path.Combine(tempDir, "traversal.zip"), arch: expectedArch, extraTraversalEntry: "../evil");
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.InspectAsync(traversalZip, expectedArch));

            string badExt = Path.Combine(tempDir, "notzip.txt");
            File.Copy(validZip, badExt);
            var publicResp = await VmGpuService.InspectLinuxGpuPvBundleAsync(badExt);
            Assert.IsFalse(publicResp.Success);
            Assert.AreEqual(ApiErrorKind.InvalidArgument, publicResp.ErrorKind);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task OnlineDownloader_VerifiesSha256SumsAndReusesMatchingCache()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-LinuxDownloadTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string expectedArch = LinuxGpuPvBundleService.GetTargetArchitecture();
            string assetName = $"linuxpv-bundle-{expectedArch}-v0.3.0.zip";
            string sourceZip = BuildBundleZip(Path.Combine(tempDir, assetName), arch: expectedArch, version: "v0.3.0");
            byte[] zipBytes = await File.ReadAllBytesAsync(sourceZip);
            string zipSha = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
            string sumsBody = $"{zipSha}  {assetName}\n";

            Assert.AreEqual("https://api.exhyperv.com/packages/linux-gpupv", LinuxGpuPvBundleService.DefaultCdnBaseUrl);

            int downloadRequests = 0;
            string? capturedSumsUrl = null;
            string? capturedZipUrl = null;
            using var handler = new StubHttpHandler(url =>
            {
                if (url.EndsWith("/SHA256SUMS", StringComparison.Ordinal))
                {
                    capturedSumsUrl = url;
                    return (HttpStatusCode.OK, Encoding.UTF8.GetBytes(sumsBody));
                }
                downloadRequests++;
                capturedZipUrl = url;
                return (HttpStatusCode.OK, zipBytes);
            });
            using var client = new HttpClient(handler);
            string cacheDir = Path.Combine(tempDir, "cache");

            var progressValues = new List<int>();
            string downloaded = await LinuxGpuPvBundleService.DownloadLatestCoreAsync(
                client,
                LinuxGpuPvBundleService.DefaultCdnBaseUrl,
                cacheDir,
                expectedArch,
                (pct, _) => progressValues.Add(pct));

            Assert.IsTrue(File.Exists(downloaded));
            Assert.AreEqual(1, downloadRequests);
            Assert.AreEqual("https://api.exhyperv.com/packages/linux-gpupv/SHA256SUMS", capturedSumsUrl);
            Assert.AreEqual($"https://api.exhyperv.com/packages/linux-gpupv/{assetName}", capturedZipUrl);
            Assert.Contains(100, progressValues);

            string cachedHit = await LinuxGpuPvBundleService.DownloadLatestCoreAsync(
                client,
                LinuxGpuPvBundleService.DefaultCdnBaseUrl,
                cacheDir,
                expectedArch);
            Assert.AreEqual(downloaded, cachedHit);
            Assert.AreEqual(1, downloadRequests, "Cache hit matching SHA256SUMS should skip re-downloading");

            using var failHandler = new StubHttpHandler(_ => (HttpStatusCode.BadGateway, Array.Empty<byte>()));
            using var failClient = new HttpClient(failHandler);
            var ex = await Assert.ThrowsExactlyAsync<LinuxBundleException>(() =>
                LinuxGpuPvBundleService.DownloadLatestCoreAsync(
                    failClient,
                    LinuxGpuPvBundleService.DefaultCdnBaseUrl,
                    Path.Combine(tempDir, "cache-fail"),
                    expectedArch));
            StringAssert.Contains(ex.Message, "HTTP 502");
            Assert.IsFalse(ex.Message.Contains("net_http_", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void WslInfFileMap_ResolvesLxssCopySectionsByArchitecture()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-LinuxInfTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string infPath = Path.Combine(tempDir, "testgpu.inf");
            File.WriteAllText(infPath, """
                [Version]
                Signature="$WINDOWS NT$"

                [DestinationDirs]
                Shared_Lxss = 11, "lxss\lib"

                [DestinationDirs.NTamd64]
                X64_Lxss = 11, "lxss\lib"

                [DestinationDirs.NTarm64]
                Arm64_Lxss = 11, "lxss\lib"

                [Shared_Lxss]
                libcommon.so

                [X64_Lxss]
                libcuda.so.1, libcuda_x64.so

                [Arm64_Lxss]
                libcuda.so.1, libcuda_arm64.so
                """);

            var x64Map = LinuxGpuPvRuntimeService.ReadWslFileMap(new FileInfo(infPath), "x86_64");
            Assert.AreEqual("libcommon.so", x64Map["libcommon.so"]);
            Assert.AreEqual("libcuda_x64.so", x64Map["libcuda.so.1"]);

            var armMap = LinuxGpuPvRuntimeService.ReadWslFileMap(new FileInfo(infPath), "aarch64");
            Assert.AreEqual("libcommon.so", armMap["libcommon.so"]);
            Assert.AreEqual("libcuda_arm64.so", armMap["libcuda.so.1"]);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void IsoBuilder_ForceUdfOnly_ProducesPureUdfWithoutIso9660Descriptor()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-LinuxIsoTests-" + Guid.NewGuid().ToString("N"));
        string stageDir = Path.Combine(tempDir, "stage");
        string isoPath = Path.Combine(tempDir, "gpupv.iso");
        Directory.CreateDirectory(Path.Combine(stageDir, "guest"));
        try
        {
            File.WriteAllText(Path.Combine(stageDir, "setup"), "#!/bin/sh\nexec sh \"$(dirname \"$0\")/guest/setup\" \"$@\"\n", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(stageDir, "guest", "setup"), "#!/bin/sh\necho ok\n", new UTF8Encoding(false));

            IsoBuilderService.BuildUdfIso(
                [new IsoDirectorySource(stageDir, string.Empty)],
                isoPath,
                LinuxGpuPvBundleService.IsoVolumeLabel,
                null,
                forceUdfOnly: true);

            Assert.IsTrue(File.Exists(isoPath));
            using var stream = File.OpenRead(isoPath);
            byte[] vrs = new byte[0x3000];
            stream.Seek(0x8000, SeekOrigin.Begin);
            int read = stream.Read(vrs, 0, vrs.Length);
            Assert.IsGreaterThan(0x800, read);
            string ascii = Encoding.ASCII.GetString(vrs, 0, read);
            Assert.Contains("BEA01", ascii, "Pure UDF ISO must contain VRS BEA01 descriptor");
            Assert.Contains("NSR0", ascii, "Pure UDF ISO must contain UDF NSR02/NSR03 descriptor");
            Assert.IsFalse(ascii.StartsWith("\u0001CD001", StringComparison.Ordinal), "Pure UDF ISO must not start sector 16 with ISO9660 CD001 PVD");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] MakeDynamicElf64(ushort type, ushort machine, string? soname, params string[] needed)
    {
        using var strTab = new MemoryStream();
        strTab.WriteByte(0);
        int AddStr(string s)
        {
            int off = (int)strTab.Position;
            byte[] b = Encoding.ASCII.GetBytes(s);
            strTab.Write(b, 0, b.Length);
            strTab.WriteByte(0);
            return off;
        }

        int? sonameOff = soname != null ? AddStr(soname) : null;
        int[] neededOffs = needed.Select(AddStr).ToArray();
        byte[] strBytes = strTab.ToArray();

        using var dyn = new MemoryStream();
        void AddDyn(long tag, ulong val)
        {
            dyn.Write(BitConverter.GetBytes(tag));
            dyn.Write(BitConverter.GetBytes(val));
        }

        const ulong loadVaddr = 0x400000UL;
        const ulong strFileOffset = 0x200UL;
        ulong dynFileOffset = strFileOffset + (ulong)((strBytes.Length + 15) & ~15);
        AddDyn(5, loadVaddr + strFileOffset); // DT_STRTAB
        AddDyn(10, (ulong)strBytes.Length);   // DT_STRSZ
        if (sonameOff.HasValue)
            AddDyn(14, (ulong)sonameOff.Value); // DT_SONAME
        foreach (int nOff in neededOffs)
            AddDyn(1, (ulong)nOff); // DT_NEEDED
        AddDyn(0, 0); // DT_NULL
        byte[] dynBytes = dyn.ToArray();

        int totalLen = (int)dynFileOffset + dynBytes.Length + 32;
        byte[] img = new byte[totalLen];
        img[0] = 0x7F; img[1] = (byte)'E'; img[2] = (byte)'L'; img[3] = (byte)'F';
        img[4] = 2; img[5] = 1;
        BitConverter.GetBytes(type).CopyTo(img, 16);
        BitConverter.GetBytes(machine).CopyTo(img, 18);
        BitConverter.GetBytes(64UL).CopyTo(img, 32); // e_phoff = 64
        BitConverter.GetBytes((ushort)56).CopyTo(img, 54); // e_phentsize = 56
        BitConverter.GetBytes((ushort)2).CopyTo(img, 56);  // e_phnum = 2 (PT_LOAD + PT_DYNAMIC)

        // Program header 0: PT_LOAD covering entire file
        int ph0 = 64;
        BitConverter.GetBytes(1u).CopyTo(img, ph0); // PT_LOAD
        BitConverter.GetBytes(0UL).CopyTo(img, ph0 + 8); // p_offset
        BitConverter.GetBytes(loadVaddr).CopyTo(img, ph0 + 16); // p_vaddr
        BitConverter.GetBytes((ulong)totalLen).CopyTo(img, ph0 + 32); // p_filesz
        BitConverter.GetBytes((ulong)totalLen).CopyTo(img, ph0 + 40); // p_memsz

        // Program header 1: PT_DYNAMIC
        int ph1 = 64 + 56;
        BitConverter.GetBytes(2u).CopyTo(img, ph1); // PT_DYNAMIC
        BitConverter.GetBytes(dynFileOffset).CopyTo(img, ph1 + 8);
        BitConverter.GetBytes(loadVaddr + dynFileOffset).CopyTo(img, ph1 + 16);
        BitConverter.GetBytes((ulong)dynBytes.Length).CopyTo(img, ph1 + 32);
        BitConverter.GetBytes((ulong)dynBytes.Length).CopyTo(img, ph1 + 40);

        Buffer.BlockCopy(strBytes, 0, img, (int)strFileOffset, strBytes.Length);
        Buffer.BlockCopy(dynBytes, 0, img, (int)dynFileOffset, dynBytes.Length);
        return img;
    }

    [TestMethod]
    public void Elf64Inspector_ResolvesDtSonamePrefersLoaderSkipsForeignArchAndIncludesExecTools()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-Elf64InspectorTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string cudaImpl = Path.Combine(tempDir, "libcuda.so.1.1");
            string cudaLoader = Path.Combine(tempDir, "libcuda_loader.so");
            string gpuComp = Path.Combine(tempDir, "libnvidia-gpucomp.so");
            string optixLoader = Path.Combine(tempDir, "libnvoptix_loader.so.1");
            string smiTool = Path.Combine(tempDir, "nvidia-smi");
            string foreignRiscv = Path.Combine(tempDir, "libgsp_fw.so");

            File.WriteAllBytes(cudaImpl, MakeDynamicElf64(3, 62, "libcuda.so.1", "libnvdxgdmal.so.1"));
            File.WriteAllBytes(cudaLoader, MakeDynamicElf64(3, 62, "libcuda.so.1", "libdl.so.2"));
            File.WriteAllBytes(gpuComp, MakeDynamicElf64(3, 62, "libnvidia-gpucomp.so.615.78.05"));
            File.WriteAllBytes(optixLoader, MakeDynamicElf64(3, 62, "libnvoptix_loader.so.1"));
            File.WriteAllBytes(smiTool, MakeElf64(2, 62));
            File.WriteAllBytes(foreignRiscv, MakeDynamicElf64(3, 243, "libgsp_fw.so")); // EM_RISCV must be skipped cleanly

            Assert.IsTrue(Elf64Inspector.TryInspect(cudaImpl, out Elf64BinaryInfo cudaInfo));
            Assert.AreEqual("libcuda.so.1", cudaInfo.Soname);
            CollectionAssert.Contains(cudaInfo.NeededLibraries.ToList(), "libnvdxgdmal.so.1");

            var exports = Elf64Inspector.DiscoverPackageExports([tempDir], Elf64Inspector.EmX86_64)
                .ToDictionary(e => e.TargetFileName, e => e, StringComparer.Ordinal);

            Assert.AreEqual(cudaLoader, exports["libcuda.so.1"].SourceFullPath, "*_loader.so must win SONAME group.");
            Assert.AreEqual(cudaLoader, exports["libcuda.so"].SourceFullPath, "Unversioned libcuda.so must point to loader.");
            Assert.AreEqual(cudaLoader, exports["libcuda.so.1.1"].SourceFullPath, "Sibling versioned filename in loader group must also point to loader.");
            Assert.AreEqual(gpuComp, exports["libnvidia-gpucomp.so"].SourceFullPath);
            Assert.AreEqual(gpuComp, exports["libnvidia-gpucomp.so.615.78.05"].SourceFullPath, "Versioned DT_SONAME must be synthesized.");
            Assert.AreEqual(optixLoader, exports["libnvoptix.so.1"].SourceFullPath, "Stripped _loader alias must be synthesized.");
            Assert.AreEqual(smiTool, exports["nvidia-smi"].SourceFullPath);
            Assert.IsTrue(exports["nvidia-smi"].IsExecutableTool);
            Assert.IsFalse(exports.ContainsKey("libgsp_fw.so"), "Foreign-architecture ELF must be skipped without throwing.");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static byte[] MakeSyntheticPe()
    {
        byte[] pe = new byte[128];
        pe[0] = (byte)'M';
        pe[1] = (byte)'Z';
        BitConverter.GetBytes(0x7Cu).CopyTo(pe, 0x3C);
        pe[0x7C] = (byte)'P';
        pe[0x7D] = (byte)'E';
        pe[0x7E] = 0;
        pe[0x7F] = 0;
        return pe;
    }

    [TestMethod]
    public void DriverStagePlan_StripsWindowsPeSynthesizesSingleSourceLinksScopesVariantsAndEnforcesDtNeeded()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-LinuxStagePlanTests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string nvPkg = Path.Combine(tempDir, "nv_dispi.inf_amd64_test");
            Directory.CreateDirectory(nvPkg);
            File.WriteAllText(Path.Combine(nvPkg, "nv_dispi.inf"), """
                [Version]
                Signature="$WINDOWS NT$"
                [DestinationDirs]
                NvLxss = 11, "lxss\lib"
                [NvLxss]
                libcuda.so.1, libcuda.so.1.1
                """);
            File.WriteAllBytes(Path.Combine(nvPkg, "libcuda_loader.so"), MakeDynamicElf64(3, 62, "libcuda.so.1", "libc.so.6"));
            File.WriteAllBytes(Path.Combine(nvPkg, "libcuda.so.1.1"), MakeDynamicElf64(3, 62, "libcuda.so.1", "libnvdxgdmal.so.1"));
            File.WriteAllBytes(Path.Combine(nvPkg, "libnvdxgdmal.so.1"), MakeDynamicElf64(3, 62, "libnvdxgdmal.so.1", "libc.so.6"));
            File.WriteAllBytes(Path.Combine(nvPkg, "nvidia-smi"), MakeElf64(2, 62));
            File.WriteAllBytes(Path.Combine(nvPkg, "nvwgf2umx.dll"), MakeSyntheticPe());
            File.WriteAllBytes(Path.Combine(nvPkg, "_nvngx.dll"), MakeSyntheticPe());
            File.WriteAllBytes(Path.Combine(nvPkg, "nvngx_dlss.dll"), MakeSyntheticPe());
            File.WriteAllBytes(Path.Combine(nvPkg, "nvlddmkm.sys"), MakeSyntheticPe());
            File.WriteAllBytes(Path.Combine(nvPkg, "nv.cat"), [1, 2, 3]);
            File.WriteAllBytes(Path.Combine(nvPkg, "dxg_on_android.cab"), [4, 5, 6]);
            File.WriteAllBytes(Path.Combine(nvPkg, "gsp_tu10x.bin"), MakeDynamicElf64(3, 243, "gsp_fw")); // EM_RISCV stripped
            File.WriteAllBytes(Path.Combine(nvPkg, "shader_sm89.cubin"), MakeElf64(2, 190)); // EM_CUDA preserved in drivers/
            File.WriteAllBytes(Path.Combine(nvPkg, "intel_kernel.zebin"), MakeElf64(2, 205)); // EM_INTELGT preserved in drivers/
            File.WriteAllBytes(Path.Combine(nvPkg, "nvcubins.bin"), [(byte)'M', (byte)'Z', 9, 9, 9, 9]); // Non-PE data starting with MZ
            string nvOpenClSub = Path.Combine(nvPkg, "opencl");
            Directory.CreateDirectory(nvOpenClSub);
            File.WriteAllBytes(Path.Combine(nvOpenClSub, "libnvidia-opencl.so.1"), MakeDynamicElf64(3, 62, "libnvidia-opencl.so.1", "libc.so.6"));

            string amdPkg = Path.Combine(tempDir, "u0419944.inf_amd64_test");
            string amdVarA = Path.Combine(amdPkg, "B419752");
            string amdVarB = Path.Combine(amdPkg, "B419822");
            Directory.CreateDirectory(amdVarA);
            Directory.CreateDirectory(amdVarB);
            File.WriteAllBytes(Path.Combine(amdVarA, "amdxc64.so"), MakeDynamicElf64(3, 62, "amdxc64.so.1", "libmissing_from_varA.so.1"));
            File.WriteAllBytes(Path.Combine(amdVarB, "amdxc64.so"), MakeDynamicElf64(3, 62, "amdxc64.so.1", "libc.so.6"));

            var plan = LinuxGpuPvRuntimeService.BuildDriverStagePlan(
                [
                    new LinuxGpuPvRuntimeService.LinuxAdapterDriverInput(
                        "RTX Test",
                        new Dictionary<string, string> { ["nv_dispi.inf_amd64_test"] = nvPkg }),
                    new LinuxGpuPvRuntimeService.LinuxAdapterDriverInput(
                        "Radeon Test",
                        new Dictionary<string, string> { ["u0419944.inf_amd64_test"] = amdPkg },
                        new Dictionary<string, string> { ["u0419944.inf_amd64_test"] = "B419822" })
                ],
                "x86_64");

            var copied = plan.CopyEntries.Select(e => e.DestRelativePosix).ToHashSet(StringComparer.Ordinal);
            Assert.DoesNotContain("nv_dispi.inf_amd64_test/nvwgf2umx.dll", copied);
            Assert.DoesNotContain("nv_dispi.inf_amd64_test/nvlddmkm.sys", copied);
            Assert.DoesNotContain("nv_dispi.inf_amd64_test/nv.cat", copied);
            Assert.DoesNotContain("nv_dispi.inf_amd64_test/dxg_on_android.cab", copied);
            Assert.DoesNotContain("nv_dispi.inf_amd64_test/gsp_tu10x.bin", copied);
            Assert.Contains("nv_dispi.inf_amd64_test/_nvngx.dll", copied);
            Assert.Contains("nv_dispi.inf_amd64_test/nvngx_dlss.dll", copied);
            Assert.Contains("nv_dispi.inf_amd64_test/shader_sm89.cubin", copied);
            Assert.Contains("nv_dispi.inf_amd64_test/intel_kernel.zebin", copied);
            Assert.DoesNotContain("shader_sm89.cubin", plan.Links.Keys);
            Assert.Contains("nv_dispi.inf_amd64_test/nvcubins.bin", copied);
            Assert.Contains("nv_dispi.inf_amd64_test/libcuda.so.1.1", copied);

            Assert.AreEqual("../drivers/nv_dispi.inf_amd64_test/libcuda_loader.so", plan.Links["libcuda.so.1"]);
            Assert.AreEqual("../drivers/nv_dispi.inf_amd64_test/libcuda_loader.so", plan.Links["libcuda.so"]);
            Assert.AreEqual("../drivers/nv_dispi.inf_amd64_test/opencl/libnvidia-opencl.so.1", plan.Links["libnvidia-opencl.so.1"]);
            Assert.AreEqual("../drivers/u0419944.inf_amd64_test/B419822/amdxc64.so", plan.Links["amdxc64.so.1"]);
            CollectionAssert.Contains(plan.Executables, "nvidia-smi");

            // Unscoped scan of amdVarA with missing vendor DT_NEEDED must fail fast
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                LinuxGpuPvRuntimeService.BuildDriverStagePlan(
                    [
                        new LinuxGpuPvRuntimeService.LinuxAdapterDriverInput(
                            "Broken Radeon",
                            new Dictionary<string, string> { ["u0419944.inf_amd64_test"] = amdPkg },
                            new Dictionary<string, string> { ["u0419944.inf_amd64_test"] = "B419752" })
                    ],
                    "x86_64"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void BuildIsoDestinationPath_ScopesFilenameByVmIdUnderConfigurationRoot()
    {
        var vmA = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var vmB = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        string sharedRoot = Path.Combine(Path.GetTempPath(), "ExHyperV-IsoRoot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sharedRoot);
        try
        {
            string pathA = LinuxGpuPvRuntimeService.BuildIsoDestinationPath(vmA, sharedRoot, @"C:\Fallback");
            string pathB = LinuxGpuPvRuntimeService.BuildIsoDestinationPath(vmB, sharedRoot, @"C:\Fallback");
            Assert.AreNotEqual(pathA, pathB);
            Assert.AreEqual(Path.Combine(sharedRoot, "exhyperv-gpupv-11111111-2222-3333-4444-555555555555.iso"), pathA);
            string fallback = LinuxGpuPvRuntimeService.BuildIsoDestinationPath(vmA, null, @"C:\Fallback");
            Assert.AreEqual(@"C:\Fallback\11111111-2222-3333-4444-555555555555.iso", fallback);
        }
        finally
        {
            Directory.Delete(sharedRoot, recursive: true);
        }
    }

    [TestMethod]
    public void Elf64Inspector_EmitsUnversionedLibNvidiaMlAlias()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-NvmlAlias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllBytes(Path.Combine(tempDir, "libnvidia-ml.so.1"), MakeDynamicElf64(3, 62, "libnvidia-ml.so.1", "libc.so.6"));
            var exports = Elf64Inspector.DiscoverPackageExports([tempDir], Elf64Inspector.EmX86_64)
                .ToDictionary(e => e.TargetFileName, e => e, StringComparer.Ordinal);
            Assert.IsTrue(exports.ContainsKey("libnvidia-ml.so.1"));
            Assert.IsTrue(exports.ContainsKey("libnvidia-ml.so"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task BundleValidator_RejectsNestedLicenseSubdirectoryEntry()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "ExHyperV-NestedLicense-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string zipPath = Path.Combine(tempDir, "nested-license.zip");
            BuildBundleZip(zipPath, extraForbiddenEntry: "LICENSE/evil.txt");
            await Assert.ThrowsExactlyAsync<LinuxBundleException>(() => LinuxGpuPvBundleService.InspectAsync(zipPath, "x86_64"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private sealed class StubHttpHandler(Func<string, (HttpStatusCode Status, byte[] Body)> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var (status, body) = responder(request.RequestUri!.ToString());
            var response = new HttpResponseMessage(status)
            {
                Content = new ByteArrayContent(body)
            };
            response.Content.Headers.ContentLength = body.Length;
            return Task.FromResult(response);
        }
    }
}
