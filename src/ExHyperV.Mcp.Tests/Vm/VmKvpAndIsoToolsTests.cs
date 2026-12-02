using ExHyperV.Mcp.Api;
using ExHyperV.Mcp.Hosting;
using ExHyperV.Mcp.Tests.Fakes;
using ExHyperV.Mcp.Tools;
using ExHyperV.Mcp.Vm;
using ExHyperV.Models;
using ExHyperV.Services;
using ExHyperV.Tools;

namespace ExHyperV.Mcp.Tests.Vm;

[TestClass]
public sealed class VmKvpAndIsoToolsTests
{
    [TestMethod]
    public async Task VmKvpXmlParsingReadSetRemoveAndUtf8LimitsWork()
    {
        Guid vmId = Guid.NewGuid();
        string rawMultiline = "line1\r\nline2 & <tag>";
        string serialized = VmKvpService.SerializeExchangeItem("ScriptPayload", rawMultiline);
        var parsed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        VmKvpService.ParseExchangeItems(
        [
            """<INSTANCE CLASSNAME="Msvm_KvpExchangeDataItem"><PROPERTY NAME="Name" TYPE="string"><VALUE>OSName</VALUE></PROPERTY><PROPERTY NAME="Data" TYPE="string"><VALUE>Windows 11 Pro</VALUE></PROPERTY></INSTANCE>""",
            serialized
        ], parsed);
        Assert.AreEqual("Windows 11 Pro", parsed["OSName"]);
        Assert.AreEqual(rawMultiline, parsed["ScriptPayload"]);

        var hostPool = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var fakeKvp = new FakeKvpBridge(vmId, parsed, new() { ["ai_result"] = "ok" }, hostPool);
        var kvpTools = new VmKvpTools(fakeKvp, static () => { });

        Assert.IsFalse(ToolReply.Normalize(await kvpTools.Set(vmId, new() { ["ai_cmd"] = "ping" })).IsError == true);
        Assert.AreEqual("ping", hostPool["ai_cmd"]);

        var read = ToolReply.Normalize(await kvpTools.Read(vmId, pool: "all", keyPrefix: "ai_"));
        Assert.IsFalse(read.IsError == true);
        var rData = read.StructuredContent!.Value.GetProperty("data");
        Assert.AreEqual("ok", rData.GetProperty("guest").GetProperty("ai_result").GetString());
        Assert.AreEqual("ping", rData.GetProperty("host").GetProperty("ai_cmd").GetString());

        Assert.IsFalse(ToolReply.Normalize(await kvpTools.Remove(vmId, ["ai_cmd"])).IsError == true);
        Assert.AreEqual(0, hostPool.Count);

        // Rejects strings > 2048 UTF-8 bytes (e.g. 1000 Chinese chars = 3000 UTF-8 bytes) for Linux hv_kvp_daemon safety.
        var overUtf8 = ToolReply.Normalize(await kvpTools.Set(vmId, new() { ["k"] = new string('中', 1000) }));
        Assert.IsTrue(overUtf8.IsError);
        Assert.AreEqual("InvalidArgument", overUtf8.StructuredContent!.Value.GetProperty("error").GetProperty("kind").GetString());
    }

    [TestMethod]
    public async Task TempIsoDeliveryMountsReusesOrAddsDriveAndCleansUpOnEject()
    {
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            string srcFile = Path.Combine(tempRoot, "hello.txt");
            File.WriteAllText(srcFile, "hello vm");
            string isoDir = Path.Combine(tempRoot, "isos");

            var objects = new ApiObjects();
            var drives = new List<VmStorageAttachment>
            {
                new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }
            };
            string? mountedPath = null;
            int addedCount = 0, removedCount = 0;

            var deliveries = new TempIsoDeliveries(
                objects,
                isoDir,
                (stage, isoPath, _) =>
                {
                    Assert.IsTrue(File.Exists(Path.Combine(stage, "hello.txt")));
                    File.WriteAllBytes(isoPath, [1, 2, 3, 4]);
                },
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                (_, drive, newPath) =>
                {
                    drive.PathOrDiskNumber = newPath;
                    drive.DiskType = string.IsNullOrEmpty(newPath) ? "Empty" : "Virtual";
                    mountedPath = newPath;
                    return Task.FromResult(ApiResponse.Ok());
                },
                (_, req) =>
                {
                    addedCount++;
                    drives.Add(new VmStorageAttachment
                    {
                        DriveType = req.DriveType,
                        DiskType = "Virtual",
                        ControllerType = req.ControllerType,
                        ControllerNumber = req.ControllerNumber,
                        ControllerLocation = req.Location,
                        PathOrDiskNumber = req.PathOrNumber ?? string.Empty
                    });
                    return Task.FromResult(ApiResponse<VmStorageSlot>.Ok(new VmStorageSlot(req.ControllerType, req.ControllerNumber, req.Location)));
                },
                (_, drive) =>
                {
                    removedCount++;
                    drives.Remove(drive);
                    return Task.FromResult(ApiResponse.Ok());
                },
                (_, _) => Task.FromResult((2, true)));

            var tools = new VmIsoTools(deliveries, static () => { });
            Guid vmId = Guid.NewGuid();

            // 1st mount reuses existing empty DVD drive.
            var mount1 = ToolReply.Normalize(await tools.MountFiles(vmId, [srcFile], "TEST_DISC"));
            Assert.IsFalse(mount1.IsError == true);
            var d1 = mount1.StructuredContent!.Value.GetProperty("data");
            Guid id1 = d1.GetProperty("deliveryId").GetGuid();
            string iso1 = d1.GetProperty("isoPath").GetString()!;
            Assert.IsFalse(d1.GetProperty("addedDrive").GetBoolean());
            Assert.IsTrue(File.Exists(iso1));
            Assert.AreEqual(iso1, mountedPath);

            // 2nd mount finds no empty DVD drive so it adds a new SCSI DVD drive.
            var mount2 = ToolReply.Normalize(await tools.MountFiles(vmId, [srcFile], "TEST_DISC_2"));
            Assert.IsFalse(mount2.IsError == true);
            var d2 = mount2.StructuredContent!.Value.GetProperty("data");
            Guid id2 = d2.GetProperty("deliveryId").GetGuid();
            string iso2 = d2.GetProperty("isoPath").GetString()!;
            Assert.IsTrue(d2.GetProperty("addedDrive").GetBoolean());
            Assert.AreEqual(1, addedCount);

            // Eject both => temp ISO files deleted, added drive removed, existing drive left empty.
            Assert.IsFalse(ToolReply.Normalize(await tools.EjectFiles(id1)).IsError == true);
            Assert.IsFalse(File.Exists(iso1));
            Assert.AreEqual("Empty", drives[0].DiskType);

            Assert.IsFalse(ToolReply.Normalize(await tools.EjectFiles(id2)).IsError == true);
            Assert.IsFalse(File.Exists(iso2));
            Assert.AreEqual(1, removedCount);
            Assert.AreEqual(0, objects.Count);
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }
    }

    [TestMethod]
    public async Task TempIsoDisambiguatesDuplicateNamesCleansPidSidecarAndEnforcesSandbox()
    {
        string tempRoot = TestStorage.CreatePath();
        Directory.CreateDirectory(tempRoot);
        try
        {
            string dirA = Path.Combine(tempRoot, "a");
            string dirB = Path.Combine(tempRoot, "b");
            string secretDir = Path.Combine(tempRoot, "secret");
            Directory.CreateDirectory(dirA);
            Directory.CreateDirectory(dirB);
            Directory.CreateDirectory(secretDir);
            string fileA = Path.Combine(dirA, "readme.txt");
            string fileB = Path.Combine(dirB, "readme.txt");
            string secretFile = Path.Combine(secretDir, "id_rsa");
            File.WriteAllText(fileA, "A");
            File.WriteAllText(fileB, "B");
            File.WriteAllText(secretFile, "PRIVATE");

            bool sawDisambiguated = false;
            var objects = new ApiObjects();
            var drives = new List<VmStorageAttachment>
            {
                new() { DriveType = "DvdDrive", DiskType = "Empty", ControllerType = "SCSI", ControllerNumber = 0, ControllerLocation = 1 }
            };
            var deliveries = new TempIsoDeliveries(
                objects,
                Path.Combine(tempRoot, "isos"),
                (stage, isoPath, _) =>
                {
                    Assert.IsTrue(File.Exists(Path.Combine(stage, "readme.txt")));
                    sawDisambiguated = File.Exists(Path.Combine(stage, "dup-2", "readme.txt"));
                    File.WriteAllBytes(isoPath, [1, 2, 3, 4]);
                },
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                (_, drive, path) =>
                {
                    drive.PathOrDiskNumber = path;
                    drive.DiskType = string.IsNullOrEmpty(path) ? "Empty" : "Virtual";
                    return Task.FromResult(ApiResponse.Ok());
                },
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)),
                allowedSourceRoots: [dirA, dirB]);

            var isoTools = new VmIsoTools(deliveries, static () => { });
            Guid vmId = Guid.NewGuid();

            var mount = ToolReply.Normalize(await isoTools.MountFiles(vmId, [fileA, fileB]));
            Assert.IsFalse(mount.IsError == true);
            Assert.IsTrue(sawDisambiguated, "重名来源文件应自动规避到 dup-2 子目录而不是覆盖报错。");
            var mData = mount.StructuredContent!.Value.GetProperty("data");
            string isoPath = mData.GetProperty("isoPath").GetString()!;
            Assert.IsTrue(File.Exists(isoPath + ".pid"));
            Assert.IsFalse(ToolReply.Normalize(await isoTools.EjectFiles(mData.GetProperty("deliveryId").GetGuid())).IsError == true);
            Assert.IsFalse(File.Exists(isoPath + ".pid"));

            // Paths outside allowedSourceRoots must be rejected with AccessDenied.
            var denied = ToolReply.Normalize(await isoTools.MountFiles(vmId, [secretFile]));
            Assert.IsTrue(denied.IsError, "白名单目录外的宿主机路径必须被拒绝打包。");

            bool packagedSecret = false;
            var junctionDeliveries = new TempIsoDeliveries(
                objects,
                Path.Combine(tempRoot, "isos-junc"),
                (stage, isoPath, _) =>
                {
                    if (File.Exists(Path.Combine(stage, "id_rsa"))) packagedSecret = true;
                    File.WriteAllBytes(isoPath, [1, 2, 3, 4]);
                },
                _ => Task.FromResult(ApiResponse<List<VmStorageAttachment>>.Ok(drives.ToList())),
                (_, drive, path) =>
                {
                    drive.PathOrDiskNumber = path;
                    drive.DiskType = string.IsNullOrEmpty(path) ? "Empty" : "Virtual";
                    return Task.FromResult(ApiResponse.Ok());
                },
                (_, _) => Task.FromResult(ApiResponse<VmStorageSlot>.Fail("unused")),
                (_, _) => Task.FromResult(ApiResponse.Ok()),
                (_, _) => Task.FromResult((2, true)),
                allowedSourceRoots: [dirA, dirB]);
            var junctionTools = new VmIsoTools(junctionDeliveries, static () => { });

            // A directory junction inside dirA pointing to secretDir must NOT bypass allowedSourceRoots.
            string junctionPath = Path.Combine(dirA, "escaped-junction");
            using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{secretDir}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!)
            {
                await mklink.WaitForExitAsync();
                Assert.AreEqual(0, mklink.ExitCode, "mklink /J should succeed on NTFS");
            }
            try
            {
                string viaJunctionFile = Path.Combine(junctionPath, "id_rsa");
                Assert.IsTrue(File.Exists(viaJunctionFile));
                var junctionDenied = ToolReply.Normalize(await junctionTools.MountFiles(vmId, [viaJunctionFile]));
                Assert.IsFalse(packagedSecret, "严禁将白名单外通过联接引入的机密文件拷入暂存目录。");
                Assert.IsTrue(junctionDenied.IsError, "通过目录联接穿越白名单沙箱的文件必须被拒绝打包。");
            }
            finally
            {
                if (Directory.Exists(junctionPath)) Directory.Delete(junctionPath, recursive: false);
            }
        }
        finally
        {
            TestStorage.Delete(tempRoot);
        }
    }
}
