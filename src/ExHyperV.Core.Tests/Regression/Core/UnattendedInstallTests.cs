using System.Text.Json;
using System.Xml.Linq;
using ExHyperV.Models;
using ExHyperV.Properties;
using ExHyperV.Services;
using ExHyperV.Tools;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ExHyperV.Core.Tests;

[TestClass]
[TestCategory("Regression")]
public sealed class UnattendedInstallTests
{
    private static readonly XNamespace Ns = "urn:schemas-microsoft-com:unattend";
    private static readonly Guid Vm = Guid.NewGuid(), Token = Guid.NewGuid();
    private static readonly InstallDvd Dvd = new(@"C:\media\setup.iso", "file", "device", "media", "empty");
    private static WindowsInstallEdition Edition(string id = "Enterprise") => new(3, "Windows", id,
        "Client", "amd64", new(10, 0, 22621, 0), ["en-US"], true);

    [TestMethod]
    [DataRow(1, false)]
    [DataRow(2, true)]
    public void DiskLayoutAccountAndFirstLogonCommands(int gen, bool auto)
    {
        var x = UnattendAnswerBuilder.Build(Vm, Token, Edition(auto ? "Enterprise" : "Core"), gen, "开发电脑",
            "LocalAdmin", "test<&password", "en-US", auto, auto, auto);
        string Value(string name) => x.Descendants(Ns + name).First().Value;
        bool gpt = gen == 2;
        Assert.AreEqual(gpt ? "EFI" : "Primary", Value("Type"));
        Assert.AreEqual(gpt ? "260" : "500", Value("Size"));
        Assert.AreEqual(!gpt, x.Descendants(Ns + "Active").Any());
        Assert.AreEqual(gpt, x.Descendants(Ns + "Type").Any(v => v.Value == "MSR"));
        Assert.AreEqual(gpt ? "3" : "2", x.Descendants(Ns + "InstallTo").Single().Element(Ns + "PartitionID")!.Value);
        Assert.AreEqual("true", Value("AcceptEula"));
        Assert.AreEqual("/IMAGE/INDEX", Value("Key"));
        Assert.AreEqual("3", x.Descendants(Ns + "MetaData").Single().Element(Ns + "Value")!.Value);
        Assert.AreEqual("en-US", x.Descendants(Ns + "SetupUILanguage").Single().Value);
        Assert.IsTrue(x.Descendants(Ns + "WillShowUI").All(v => v.Value == "OnError"));
        Assert.AreEqual(auto, x.Descendants(Ns + "AutoLogon").Any());
        var productKey = x.Descendants(Ns + "ProductKey").Single();
        Assert.AreEqual(auto ? "NPPR9-FWDCX-D2C8J-H872K-2YT43" : string.Empty, productKey.Element(Ns + "Key")!.Value);
        Assert.AreEqual("OnError", productKey.Element(Ns + "WillShowUI")!.Value);
        Assert.AreEqual(auto ? 5 : 0, x.Descendants(Ns + "Path").Count(v => v.Value.Contains("LabConfig")));
        Assert.AreEqual(auto, x.Descendants(Ns + "Path").Any(v => v.Value.Contains("BypassNRO")));
        if (auto) Assert.AreEqual("1", Value("LogonCount"));
        Assert.AreEqual("test<&password", x.Descendants(Ns + "LocalAccount").Single().Element(Ns + "Password")!.Element(Ns + "Value")!.Value);
        string command = Value("CommandLine");
        StringAssert.Contains(command, @"Winlogon"" /v AutoLogonCount /t REG_DWORD /d 0 /f && reg.exe add ");
        StringAssert.Contains(command, @"HKLM\SOFTWARE\Microsoft\Virtual Machine\Guest"" /v ExHyperV.UnattendDone");
        StringAssert.Contains(command, Token.ToString("D"));
        Assert.IsTrue(Value("ComputerName").Length is > 0 and <= 15 && Value("ComputerName").All(char.IsAscii));
    }

    [TestMethod]
    [DataRow(false, "")]
    [DataRow(true, "")]
    [DataRow(true, null)]
    [DataRow(false, null)]
    public void ClientAllowsEmptyPassword(bool auto, string? password)
    {
        var edition = Edition("CoreCountrySpecific");
        Assert.IsFalse(edition.RequiresPassword);
        var doc = UnattendAnswerBuilder.Build(Vm, Token, edition, 2, "computer", "User", password, "en-US", auto, true, true);
        var passwords = doc.Descendants(Ns + "Password").ToArray();
        Assert.AreEqual(auto ? 2 : 1, passwords.Length);
        Assert.IsTrue(passwords.All(p => p.Element(Ns + "Value")?.IsEmpty == true && p.Element(Ns + "PlainText")?.Value == "true"));
        var productKey = doc.Descendants(Ns + "ProductKey").Single();
        Assert.AreEqual(string.Empty, productKey.Element(Ns + "Key")!.Value);
        Assert.IsFalse(productKey.Element(Ns + "Key")!.IsEmpty);
        Assert.AreEqual("OnError", productKey.Element(Ns + "WillShowUI")!.Value);
    }

    [TestMethod]
    public void SupportedClientAndServerSkusAndLanguageAvailability()
    {
        foreach (string id in new[] { "CoreCountrySpecific", "ProfessionalWorkstation", "ProfessionalEducation", "ProfessionalN", "CoreN", "EnterpriseN", "EducationN" })
            Assert.IsFalse(Edition(id).RequiresKeyWarning, id);
        Assert.IsTrue(Edition("Professional").IsLanguageLocked);
        Assert.IsFalse(Edition("Professional").IsSingleLanguage);
        foreach (int build in new[] { 17763, 20348, 26100 })
        foreach (string id in new[] { "ServerStandard", "ServerDatacenter" })
        foreach (string type in new[] { "Server", "Server Core" })
        {
            var edition = new WindowsInstallEdition(1, id, id, type, "amd64", new(10, 0, build), ["en-US", "zh-CN"], true);
            Assert.IsTrue(edition.RequiresPassword);
            Assert.IsFalse(edition.IsLanguageLocked);
            Assert.IsNotNull(UnattendAnswerBuilder.KeyPolicy(edition).Key);
            Assert.ThrowsExactly<ArgumentException>(() => UnattendAnswerBuilder.Build(Vm, Token, edition, 2,
                "computer", "User", "", "en-US", false, false, false));
        }
    }

    [TestMethod]
    public void InvalidLocalAccountsAndUnknownEditionsFailBeforeGenerating()
    {
        foreach (string name in new[] { "", "bad/user", "God|mode", "%USER%", "none", "administrator", "DEFAULTACCOUNT", "guest", "computer", "LPT1", "end." })
            Assert.ThrowsExactly<ArgumentException>(() => UnattendAnswerBuilder.ValidateAccount(name, "Computer"));
        Assert.AreEqual("ABCDEFGHIJKLMNO", UnattendAnswerBuilder.ComputerName("ABCDEFGHIJKLMNOPQ", Vm));
        Assert.IsTrue(Edition("Unexpected").RequiresKeyWarning);
    }

    [TestMethod]
    public async Task EjectionUsesBothTokensAndNeverRemovesChangedMedia()
    {
        VmStorageAttachment Drive(string token, string file = "file", string path = @"C:\media\setup.iso") => new()
        {
            DriveType = "DvdDrive", DiskType = token == "empty" ? "Empty" : "Virtual", PathOrDiskNumber = path,
            DeviceToken = "device", SelectionToken = token, MediaFileToken = file
        };
        int ejects = 0, removes = 0;
        Task<string> Clean(bool remove, bool canRemove, params VmStorageAttachment[] states)
        {
            var q = new Queue<VmStorageAttachment>(states);
            return VmStorageService.CleanupDvdAsync(Dvd, remove, () => Task.FromResult<VmStorageAttachment?>(q.Dequeue()),
                _ => { ejects++; return Task.FromResult(ApiResponse.Ok()); },
                d => { removes++; Assert.AreEqual("empty", d.SelectionToken); return Task.FromResult(canRemove); });
        }
        Assert.AreEqual("Conflict", await Clean(true, true, Drive("media", "replaced")));
        Assert.AreEqual("Conflict", await Clean(true, true, Drive("media", path: @"C:\user.iso")));
        Assert.AreEqual("Conflict", await Clean(true, true, Drive("other")));
        Assert.AreEqual(0, ejects);
        Assert.AreEqual("Conflict", await Clean(true, true, Drive("media"), Drive("new")));
        Assert.AreEqual(0, removes);
        Assert.AreEqual("EmptySlot", await Clean(true, false, Drive("media"), Drive("empty")));
        Assert.AreEqual("Detached", await Clean(true, true, Drive("empty")));
        Assert.AreEqual("Ejected", await Clean(false, true, Drive("empty")));
        Assert.AreEqual(2, ejects);
    }

    [TestMethod]
    public void BootPlanKeepsDiskAheadOfBothDvdsAndExcludesPxe()
    {
        BootOrderItem Item(string name, BootDeviceKind kind) => new() { Description = name, FwPath = name, Kind = kind, Reference = name };
        var plan = VmBootService.PlanInstallBoot([Item("net", BootDeviceKind.Network), Item("unattend.iso", BootDeviceKind.OpticalDrive),
            Item("setup.iso", BootDeviceKind.OpticalDrive), Item("disk.vhdx", BootDeviceKind.HardDisk)],
            @"C:\test\disk.vhdx", Dvd.Path, "unattend.iso");
        CollectionAssert.AreEqual(new[] { "disk.vhdx", "setup.iso", "unattend.iso" }, plan.Installed);
        Assert.AreEqual("net", plan.Original[0]);
    }

    [TestMethod]
    public void NewDiskReceiptDetectsInPlaceChangesAndPathReplacement()
    {
        string folder = Directory.CreateTempSubdirectory("ExHyperV-DiskReceipt-").FullName;
        string disk = Path.Combine(folder, "disk.vhdx"), moved = Path.Combine(folder, "original.vhdx");
        try
        {
            byte[] bytes = new byte[8192];
            File.WriteAllBytes(disk, bytes);
            var original = InstallDiskReceipt.TryCapture(Vm, 2, disk);
            Assert.IsNotNull(original);
            bytes[^1] = 17;
            File.WriteAllBytes(disk, bytes);
            Assert.AreNotEqual(original.ContentHash, InstallDiskReceipt.TryCapture(Vm, 2, disk)!.ContentHash);
            File.Move(disk, moved);
            File.WriteAllBytes(disk, new byte[8192]);
            Assert.AreNotEqual(original.FileId, InstallDiskReceipt.TryCapture(Vm, 2, disk)!.FileId);
        }
        finally { File.Delete(disk); File.Delete(moved); Directory.Delete(folder); }
    }

    [TestMethod]
    public void JournalPublishesCompleteRevisionsAndRejectsAnotherVm()
    {
        string folder = Directory.CreateTempSubdirectory("ExHyperV-InstallJournal-").FullName;
        var path = Path.Combine(folder, "session.json");
        try
        {
            var j = new InstallJournal { Disk = new(Vm, 2, "target.vhdx", "file-id", 10, "digest"),
                System = Dvd, RunToken = Token, ColdBootStarted = true };
            j.Write(path);
            using var previous = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            j.Phase = WindowsInstallPhase.OutcomeUnknown;
            j.Write(path);
            Assert.AreEqual(WindowsInstallPhase.Preparing, JsonSerializer.Deserialize(previous, InstallJson.Default.InstallJournal)!.Phase);
            Assert.AreEqual(WindowsInstallPhase.OutcomeUnknown, InstallJournal.Read(path, Vm)!.Phase);
            Assert.ThrowsExactly<InvalidDataException>(() => InstallJournal.Read(path, Guid.NewGuid()));
            CollectionAssert.AreEqual(new[] { path }, Directory.GetFiles(folder));
        }
        finally { File.Delete(path); Directory.Delete(folder); }
    }

    [TestMethod]
    public void PublishingAnswerIsoImmediatelyErasesTheSourceFile()
    {
        string folder = Directory.CreateTempSubdirectory("ExHyperV-AnswerIso-").FullName;
        var j = new InstallJournal { Disk = new(Vm, 2, "target.vhdx", "file-id", 10, "digest"), System = Dvd,
            RunToken = Token, StoreDirectory = folder };
        try
        {
            j.Save();
            // Exercise the real IMAPI and source-erasure path in the test process's private temp directory.
            Directory.CreateDirectory(j.Workspace);
            j.BuildAnswerMedia(new XDocument(new XElement("unattend", "synthetic")));
            Assert.IsFalse(File.Exists(j.XmlPath));
            Assert.AreEqual(j.IsoId, HostDiskResource.Image(j.IsoPath));
            using var input = File.OpenRead(j.IsoPath);
            var udf = UdfDirectory.TryRead(input, default);
            Assert.IsNotNull(udf);
            Assert.IsTrue(udf.ContainsKey("autounattend.xml"));
            Assert.IsFalse(File.ReadAllText(Path.Combine(folder, Vm.ToString("N"), "session.json")).Contains("synthetic"));
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    [TestMethod]
    public async Task RestartWithPartialCleanupAndManualLogonCanOnlyObserveOrClean()
    {
        var j = new InstallJournal { Disk = new(Vm, 2, "target.vhdx", "file-id", 10, "headers"),
            System = Dvd, Answer = Dvd with { Path = "unattend.iso" }, RunToken = Token, ColdBootStarted = true,
            Phase = WindowsInstallPhase.WaitingForFirstManualLogon, AnswerResult = "Ejected" };
        var json = JsonSerializer.Serialize(j, InstallJson.Default.InstallJournal);
        foreach (string secret in new[] { "password", "administrator", "credential", "Autounattend.xml", "<unattend" })
            Assert.IsFalse(json.Contains(secret, StringComparison.OrdinalIgnoreCase));
        var recovered = JsonSerializer.Deserialize(json, InstallJson.Default.InstallJournal)!;
        Assert.AreEqual(j.Answer, recovered.Answer);
        int saves = 0, cleanups = 0;
        Task<WindowsInstallStatus> Recover(bool ready) => WindowsUnattendedInstallService.RecoverAsync(recovered, false,
            t => { Assert.AreEqual(Token, t); return Task.FromResult(ready); }, _ => saves++,
            state => { cleanups++; Assert.AreEqual("Ejected", state.AnswerResult); state.Phase = WindowsInstallPhase.Completed; return Task.CompletedTask; });
        Assert.AreEqual(WindowsInstallPhase.WaitingForFirstManualLogon, WindowsUnattendedInstallService.Waiting(recovered));
        Assert.AreEqual(WindowsInstallPhase.WaitingForFirstManualLogon, (await Recover(false)).Phase);
        recovered.Phase = WindowsInstallPhase.OutcomeUnknown;
        recovered.LastError = "无法分配 4096 MB 的 RAM (0x800705AA)";
        var unknownStatus = await Recover(false);
        Assert.AreEqual(WindowsInstallPhase.OutcomeUnknown, unknownStatus.Phase);
        Assert.AreEqual("无法分配 4096 MB 的 RAM (0x800705AA)", unknownStatus.Error);
        Assert.AreEqual(0, saves);
        var completedStatus = await Recover(true);
        Assert.AreEqual(WindowsInstallPhase.Completed, completedStatus.Phase);
        Assert.IsNull(completedStatus.Error);
        Assert.AreEqual(WindowsInstallPhase.Completed, (await Recover(true)).Phase);
        Assert.AreEqual(1, cleanups);
        string item = VmMetadataService.SerializeItem("ExHyperV.UnattendDone", Token.ToString("D"));
        Assert.IsFalse(WindowsUnattendedInstallService.GuestReady([item], Token));
        string guest = item.Replace("<VALUE>4</VALUE>", "<VALUE>1</VALUE>", StringComparison.Ordinal);
        Assert.IsFalse(WindowsUnattendedInstallService.GuestReady([guest], Guid.NewGuid()));
        Assert.IsTrue(WindowsUnattendedInstallService.GuestReady([guest], Token));
    }

    [TestMethod]
    public void HyperVBootFailureEventXmlParserDistinguishesVmRecordAndSecureBoot()
    {
        var vmId = Guid.Parse("5B9E75AD-A360-4616-A7D2-63F0B45F4074");
        string timeoutXml = """
            <Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'>
              <System>
                <EventID>18603</EventID>
                <EventRecordID>20345</EventRecordID>
              </System>
              <UserData>
                <VmlEventLog xmlns='http://www.microsoft.com/Windows/Virtualization/Events'>
                  <VmName>NewVM</VmName>
                  <VmId>5B9E75AD-A360-4616-A7D2-63F0B45F4074</VmId>
                  <VmBootSourceResult>&lt;VmBootSourceResultDetail&gt;&lt;Status&gt;0x00010003&lt;/Status&gt;&lt;ExtendedStatus&gt;0x00000013&lt;/ExtendedStatus&gt;&lt;DevicePath&gt;Scsi(0,1)/\EFI\BOOT\BOOTAA64.EFI&lt;/DevicePath&gt;&lt;/VmBootSourceResultDetail&gt;</VmBootSourceResult>
                </VmlEventLog>
              </UserData>
            </Event>
            """;

        Assert.IsTrue(HyperVBootEventProbe.TryParseBootFailureEventXml(timeoutXml, vmId, 0, out var evt, out ulong recordId));
        Assert.AreEqual(20345UL, recordId);
        Assert.IsNotNull(evt);
        Assert.IsFalse(evt!.IsSecureBootViolation);
        Assert.AreEqual(1, evt.Details.Count);
        Assert.AreEqual("0x00010003", evt.Details[0].Status);
        Assert.AreEqual("0x00000013", evt.Details[0].ExtendedStatus);

        // Rejects another VM and already-processed RecordId.
        Assert.IsFalse(HyperVBootEventProbe.TryParseBootFailureEventXml(timeoutXml, Guid.NewGuid(), 0, out _, out _));
        Assert.IsFalse(HyperVBootEventProbe.TryParseBootFailureEventXml(timeoutXml, vmId, 20345, out _, out _));

        string secureBootXml = timeoutXml.Replace("0x00000013", "0x0000001A", StringComparison.Ordinal);
        Assert.IsTrue(HyperVBootEventProbe.TryParseBootFailureEventXml(secureBootXml, vmId, 0, out var sbEvt, out _));
        Assert.IsNotNull(sbEvt);
        Assert.IsTrue(sbEvt!.IsSecureBootViolation);
        StringAssert.Contains(HyperVBootEventProbe.FormatFailureReason(sbEvt, false), SR.Install_SecureBootBlockedMedia);
    }

    [TestMethod]
    public void BootReadThresholdsAdaptToIsoElToritoAndBootWimMetadata()
    {
        // Synthetic minimal ISO with Boot Record Volume Descriptor at sector 17 pointing to Boot Catalog at sector 22
        // containing BIOS entry (8 sectors = 4096 bytes) and UEFI section entry (3360 sectors = 1,720,320 bytes).
        var iso = new byte[24 * 2048];
        int vd = 17 * 2048;
        iso[vd] = 0x00;
        System.Text.Encoding.ASCII.GetBytes("CD001").CopyTo(iso, vd + 1);
        iso[vd + 6] = 0x01;
        System.Text.Encoding.ASCII.GetBytes("EL TORITO SPECIFICATION").CopyTo(iso, vd + 7);
        BitConverter.TryWriteBytes(iso.AsSpan(vd + 0x47, 4), 22u);
        iso[18 * 2048] = 0xFF;

        int cat = 22 * 2048;
        iso[cat] = 0x01; iso[cat + 1] = 0x00; iso[cat + 30] = 0x55; iso[cat + 31] = 0xAA; // Validation (BIOS)
        iso[cat + 32] = 0x88; BitConverter.TryWriteBytes(iso.AsSpan(cat + 32 + 6, 2), (ushort)8); // BIOS 4 KiB
        iso[cat + 64] = 0x91; iso[cat + 65] = 0xEF; BitConverter.TryWriteBytes(iso.AsSpan(cat + 64 + 2, 2), (ushort)1); // UEFI header
        iso[cat + 96] = 0x88; BitConverter.TryWriteBytes(iso.AsSpan(cat + 96 + 6, 2), (ushort)3360); // UEFI 1,720,320 bytes

        using var ms = new MemoryStream(iso);
        Assert.AreEqual(1_720_320UL, WindowsInstallationMedia.TryReadElToritoBootImageBytes(ms, 2));
        Assert.AreEqual(4_096UL, WindowsInstallationMedia.TryReadElToritoBootImageBytes(ms, 1));

        // Large Win11 ARM64 boot.wim (889 MiB) -> burst capped at 16 MiB, strictly above El Torito + margin.
        var win11 = WindowsUnattendedInstallService.ComputeBootReadThresholds(1_720_320UL, 889UL * 1024 * 1024);
        Assert.AreEqual(16UL * 1024 * 1024, win11.BurstBytes);
        Assert.IsTrue(win11.AbsoluteBytes > win11.BurstBytes + 1_720_320UL);

        // Smaller Win7 boot.wim (180 MiB) -> scales down to ~5.6 MiB.
        var win7 = WindowsUnattendedInstallService.ComputeBootReadThresholds(1_474_560UL, 180UL * 1024 * 1024);
        Assert.AreEqual((180UL * 1024 * 1024) / 32, win7.BurstBytes);

        // Tiny custom WinPE (24 MiB) -> clamped cleanly to El Torito + 1 MiB ceiling (~2.4 MiB), well below 24 MiB.
        var tinyPe = WindowsUnattendedInstallService.ComputeBootReadThresholds(1_474_560UL, 24UL * 1024 * 1024);
        Assert.AreEqual(1_474_560UL + 1024UL * 1024, tinyPe.BurstBytes);
        Assert.IsTrue(tinyPe.AbsoluteBytes < 24UL * 1024 * 1024);
    }

    [TestMethod]
    public async Task FirstBootAssistUsesIoAndEvent18603ProbesWithResetRecoveryAndFailFast()
    {
        const ulong Burst = 8UL * 1024 * 1024;
        const ulong Abs = 16UL * 1024 * 1024;
        var diskPerf = new WindowsUnattendedInstallService.BootStoragePerfSample(
            "C:-Hyper-V-NewVM-Virtual Hard Disks-NewVM.vhdx", 0, 21504);
        var duplicateOtherPerf = new WindowsUnattendedInstallService.BootStoragePerfSample(
            "D:-Archive-NewVM.vhdx", 5, 1024);
        var exact = WindowsUnattendedInstallService.MatchSingleStoragePerf(
            [diskPerf, duplicateOtherPerf], @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx");
        Assert.AreEqual(diskPerf, exact);

        // 1. Waits while ISO ReadBytes == 0 (0 wasted keys), fires Space when ISO read begins, confirms on boot.wim burst.
        var isoReads1 = new Queue<ulong>([0, 0, 1_890_304, 15_000_000]);
        ulong currentIso1 = 0;
        int sentKeys1 = 0;
        var res1 = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([12]),
            _ =>
            {
                if (isoReads1.Count > 0) currentIso1 = isoReads1.Dequeue();
                return Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([
                    diskPerf,
                    new("C:-Users-saniye-Downloads-Win11.ISO", 0, currentIso1)
                ]);
            },
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 900)),
            (_, _) => Task.FromResult<BootFailureEvent?>(null),
            () => { sentKeys1++; return Task.FromResult(true); },
            () => Task.FromResult(true),
            _ => Task.CompletedTask,
            default);
        Assert.IsTrue(res1.BootConfirmed);
        Assert.IsNull(res1.FailureReason);
        Assert.AreEqual(1, sentKeys1);

        // 2. Stops immediately on Disk.WriteOps > 0, Guest Heartbeat == 2, or already-loaded ISO >= Abs.
        int stoppedOnWrite = 0;
        var resWrite = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([12]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([
                new("C:-Hyper-V-NewVM-Virtual Hard Disks-NewVM.vhdx", 1, 21504)
            ]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 900)),
            (_, _) => Task.FromResult<BootFailureEvent?>(null),
            () => { stoppedOnWrite++; return Task.FromResult(true); },
            () => Task.FromResult(true),
            _ => Task.CompletedTask,
            default);
        Assert.IsTrue(resWrite.BootConfirmed);
        Assert.AreEqual(0, stoppedOnWrite);

        var bracketDiskPerf = new WindowsUnattendedInstallService.BootStoragePerfSample(
            "C:-Hyper-V-NewVM [2]-Virtual Hard Disks-NewVM [2].vhdx", 0, 9216);
        Assert.AreEqual(bracketDiskPerf, WindowsUnattendedInstallService.MatchSingleStoragePerf(
            [bracketDiskPerf], @"C:\Hyper-V\NewVM (2)\Virtual Hard Disks\NewVM (2).vhdx"));

        int stoppedOnGuestHeartbeat = 0;
        var resHb = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM (2)\Virtual Hard Disks\NewVM (2).vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([2]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([bracketDiskPerf]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 900)),
            (_, _) => Task.FromResult<BootFailureEvent?>(null),
            () => { stoppedOnGuestHeartbeat++; return Task.FromResult(true); },
            () => Task.FromResult(true),
            _ => Task.CompletedTask,
            default);
        Assert.IsTrue(resHb.BootConfirmed);
        Assert.AreEqual(0, stoppedOnGuestHeartbeat);

        // 3. Event 18603 timeout recovery: calls WMI Reset once -> ISO counter resets to 0 -> Space on ISO read -> Confirmed!
        var timeoutEvt = new BootFailureEvent(100, [new("0x00010003", "0x00000013", "Scsi(0,1)")]);
        int resets = 0, recoverKeys = 0;
        ulong recoveryIso = 2_054_144;
        var resRecover = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([
                diskPerf,
                new("C:-Users-saniye-Downloads-Win11.ISO", 0, recoveryIso)
            ]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 5000)),
            (minId, _) => Task.FromResult(minId < 100 ? timeoutEvt : null),
            () => { recoverKeys++; recoveryIso = 20_000_000; return Task.FromResult(true); },
            () => { resets++; recoveryIso = 1_890_304; return Task.FromResult(true); },
            _ => Task.CompletedTask,
            default);
        Assert.IsTrue(resRecover.BootConfirmed);
        Assert.IsNull(resRecover.FailureReason);
        Assert.AreEqual(1, resets);
        Assert.AreEqual(1, recoverKeys);

        // 4. Event 18603 Secure Boot violation -> Fail-fast IMMEDIATELY without resetting!
        var sbEvt = new BootFailureEvent(200, [new("0x00010003", "0x0000001A", "Scsi(0,1)")]);
        int sbResets = 0;
        var resSb = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([
                diskPerf,
                new("C:-Users-saniye-Downloads-Win11.ISO", 0, 2_054_144)
            ]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 4000)),
            (minId, _) => Task.FromResult(minId < 200 ? sbEvt : null),
            () => Task.FromResult(true),
            () => { sbResets++; return Task.FromResult(true); },
            _ => Task.CompletedTask,
            default);
        Assert.IsFalse(resSb.BootConfirmed);
        Assert.AreEqual(0, sbResets);
        Assert.IsNotNull(resSb.FailureReason);
        StringAssert.Contains(resSb.FailureReason, SR.Install_SecureBootBlockedMedia);

        // 5. Persistent Event 18603 after 1 reset -> Fail-fast with Event 18603 diagnostic!
        ulong nextEvtId = 300;
        int persistResets = 0;
        var resFail = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([
                diskPerf,
                new("C:-Users-saniye-Downloads-Win11.ISO", 0, 2_054_144)
            ]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 5000)),
            (_, _) => Task.FromResult<BootFailureEvent?>(new(++nextEvtId, [new("0x00010003", "0x00000013", "Scsi(0,1)")])),
            () => Task.FromResult(true),
            () => { persistResets++; return Task.FromResult(true); },
            _ => Task.CompletedTask,
            default);
        Assert.IsFalse(resFail.BootConfirmed);
        Assert.AreEqual(1, persistResets);
        Assert.IsNotNull(resFail.FailureReason);
        StringAssert.Contains(resFail.FailureReason, "18603");

        // 6. Fallback when storage perf is missing on first poll, then boot.wim burst confirms.
        int sentFallback = 0, perfPoll = 0;
        ulong isoBurstBytes = 1_890_304;
        var resFallback = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM (2)\Virtual Hard Disks\NewVM (2).vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>(
                perfPoll++ == 0 ? [] : [bracketDiskPerf, new("C:-Users-saniye-Downloads-Win11.ISO", 0, isoBurstBytes)]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((true, 600)),
            (_, _) => Task.FromResult<BootFailureEvent?>(null),
            () => { sentFallback++; isoBurstBytes += 12_000_000; return Task.FromResult(true); },
            () => Task.FromResult(true),
            _ => Task.CompletedTask,
            default);
        Assert.IsTrue(resFallback.BootConfirmed);
        Assert.AreEqual(2, sentFallback);

        // 7. Fail-fast when VM stops during first boot.
        var resStopped = await WindowsUnattendedInstallService.AssistFirstBootCoreAsync(
            @"C:\Hyper-V\NewVM\Virtual Hard Disks\NewVM.vhdx",
            @"C:\Users\saniye\Downloads\Win11.ISO",
            System.Diagnostics.Stopwatch.StartNew(),
            Burst, Abs,
            _ => Task.FromResult<ushort[]>([]),
            _ => Task.FromResult<IReadOnlyList<WindowsUnattendedInstallService.BootStoragePerfSample>>([]),
            _ => Task.FromResult<(bool Running, ulong Uptime)?>((false, 0)),
            (_, _) => Task.FromResult<BootFailureEvent?>(null),
            () => Task.FromResult(true),
            () => Task.FromResult(true),
            _ => Task.CompletedTask,
            default);
        Assert.IsFalse(resStopped.BootConfirmed);
        Assert.IsNotNull(resStopped.FailureReason);
        StringAssert.Contains(resStopped.FailureReason, SR.Install_VmStoppedFirstBoot);
    }
}
